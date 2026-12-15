using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace FrameForge.Sys
{
    internal sealed partial class GammaRecovery
    {
        // 自检不枚举真实屏幕、不创建 HDC，不读写用户的 filter_gamma.dat。
        private sealed class FakeOutput : GammaOutput
        {
            internal ushort[] Current;
            internal int Writes;
            internal int Quantization;
            internal Action BeforeWrite;
            internal bool Reject, Silent, Throw, Unreadable;
            internal FakeOutput(int slot, string id, ushort[] original) : base(@"\\.\DISPLAY" + slot, id)
            {
                Current = original;
            }
            internal override ushort[] Read() { return Unreadable ? null : (ushort[])Current.Clone(); }
            internal override bool Write(ushort[] ramp)
            {
                Writes++;
                if (BeforeWrite != null) BeforeWrite();
                if (Throw) throw new InvalidOperationException("mock display disconnected");
                if (Reject) return false;
                if (!Silent)
                {
                    Current = (ushort[])ramp.Clone();
                    if (Quantization > 0)
                        for (int i = 0; i < Words; i++) Current[i] = (ushort)(Current[i] & (0xffff << Quantization));
                }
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
                expect(g.Apply(effect) && screen1.Writes == 1 && screen2.Writes == 1,
                    "already-correct output is not rewritten");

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
                expect(File.Exists(old) && !File.Exists(path) && Equal(again.Current, a), "alias-only legacy bytes retained");
                again.Current = c;
                connected.Clear(); connected.Add(new FakeOutput(4, "A", c));
                g.ReleaseDisplays();
                expect(!g.Apply(effect) && g.LegacyBlocked && !File.Exists(path), "re-numbered legacy baseline not captured");
                File.Delete(old); // simulated user archive after confirming calibration outside FrameForge
                connected.Clear(); connected.Add(again);
                again.Current = a;
                g = start();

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
                expect(Verified(aligned, a), "8-bit driver quantization");
                aligned[Words - 1] ^= 0x100;
                expect(!Verified(aligned, a), "last blue sample mismatch");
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
                ushort[] neutral = (ushort[])again.Current.Clone();
                expect(!g.Apply(effect) && Equal(again.Current, neutral), "unexpected neutral calibration preserved");
                g.Restore();
                expect(File.Exists(path) && Equal(again.Current, neutral), "unknown post-toggle state retains backup");
                again.Current = effect;
                g.Restore();
                expect(Equal(again.Current, a) && !File.Exists(path), "ownership proven again");

                again.Silent = true;
                int writes = again.Writes;
                expect(!g.Apply(effect) && again.Writes == writes + 1 && Equal(again.Current, a),
                    "true but no color change is not confirmed");
                again.Silent = false;
                g.Restore();

                again.Quantization = 6; // 10-bit hardware LUT stored in the WORD's upper bits
                for (int i = 0; i < Words; i++) again.Current[i] = (ushort)(a[i] & 0xffc0);
                ushort[] baseline = (ushort[])again.Current.Clone();
                expect(g.Apply(effect) && !Equal(again.Current, effect), "10-bit readback attested");
                ushort[] attested = (ushort[])again.Current.Clone();
                int counted = again.Writes;
                expect(g.Apply(effect) && again.Writes == counted, "attested target never rewritten");
                g = start();
                again.Current[10] ^= 64;
                g.Restore();
                expect(File.Exists(path) && again.Writes == counted, "nearby but foreign 10-bit ramp not taken");
                again.Current = attested;
                g.Restore();
                expect(!File.Exists(path) && Equal(again.Current, baseline), "10-bit restored after restart");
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

        internal static bool TestWorker(out string detail)
        {
            string root = Path.Combine(Path.GetTempPath(), "frameforge-gamma-worker-" + Guid.NewGuid().ToString("N"));
            string path = Path.Combine(root, "fake-v2.dat");
            var a = TestRamp(1);
            var c = TestRamp(409);
            var target = new FakeOutput(1, "Worker A", a);
            var second = new FakeOutput(2, "Worker B", a);
            var entered = new ManualResetEventSlim();
            var release = new ManualResetEventSlim();
            var warning = "";
            var recovery = new GammaRecovery(delegate
            {
                return new List<GammaOutput> { target, second };
            }, path, delegate(string text) { warning = text; });
            var w = new GammaWorker(recovery, delegate(string text) { warning = text; });
            try
            {
                target.BeforeWrite = delegate
                {
                    entered.Set();
                    if (!release.Wait(3000)) throw new TimeoutException("test gate");
                };
                w.Set(TestRamp(371));
                if (!entered.Wait(3000))
                    throw new InvalidOperationException("writer did not enter");
                w.Set(c);
                w.Rescan();
                w.Set(null);
                var elapsed = System.Diagnostics.Stopwatch.StartNew();
                if (w.Close(20) || elapsed.ElapsedMilliseconds > 500)
                    throw new InvalidOperationException("slow driver blocked bounded close");
                release.Set();
                if (!w.WaitIdle(3000)) throw new InvalidOperationException("restore did not drain");
                if (!Equal(target.Current, a) || !Equal(second.Current, a) || File.Exists(path) || w.Verified)
                    throw new InvalidOperationException("pending correction survived close: " + warning);
                if (target.Writes != 2 || second.Writes != 0)
                    throw new InvalidOperationException("superseded colour reached driver");
                w.Set(c); w.Poll(); w.Rescan();
                if (!w.WaitIdle(100) || target.Writes != 2 || w.Requested)
                    throw new InvalidOperationException("late callback rearmed shutdown worker");
                detail = "coalesced superseded writes; capture/close barrier; bounded wait; restored in-flight write; no rearm";
                return true;
            }
            catch (Exception ex) { detail = ex.Message; return false; }
            finally
            {
                release.Set();
                if (w.Close(3500))
                {
                    entered.Dispose(); release.Dispose();
                    try { if (File.Exists(path)) File.Delete(path); } catch { }
                    try { if (Directory.Exists(root)) Directory.Delete(root); } catch { }
                }
            }
        }
    }
}
