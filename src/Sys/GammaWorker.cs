using System;
using System.Threading;

namespace FrameForge.Sys
{
    // Only this worker touches the gamma device contexts and transaction log.
    // Burst edits collapse into the latest desired ramp; a pause/stop is a barrier
    // even if a newer edit arrives while the existing driver call completes.
    internal sealed class GammaWorker
    {
        private readonly object gate = new object();
        private readonly GammaRecovery recovery;
        private readonly ManualResetEventSlim idle = new ManualResetEventSlim(true);
        private readonly Action<string> warn;
        private ushort[] desired;
        private int epoch;
        private bool running, pending, restoreFirst, closed, verified, partial, legacyBlocked;

        internal GammaWorker(GammaRecovery recovery, Action<string> warning)
        {
            this.recovery = recovery;
            warn = warning;
        }

        internal bool Verified { get { lock (gate) return verified; } }
        internal bool Partial { get { lock (gate) return partial; } }
        internal bool LegacyBlocked { get { lock (gate) return legacyBlocked; } }
        internal bool Requested { get { lock (gate) return desired != null; } }

        internal void Set(ushort[] ramp)
        {
            lock (gate)
            {
                if (closed || (ramp == null && desired == null) || GammaRecovery.Equal(desired, ramp)) return;
                desired = ramp == null ? null : (ushort[])ramp.Clone();
                verified = partial = false;
                if (desired == null) restoreFirst = true;
                epoch++;
                Queue();
            }
        }

        // WM_DISPLAYCHANGE invalidates routing and coalesces with in-flight work.
        internal void Rescan()
        {
            lock (gate)
            {
                if (closed) return;
                verified = partial = false;
                if (desired == null) restoreFirst = true;
                epoch++;
                Queue();
            }
        }

        internal void Poll()
        {
            lock (gate)
            {
                if (!closed && desired != null && !running) Queue();
            }
        }

        internal bool Close(int waitMs)
        {
            lock (gate)
            {
                if (!closed)
                {
                    desired = null;
                    verified = partial = false;
                    restoreFirst = closed = true;
                    epoch++;
                    Queue();
                }
            }
            return idle.Wait(waitMs);
        }

        private void Queue()
        {
            pending = true;
            if (running) return;
            running = true;
            idle.Reset();
            ThreadPool.QueueUserWorkItem(Drain);
        }

        private bool Current(int expected)
        {
            lock (gate) return !closed && !restoreFirst && epoch == expected && desired != null;
        }

        private void Drain(object ignored)
        {
            while (true)
            {
                ushort[] ramp;
                int ticket;
                bool restore;
                lock (gate)
                {
                    if (!pending)
                    {
                        running = false;
                        idle.Set();
                        return;
                    }
                    pending = false;
                    ticket = epoch;
                    ramp = desired;
                    restore = restoreFirst;
                    restoreFirst = false;
                }
                try
                {
                    if (restore) recovery.Restore();
                    if (ramp == null || !Current(ticket)) continue;
                    bool ok = recovery.Apply(ramp, delegate { return Current(ticket); });
                    lock (gate)
                    {
                        if (Current(ticket))
                        {
                            verified = ok;
                            partial = recovery.Partial;
                            legacyBlocked = recovery.LegacyBlocked;
                        }
                    }
                }
                catch (Exception ex) { warn("gamma worker: " + ex.Message); }
                finally { recovery.ReleaseDisplays(); }
            }
        }

        internal bool WaitIdle(int ms) { return idle.Wait(ms); }
        internal static bool SelfTest(out string detail) { return GammaRecovery.TestWorker(out detail); }
    }
}
