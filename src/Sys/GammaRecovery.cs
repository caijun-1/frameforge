using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace FrameForge.Sys
{
    // GDI 的 DISPLAY1 等名称会被重新编号；只用它打开当前连接的 DC，
    // 快照按监视器设备接口标识索引，不能按屏幕顺序或临时句柄索引。
    internal abstract class GammaOutput : IDisposable
    {
        internal readonly string Name;
        internal readonly string Key;

        protected GammaOutput(string name, string interfaceName)
        {
            Name = name;
            Key = "monitor:" + GammaRecovery.Hash(interfaceName.ToUpperInvariant());
        }

        internal abstract ushort[] Read();
        internal abstract bool Write(ushort[] ramp);
        public abstract void Dispose();
    }

    internal sealed class WindowsGammaOutput : GammaOutput
    {
        private IntPtr dc;

        private WindowsGammaOutput(string name, string id, IntPtr handle) : base(name, id)
        {
            dc = handle;
        }

        internal static List<GammaOutput> Connected()
        {
            var outputs = new List<GammaOutput>();
            // 直接枚举，避免 WM_DISPLAYCHANGE 中 Screen.AllScreens 的旧缓存。
            const uint attached = 1, active = 1, getInterface = 1, mirrorDriver = 8;
            int size = Marshal.SizeOf(typeof(Display.DisplayDevice));
            try
            {
                for (uint i = 0; i < 128; i++)
                {
                    var adapter = new Display.DisplayDevice { Size = size };
                    if (!Display.EnumDisplayDevices(null, i, ref adapter, 0)) break;
                    if ((adapter.StateFlags & (attached | mirrorDriver)) != attached || string.IsNullOrEmpty(adapter.DeviceName)) continue;
                    string id = null;
                    for (uint j = 0; j < 64; j++)
                    {
                        var monitor = new Display.DisplayDevice { Size = size };
                        if (!Display.EnumDisplayDevices(adapter.DeviceName, j, ref monitor, getInterface)) break;
                        if ((monitor.StateFlags & active) == 0) continue;
                        // 复制模式下不能将多个物理屏的不同快照写入同一个 DC。
                        if (id != null || string.IsNullOrEmpty(monitor.DeviceID)) { id = null; break; }
                        id = monitor.DeviceID;
                    }
                    if (id == null) continue;
                    IntPtr dc = Native.CreateDC("DISPLAY", adapter.DeviceName, IntPtr.Zero, IntPtr.Zero);
                    if (dc != IntPtr.Zero) outputs.Add(new WindowsGammaOutput(adapter.DeviceName, id, dc));
                }
            }
            catch (Exception ex) { Log.Warn("gamma enumeration: " + ex.Message); }
            return outputs;
        }

        internal override ushort[] Read()
        {
            var values = new ushort[768];
            return Native.GetDeviceGammaRamp(dc, values) ? values : null;
        }

        internal override bool Write(ushort[] ramp) { return Native.SetDeviceGammaRamp(dc, ramp); }

        public override void Dispose()
        {
            if (dc != IntPtr.Zero) Native.DeleteDC(dc);
            dc = IntPtr.Zero;
        }
    }

    /// <summary>
    /// GammaWorker 单线程序列化。先持久保存原始 LUT，再允许设备写入。
    /// 开关滤镜与恢复是否完成分开管理：待恢复的离线设备不应重启已关闭的滤镜。
    /// </summary>
    internal sealed partial class GammaRecovery
    {
        private const int Words = 3 * 256;
        private readonly Func<List<GammaOutput>> enumerate;
        private readonly Journal local;
        private readonly List<Journal> legacy = new List<Journal>();
        private readonly Action<string> warn;
        private List<GammaOutput> outputs;
        private DateTime warnedAt;

        internal static GammaRecovery ForWindows()
        {
            const string marker = "filter_gamma.dat";
            string oldDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "FrameForge");
            return new GammaRecovery(WindowsGammaOutput.Connected, Path.Combine(Settings.Dir, "filter_gamma_v2.dat"),
                Log.Warn, Path.Combine(Settings.Dir, marker), Path.Combine(oldDir, marker));
        }

        private GammaRecovery(Func<List<GammaOutput>> connected, string userPath, Action<string> warning, params string[] oldPaths)
        {
            enumerate = connected;
            warn = warning;
            local = new Journal(userPath, Warn, false);
            foreach (string path in oldPaths) legacy.Add(new Journal(path, Warn, true));
        }

        private void Warn(string message)
        {
            if ((DateTime.UtcNow - warnedAt).TotalSeconds < 30) return;
            warnedAt = DateTime.UtcNow;
            warn(message);
        }

        private List<GammaOutput> Devices()
        {
            if (outputs != null && outputs.Count != 0) return outputs;
            outputs = enumerate();
            // 标识重复时无法区分两份原始曲线，两个都跳过，不按枚举顺序猜测。
            var seen = new HashSet<string>();
            var duplicate = new HashSet<string>();
            foreach (GammaOutput device in outputs) if (!seen.Add(device.Key)) duplicate.Add(device.Key);
            for (int i = outputs.Count - 1; i >= 0; i--)
            {
                if (!duplicate.Contains(outputs[i].Key)) continue;
                try { outputs[i].Dispose(); } catch { }
                outputs.RemoveAt(i);
            }
            return outputs;
        }

        internal void ReleaseDisplays()
        {
            if (outputs == null) return;
            foreach (GammaOutput output in outputs) try { output.Dispose(); } catch { }
            outputs = null;
        }

        private sealed class Snapshot
        {
            internal ushort[] Original, Effect, Previous;
            // Previous is an exact device readback: the last pre-write state, or the
            // attested quantized target after success. Kept in the v1.7.3 disk format.
            internal bool MatchesTarget(ushort[] current)
            {
                return Equal(current, Effect)
                    || (Equal(current, Previous) && Verified(current, Effect));
            }
            internal bool Owns(ushort[] current)
            {
                return Equal(current, Original) || Equal(current, Effect) || Equal(current, Previous);
            }
        }

        private bool UnresolvedLegacy(List<GammaOutput> devices, Dictionary<string, ushort[]> readings)
        {
            foreach (Journal journal in legacy)
            {
                if (!journal.Load()) return true; // unreadable legacy may refer to another GDI name
                if (journal.Records.Count == 0) continue;
                // Don't delete alias-only legacy bytes or trust a single matching GDI name.
                // If every attached output is present and already reads its original, it
                // can be used safely for this pass, but keep the legacy marker for migration.
                if (journal.Records.Count != devices.Count) return true;
                foreach (GammaOutput output in devices)
                {
                    Snapshot saved;
                    ushort[] current;
                    if (!journal.Records.TryGetValue(output.Name, out saved)
                        || !readings.TryGetValue(output.Key, out current) || !Equal(current, saved.Original)) return true;
                }
            }
            return false;
        }

        internal bool Partial { get; private set; }
        internal bool LegacyBlocked { get; private set; }

        internal bool Apply(ushort[] ramp) { return Apply(ramp, delegate { return true; }); }

        internal bool Apply(ushort[] ramp, Func<bool> wanted)
        {
            Partial = LegacyBlocked = false;
            if (ramp == null || ramp.Length != Words || !wanted() || !local.Load()) return false;
            var connected = Devices();
            var readings = new Dictionary<string, ushort[]>();
            foreach (GammaOutput output in connected)
            {
                if (!wanted()) return false;
                try { readings[output.Key] = output.Read(); }
                catch (Exception ex) { Warn("gamma read: " + ex.Message); }
            }
            var before = new Dictionary<string, ushort[]>();
            Dictionary<string, Snapshot> edits = null;
            bool newScreenBlocked = UnresolvedLegacy(connected, readings);
            int successes = 0;
            foreach (GammaOutput output in connected)
            {
                if (!wanted()) return false;
                try
                {
                    ushort[] current;
                    if (!readings.TryGetValue(output.Key, out current) || current == null || current.Length != Words) continue;
                    Snapshot saved;
                    if (local.Records.TryGetValue(output.Key, out saved))
                    {
                        if (!saved.Owns(current)) { Warn("gamma: external calibration retained"); continue; }
                        if (Equal(saved.Effect, ramp) && saved.MatchesTarget(current)) { successes++; continue; }
                        if (Equal(current, ramp)) { successes++; continue; }
                    }
                    else
                    {
                        if (newScreenBlocked)
                        {
                            LegacyBlocked = true;
                            Warn("gamma: legacy backup unresolved; check original Windows calibration before retry");
                            continue;
                        }
                        // An indistinguishable/no-op setting does not require ownership.
                        if (Verified(current, ramp)) { successes++; continue; }
                    }

                    ushort[] original = saved == null ? current : saved.Original;
                    if (edits == null) edits = local.Copy();
                    edits[output.Key] = new Snapshot
                    {
                        Original = original, Effect = (ushort[])ramp.Clone(),
                        Previous = Equal(current, original) ? null : current
                    };
                    before[output.Key] = current;
                }
                catch (Exception ex) { Warn("gamma read: " + ex.Message); }
            }
            // Back up all displays before any writes; a failed journal update prevents every new mutation.
            if (edits != null && wanted() && local.Commit(edits))
            {
                var verified = local.Copy();
                var quantized = new List<KeyValuePair<GammaOutput, ushort[]>>();
                foreach (GammaOutput output in connected)
                {
                    if (!wanted()) break;
                    ushort[] prior;
                    if (!before.TryGetValue(output.Key, out prior)) continue;
                    try
                    {
                        if (!Equal(output.Read(), prior)) continue; // changed after prepare
                        if (!wanted() || !output.Write(ramp)) continue;
                        ushort[] actual = output.Read();
                        if (!Verified(actual, ramp) || Equal(actual, prior))
                        {
                            Warn("gamma: driver did not confirm the requested ramp");
                            continue;
                        }
                        if (Equal(actual, ramp)) successes++;
                        else
                        {
                            verified[output.Key] = new Snapshot
                            {
                                Original = local.Records[output.Key].Original, Effect = ramp, Previous = actual
                            };
                            quantized.Add(new KeyValuePair<GammaOutput, ushort[]>(output, actual));
                        }
                    }
                    catch (Exception ex) { Warn("gamma write: " + ex.Message); }
                }
                // Finish the recovery record even if a pause arrived during a driver call.
                if (quantized.Count != 0)
                {
                    if (local.Commit(verified)) successes += quantized.Count;
                    else
                    {
                        // Don't claim a state we can't recover. Best effort cancellation, but only
                        // if the output still reads exactly what we just wrote.
                        foreach (var item in quantized)
                        {
                            try
                            {
                                if (Equal(item.Key.Read(), item.Value)) item.Key.Write(before[item.Key.Key]);
                            }
                            catch (Exception ex) { Warn("gamma rollback: " + ex.Message); }
                        }
                    }
                }
            }
            Partial = successes > 0 && successes < connected.Count;
            return successes > 0;
        }

        internal void Restore()
        {
            ReleaseDisplays();
            try
            {
                RestoreSaved();
            }
            finally { ReleaseDisplays(); }
        }

        private void RestoreSaved()
        {
            if (!local.Load() || local.Records.Count == 0) return;
            var next = local.Copy();
            foreach (GammaOutput output in Devices())
            {
                string key = output.Key;
                Snapshot saved;
                if (!local.Records.TryGetValue(key, out saved)) continue;
                ushort[] original = saved.Original;
                try
                {
                    ushort[] current = output.Read();
                    if (!Verified(current, original))
                    {
                        // A newly quantized or foreign value without an attested snapshot is
                        // not ours after restart. Don't turn proximity into ownership.
                        if (!saved.Owns(current))
                        {
                            Warn("gamma: unexpected current calibration; retaining backup without overwriting");
                            continue;
                        }
                        if (current == null || !Equal(output.Read(), current) || !output.Write(original)
                            || !Verified(output.Read(), original))
                        {
                            Warn("gamma: restore not verified; snapshot retained");
                            continue;
                        }
                    }
                    next.Remove(key);
                }
                catch (Exception ex) { Warn("gamma restore: " + ex.Message); }
            }
            if (next.Count != local.Records.Count) local.Commit(next);
        }

        internal static bool Equal(ushort[] a, ushort[] b)
        {
            if (a == null || b == null || a.Length != Words || b.Length != Words) return false;
            for (int i = 0; i < Words; i++) if (a[i] != b[i]) return false;
            return true;
        }

        // Constrained quantization models used only to attest readback from a known
        // write, never to guess that some different current curve is ours.
        private static bool Verified(ushort[] actual, ushort[] expected)
        {
            if (Equal(actual, expected)) return true;
            if (actual == null || expected == null || actual.Length != Words || expected.Length != Words) return false;
            for (int bits = 8; bits <= 14; bits += 2)
            {
                int shift = 16 - bits, max = (1 << bits) - 1;
                bool align = true, expanded = true, rounded = true;
                for (int i = 0; i < Words && (align || expanded || rounded); i++)
                {
                    int q = expected[i] >> shift;
                    int nearest = (expected[i] * max + 32767) / 65535;
                    if (actual[i] != q << shift) align = false;
                    if (actual[i] != ((q << shift) | (q >> (bits - shift)))) expanded = false;
                    if (actual[i] != (nearest * 65535 + max / 2) / max) rounded = false;
                }
                if (align || expanded || rounded) return true;
            }
            return false;
        }

        internal static string Hash(string input)
        {
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(input))).Replace("-", "");
        }

        // 身份与三通道快照一起校验，损坏或未知文件保留原样。历史记录为 DISPLAYn=base64。
        private sealed class Journal
        {
            private readonly string path;
            private readonly Action<string> warn;
            private bool loaded;
            internal Dictionary<string, Snapshot> Records = new Dictionary<string, Snapshot>(StringComparer.OrdinalIgnoreCase);

            internal readonly bool Legacy;

            internal Journal(string file, Action<string> warning, bool legacy)
            {
                path = file;
                warn = warning;
                Legacy = legacy;
            }

            internal Dictionary<string, Snapshot> Copy()
            {
                return new Dictionary<string, Snapshot>(Records, StringComparer.OrdinalIgnoreCase);
            }

            private static ushort[] Decode(string field)
            {
                byte[] raw = Convert.FromBase64String(field);
                if (raw.Length != Words * 2) throw new InvalidDataException("invalid gamma size");
                ushort[] ramp = new ushort[Words];
                Buffer.BlockCopy(raw, 0, ramp, 0, raw.Length);
                return ramp;
            }

            private static string Encode(ushort[] ramp)
            {
                byte[] raw = new byte[Words * 2];
                Buffer.BlockCopy(ramp, 0, raw, 0, raw.Length);
                return Convert.ToBase64String(raw);
            }

            internal bool Load()
            {
                if (loaded) return true;
                try
                {
                    var records = Copy();
                    using (var fs = File.OpenRead(path))
                    using (var reader = new StreamReader(fs, Encoding.UTF8))
                    {
                        if (fs.Length > 1024 * 1024) throw new InvalidDataException("gamma journal too large");
                        string line;
                        while ((line = reader.ReadLine()) != null)
                        {
                            if (line.Length == 0) continue;
                            int split = line.IndexOf('=');
                            if (split <= 0) throw new InvalidDataException("invalid gamma record");
                            string key = line.Substring(0, split);
                            int separator = line.IndexOf('|', split);
                            if (!Legacy)
                            {
                                if (!key.StartsWith("monitor:", StringComparison.Ordinal) || separator < 0
                                    || Hash(line.Substring(0, separator)) != line.Substring(separator + 1))
                                    throw new InvalidDataException("gamma checksum");
                                line = line.Substring(0, separator);
                            }
                            else if (!key.StartsWith(@"\\.\DISPLAY", StringComparison.OrdinalIgnoreCase))
                                throw new InvalidDataException("missing gamma checksum");
                            string[] fields = line.Substring(split + 1).Split(':');
                            if (Legacy ? fields.Length != 1 : (fields.Length != 2 && fields.Length != 3))
                                throw new InvalidDataException("invalid gamma fields");
                            records.Add(key, new Snapshot
                            {
                                Original = Decode(fields[0]), Effect = Legacy ? null : Decode(fields[1]),
                                Previous = fields.Length == 3 ? Decode(fields[2]) : null
                            });
                        }
                    }
                    Records = records;
                }
                catch (FileNotFoundException) { }
                catch (DirectoryNotFoundException) { }
                catch (Exception ex) { warn("gamma journal read: " + ex.Message); return false; }
                loaded = true;
                return true;
            }

            internal bool Commit(Dictionary<string, Snapshot> next)
            {
                // 不直接覆盖，也不在原子替换失败后退回截断式复制：旧备份必须完整。
                string tmp = null;
                try
                {
                    if (next.Count == 0) File.Delete(path);
                    else
                    {
                        var text = new StringBuilder();
                        foreach (var pair in next)
                        {
                            Snapshot value = pair.Value;
                            string line = pair.Key + "=" + Encode(value.Original);
                            if (!Legacy) line += ":" + Encode(value.Effect);
                            if (!Legacy && value.Previous != null) line += ":" + Encode(value.Previous);
                            text.Append(line);
                            if (!Legacy) text.Append('|').Append(Hash(line));
                            text.Append('\n');
                        }
                        if (text.Length > 1024 * 1024) throw new InvalidDataException("gamma journal too large");
                        Directory.CreateDirectory(Path.GetDirectoryName(path));
                        tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                        using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
                        using (var writer = new StreamWriter(fs, new UTF8Encoding(false)))
                        {
                            writer.Write(text.ToString());
                            writer.Flush();
                            fs.Flush(true);
                        }
                        if (File.Exists(path)) File.Replace(tmp, path, null);
                        else File.Move(tmp, path);
                        tmp = null;
                    }
                    Records = next;
                    return true;
                }
                catch (Exception ex) { warn("gamma journal commit: " + ex.Message); return false; }
                finally { if (tmp != null) try { File.Delete(tmp); } catch { } }
            }
        }
    }
}
