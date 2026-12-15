using System;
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
            private readonly int caller = Thread.CurrentThread.ManagedThreadId;

            public string FindVerified()
            {
                Verifying.Set();
                if (!AllowCheck.WaitOne(3000) || Thread.CurrentThread.ManagedThreadId == caller) Fault = true;
                return "fixture";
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
                    if (!f.Started.WaitOne(3000) || f.Pid != 11 || f.Starts != 2 || f.Stops != 1) return false;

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
                    if (!SelfTestRecovery(out detail)) return false;
                    if (!SelfTestStutterAndCleanup(out detail)) return false;
                    detail = "serial handoff, fallback, focus/manual recovery, PID stutters, cleanup codes (fake)";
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

    }
}
