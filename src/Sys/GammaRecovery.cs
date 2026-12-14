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
    /// UI 线程独占。先把原始 LUT 落盘，再允许设备写入；换 DC 并不结束事务。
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
            internal ushort[] Original, Effect, Previous, Observed;
            internal bool AppliedHere; // 仅当前进程可信；不会跨越崩溃。

            internal bool Recognizes(ushort[] current)
            {
                // 记录写入前的实际读数，覆盖“新目标已落盘，尚未完成写入”这个崩溃窗口。
                if (Restored(current, Original) || Restored(current, Effect) || Restored(current, Previous)
                    || Equal(current, Observed)) return true;
                // 分辨率切换时驱动可能清成线性表；只允许当前会话继续接管该已知重置。
                if (!AppliedHere || current == null || current.Length != Words) return false;
                for (int i = 0; i < Words; i++)
                {
                    int value = i % 256;
                    if (current[i] != value * 257 && current[i] != value * 256) return false;
                }
                return true;
            }
        }

        private bool LegacyConflict(GammaOutput output, ushort[] current)
        {
            foreach (Journal journal in legacy)
            {
                Snapshot saved;
                if (!journal.Load() || !journal.Records.TryGetValue(output.Name, out saved)) continue;
                // 旧版崩溃时留下的效果不能当成新原值。每次初次接管前重读，校准恢复后可重试。
                if (!Restored(current, saved.Original))
                {
                    Warn("gamma: unresolved legacy snapshot; back up filter_gamma.dat and check Windows color calibration");
                    return true;
                }
            }
            return false;
        }

        internal bool Apply(ushort[] ramp)
        {
            if (ramp == null || ramp.Length != Words || !local.Load()) return false;
            var connected = Devices();
            Dictionary<string, Snapshot> next = null;
            // 一次保存所有新增屏幕，再写入任何一个，避免共用硬件 LUT 时把已调色值备份。
            foreach (GammaOutput output in connected)
            {
                Snapshot saved;
                local.Records.TryGetValue(output.Key, out saved);
                if (saved != null && Equal(saved.Effect, ramp)) continue; // 例行补写不重复落盘。
                try
                {
                    ushort[] current = output.Read();
                    if (current == null || current.Length != Words) continue;
                    if (saved == null ? LegacyConflict(output, current) : !saved.Recognizes(current)) continue;
                    ushort[] original = saved == null ? current : saved.Original;
                    if (next == null) next = local.Copy();
                    next[output.Key] = new Snapshot
                    {
                        Original = original, Effect = (ushort[])ramp.Clone(),
                        Previous = Equal(current, original) ? null : current,
                        AppliedHere = saved != null && saved.AppliedHere
                    };
                }
                catch (Exception ex) { Warn("gamma read: " + ex.Message); }
            }
            if (next != null) local.Commit(next);
            bool any = false;
            foreach (GammaOutput output in connected)
            {
                // 日志写入失败时，仍可刷新已有备份的旧屏，不触碰未备份的新屏。
                Snapshot saved;
                if (!local.Records.TryGetValue(output.Key, out saved) || !Equal(saved.Effect, ramp)) continue;
                try
                {
                    if (!saved.Recognizes(output.Read())) continue;
                    if (output.Write(ramp))
                    {
                        saved.AppliedHere = true;
                        any = true;
                        // 只记当前会话中首次写入后的实际读数，不把未知外部校准当作已写入目标。
                        if (saved.Observed == null) saved.Observed = output.Read();
                    }
                }
                catch (Exception ex) { Warn("gamma write: " + ex.Message); }
            }
            return any;
        }

        internal void Restore()
        {
            ReleaseDisplays();
            try
            {
                Restore(local);
                foreach (Journal journal in legacy) Restore(journal);
            }
            finally { ReleaseDisplays(); }
        }

        private void Restore(Journal journal)
        {
            if (!journal.Load() || journal.Records.Count == 0) return;
            var next = journal.Copy();
            foreach (GammaOutput output in Devices())
            {
                string key = journal.Legacy ? output.Name : output.Key;
                Snapshot saved;
                if (!journal.Records.TryGetValue(key, out saved)) continue;
                ushort[] original = saved.Original;
                try
                {
                    ushort[] current = output.Read();
                    if (!Restored(current, original))
                    {
                        // v1 只存 DISPLAYn，编号可被复用。仅在已经恢复时清理，绝不猜测写入。
                        if (journal.Legacy)
                        {
                            Warn("gamma: legacy filter_gamma.dat retained; back up the file and check Windows color calibration");
                            continue;
                        }
                        // 崩溃之后系统或校色工具可能已接管，不能把外部修改覆盖掉。
                        if (!saved.Recognizes(current))
                        {
                            Warn("gamma: unexpected current calibration; retaining backup without overwriting");
                            continue;
                        }
                        // 驱动可能返回 TRUE 却静默拒绝写入，必须读回全部三通道。
                        if (current == null || !output.Write(original) || !Restored(output.Read(), original))
                        {
                            Warn("gamma: restore not verified; snapshot retained");
                            continue;
                        }
                    }
                    saved.AppliedHere = false;
                    saved.Observed = null;
                    next.Remove(key);
                }
                catch (Exception ex) { Warn("gamma restore: " + ex.Message); }
            }
            if (next.Count != journal.Records.Count) journal.Commit(next);
        }

        private static bool Equal(ushort[] a, ushort[] b)
        {
            if (a == null || b == null || a.Length != Words || b.Length != Words) return false;
            for (int i = 0; i < Words; i++) if (a[i] != b[i]) return false;
            return true;
        }

        private static bool Restored(ushort[] actual, ushort[] expected)
        {
            if (Equal(actual, expected)) return true;
            if (actual == null || expected == null || actual.Length != Words || expected.Length != Words) return false;
            // GDI 要求有效数据放在 WORD 高位。仅当整张回读表确实采用 8 位对齐
            // 或 8 位复制扩展、且每个通道的高字节均相同时，才接受驱动的量化。
            bool aligned = true, expanded = true;
            for (int i = 0; i < Words; i++)
            {
                int high = actual[i] >> 8, low = actual[i] & 255;
                if (high != (expected[i] >> 8)) return false;
                if (low != 0) aligned = false;
                if (low != high) expanded = false;
            }
            return aligned || expanded;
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
