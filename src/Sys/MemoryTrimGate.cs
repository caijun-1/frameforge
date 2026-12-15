using System;
using System.Diagnostics;
using System.Threading;

namespace FrameForge.Sys
{
    // All trim modes share the same lease for the entire operation, including result sampling.
    // A monotonic clock makes the cooldown independent of Windows clock changes.
    internal sealed class MemoryTrimGate
    {
        internal static readonly MemoryTrimGate Shared = new MemoryTrimGate(Stopwatch.GetTimestamp, 30L * Stopwatch.Frequency);
        private readonly Func<long> clock;
        private readonly long cooldown;
        private int active;
        private long lastEnd;
        private bool ran;

        internal MemoryTrimGate(Func<long> clock, long cooldown)
        {
            this.clock = clock;
            this.cooldown = cooldown;
        }

        internal bool TryRun<T>(Func<bool> allowed, Func<T> work, out T result)
        {
            result = default(T);
            if (Interlocked.CompareExchange(ref active, 1, 0) != 0) return false;
            bool started = false;
            try
            {
                long now = clock();
                if (ran && now - lastEnd < cooldown) return false;
                if (allowed != null && !allowed()) return false;
                started = true;
                result = work();
                return true;
            }
            finally
            {
                if (started) { ran = true; lastEnd = clock(); }
                Volatile.Write(ref active, 0);
            }
        }

        internal static bool SelfTest(out string detail)
        {
            long ticks = 1;
            var gate = new MemoryTrimGate(delegate { return ticks; }, 30);
            bool busyBlocked = false;
            bool allow = false;
            int value;
            bool recheckDenied = !gate.TryRun(delegate { return allow; }, delegate { return 1; }, out value);
            allow = true;
            bool ran = gate.TryRun(delegate { return allow; }, delegate
            {
                int other;
                busyBlocked = !gate.TryRun<int>(null, delegate { return -1; }, out other);
                return 7;
            }, out value) && value == 7;
            bool cooldownBlocked = !gate.TryRun<int>(null, delegate { return 1; }, out value);
            ticks += 30;
            bool unlocked = gate.TryRun<int>(null, delegate { return 8; }, out value) && value == 8;
            detail = "dequeued predicate, shared exclusion, monotonic cooldown, release";
            return recheckDenied && busyBlocked && ran && cooldownBlocked && unlocked;
        }
    }
}
