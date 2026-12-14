using System;
using System.Collections.Generic;
using System.IO;

namespace FrameForge.Sys
{
    internal sealed partial class GammaRecovery
    {
        // 自检不枚举真实屏幕、不创建 HDC，不读写用户的 filter_gamma.dat。
        private sealed class FakeOutput : GammaOutput
        {
            internal ushort[] Current;
            internal int Writes;
            internal bool Reject, Silent, Throw, Unreadable;
            internal FakeOutput(int slot, string id, ushort[] original) : base(@"\\.\DISPLAY" + slot, id)
            {
                Current = original;
            }
            internal override ushort[] Read() { return Unreadable ? null : (ushort[])Current.Clone(); }
            internal override bool Write(ushort[] ramp)
            {
                Writes++;
                if (Throw) throw new InvalidOperationException("mock display disconnected");
                if (Reject) return false;
                if (!Silent) Current = (ushort[])ramp.Clone();
                return true;
            }
            public override void Dispose() { }
        }

        private static ushort[] TestRamp(int shift)
        {
            var ramp = new ushort[Words];
            for (int i = 0; i < Words; i++) ramp[i] = (ushort)((i % 256) * 250 + shift + i / 256);
            return ramp;
        }

        internal static bool SelfTest(out string detail)
        {
            string dir = Path.Combine(Path.GetTempPath(), "frameforge-gamma-" + Guid.NewGuid().ToString("N"));
            string path = Path.Combine(dir, "user.dat"), old = Path.Combine(dir, "old.dat");
            int checks = 0;
            Action<bool, string> expect = delegate(bool ok, string label)
            {
                if (!ok) throw new InvalidOperationException(label);
                checks++;
            };
            try
            {
                var connected = new List<GammaOutput>();
                Func<GammaRecovery> start = delegate
                {
                    return new GammaRecovery(delegate { return new List<GammaOutput>(connected); }, path, delegate { }, old);
                };
                ushort[] a = TestRamp(1), b = TestRamp(2), c = TestRamp(3), effect = TestRamp(100);
                var screen1 = new FakeOutput(1, "A", a);
                var screen2 = new FakeOutput(2, "B", b);
                connected.Add(screen1);
                connected.Add(screen2);
                GammaRecovery g = start();
                expect(g.Apply(effect) && File.ReadAllLines(path).Length == 2, "backup before apply");

                // 原屏 A 重新编号且驱动仍保留效果；B 离线后，C 复用其原名称。
                g.ReleaseDisplays();
                connected.Clear();
                var again = new FakeOutput(3, "a", screen1.Current);
                var other = new FakeOutput(2, "C", c);
                connected.Add(again);
                connected.Add(other);
                using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    expect(g.Apply(effect) && other.Writes == 0 && File.ReadAllLines(path).Length == 2,
                        "locked journal protects new display");
                }
                expect(g.Apply(effect) && File.ReadAllLines(path).Length == 3, "new display appended");
                g.Restore();
                expect(Equal(again.Current, a) && Equal(other.Current, c) && File.ReadAllLines(path).Length == 1,
                    "renumber and keep disconnected");
                g = start();
                g.Restore();
                expect(File.Exists(path) && other.Writes == 2, "do not restore onto reused display name");
                screen2 = new FakeOutput(1, "B", screen2.Current);
                connected.Add(screen2);
                g.Restore();
                expect(Equal(screen2.Current, b) && !File.Exists(path), "reconnected after restart");

                // 部分写入失败时，不能移除该屏备份，也不能重复改动已还原的其他屏。
                g.Apply(effect);
                screen2.Reject = true;
                again.Throw = true;
                g.Restore();
                expect(File.ReadAllLines(path).Length == 2 && Equal(other.Current, c), "failed and throwing driver");
                screen2.Reject = false;
                screen2.Silent = true;
                again.Throw = false;
                g.Restore();
                expect(File.ReadAllLines(path).Length == 1 && Equal(again.Current, a), "success return without change");
                screen2.Silent = false;
                screen2.Unreadable = true;
                g.Restore();
                expect(File.Exists(path), "missing readback");
                screen2.Unreadable = false;
                g.Restore();
                expect(!File.Exists(path) && Equal(screen2.Current, b), "verified recovery");
                connected.Clear();
                connected.Add(again);
                again.Current = c;
                g.Apply(effect);
                g.Restore();
                expect(Equal(again.Current, c), "fresh baseline after disable");

                byte[] raw = new byte[Words * 2];
                Buffer.BlockCopy(a, 0, raw, 0, raw.Length);
                File.WriteAllText(old, again.Name + "=" + Convert.ToBase64String(raw) + "\n");
                g = start();
                g.Restore();
                expect(Equal(again.Current, c) && File.Exists(old), "legacy name does not authorize a write");
                expect(!g.Apply(effect) && !File.Exists(path) && Equal(again.Current, c),
                    "legacy ambiguity suppresses automatic recapture");
                again.Current = a;
                expect(g.Apply(effect) && File.Exists(path), "retry after restoring legacy calibration");
                g.Restore();
                expect(!File.Exists(old) && !File.Exists(path) && Equal(again.Current, a), "clear verified legacy only");

                // 无法持久化第一份备份时，不能先写硬件再试图补救。
                Directory.CreateDirectory(path);
                expect(!g.Apply(effect) && Equal(again.Current, a), "unwritable destination");
                Directory.Delete(path);
                g.ReleaseDisplays();
                expect(g.Apply(effect), "resume after storage error");
                string original = File.ReadAllText(path);
                string corrupt = original.Replace("monitor:", "monitor:X");
                File.WriteAllText(path, corrupt);
                g = start();
                g.Restore();
                expect(File.ReadAllText(path) == corrupt && Equal(again.Current, effect) && !g.Apply(b),
                    "corrupt marker retained, writes suppressed");
                File.WriteAllText(path, original);
                g.Restore();
                expect(!File.Exists(path) && Equal(again.Current, a), "recovered intact marker");
                ushort[] aligned = (ushort[])a.Clone();
                for (int i = 0; i < Words; i++) aligned[i] = (ushort)(aligned[i] & 0xff00);
                expect(Restored(aligned, a), "8-bit driver quantization");
                aligned[Words - 1] ^= 0x100;
                expect(!Restored(aligned, a), "last blue sample mismatch");
                g.Apply(effect);
                using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    g.Restore();
                    expect(File.Exists(path) && Equal(again.Current, a), "cleanup failure keeps backup");
                }
                g.Restore();
                expect(!File.Exists(path), "retry failed cleanup");
                g.Apply(effect);
                again.Current = c; // 其他校色软件接管，不能因为是同一个屏就盲写。
                expect(!g.Apply(effect) && !g.Apply(b) && Equal(again.Current, c), "external calibration during live edit");
                g.Restore();
                expect(File.Exists(path) && Equal(again.Current, c), "live restore respects external calibration");
                g = start();
                g.Restore();
                expect(Equal(again.Current, c) && File.Exists(path), "external calibration preserved after crash");
                expect(!g.Apply(b) && Equal(again.Current, c), "reapply does not adopt unrelated calibration");
                again.Current = effect;
                g.Restore();
                expect(Equal(again.Current, a) && !File.Exists(path), "retry after expected state returns");

                g.Apply(effect);
                again.Reject = true;
                expect(!g.Apply(b), "driver rejects changed effect");
                expect(!g.Apply(c), "second rejected target must not replace last accepted state");
                again.Reject = false;
                g = start();
                g.Restore();
                expect(Equal(again.Current, a) && !File.Exists(path), "previous target survived interrupted update");

                g.Apply(effect);
                for (int i = 0; i < Words; i++) again.Current[i] = (ushort)((i % 256) * 257);
                g.ReleaseDisplays();
                expect(g.Apply(effect) && Equal(again.Current, effect), "driver reset to neutral during display change");
                g.Restore();
                expect(Equal(again.Current, a) && !File.Exists(path), "neutral reset does not replace original");
                connected.Add(new FakeOutput(4, "A", c));
                expect(!g.Apply(effect) && !File.Exists(path), "duplicate monitor identity skipped");
                detail = checks + " checks, simulated outputs and isolated journals";
                return true;
            }
            catch (Exception ex) { detail = ex.Message; return false; }
            finally
            {
                try { if (File.Exists(path)) File.Delete(path); } catch { }
                try { if (File.Exists(old)) File.Delete(old); } catch { }
                try { if (Directory.Exists(path)) Directory.Delete(path); } catch { }
                try { if (Directory.Exists(dir)) Directory.Delete(dir); } catch { }
            }
        }
    }
}
