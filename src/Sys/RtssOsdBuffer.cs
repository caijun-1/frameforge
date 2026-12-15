using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace FrameForge.Sys
{
    // RTSS v2 shared OSD table. Keep the borrowed view and its logical field bounds
    // separate from opening the mapping so the exact protocol can be tested in memory.
    internal sealed class RtssOsdBuffer
    {
        internal const int Signature = 0x52545353;
        private const string Owner = "FrameForge";
        private const int Counter = 32, LegacySize = 256, OwnerOffset = 256, OwnerSize = 256, ExtendedOffset = 512, ExtendedSize = 4096;
        private static readonly byte[] ownerBytes = Encoding.ASCII.GetBytes(Owner);
        private static readonly byte[] zeros = new byte[ExtendedSize];
        private readonly IntPtr view;
        private readonly int offset, size, count, textOffset, capacity;
        private int slot = -1;
        private string published;

        private RtssOsdBuffer(IntPtr view, int offset, int size, int count, bool ext)
        {
            this.view = view;
            this.offset = offset;
            this.size = size;
            this.count = count;
            textOffset = ext ? ExtendedOffset : 0;
            capacity = ext ? Math.Min(ExtendedSize, size - ExtendedOffset) : LegacySize;
        }

        internal static RtssOsdBuffer Open(IntPtr view, long available)
        {
            if (view == IntPtr.Zero || available < 36 || Marshal.ReadInt32(view) != Signature) return null;
            int version = Marshal.ReadInt32(view, 4);
            int size = Marshal.ReadInt32(view, 20);
            int offset = Marshal.ReadInt32(view, 24);
            int count = Marshal.ReadInt32(view, 28);
            bool extended = version >= 0x00020007;
            if (version < 0x00020000 || version >= 0x00030000 || size < 512 || offset < 36 || count < 2
                || (extended && size < ExtendedOffset + 2)
                || (long)offset + (long)size * count > Math.Min(available, int.MaxValue))
                return null;
            return new RtssOsdBuffer(view, offset, size, count, extended);
        }

        private IntPtr Entry(int i, int field)
        { return IntPtr.Add(view, offset + i * size + field); }

        private bool IsOwned(int i)
        {
            if (i < 1 || i >= count) return false;
            IntPtr address = Entry(i, OwnerOffset);
            for (int n = 0; n < ownerBytes.Length; n++)
                if (Marshal.ReadByte(address, n) != ownerBytes[n]) return false;
            return Marshal.ReadByte(address, ownerBytes.Length) == 0;
        }

        private bool Alive { get { return Marshal.ReadInt32(view) == Signature; } }

        internal bool Publish(string text)
        {
            if (!Alive || string.IsNullOrEmpty(text)) return false;
            if (IsOwned(slot) && text == published) return true;
            if (!IsOwned(slot))
            {
                slot = -1;
                // A previous process may have crashed with our slot still reserved.
                for (int i = 1; i < count; i++)
                    if (IsOwned(i)) { slot = i; break; }
                if (slot < 0)
                {
                    for (int i = 1; i < count; i++)
                        if (Marshal.ReadByte(Entry(i, OwnerOffset)) == 0)
                        {
                            Marshal.Copy(zeros, 0, Entry(i, OwnerOffset), OwnerSize);
                            Marshal.Copy(ownerBytes, 0, Entry(i, OwnerOffset), ownerBytes.Length);
                            slot = i;
                            break;
                        }
                }
                if (slot < 0) return false;
            }

            byte[] bytes = EncodeText(text, capacity);
            if (bytes.Length == 0) return false;
            IntPtr address = Entry(slot, textOffset);
            Marshal.Copy(zeros, 0, address, capacity);
            Marshal.Copy(bytes, 0, address, bytes.Length);
            Changed();
            published = text;
            return true;
        }

        internal void ReleaseOwned()
        {
            slot = -1;
            published = null;
            if (!Alive) return;
            bool changed = false;
            // Also reclaim duplicate entries left by old builds. Never reserve a slot to clear it.
            for (int i = 1; i < count; i++)
            {
                if (!IsOwned(i)) continue;
                Marshal.Copy(zeros, 0, Entry(i, 0), LegacySize);
                if (textOffset != 0) Marshal.Copy(zeros, 0, Entry(i, textOffset), capacity);
                // Clear the owner last: after that another client may take the slot.
                Marshal.Copy(zeros, 0, Entry(i, OwnerOffset), OwnerSize);
                changed = true;
            }
            if (changed) Changed();
        }

        private void Changed()
        { Marshal.WriteInt32(view, Counter, unchecked(Marshal.ReadInt32(view, Counter) + 1)); }

        private static byte[] EncodeText(string text, int cap)
        {
            Encoding enc = Encoding.Default;
            if (enc.GetByteCount(text) <= cap - 1) return enc.GetBytes(text);
            // Legacy slots are only 256 bytes. Drop formatting before truncating, avoiding
            // a dangling <C>/<S> tag leaking into the next provider's OSD.
            text = Regex.Replace(text, @"<[CS](?:=[^>]+)?>", "");
            if (enc.GetByteCount(text) <= cap - 1) return enc.GetBytes(text);
            int lo = 0, hi = text.Length;
            char[] chars = text.ToCharArray();
            while (lo < hi)
            {
                int mid = (lo + hi + 1) / 2;
                if (enc.GetByteCount(chars, 0, mid) <= cap - 1) lo = mid;
                else hi = mid - 1;
            }
            if (lo > 0 && char.IsHighSurrogate(chars[lo - 1])) lo--;
            return enc.GetBytes(chars, 0, lo);
        }

        internal static bool SelfTest()
        {
            foreach (bool ext in new[] { false, true })
            {
                const int off = 36;
                int step = ext ? 4608 : 512;
                int total = off + step * 3;
                IntPtr mem = Marshal.AllocHGlobal(total);
                try
                {
                    Marshal.Copy(new byte[total], 0, mem, total);
                    Marshal.WriteInt32(mem, Signature);
                    Marshal.WriteInt32(mem, 4, ext ? 0x00020007 : 0x00020006);
                    Marshal.WriteInt32(mem, 20, step);
                    Marshal.WriteInt32(mem, 24, off);
                    Marshal.WriteInt32(mem, 28, 3);
                    const int owner = 256;
                    Marshal.WriteByte(mem, off + step + owner, 66);
                    Marshal.WriteByte(mem, off + step * 2 + owner, 67);
                    if (Open(mem, total - 1) != null) return false;
                    var buffer = Open(mem, total);
                    if (buffer == null || buffer.Publish("must-fallback")) return false;
                    buffer.ReleaseOwned();
                    if (Marshal.ReadByte(mem, off + step + owner) != 66 || Marshal.ReadInt32(mem, Counter) != 0) return false;
                    Marshal.WriteByte(mem, off + step * 2 + owner, 0);
                    if (!buffer.Publish("<C=FF123456>" + new string('x', 300) + "<C>")) return false;
                    int text = off + step * 2 + (ext ? 512 : 0);
                    if (Marshal.ReadByte(mem, text) != (ext ? (byte)'<' : (byte)'x')) return false;
                    if (!buffer.IsOwned(2)) return false; // writing legacy text must not overwrite the owner
                    var reopened = Open(mem, total);
                    if (reopened == null || !reopened.Publish("reuse") || !reopened.IsOwned(2)) return false;
                    int stamp = Marshal.ReadInt32(mem, Counter);
                    if (!reopened.Publish("reuse") || Marshal.ReadInt32(mem, Counter) != stamp) return false;
                    reopened.ReleaseOwned();
                    if (reopened.IsOwned(2) || Marshal.ReadByte(mem, text) != 0
                        || Marshal.ReadByte(mem, off + step + owner) != 66 || Marshal.ReadInt32(mem, Counter) != stamp + 1) return false;
                }
                finally { Marshal.FreeHGlobal(mem); }
            }
            return true;
        }
    }
}
