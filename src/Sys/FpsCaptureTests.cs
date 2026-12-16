using System;
using System.Collections.Generic;
using System.Threading;

namespace FrameForge.Sys
{
    public sealed partial class FpsEngine
    {
        // 屏障而非 Sleep 控制乱序。整个自检不启动外部程序、不访问真实采集/日志。
        private sealed class CaptureFixture : ICaptureSource, IDisposable
        {
            internal readonly ManualResetEvent Verifying = new ManualResetEvent(false);
            internal readonly ManualResetEvent AllowCheck = new ManualResetEvent(false);
            internal readonly ManualResetEvent Preparing = new ManualResetEvent(false);
            internal readonly ManualResetEvent AllowPrepare = new ManualResetEvent(true);
            internal readonly AutoResetEvent Started = new AutoResetEvent(false);
            internal readonly ManualResetEvent AllowStart = new ManualResetEvent(true);
            internal readonly AutoResetEvent Stopping = new AutoResetEvent(false);
            internal readonly ManualResetEvent AllowStop = new ManualResetEvent(true);
            internal int Pid, Starts, Stops;
            internal Action<string> Out, Err;
            internal string Name;
            internal bool Fault;
            internal volatile bool EndImmediately;
            internal int SimpleStarts;
            internal int Prepares;
            private readonly int caller = Thread.CurrentThread.ManagedThreadId;

            public string FindVerified()
            {
                Verifying.Set();
                if (!AllowCheck.WaitOne(3000) || Thread.CurrentThread.ManagedThreadId == caller) Fault = true;
                return "fixture";
            }

            public void PrepareCapture()
            {
                if (Thread.CurrentThread.ManagedThreadId == caller) Fault = true;
                Interlocked.Increment(ref Prepares);
                Preparing.Set();
                if (!AllowPrepare.WaitOne(3000)) Fault = true;
            }

            public Action Start(string path, int pid, string name, bool simple, Action<string> output, Action<string> error)
            {
                if (Starts != Stops || Name == name || !name.StartsWith("FrameForge-", StringComparison.Ordinal)
                    || Thread.CurrentThread.ManagedThreadId == caller) Fault = true;
                Pid = pid;
                Name = name;
                Out = output;
                Err = error;
                Interlocked.Increment(ref Starts);
                if (simple) Interlocked.Increment(ref SimpleStarts);
                Started.Set();
                if (!AllowStart.WaitOne(3000)) Fault = true;
                if (EndImmediately) { output(null); error(null); }
                return delegate
                {
                    Stopping.Set();
                    if (!AllowStop.WaitOne(3000) || Thread.CurrentThread.ManagedThreadId == caller) Fault = true;
                    Interlocked.Increment(ref Stops);
                };
            }

            public void Dispose()
            {
                Verifying.Close();
                AllowCheck.Close();
                Preparing.Close();
                AllowPrepare.Close();
                Started.Close();
                AllowStart.Close();
                Stopping.Close();
                AllowStop.Close();
            }
        }

        internal static bool SelfTestLifecycle(out string detail)
        {
            const string header = "TimeInSeconds,MsBetweenPresents";
            using (var f = new CaptureFixture())
            {
                var e = new FpsEngine(f, delegate { });
                try
                {
                    detail = "coalesce PID while verifying";
                    e.Track(7);
                    if (!f.Verifying.WaitOne(3000)) return false;
                    e.Track(11);
                    e.Track(11);
                    f.AllowCheck.Set();
                    if (!f.Started.WaitOne(3000) || f.Pid != 11 || f.Starts != 1) return false;

                    Action<string> oldOut = f.Out, oldErr = f.Err;
                    oldOut(header);
                    oldOut("0.0,16");
                    oldOut("0.04,16");
                    if (e.Fps <= 0 || e.FrameTime != 16 || e.graphCount == 0) return false;

                    detail = "nonblocking stop, reset and same-PID restart";
                    f.AllowStop.Reset();
                    e.Stop();
                    if (!f.Stopping.WaitOne(3000) || e.Fps >= 0 || e.Low01 >= 0 || e.graphCount != 0) return false;
                    e.Track(99);
                    e.Stop();
                    e.Track(11);
                    if (f.Starts != 1 || f.Fault) return false;
                    f.AllowStop.Set();
                    if (!f.Started.WaitOne(3000) || f.Pid != 11 || f.Starts != 2 || f.Stops != 1
                        || f.Prepares != 2) return false;

                    detail = "late stdout/stderr from retired generation";
                    f.Out(header);
                    f.Err("warning: PresentMon requires elevated privilege in order to query processes that are");
                    f.Out("0.1,9");
                    oldOut("2.0,450");
                    oldErr("error: failed to start trace session: access denied.");
                    oldOut(null);
                    oldErr(null);
                    if (e.FrameTime != 9 || e.Fps >= 0 || e.Status != FpsStatus.Running || e.graphCount != 0)
                        return false;

                    detail = "stderr privilege after stdout EOF";
                    f.Out(null);
                    f.Err("error: failed to start trace session: access denied.");
                    f.Err(null);
                    if (!f.Stopping.WaitOne(3000) || e.Status != FpsStatus.NeedAdmin) return false;
                    e.Track(22);
                    if (!f.Started.WaitOne(3000) || f.Pid != 22 || f.Starts != 3) return false;

                    detail = "nonblocking close and no restart";
                    f.AllowStop.Reset();
                    e.Dispose();
                    if (!f.Stopping.WaitOne(3000) || f.Fault) return false;
                    e.Track(77);
                    f.AllowStop.Set();
                    if (!e.owner.Join(3000) || f.Starts != 3 || f.Stops != 3 || f.Fault
                        || e.Status != FpsStatus.Idle) return false;

                    detail = "blocked launch must not pin the UI or owner thread at shutdown";
                    using (var pending = new CaptureFixture())
                    {
                        pending.AllowCheck.Set();
                        pending.AllowStart.Reset();
                        var closing = new FpsEngine(pending, delegate { });
                        try
                        {
                            closing.Track(1);
                            if (!pending.Started.WaitOne(3000)) return false;
                            closing.Dispose();
                            if (!closing.owner.IsBackground || pending.Fault) return false;
                            pending.AllowStart.Set();
                            if (!closing.owner.Join(3000) || pending.Stops != 1 || pending.Fault) return false;
                        }
                        finally
                        {
                            pending.AllowStart.Set();
                            closing.Dispose();
                            if (closing.owner != null) closing.owner.Join(3000);
                        }
                    }
                    detail = "switch during ETW preparation cancels the stale launch";
                    using (var pending = new CaptureFixture())
                    {
                        pending.AllowCheck.Set();
                        pending.AllowPrepare.Reset();
                        var switched = new FpsEngine(pending, delegate { });
                        try
                        {
                            switched.Track(71);
                            if (!pending.Preparing.WaitOne(3000)) return false;
                            switched.Track(72);
                            pending.AllowPrepare.Set();
                            if (!pending.Started.WaitOne(3000) || pending.Pid != 72 || pending.Starts != 1
                                || pending.Prepares != 2 || pending.Fault) return false;
                        }
                        finally
                        {
                            pending.AllowPrepare.Set();
                            switched.Dispose();
                            if (switched.owner != null) switched.owner.Join(3000);
                        }
                    }
                    if (!SelfTestRecovery(out detail)) return false;
                    if (!SelfTestPausedProbe(out detail)) return false;
                    if (!SelfTestDiagnostics(out detail)) return false;
                    if (!SelfTestEtwSweep(out detail)) return false;
                    if (!SelfTestStutterAndCleanup(out detail)) return false;
                    detail = "serial handoff, fallback, focus/manual/probe recovery, diagnostics, ETW names, PID stutters, cleanup codes (fake)";
                    return true;
                }
                finally
                {
                    f.AllowCheck.Set();
                    f.AllowStop.Set();
                    e.Dispose();
                    if (e.owner != null) e.owner.Join(3000);
                }
            }
        }
        private static bool SelfTestRecovery(out string detail)
        {
            using (var f = new CaptureFixture())
            {
                f.AllowCheck.Set();
                f.EndImmediately = true;
                var e = new FpsEngine(f, delegate { }, 1000);
                try
                {
                    detail = "exhaust bounded attempts for one PID, alternating capture modes";
                    e.Track(81, false);
                    if (!SpinWait.SpinUntil(delegate
                    {
                        return e.Status == FpsStatus.Paused && Volatile.Read(ref f.Stops) == MaxFails;
                    }, 3000) || f.Pid != 81 || f.SimpleStarts != MaxFails / 2 || !e.CanRetry) return false;

                    detail = "same-PID game regains foreground after retry exhaustion";
                    f.EndImmediately = false;
                    f.Started.WaitOne(0);
                    e.Track(81, false); // polling does not retry
                    e.Track(81, true);
                    if (!f.Started.WaitOne(3000) || f.Starts != MaxFails + 1 ||
                        f.Pid != 81 || e.Status != FpsStatus.Waiting) return false;

                    detail = "manual retry remains available if auto retry exhausts again";
                    f.EndImmediately = true;
                    f.Out(null);
                    f.Err(null);
                    if (!SpinWait.SpinUntil(delegate
                    {
                        return e.Status == FpsStatus.Paused && Volatile.Read(ref f.Stops) == 2 * MaxFails;
                    }, 3000)) return false;
                    f.EndImmediately = false;
                    f.Started.WaitOne(0);
                    e.Track(81, false);
                    e.Track(81, true); // 60 秒内再次回焦不启动新一串重试
                    if (e.Status != FpsStatus.Paused || !e.Retry() || !f.Started.WaitOne(3000)
                        || f.Starts != 2 * MaxFails + 1 || f.Fault) return false;
                    return true;
                }
                finally
                {
                    f.AllowStop.Set();
                    e.Dispose();
                    if (e.owner != null) e.owner.Join(3000);
                }
            }
        }

        private static bool SelfTestStutterAndCleanup(out string detail)
        {
            detail = "5/0/missing cleanup exit classification";
            if (ClassifyCleanup(5) != CleanupResult.Failed || ClassifyCleanup(0) != CleanupResult.Stopped
                || ClassifyCleanup(unchecked((int)0x80300002u)) != CleanupResult.AlreadyAbsent
                || ClassifyCleanup(4201) != CleanupResult.AlreadyAbsent) return false;

            detail = "600ms stutter remains associated with PID after display restart";
            var f = new FpsEngine();
            try
            {
                f.wantedPid = 42; // direct fixture; no capture process started.
                lock (f.Gate) f.ResetReadings(true);
                for (int i = 0; i <= 250; i++) f.Push(i / 60.0, 1000.0 / 60.0);
                f.Push(250 / 60.0 + 0.6, 600);
                var before = f.Snapshot();
                lock (f.Gate) f.ResetReadings();
                var after = f.Snapshot();
                if (before.StutterCount != 1 || after.StutterCount != 1 || after.TargetPid != 42
                    || after.Generation <= before.Generation || after.Fps >= 0) return false;
                f.Stop();
                return f.Snapshot().StutterCount == 0 && f.Snapshot().TargetPid < 0;
            }
            finally { f.Dispose(); }
        }

        private static bool SelfTestPausedProbe(out string detail)
        {
            using (var f = new CaptureFixture())
            {
                f.AllowCheck.Set();
                f.EndImmediately = true;
                var e = new FpsEngine(f, delegate { }, 1000);
                try
                {
                    detail = "paused game staying foreground gets bounded single-shot probes";
                    e.Track(82, true);
                    if (!SpinWait.SpinUntil(delegate
                    {
                        return e.Status == FpsStatus.Paused && Volatile.Read(ref f.Stops) == MaxFails;
                    }, 3000) || f.SimpleStarts != MaxFails / 2) return false;

                    detail = "paused polling does not probe before cooldown";
                    f.Started.WaitOne(0);
                    e.Track(82, true);
                    if (f.Starts != MaxFails || e.Status != FpsStatus.Paused) return false;

                    detail = "single-shot probe after cooldown uses present-only mode";
                    lock (e.Gate) e.lastPausedProbe = e.appClock.ElapsedMilliseconds - PausedProbeCooldownMs;
                    e.Track(82, true);
                    if (!f.Started.WaitOne(3000) || f.Starts != MaxFails + 1
                        || f.SimpleStarts != MaxFails / 2 + 1) return false;
                    if (!SpinWait.SpinUntil(delegate
                    {
                        return e.Status == FpsStatus.Paused && Volatile.Read(ref f.Stops) == MaxFails + 1;
                    }, 3000)) return false;

                    detail = "second probe allowed, third blocked by limit";
                    f.Started.WaitOne(0);
                    lock (e.Gate) e.lastPausedProbe = e.appClock.ElapsedMilliseconds - PausedProbeCooldownMs;
                    e.Track(82, true);
                    if (!f.Started.WaitOne(3000) || f.Starts != MaxFails + 2
                        || f.SimpleStarts != MaxFails / 2 + 2) return false;
                    if (!SpinWait.SpinUntil(delegate
                    {
                        return e.Status == FpsStatus.Paused && Volatile.Read(ref f.Stops) == MaxFails + 2;
                    }, 3000)) return false;
                    f.Started.WaitOne(0);
                    lock (e.Gate) e.lastPausedProbe = e.appClock.ElapsedMilliseconds - PausedProbeCooldownMs;
                    e.Track(82, true);
                    if (f.Starts != MaxFails + 2 || e.Status != FpsStatus.Paused) return false;

                    detail = "manual retry restores probe budget";
                    if (!e.Retry() || !f.Started.WaitOne(3000) || f.Starts != MaxFails + 3
                        || f.SimpleStarts != MaxFails / 2 + 3 || f.Fault) return false;
                    return true;
                }
                finally
                {
                    f.AllowStop.Set();
                    e.Dispose();
                    if (e.owner != null) e.owner.Join(3000);
                }
            }
        }

        private static bool SelfTestDiagnostics(out string detail)
        {
            using (var f = new CaptureFixture())
            {
                f.AllowCheck.Set();
                var lines = new List<string>();
                var gate = new object();
                var e = new FpsEngine(f, delegate(string line) { lock (gate) lines.Add(line); });
                try
                {
                    detail = "diagnostics record start, first frame and bounded stderr samples";
                    e.Track(91, true);
                    if (!f.Started.WaitOne(3000)) return false;
                    e.Track(91, true);
                    f.Out("TimeInSeconds,MsBetweenPresents");
                    f.Out("0.0,8.5");
                    f.Err("warning: PresentMon requires elevated privilege in order to query processes that are");
                    f.Err("warning: 331 ETW events were lost.");
                    if (e.EtwLoss != 331) return false;
                    f.Err("error: could not open process 91: access denied");
                    f.Out("0.016,8.4");
                    if (!SpinWait.SpinUntil(delegate { lock (gate) return HasPrefix(lines, "presentmon first frame pid=91 at="); }, 3000))
                        return false;
                    if (e.Status != FpsStatus.Running || e.Fps <= 0) return false;
                    f.Out(null);
                    f.Err(null);
                    if (!SpinWait.SpinUntil(delegate { lock (gate) return HasPrefix(lines, "presentmon exited pid=91"); }, 3000))
                        return false;
                    if (e.EtwLoss != 331) return false;
                    e.Stop();
                    if (e.EtwLoss != 0) return false;
                    lock (gate)
                    {
                        if (!HasPrefix(lines, "presentmon start pid=91 mode=presents session=FrameForge-")) return false;
                        bool sample = false, start = false, exited = false, first = false, admin = false, noise = false;
                        foreach (string line in lines)
                        {
                            if (line.IndexOf("stderr=", StringComparison.Ordinal) >= 0)
                            {
                                if (line.IndexOf("warning: PresentMon requires elevated privilege", StringComparison.Ordinal) >= 0) noise = true;
                                if (line.IndexOf(" etwLost=331 ", StringComparison.Ordinal) >= 0
                                    && line.IndexOf("warning: 331 ETW events were lost.", StringComparison.Ordinal) >= 0
                                    && line.IndexOf("error: could not open process 91: access denied", StringComparison.Ordinal) >= 0) sample = true;
                            }
                            if (line.StartsWith("presentmon start pid=91 mode=presents session=FrameForge-", StringComparison.Ordinal)) start = true;
                            if (line.StartsWith("presentmon exited pid=91", StringComparison.Ordinal)) exited = true;
                            if (line.StartsWith("presentmon first frame pid=91 at=", StringComparison.Ordinal)) first = true;
                            if (line.IndexOf("needs admin", StringComparison.Ordinal) >= 0) admin = true;
                        }
                        detail = "diagnostics capture start/first frame/etwLost/stderr, filter privilege noise and stay non-admin";
                        if (!sample || !start || !exited || !first || admin || noise || f.Fault) return false;
                    }
                    return true;
                }
                finally
                {
                    f.AllowStop.Set();
                    e.Dispose();
                    if (e.owner != null) e.owner.Join(3000);
                }
            }
        }

        private static bool HasPrefix(List<string> lines, string prefix)
        {
            foreach (string line in lines)
                if (line.StartsWith(prefix, StringComparison.Ordinal)) return true;
            return false;
        }

        private static bool SelfTestEtwSweep(out string detail)
        {
            detail = "logman session parsing only accepts own FrameForge session names";
            string sample = "Data Collector Set                      Type                          Status\r\n"
                + "-------------------------------------------------------------------------------\r\n"
                + "NT Kernel Logger                        Trace                         Running\r\n"
                + "FrameForge-a77626be421c43f7b1378e61daa1bd44 Trace                    Running\r\n"
                + "FrameForge-a77626be421c43f7b1378e61daa1bd44 Trace                    Running\r\n"
                + "FrameForge-0123456789abcdef0123456789abcdef Trace                    Running\r\n"
                + "FrameForge-ABCDEF0123456789ABCDEF0123456789 Trace                    Running\r\n"
                + "FrameForge-zzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzz Trace                    Running\r\n"
                + "FrameForge-abc Trace                                      Running\r\n"
                + "Other-0123456789abcdef0123456789abcdef Trace                Running\r\n";
            List<string> parsed = ParseFrameForgeSessions(sample);
            if (parsed.Count != 3
                || parsed[0] != "FrameForge-a77626be421c43f7b1378e61daa1bd44"
                || parsed[1] != "FrameForge-0123456789abcdef0123456789abcdef"
                || parsed[2] != "FrameForge-ABCDEF0123456789ABCDEF0123456789") return false;
            if (ParseFrameForgeSessions("").Count != 0 || ParseFrameForgeSessions(null).Count != 0) return false;

            detail = "presentmon command line session extraction";
            if (ExtractSessionName("presentmon.exe --output_stdout --process_id 42 --session_name FrameForge-aaaabbbbccccddddeeeeffff00001111")
                    != "FrameForge-aaaabbbbccccddddeeeeffff00001111") return false;
            if (ExtractSessionName("presentmon.exe --session_name=\"FrameForge-0123456789abcdef0123456789abcdef\" --process_id 42")
                    != "FrameForge-0123456789abcdef0123456789abcdef") return false;
            if (ExtractSessionName("presentmon.exe --process_id 42") != "") return false;
            if (ExtractSessionName("presentmon.exe --session_name") != "") return false;
            if (ExtractSessionName(null) != "") return false;

            detail = "logman query exit codes map to running/absent/unknown";
            if (ClassifyQuery(0) != SessionState.Running
                || ClassifyQuery(unchecked((int)0x80300002u)) != SessionState.Absent
                || ClassifyQuery(4201) != SessionState.Absent
                || ClassifyQuery(unchecked((int)0x80071069u)) != SessionState.Absent
                || ClassifyQuery(5) != SessionState.Unknown) return false;

            detail = "noisy diagnostic session parsing handles overflowed and spaced names";
            string noisy = "Data Collector Set                      Type                          Status\r\n"
                + "-------------------------------------------------------------------------------\r\n"
                + "NT Kernel Logger                        Trace                         Running \r\n"
                + "WinDiag-Realtime-Session                Trace                         Running \r\n"
                + "SHS-12152026-200458-7-1ff               Trace                         Running \r\n"
                + "WPR_initiated_DiagTrackMiniLogger_OneTrace_User_Logger_20260706_1_EC_0 Trace Running \r\n"
                + "WPR_initiated_DiagTrackMiniLogger_WPR System Collector Trace          Running \r\n"
                + "ETWSessionRecorder                      Trace                         Running \r\n"
                + "DiagLog                                 Trace                         Running \r\n"
                + "WinDiag-Realtime-Session                Trace                         Running \r\n"
                + "FrameForge-a77626be421c43f7b1378e61daa1bd44 Trace                   Running \r\n"
                + "MpWppCoreTracing-20261215-200448-00000003-100000000 Trace           Running \r\n"
                + "NVIDIA-NVTOPPS-NOCAT                    Trace                         Running \r\n";
            List<string> noisySessions = ParseNoisySessions(noisy);
            // System diagnostics are counted only. None may reach the stop command.
            foreach (string session in noisySessions) if (IsOwnSessionName(session)) return false;
            if (ParseFrameForgeSessions(noisy).Count != 1) return false;
            if (noisySessions.Count != 6
                || noisySessions[0] != "WinDiag-Realtime-Session"
                || noisySessions[1] != "SHS-12152026-200458-7-1ff"
                || noisySessions[2] != "WPR_initiated_DiagTrackMiniLogger_OneTrace_User_Logger_20260706_1_EC_0"
                || noisySessions[3] != "WPR_initiated_DiagTrackMiniLogger_WPR System Collector"
                || noisySessions[4] != "ETWSessionRecorder"
                || noisySessions[5] != "DiagLog") return false;
            if (ParseNoisySessions("").Count != 0 || ParseNoisySessions(null).Count != 0) return false;
            if (IsNoisySessionName("FrameForge-a77626be421c43f7b1378e61daa1bd44")
                || IsNoisySessionName("NT Kernel Logger") || IsNoisySessionName("MpWppCoreTracing-1")) return false;

            detail = "ETW lost event warnings and elevated-privilege noise classification";
            if (ParseEtwLostWarning("warning: 331 ETW events were lost.") != 331
                || ParseEtwLostWarning("warning: 67340 ETW events were lost.") != 67340
                || ParseEtwLostWarning("warning: PresentMon requires elevated privilege in order to query processes that are") != 0
                || ParseEtwLostWarning("ETW events were lost.") != 0
                || ParseEtwLostWarning(null) != 0) return false;
            if (!IsElevatedWarningNoise("warning: PresentMon requires elevated privilege in order to query processes that are")
                || !IsElevatedWarningNoise("         short-running or started on another account.  Without it, those processes will")
                || !IsElevatedWarningNoise("         be listed as '<unknown>' and they can't be targeted by --process_name nor trigger")
                || !IsElevatedWarningNoise("         --terminate_on_proc_exit.")
                || IsElevatedWarningNoise("warning: 331 ETW events were lost.")
                || IsElevatedWarningNoise("error: could not open process 91: access denied")) return false;
            return true;
        }

    }
}
