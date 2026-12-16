using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Management;
using System.Text;
using System.Text.RegularExpressions;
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
        // 反作弊游戏可能长时间拿不到事件。暂停后游戏仍留在前台时只做两次单发探测，
        // 不复用整串重试，避免持续消耗 CPU 或反复拆建 ETW 会话。
        private const long PausedProbeCooldownMs = 120000;
        private const int PausedProbeLimit = 2;
        private const int ProbeFirstWaitMs = 12000;
        private readonly Stopwatch appClock = Stopwatch.StartNew();
        private long lastFocusRetry = -FocusRetryCooldownMs;
        private long lastPausedProbe = -PausedProbeCooldownMs;
        private int pausedProbes;
        private bool probePending;
        private int lastEtwLoss;

        internal int EtwLoss
        {
            get { lock (Gate) return current != null && CanPublish(current) ? current.EtwLost : lastEtwLoss; }
        }

        private sealed class Capture
        {
            internal readonly long Epoch;
            internal readonly int Pid;
            internal readonly FpsSwapChains Stream;
            internal readonly Stopwatch Clock = Stopwatch.StartNew();
            internal long LastFrame = -1;
            internal long OutputEnded = -1;
            internal bool ErrorEnded;
            internal bool NeedAdmin;
            internal bool Retired;
            internal bool HeaderSeen;
            internal int ValidRows;
            internal int EtwLost;
            internal readonly List<string> ErrorSamples = new List<string>();

            internal Capture(long id, int pid)
            {
                Epoch = id;
                Pid = pid;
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
                long now = appClock.ElapsedMilliseconds;
                if (changed)
                {
                    lastFocusRetry = -FocusRetryCooldownMs;
                    lastPausedProbe = -PausedProbeCooldownMs;
                    pausedProbes = 0;
                    RequestLocked(pid, false, true);
                }
                else if (regained && Status == FpsStatus.Paused &&
                    now - lastFocusRetry >= FocusRetryCooldownMs)
                {
                    // 同 PID 在重新回到游戏前台时允许一次受控恢复。普通轮询不能重置退避。
                    lastFocusRetry = now;
                    pausedProbes = 0;
                    RequestLocked(pid, false, false);
                }
                else if (foreground && Status == FpsStatus.Paused && pausedProbes < PausedProbeLimit
                    && now - lastPausedProbe >= PausedProbeCooldownMs)
                {
                    // 游戏一直留在前台、加载完成或 ETW 状态恢复后给一次单发探测；
                    // 成功出帧会重置探测预算，失败则回到 Paused 等下一次冷却。
                    pausedProbes++;
                    lastPausedProbe = now;
                    RequestLocked(pid, false, false);
                    probePending = true;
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
                pausedProbes = 0;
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
            probePending = false;
            epoch++; // 即使 A→停止→A 合并为一次唤醒，上一代回调也会立即失效。
            ResetReadings(targetChanged);
            if (targetChanged) lastEtwLoss = 0;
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
                bool probe = false;
                lock (Gate)
                {
                    while (!disposed && wantedPid < 0) Signals.Wait(Gate);
                    if (disposed) return;
                    id = epoch;
                    pid = wantedPid;
                    if (id != lastEpoch)
                    {
                        probe = probePending;
                        probePending = false;
                    }
                }
                if (id != lastEpoch)
                {
                    failures = probe ? MaxFails - 1 : 0;
                    lastEpoch = id;
                }
                int delay;
                try { delay = RunCapture(pid, id, ref failures, probe); }
                catch (Exception ex)
                {
                    lock (Gate)
                    {
                        if (epoch != id) continue;
                        failures++;
                        Message = ex.Message;
                        if (failures >= MaxFails)
                        {
                            Status = FpsStatus.Paused;
                            lastPausedProbe = appClock.ElapsedMilliseconds;
                        }
                        else Status = FpsStatus.Failed;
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

        private int RunCapture(int pid, long id, ref int failures, bool probe)
        {
            string path = source.FindVerified();
            var run = path == null ? null : new Capture(id, pid);
            lock (Gate)
            {
                if (epoch != id) return 0;
                if (path == null)
                {
                    failures = 0;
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
            int firstWait = probe ? ProbeFirstWaitMs : 10000 << Math.Min(2, failures);
            // 默认先只数 Present 事件：本机系统诊断 ETW 会话占满实时缓冲时，带 GPU/显示
            // 追踪的会话会丢大量事件且拿不到一行 CSV，纯 Present 计数仍能工作。
            // 失败后交替尝试完整追踪，兼顾需要显示阶段数据的机器；探测始终使用轻量模式。
            bool simple = probe || (failures & 1) == 0;
            try
            {
                // 准备过程中可能已切换游戏或退出，不要为过期目标创建进程。
                source.PrepareCapture();
                lock (Gate)
                {
                    if (!CanPublish(run)) return 0;
                    run.Clock.Restart();
                }
                // 每代独享一个随机名称：即使旧进程清理超时，也不会拆掉新一代或别人的 ETW。
                string name = "FrameForge-" + Guid.NewGuid().ToString("N");
                trace("presentmon start pid=" + pid + " mode=" + (simple ? "presents" : "display")
                    + (probe ? " probe=1" : "") + " session=" + name);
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
                        lastEtwLoss = run.EtwLost;
                        if (!run.NeedAdmin) failures = run.LastFrame >= 0 ? 1 : failures + 1;
                        ResetReadings();
                        Message = run.NeedAdmin ? "presentmon needs admin" : reason;
                        if (run.NeedAdmin) Status = FpsStatus.NeedAdmin;
                        else if (failures >= MaxFails)
                        {
                            Status = FpsStatus.Paused;
                            lastPausedProbe = appClock.ElapsedMilliseconds;
                        }
                        else Status = FpsStatus.Failed;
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
            string stderr = "";
            lock (Gate)
            {
                if (run.ErrorSamples.Count > 0)
                {
                    var joined = new StringBuilder();
                    foreach (string sample in run.ErrorSamples)
                    {
                        if (joined.Length > 0) joined.Append(" | ");
                        joined.Append(sample);
                    }
                    stderr = joined.ToString();
                }
            }
            trace(reason + " pid=" + pid + " retry=" + failures + " mode=" + (simple ? "presents" : "display")
                + (probe ? " probe=1" : "")
                + " header=" + (run.HeaderSeen ? "yes" : "no") + " validRows=" + run.ValidRows
                + (run.EtwLost > 0 ? " etwLost=" + run.EtwLost.ToString(CultureInfo.InvariantCulture) : "")
                + (stderr.Length > 0 ? " stderr=" + stderr : ""));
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
            bool firstFrame = false;
            long firstAt = 0;
            lock (Gate)
            {
                if (!CanPublish(run) || run.NeedAdmin || run.OutputEnded >= 0) return;
                if (run.Stream.HasHeader) run.HeaderSeen = true;
                if (observed && run.ValidRows < int.MaxValue) run.ValidRows++;
                if (changed) ResetReadings();
                if (!accepted) return;
                firstFrame = run.LastFrame < 0;
                run.LastFrame = run.Clock.ElapsedMilliseconds;
                firstAt = run.LastFrame;
                if (firstFrame) pausedProbes = 0; // 成功出帧后重新给暂停探测留额度。
                Status = FpsStatus.Running;
                PushLocked(t, ms);
            }
            if (firstFrame) trace("presentmon first frame pid=" + run.Pid + " at=" + firstAt + "ms");
        }

        private void Error(Capture run, string line)
        {
            // 始终排空 stderr；大量 lost events 不应堵塞 CSV 管道。前几条非权限错误留作诊断。
            if (line != null)
            {
                int lost = ParseEtwLostWarning(line);
                if (lost > 0)
                {
                    lock (Gate)
                        if (CanPublish(run) && lost > run.EtwLost) run.EtwLost = lost;
                }
                if (!RequiresAdmin(line))
                {
                    if (!IsElevatedWarningNoise(line))
                    {
                        lock (Gate)
                        {
                            if (CanPublish(run) && run.ErrorSamples.Count < 4)
                            {
                                string text = line.Trim();
                                if (text.Length > 160) text = text.Substring(0, 160);
                                if (text.Length > 0) run.ErrorSamples.Add(text);
                            }
                        }
                    }
                    return;
                }
            }
            lock (Gate)
            {
                if (!CanPublish(run)) return;
                if (line == null) run.ErrorEnded = true;
                else run.NeedAdmin = true;
                Signals.PulseAll(Gate);
            }
        }

        // PresentMon 在 ETW 缓冲丢失事件时输出 "warning: N ETW events were lost."；
        // 该计数是判断系统诊断会话挤占实时缓冲、以及排查采集失败原因的关键证据。
        internal static int ParseEtwLostWarning(string line)
        {
            if (string.IsNullOrEmpty(line)) return 0;
            int idx = line.IndexOf("ETW events were lost", StringComparison.OrdinalIgnoreCase);
            if (idx < 0) return 0;
            int end = idx;
            while (end > 0 && (line[end - 1] == ' ' || line[end - 1] == '\t')) end--;
            int start = end;
            while (start > 0 && line[start - 1] >= '0' && line[start - 1] <= '9') start--;
            if (start == end) return 0;
            int value;
            if (!int.TryParse(line.Substring(start, end - start), NumberStyles.None,
                CultureInfo.InvariantCulture, out value)) return 0;
            return value > 0 ? value : 0;
        }

        // PresentMon 非管理员时的多行权限说明属于已知噪声，不该挤掉真正的错误样本。
        internal static bool IsElevatedWarningNoise(string line)
        {
            string text = line.Trim();
            return text.StartsWith("warning: PresentMon requires elevated privilege", StringComparison.OrdinalIgnoreCase)
                || text.StartsWith("short-running or started on another account", StringComparison.OrdinalIgnoreCase)
                || text.StartsWith("be listed as '<unknown>'", StringComparison.OrdinalIgnoreCase)
                || text.StartsWith("--terminate_on_proc_exit.", StringComparison.OrdinalIgnoreCase);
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
            void PrepareCapture();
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
        private enum SessionState { Running, Absent, Unknown }

        private static CleanupResult ClassifyCleanup(int exitCode)
        {
            if (exitCode == 0) return CleanupResult.Stopped;
            // PLA_E_DCS_NOT_FOUND / ERROR_WMI_INSTANCE_NOT_FOUND（含 HRESULT 包装）。
            // 不依赖 logman 的系统语言，权限失败等其它非零退出都明确记为失败。
            if (exitCode == unchecked((int)0x80300002u) || exitCode == 4201
                || exitCode == unchecked((int)0x80071069u)) return CleanupResult.AlreadyAbsent;
            return CleanupResult.Failed;
        }

        // logman query <name> -ets：0 表示会话仍存在；PLA_E_DCS_NOT_FOUND 等表示已消失。
        private static SessionState ClassifyQuery(int exitCode)
        {
            if (exitCode == 0) return SessionState.Running;
            return ClassifyCleanup(exitCode) == CleanupResult.AlreadyAbsent ? SessionState.Absent : SessionState.Unknown;
        }

        private static readonly Regex SessionNamePattern = new Regex(
            "--session_name(?:\\s+|=)(?:\"([^\"]*)\"|(\\S+))",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        // 只认本程序生成的会话名，避免误扫其它 ETW 会话（名称里只有 ASCII 十六进制）。
        private static bool IsOwnSessionName(string name)
        {
            // "FrameForge-" (11) + Guid "N" (32) = 43 个字符。
            if (name == null || name.Length != 43 || !name.StartsWith("FrameForge-", StringComparison.Ordinal)) return false;
            for (int i = 11; i < name.Length; i++)
            {
                char c = name[i];
                bool hex = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
                if (!hex) return false;
            }
            return true;
        }

        private static List<string> ParseFrameForgeSessions(string output)
        {
            var sessions = new List<string>();
            if (string.IsNullOrEmpty(output)) return sessions;
            string[] lines = output.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (string raw in lines)
            {
                string line = raw.TrimStart();
                if (line.Length == 0) continue;
                int end = 0;
                while (end < line.Length && line[end] != ' ' && line[end] != '\t') end++;
                string name = line.Substring(0, end);
                if (!IsOwnSessionName(name) || sessions.Contains(name)) continue;
                sessions.Add(name);
            }
            return sessions;
        }

        // 系统诊断会话仅做计数，用于对照丢帧日志。它们可能由其他软件或用户持有。
        private static readonly string[] NoisySessionPrefixes = new string[]
        {
            "WinDiag", "SHS-", "DiagLog", "ETWSessionRecorder", "WPR_initiated_DiagTrackMiniLogger"
        };

        internal static bool IsNoisySessionName(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            for (int i = 0; i < NoisySessionPrefixes.Length; i++)
            {
                if (name.StartsWith(NoisySessionPrefixes[i], StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        internal static List<string> ParseNoisySessions(string output)
        {
            var sessions = new List<string>();
            if (string.IsNullOrEmpty(output)) return sessions;
            string[] lines = output.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (string raw in lines)
            {
                string line = raw.TrimStart();
                if (line.Length == 0) continue;
                // logman 的列宽 40 字符；超长会话名会溢出并只隔一个空格接 Type 列，
                // 且 WPR 等会话名本身可能含空格，所以优先按 " Trace" 列边界截取。
                string trimmed = line.TrimEnd();
                int trace = trimmed.IndexOf(" Trace", StringComparison.Ordinal);
                string name;
                if (trace > 0) name = trimmed.Substring(0, trace).TrimEnd();
                else
                {
                    int end = 0;
                    while (end < trimmed.Length && trimmed[end] != ' ' && trimmed[end] != '\t') end++;
                    name = trimmed.Substring(0, end);
                }
                if (!IsNoisySessionName(name) || sessions.Contains(name)) continue;
                sessions.Add(name);
            }
            return sessions;
        }

        private static string ExtractSessionName(string commandLine)
        {
            if (string.IsNullOrEmpty(commandLine)) return "";
            Match match = SessionNamePattern.Match(commandLine);
            if (!match.Success) return "";
            return match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value;
        }

        private sealed class PresentMonSource : ICaptureSource
        {
            private readonly Stopwatch lastSweep = new Stopwatch();

            public void PrepareCapture()
            {
                // The owner thread serializes starts. One query covers all retries in this window.
                if (lastSweep.IsRunning && lastSweep.ElapsedMilliseconds < 60000) return;
                lastSweep.Restart();
                SweepStaleSessions();
            }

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

            // 返回 null 表示无法可靠判断哪些会话仍被活的 presentmon 使用，此时保守跳过清扫。
            private static HashSet<string> LiveSessionNames()
            {
                Process[] procs = Process.GetProcessesByName("presentmon");
                try
                {
                    var live = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    if (procs.Length == 0) return live;
                    var pending = new HashSet<int>();
                    foreach (Process process in procs) pending.Add(process.Id);
                    using (var searcher = new ManagementObjectSearcher(
                        "SELECT ProcessId, CommandLine FROM Win32_Process WHERE Name='presentmon.exe'"))
                    {
                        searcher.Options.Timeout = TimeSpan.FromMilliseconds(600);
                        using (ManagementObjectCollection found = searcher.Get())
                        foreach (ManagementBaseObject item in found)
                        {
                            pending.Remove(Convert.ToInt32(item["ProcessId"], CultureInfo.InvariantCulture));
                            string commandLine = null;
                            try { commandLine = item["CommandLine"] as string; }
                            catch { return null; }
                            if (string.IsNullOrEmpty(commandLine)) return null;
                            string session = ExtractSessionName(commandLine);
                            if (session.Length > 0) live.Add(session);
                        }
                    }
                    if (pending.Count != 0) return null;
                    return live;
                }
                catch { return null; }
                finally
                {
                    foreach (Process p in procs)
                    {
                        try { p.Dispose(); } catch { }
                    }
                }
            }

            // 无重定向、无同步读管道。只收本次已成功启动的唯一名称，绝不查询或停其他会话。
            private static CleanupResult StopSession(string name, Stopwatch elapsed, int budgetMs, out int exitCode)
            {
                exitCode = -1;
                if (!IsOwnSessionName(name)) return CleanupResult.Failed;
                if (elapsed.ElapsedMilliseconds >= budgetMs) return CleanupResult.TimedOut;
                var psi = new ProcessStartInfo(Native.System32("logman.exe"), "stop \"" + name + "\" -ets");
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                return RunBounded(psi, elapsed, budgetMs, out exitCode);
            }

            private static SessionState QuerySession(string name, Stopwatch elapsed, int budgetMs)
            {
                int left = (int)Math.Max(0L, budgetMs - 100L - elapsed.ElapsedMilliseconds);
                if (left <= 0) return SessionState.Unknown;
                string ignored;
                int exitCode;
                if (!RunText("query " + name + " -ets", left, out ignored, out exitCode)) return SessionState.Unknown;
                return ClassifyQuery(exitCode);
            }

            // logman 输出按行读取并有界等待；超时就杀进程，绝不让采集线程无限挂起。
            internal static bool RunText(string arguments, int budgetMs, out string output, out int exitCode)
            {
                output = "";
                exitCode = -1;
                if (budgetMs <= 0) return false;
                var clock = Stopwatch.StartNew();
                var psi = new ProcessStartInfo(Native.System32("logman.exe"), arguments);
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                var text = new StringBuilder();
                var gate = new object();
                bool drained = false;
                using (var p = new Process { StartInfo = psi })
                {
                    p.OutputDataReceived += delegate(object sender, DataReceivedEventArgs e)
                    {
                        lock (gate)
                        {
                            if (e.Data == null) { drained = true; Signals.PulseAll(gate); }
                            else if (text.Length < 512 * 1024) text.AppendLine(e.Data);
                        }
                    };
                    p.ErrorDataReceived += delegate(object sender, DataReceivedEventArgs e) { };
                    try
                    {
                        if (!p.Start()) return false;
                        p.BeginOutputReadLine();
                        p.BeginErrorReadLine();
                        if (!p.WaitForExit((int)Math.Max(0L, budgetMs - clock.ElapsedMilliseconds)))
                        {
                            try { if (!p.HasExited) p.Kill(); }
                            catch (InvalidOperationException) { }
                            return false;
                        }
                        // WaitForExit() without a deadline can block indefinitely on an inherited pipe.
                        lock (gate)
                        {
                            while (!drained)
                            {
                                long left = budgetMs - clock.ElapsedMilliseconds;
                                if (left <= 0) return false;
                                Signals.Wait(gate, (int)left);
                            }
                            output = text.ToString();
                        }
                        exitCode = p.ExitCode;
                        return true;
                    }
                    catch { return false; }
                }
            }

            private static void SweepStaleSessions()
            {
                try
                {
                    var elapsed = Stopwatch.StartNew();
                    string output;
                    int exitCode;
                    if (!RunText("query -ets", 1500, out output, out exitCode) || exitCode != 0) return;
                    int diagnostics = ParseNoisySessions(output).Count;
                    if (diagnostics != 0) WriteLater("presentmon ETW diagnostics active=" + diagnostics);
                    List<string> sessions = ParseFrameForgeSessions(output);
                    if (sessions.Count == 0) return;
                    HashSet<string> live = LiveSessionNames();
                    if (live == null) return;
                    int removed = 0;
                    foreach (string session in sessions)
                    {
                        if (live.Contains(session)) continue;
                        if (removed >= 8 || elapsed.ElapsedMilliseconds > 2500) break;
                        int stopCode;
                        CleanupResult result = StopSession(session, elapsed, 2500, out stopCode);
                        if (result == CleanupResult.Stopped || result == CleanupResult.AlreadyAbsent)
                        {
                            removed++;
                            WriteLater("presentmon ETW sweep: removed stale session " + session);
                        }
                        else
                        {
                            WriteLater("presentmon ETW sweep: failed session=" + session + " result=" + result
                                + " logman=0x" + unchecked((uint)stopCode).ToString("X8", CultureInfo.InvariantCulture));
                        }
                    }
                }
                catch (Exception ex) { WriteLater("presentmon ETW sweep: " + ex.Message); }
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

                // 已不存在属正常：--terminate_on_proc_exit 也会自行清理。同名必须是本代随机名称。
                // 停止命令超时/失败时补一次查询与重试，确认会话真的消失；总预算留在退出宽限 1600ms 内。
                try
                {
                    int exitCode;
                    CleanupResult result = StopSession(name, elapsed, 950, out exitCode);
                    if (result == CleanupResult.Stopped || result == CleanupResult.AlreadyAbsent) return;
                    SessionState state = QuerySession(name, elapsed, 1250);
                    if (state == SessionState.Absent) return;
                    if (state == SessionState.Running && elapsed.ElapsedMilliseconds < 600)
                    {
                        result = StopSession(name, elapsed, 1450, out exitCode);
                        if (result == CleanupResult.Stopped || result == CleanupResult.AlreadyAbsent) return;
                        state = QuerySession(name, elapsed, 1550);
                        if (state == SessionState.Absent) return;
                    }
                    WriteLater("presentmon ETW cleanup failed session=" + name + " result=" + result
                        + " state=" + state + " logman=0x" + unchecked((uint)exitCode).ToString("X8", CultureInfo.InvariantCulture));
                }
                catch (Exception ex) { WriteLater("presentmon ETW cleanup: " + ex.Message + " session=" + name); }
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
