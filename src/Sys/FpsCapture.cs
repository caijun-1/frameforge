using System;
using System.Diagnostics;
using System.Globalization;
using System.Threading;
using Signals = System.Threading.Monitor;

namespace FrameForge.Sys
{
    public sealed partial class FpsEngine
    {
        // UI 只提交最新目标；所有可能等待进程/验签的工作都在同一个所有者线程完成。
        // Gate 仅保护命令、当前代和统计。不能在持锁时启动/结束进程、写日志或等待 I/O。
        private readonly object Gate = new object();
        private readonly ICaptureSource source;
        private readonly Action<string> trace;
        private Thread owner;
        private int wantedPid = -1;
        private long epoch;
        private bool disposed;
        private Capture current;

        private sealed class Capture
        {
            internal readonly long Epoch;
            internal readonly FpsSwapChains Stream;
            internal readonly Stopwatch Clock = Stopwatch.StartNew();
            internal long LastFrame = -1;
            internal long OutputEnded = -1;
            internal bool ErrorEnded;
            internal bool NeedAdmin;
            internal bool Retired;

            internal Capture(long id, int pid)
            {
                Epoch = id;
                Stream = new FpsSwapChains(pid);
            }
        }

        public FpsEngine() : this(new PresentMonSource(), WriteLater) { }

        private FpsEngine(ICaptureSource source, Action<string> trace)
        {
            this.source = source;
            this.trace = trace;
        }

        // 日志可能在等另一个进程的文件锁，不应吃掉停采集的超时预算。
        private static void WriteLater(string message)
        {
            ThreadPool.QueueUserWorkItem(delegate { Log.Write(message); });
        }

        public void Track(int pid) { Request(pid > 0 ? pid : -1, false); }
        public void Stop() { Request(-1, false); }
        public void Dispose() { Request(-1, true); }

        private void Request(int pid, bool close)
        {
            lock (Gate)
            {
                if (disposed || (wantedPid == pid && !close)) return;
                disposed = close;
                wantedPid = pid;
                epoch++; // 即使 A→停止→A 合并为一次唤醒，上一代回调也会立即失效。
                ResetReadings();
                Message = "";
                Status = FpsStatus.Idle;
                if (pid > 0 && owner == null)
                {
                    owner = new Thread(OwnerLoop);
                    owner.IsBackground = true;
                    owner.Name = "FrameForge.FpsOwner";
                    owner.Start();
                }
                Signals.PulseAll(Gate);
                // 关窗时留出一次有上限的收尾期，覆盖“子进程已创建、Start 尚未返回”的间隙。
                // UI 从不 Join；即使系统的进程创建/杀毒扫描长期挂起，所有者本身仍是后台线程。
                if (close && current != null)
                {
                    var grace = new Thread(delegate() { owner.Join(1600); });
                    grace.Name = "FrameForge.FpsExitGrace";
                    grace.IsBackground = false;
                    grace.Start();
                }
            }
        }

        private void OwnerLoop()
        {
            long lastEpoch = -1;
            int failures = 0;
            for (;;)
            {
                int pid;
                long id;
                lock (Gate)
                {
                    while (!disposed && wantedPid < 0) Signals.Wait(Gate);
                    if (disposed) return;
                    id = epoch;
                    pid = wantedPid;
                }
                if (id != lastEpoch) { failures = 0; lastEpoch = id; }
                int delay;
                try { delay = RunCapture(pid, id, ref failures); }
                catch (Exception ex)
                {
                    lock (Gate)
                    {
                        if (epoch != id) continue;
                        Message = ex.Message;
                        Status = FpsStatus.Failed;
                    }
                    trace("presentmon start: " + ex.Message);
                    delay = ++failures >= MaxFails ? Timeout.Infinite : 3000;
                }
                // 新目标随时打断退避；达到上限或明确需要管理员后，本局不再重启。
                lock (Gate)
                    if (epoch == id && delay != 0) Signals.Wait(Gate, delay);
            }
        }

        private int RunCapture(int pid, long id, ref int failures)
        {
            string path = source.FindVerified();
            var run = path == null ? null : new Capture(id, pid);
            lock (Gate)
            {
                if (epoch != id) return 0;
                if (path == null)
                {
                    Status = FpsStatus.NotInstalled;
                    Message = "";
                    return 1000; // 设置页安装完成后自动接上。
                }
                current = run;
                Message = "";
                Status = FpsStatus.Running;
            }

            Action cleanup = null;
            string reason = "presentmon exited";
            int firstWait = 10000 << Math.Min(2, failures);
            try
            {
                // 每代独享一个随机名称：即使旧进程清理超时，也不会拆掉新一代或别人的 ETW。
                string name = "FrameForge-" + Guid.NewGuid().ToString("N");
                cleanup = source.Start(path, pid, name,
                    delegate(string line) { Output(run, line); },
                    delegate(string line) { Error(run, line); });
                lock (Gate)
                {
                    while (epoch == id && !run.NeedAdmin)
                    {
                        long now = run.Clock.ElapsedMilliseconds;
                        if (run.OutputEnded >= 0)
                        {
                            // 两根管道独立排空。stdout 先结束时，给 stderr 的权限提示留出窗口。
                            int grace = (int)(250 - (now - run.OutputEnded));
                            if (run.ErrorEnded || grace <= 0) break;
                            Signals.Wait(Gate, grace);
                            continue;
                        }
                        long left = run.LastFrame < 0 ? firstWait - now : 15000 - (now - run.LastFrame);
                        if (left <= 0)
                        {
                            reason = run.LastFrame < 0 ? "presentmon no data" : "presentmon stalled";
                            break;
                        }
                        // 正常帧不唤醒线程：到期再检查最新心跳，替代每个进程额外的看门狗。
                        Signals.Wait(Gate, (int)left);
                    }
                }
            }
            finally
            {
                lock (Gate)
                {
                    run.Retired = true;
                    if (epoch == id)
                    {
                        ResetReadings();
                        Message = run.NeedAdmin ? "presentmon needs admin" : reason;
                        Status = run.NeedAdmin ? FpsStatus.NeedAdmin : FpsStatus.Failed;
                    }
                }
                try { if (cleanup != null) cleanup(); }
                finally { lock (Gate) current = null; }
            }
            lock (Gate) if (epoch != id) return 0;
            if (run.NeedAdmin) return Timeout.Infinite;
            failures = run.LastFrame >= 0 ? 1 : failures + 1;
            trace(reason + " pid=" + pid + " retry=" + failures);
            if (failures >= MaxFails) return Timeout.Infinite;
            return run.LastFrame < 0 && reason == "presentmon no data"
                ? (firstWait >= 20000 ? 30000 : 10000) : 3000;
        }

        // ReadLine 回调可能晚于 Stop/Dispose 或新的同 PID 会话。检查和提交必须同一把锁。
        private bool CanPublish(Capture run)
        {
            return run.Epoch == epoch && !run.Retired && ReferenceEquals(current, run);
        }

        private void Output(Capture run, string line)
        {
            if (line == null)
            {
                lock (Gate)
                {
                    if (!CanPublish(run)) return;
                    run.OutputEnded = run.Clock.ElapsedMilliseconds;
                    Signals.PulseAll(Gate);
                }
                return;
            }
            double t, ms;
            bool changed;
            if (!run.Stream.TryAccept(line, out t, out ms, out changed)) return;
            lock (Gate)
            {
                if (!CanPublish(run) || run.NeedAdmin || run.OutputEnded >= 0) return;
                run.LastFrame = run.Clock.ElapsedMilliseconds;
                if (changed) ResetReadings();
                PushLocked(t, ms);
            }
        }

        private void Error(Capture run, string line)
        {
            // 始终排空 stderr；大量 lost events 不应堵塞 CSV 管道。
            if (line != null && line.IndexOf("elevated privilege", StringComparison.OrdinalIgnoreCase) < 0) return;
            lock (Gate)
            {
                if (!CanPublish(run)) return;
                if (line == null) run.ErrorEnded = true;
                else run.NeedAdmin = true;
                Signals.PulseAll(Gate);
            }
        }

        private interface ICaptureSource
        {
            string FindVerified();
            Action Start(string path, int pid, string name, Action<string> output, Action<string> error);
        }

        // 设置页和加速页每 200ms～2s 刷新。UI 绝不拿签名锁，也不触发同步网络验签。
        // null 表示首次检查尚未结束；缓存仅影响显示，启动进程时仍验证实际路径。
        private sealed class InstallState
        {
            internal readonly int CheckedAt = Environment.TickCount;
            internal readonly bool Installed;
            internal InstallState(bool ok) { Installed = ok; }
        }

        private static volatile InstallState installState;
        private static int checking;
        internal static bool? InstalledForUi
        {
            get
            {
                InstallState state = installState;
                if ((state == null || unchecked((uint)(Environment.TickCount - state.CheckedAt)) >= 2000U)
                    && Interlocked.CompareExchange(ref checking, 1, 0) == 0)
                {
                    ThreadPool.QueueUserWorkItem(delegate
                    {
                        try { installState = new InstallState(Installed); }
                        catch { installState = new InstallState(false); }
                        finally { Interlocked.Exchange(ref checking, 0); }
                    });
                }
                return state == null ? (bool?)null : state.Installed;
            }
        }

        private sealed class PresentMonSource : ICaptureSource
        {
            public string FindVerified()
            {
                string path = ExePath;
                bool ok = VerifiedOurs(path);
                installState = new InstallState(ok);
                return ok ? path : null;
            }

            public Action Start(string path, int pid, string name, Action<string> output, Action<string> error)
            {
                var psi = new ProcessStartInfo(path,
                    "--output_stdout --no_console_stats --v1_metrics --no_track_input --terminate_on_proc_exit"
                    + " --process_id " + pid.ToString(CultureInfo.InvariantCulture) + " --session_name " + name);
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                var p = new Process { StartInfo = psi };
                p.OutputDataReceived += delegate(object sender, DataReceivedEventArgs e)
                {
                    try { output(e.Data); }
                    catch (Exception ex) { WriteLater("presentmon csv: " + ex.Message); }
                };
                p.ErrorDataReceived += delegate(object sender, DataReceivedEventArgs e)
                {
                    try { error(e.Data); }
                    catch (Exception ex) { WriteLater("presentmon stderr: " + ex.Message); }
                };
                bool started = false;
                try
                {
                    started = p.Start();
                    if (!started) throw new InvalidOperationException("presentmon did not start");
                    p.BeginOutputReadLine();
                    p.BeginErrorReadLine();
                    return delegate { Shutdown(p, name); };
                }
                catch
                {
                    if (started) Shutdown(p, name);
                    else p.Dispose();
                    throw;
                }
            }

            private static void Shutdown(Process p, string name)
            {
                var elapsed = Stopwatch.StartNew();
                try
                {
                    if (!p.HasExited) p.Kill();
                    if (!p.WaitForExit(300)) WriteLater("presentmon exit timed out");
                }
                catch (Exception ex) { WriteLater("presentmon stop: " + ex.Message); }
                finally { p.Dispose(); }

                // 无重定向、无同步读管道。只收本次已成功启动的唯一名称，绝不查询或停其他会话。
                var psi = new ProcessStartInfo(Native.System32("logman.exe"), "stop " + name + " -ets");
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                try
                {
                    if (!RunBounded(psi, elapsed, 1200)) WriteLater("presentmon ETW cleanup timed out");
                }
                catch (Exception ex) { WriteLater("presentmon ETW cleanup: " + ex.Message); }
            }

            private static bool RunBounded(ProcessStartInfo psi, Stopwatch elapsed, int budgetMs)
            {
                using (Process p = Process.Start(psi))
                {
                    if (p == null) return false;
                    int left = (int)Math.Max(0L, budgetMs - 100L - elapsed.ElapsedMilliseconds);
                    if (p.WaitForExit(left)) return true;
                    try { if (!p.HasExited) p.Kill(); }
                    catch (InvalidOperationException) { }
                    p.WaitForExit((int)Math.Max(0L, budgetMs - elapsed.ElapsedMilliseconds));
                    return false;
                }
            }
        }
    }
}
