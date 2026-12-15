using System;
using System.Collections.Generic;
using System.Globalization;

namespace FrameForge.Sys
{
    internal struct HotkeyGesture
    {
        internal readonly uint Modifiers, Key;
        private HotkeyGesture(uint modifiers, uint key) { Modifiers = modifiers; Key = key; }

        internal static bool TryParse(string text, out HotkeyGesture result)
        {
            result = new HotkeyGesture();
            string[] p = (text ?? "").Split('+');
            if (p.Length < 3 || p.Length > 4) return false;
            uint mask = 0, key = 0;
            for (int i = 0; i < p.Length - 1; i++)
            {
                string part = p[i].Trim().ToUpperInvariant();
                uint bit = part == "CTRL" || part == "CONTROL" ? 2u : part == "ALT" ? 1u : part == "SHIFT" ? 4u : 0u;
                if (bit == 0 || (mask & bit) != 0) return false;
                mask |= bit;
            }
            string k = p[p.Length - 1].Trim().ToUpperInvariant();
            if (k.Length == 1 && ((k[0] >= 'A' && k[0] <= 'Z') || (k[0] >= '0' && k[0] <= '9'))) key = k[0];
            else if (k.Length >= 2 && k[0] == 'F')
            {
                int f;
                if (int.TryParse(k.Substring(1), NumberStyles.None, CultureInfo.InvariantCulture, out f) && f >= 1 && f <= 11)
                    key = (uint)(0x70 + f - 1);
            }
            if (key == 0) return false;
            result = new HotkeyGesture(mask, key);
            return true;
        }

        internal bool Same(HotkeyGesture other) { return Modifiers == other.Modifiers && Key == other.Key; }

        internal static string Normalize(string raw, string fallback)
        { HotkeyGesture gesture; return TryParse(raw, out gesture) ? gesture.ToString() : fallback; }

        public override string ToString()
        {
            return ((Modifiers & 2) != 0 ? "Ctrl+" : "") + ((Modifiers & 1) != 0 ? "Alt+" : "")
                + ((Modifiers & 4) != 0 ? "Shift+" : "")
                + (Key >= 0x70 ? "F" + (Key - 0x70 + 1).ToString(CultureInfo.InvariantCulture) : ((char)Key).ToString());
        }
    }

    /// <summary>Register the replacement under a spare id before releasing the working shortcut.</summary>
    internal sealed class HotkeyBindings : IDisposable
    {
        internal const int Unbound = -1, SaveFailed = -2, Conflict = 1409;
        private readonly Func<int, HotkeyGesture, int> register;
        private readonly Action<int> unregister;
        private readonly HashSet<int> held = new HashSet<int>();
        private readonly int[] ids = new int[4];
        private readonly int[] errors = { Unbound, Unbound, Unbound, Unbound };
        private readonly HotkeyGesture[] gesture = new HotkeyGesture[4];

        internal HotkeyBindings(Func<int, HotkeyGesture, int> register, Action<int> unregister)
        { this.register = register; this.unregister = unregister; }

        internal int ErrorFor(int action) { return errors[action]; }

        internal int Resolve(int token)
        {
            for (int i = 1; i < ids.Length; i++) if (token != 0 && ids[i] == token) return i;
            return 0;
        }

        internal void Initial(int action, HotkeyGesture next)
        { errors[action] = Bind(action, next, null); }

        internal int Bind(int action, HotkeyGesture next, Func<bool> persist)
        {
            int old = ids[action];
            if (old != 0 && gesture[action].Same(next)) return 0;
            for (int i = 1; i < ids.Length; i++)
                if (i != action && ids[i] != 0 && gesture[i].Same(next)) return Conflict;
            int spare = old == action ? action + 100 : action;
            int error = register(spare, next);
            if (error != 0) return error;
            held.Add(spare);
            try
            {
                if (persist != null && !persist()) { Release(spare); return SaveFailed; }
            }
            catch { Release(spare); return SaveFailed; }
            if (old != 0) Release(old);
            ids[action] = spare;
            gesture[action] = next;
            errors[action] = 0;
            return 0;
        }

        private void Release(int id)
        {
            try { unregister(id); held.Remove(id); }
            catch { /* Dispose will retry anything that wasn't released. */ }
        }

        public void Dispose()
        {
            foreach (int id in new List<int>(held)) Release(id);
            Array.Clear(ids, 0, ids.Length);
        }

        internal static bool SelfTest()
        {
            var active = new Dictionary<int, HotkeyGesture>();
            HotkeyGesture first, collision, second, invalid;
            if (!HotkeyGesture.TryParse("ctrl + ALT + b", out first) || first.ToString() != "Ctrl+Alt+B"
                || !HotkeyGesture.TryParse("Shift+Ctrl+F10", out second) || second.ToString() != "Ctrl+Shift+F10"
                || HotkeyGesture.TryParse("Ctrl+Alt+F12", out invalid) || HotkeyGesture.TryParse("Alt+A", out invalid)
                || HotkeyGesture.TryParse("Alt+Alt+A", out invalid) || !HotkeyGesture.TryParse("Ctrl+Alt+C", out collision)) return false;
            using (var hooks = new HotkeyBindings(delegate(int id, HotkeyGesture key)
            {
                if (key.Same(collision)) return Conflict;
                active.Add(id, key);
                return 0;
            }, delegate(int id) { active.Remove(id); }))
            {
                hooks.Initial(1, first);
                hooks.Initial(2, collision);
                if (hooks.ErrorFor(1) != 0 || hooks.ErrorFor(2) != Conflict || hooks.Resolve(1) != 1) return false;
                if (hooks.Bind(1, collision, delegate { return true; }) != Conflict || hooks.Resolve(1) != 1) return false;
                if (hooks.Bind(1, second, delegate { return false; }) != SaveFailed || !active.ContainsKey(1)
                    || active.ContainsKey(101)) return false;
                if (hooks.Bind(1, second, delegate { return true; }) != 0 || active.ContainsKey(1)
                    || hooks.Resolve(1) != 0 || hooks.Resolve(101) != 1 || hooks.Bind(2, second, null) != Conflict) return false;
            }
            return active.Count == 0;
        }
    }
}
