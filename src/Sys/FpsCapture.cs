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
        private bool disposed, foreground;
        private Capture current;
        private readonly int retryDivisor;
        private const long FocusRetryCooldownMs = 60000;
        private readonly Stopwatch appClock = Stopwatch.StartNew();
        private long lastFocusRetry = -FocusRetryCooldownMs;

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
            internal bool HeaderSeen;
            internal int ValidRows;

            internal Capture(long id, int pid)
            {
                Epoch = id;
                Stream = new FpsSwapChains(pid);
            }
        }

        public FpsEngine() : this(new PresentMonSource(), WriteLater) { }

        // retryDivisor 仅用于缩短无系统调用的测试等待。真实采集使用完整等待。
        private FpsEngine(ICaptureSource source, Action<string> trace, int retryDivisor = 1)
        {
            this.source = source;
            this.trace = trace;
            this.retryDivisor = Math.Max(1, retryDivisor);
        }

        // 日志可能在等另一个进程的文件锁，不应吃掉停采集的超时预算。
        private static void WriteLater(string message)
        {
            ThreadPool.QueueUserWorkItem(delegate { Log.Write(message); });
        }

        public void Track(int pid) { Track(pid, false); }

        public void Track(int pid, bool isForeground)
        {
            pid = pid > 0 ? pid : -1;
            lock (Gate)
            {
                if (disposed) return;
                bool changed = wantedPid != pid;
                bool regained = !foreground && isForeground && pid > 0;
                foreground = pid > 0 && isForeground;
                if (changed)
                {
                    lastFocusRetry = -FocusRetryCooldownMs;
                    RequestLocked(pid, false, true);
                }
                else if (regained && Status == FpsStatus.Paused &&
                    appClock.ElapsedMilliseconds - lastFocusRetry >= FocusRetryCooldownMs)
                {
                    // 同 PID 在重新回到游戏前台时允许一次受控恢复。普通轮询不能重置退避。
                    lastFocusRetry = appClock.ElapsedMilliseconds;
                    RequestLocked(pid, false, false);
                }
            }
        }

        public bool CanRetry
        {
            get { lock (Gate) return CanRetryLocked(); }
        }

        private bool CanRetryLocked()
        {
            return !disposed && wantedPid > 0
                && (Status == FpsStatus.Paused || Status == FpsStatus.Failed);
        }

        public bool Retry()
        {
            lock (Gate)
            {
                if (!CanRetryLocked()) return false;
                RequestLocked(wantedPid, false, false);
                return true;
            }
        }

        public void Stop() { Track(-1, false); }

        public void Dispose()
        {
            lock (Gate) if (!disposed) RequestLocked(-1, true, true);
        }

        private void RequestLocked(int pid, bool close, bool targetChanged)
        {
            disposed = close;
            wantedPid = pid;
            epoch++; // 即使 A→停止→A 合并为一次唤醒，上一代回调也会立即失效。
            ResetReadings(targetChanged);
            Message = "";
            Status = pid > 0 ? FpsStatus.Waiting : FpsStatus.Idle;
            if (pid > 0 && owner == null)
            {
                owner = new Thread(OwnerLoop);
                owner.IsBackground = true;
                owner.Name = "FrameForge.FpsOwner";
                owner.Start();
            }
            Signals.PulseAll(Gate);
            // 给已创建的子进程一次有限收尾期；UI 自身不等待。
            if (close && current != null)
            {
                var grace = new Thread(delegate() { owner.Join(1600); });
                grace.Name = "FrameForge.FpsExitGrace";
                grace.IsBackground = false;
                grace.Start();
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
                        failures++;
                        Message = ex.Message;
                        Status = failures >= MaxFails ? FpsStatus.Paused : FpsStatus.Failed;
                    }
                    trace("presentmon start: " + ex.Message);
                    delay = failures >= MaxFails ? Timeout.Infinite : 3000;
                }
                // 新目标随时打断退避；达到上限或明确需要管理员后，本局不再重启。
                lock (Gate)
                    if (epoch == id && delay != 0)
                        Signals.Wait(Gate, delay > 0 ? Math.Max(1, delay / retryDivisor) : delay);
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
                ResetReadings();
                Message = "";
                Status = FpsStatus.Waiting;
            }

            Action cleanup = null;
            bool completed = false;
            string reason = "presentmon exited";
            int firstWait = 10000 << Math.Min(2, failures);
            // 缺样本时交替试纯 Present 计数。显示追踪受阻时仍有真实的呈现时间，
            // 驱动/权限完全不提供事件时则明确停手，不停别人的 ETW 会话。
            bool simple = (failures & 1) != 0;
            try
            {
                // 每代独享一个随机名称：即使旧进程清理超时，也不会拆掉新一代或别人的 ETW。
                string name = "FrameForge-" + Guid.NewGuid().ToString("N");
                cleanup = source.Start(path, pid, name, simple,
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
                    completed = true;
                }
            }
            finally
            {
                lock (Gate)
                {
                    run.Retired = true;
                    if (epoch == id && completed)
                    {
                        if (!run.NeedAdmin) failures = run.LastFrame >= 0 ? 1 : failures + 1;
                        ResetReadings();
                        Message = run.NeedAdmin ? "presentmon needs admin" : reason;
                        Status = run.NeedAdmin ? FpsStatus.NeedAdmin :
                            failures >= MaxFails ? FpsStatus.Paused : FpsStatus.Failed;
                    }
                }
                try { if (cleanup != null) cleanup(); }
                catch (Exception ex) { trace("presentmon cleanup: " + ex.Message); }
                finally { lock (Gate) current = null; }
            }
            lock (Gate) if (epoch != id) return 0;
            if (run.NeedAdmin)
            {
                trace("presentmon cannot access graphics tracing; administrator/Performance Log Users permission needed");
                return Timeout.Infinite;
            }
            trace(reason + " pid=" + pid + " retry=" + failures + " mode=" + (simple ? "presents" : "display")
                + " header=" + (run.HeaderSeen ? "yes" : "no") + " validRows=" + run.ValidRows);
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
            bool changed, observed;
            bool accepted = run.Stream.TryAccept(line, out t, out ms, out changed, out observed);
            if (!observed && !run.Stream.HasHeader) return;
            lock (Gate)
            {
                if (!CanPublish(run) || run.NeedAdmin || run.OutputEnded >= 0) return;
                if (run.Stream.HasHeader) run.HeaderSeen = true;
                if (observed && run.ValidRows < int.MaxValue) run.ValidRows++;
                if (changed) ResetReadings();
                if (!accepted) return;
                run.LastFrame = run.Clock.ElapsedMilliseconds;
                Status = FpsStatus.Running;
                PushLocked(t, ms);
            }
        }

        private void Error(Capture run, string line)
        {
            // 始终排空 stderr；大量 lost events 不应堵塞 CSV 管道。
            if (line != null && !RequiresAdmin(line)) return;
            lock (Gate)
            {
                if (!CanPublish(run)) return;
                if (line == null) run.ErrorEnded = true;
                else run.NeedAdmin = true;
                Signals.PulseAll(Gate);
            }
        }

        private static bool RequiresAdmin(string line)
        {
            // PresentMon 2.6 未获得 SeDebugPrivilege 时会警告无法读取其它账户或短命的
            // 进程，但同账户采集还可能正常。不能因该 warning 提前杀掉采集进程。
            string message = line.TrimStart();
            if (message.StartsWith("warning:", StringComparison.OrdinalIgnoreCase)) return false;
            return message.IndexOf("requires either administrative privileges", StringComparison.OrdinalIgnoreCase) >= 0
                || message.IndexOf("failed to start trace session: access denied", StringComparison.OrdinalIgnoreCase) >= 0
                || (message.StartsWith("error:", StringComparison.OrdinalIgnoreCase)
                    && message.IndexOf("elevated privilege", StringComparison.OrdinalIgnoreCase) >= 0);
        }

        private interface ICaptureSource
        {
            string FindVerified();
            Action Start(string path, int pid, string name, bool simple, Action<string> output, Action<string> error);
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

        private enum CleanupResult { Stopped, AlreadyAbsent, Failed, TimedOut }

        private static CleanupResult ClassifyCleanup(int exitCode)
        {
            if (exitCode == 0) return CleanupResult.Stopped;
            // PLA_E_DCS_NOT_FOUND / ERROR_WMI_INSTANCE_NOT_FOUND（含 HRESULT 包装）。
            // 不依赖 logman 的系统语言，权限失败等其它非零退出都明确记为失败。
            if (exitCode == unchecked((int)0x80300002u) || exitCode == 4201
                || exitCode == unchecked((int)0x80071069u)) return CleanupResult.AlreadyAbsent;
            return CleanupResult.Failed;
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

            public Action Start(string path, int pid, string name, bool simple, Action<string> output, Action<string> error)
            {
                var psi = new ProcessStartInfo(path,
                    "--output_stdout --no_console_stats --v1_metrics --no_track_input --terminate_on_proc_exit"
                    + (simple ? " --no_track_gpu --no_track_display" : "")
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
                    int exitCode;
                    CleanupResult result = RunBounded(psi, elapsed, 1200, out exitCode);
                    if (result == CleanupResult.TimedOut) WriteLater("presentmon ETW cleanup timed out");
                    else if (result == CleanupResult.Failed) WriteLater("presentmon ETW cleanup failed, logman exit=0x"
                        + unchecked((uint)exitCode).ToString("X8", CultureInfo.InvariantCulture));
                    // 已不存在属正常：--terminate_on_proc_exit 也会自行清理。同名必须是本代随机名称。
                }
                catch (Exception ex) { WriteLater("presentmon ETW cleanup: " + ex.Message); }
            }

            internal static CleanupResult RunBounded(ProcessStartInfo psi, Stopwatch elapsed, int budgetMs,
                out int exitCode)
            {
                exitCode = -1;
                using (Process p = Process.Start(psi))
                {
                    if (p == null) return CleanupResult.Failed;
                    int left = (int)Math.Max(0L, budgetMs - 100L - elapsed.ElapsedMilliseconds);
                    if (p.WaitForExit(left))
                    {
                        exitCode = p.ExitCode;
                        return ClassifyCleanup(exitCode);
                    }
                    try { if (!p.HasExited) p.Kill(); }
                    catch (InvalidOperationException) { }
                    p.WaitForExit((int)Math.Max(0L, budgetMs - elapsed.ElapsedMilliseconds));
                    return CleanupResult.TimedOut;
                }
            }
        }
    }
}
