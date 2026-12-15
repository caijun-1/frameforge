using System;
using System.Globalization;
using System.Runtime.InteropServices;

namespace FrameForge.Sys
{
    // Advanced process/thread tweaks reuse the same exact transaction and read-before-write policy.
    // All accessors are legible and side-effect-free unless explicitly named Set.
    internal static class BoostNativeState
    {
        [StructLayout(LayoutKind.Sequential)]
        internal struct ProcessorNumber
        {
            internal ushort Group;
            internal byte Number;
            internal byte Reserved;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        internal static extern bool GetThreadIdealProcessorEx(IntPtr thread, out ProcessorNumber processor);

        [DllImport("kernel32.dll", SetLastError = true)]
        internal static extern bool SetThreadIdealProcessorEx(IntPtr thread, ref ProcessorNumber processor, IntPtr previous);

        [DllImport("kernel32.dll", SetLastError = true)]
        internal static extern int GetProcessIdOfThread(IntPtr thread);

        [DllImport("kernel32.dll", SetLastError = true)]
        internal static extern bool GetProcessTimes(IntPtr process, out long creation, out long exit, out long kernel, out long user);

        internal static bool MatchesHandle(IntPtr process, ProcessGuard guard)
        {
            if (guard == null || guard.StartTime <= 0) return false;
            long start, end, kernel, user;
            return GetProcessTimes(process, out start, out end, out kernel, out user)
                && start > 0 && DateTime.FromFileTime(start).Ticks == guard.StartTime;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        internal static extern bool GetProcessInformation(IntPtr process, int informationClass,
            ref Native.PROCESS_POWER_THROTTLING_STATE value, int size);

        internal static bool TryGetCpu(IntPtr thread, out ProcessorNumber value, out long creation)
        {
            value = new ProcessorNumber();
            creation = 0;
            long exit, kernel, user;
            return Native.GetThreadTimes(thread, out creation, out exit, out kernel, out user)
                && creation > 0 && GetThreadIdealProcessorEx(thread, out value);
        }

        internal static string EncodeProcessor(ProcessorNumber value)
        {
            return value.Group.ToString(CultureInfo.InvariantCulture) + ":" + value.Number.ToString(CultureInfo.InvariantCulture);
        }

        internal static bool TryGetProcessor(string text, out ProcessorNumber value)
        {
            value = new ProcessorNumber();
            string[] parts = (text ?? "").Split(':');
            return parts.Length == 2
                && ushort.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out value.Group)
                && byte.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out value.Number)
                && value.Number < 64;
        }

        internal static bool TryGetEco(IntPtr process, out Native.PROCESS_POWER_THROTTLING_STATE state)
        {
            state = new Native.PROCESS_POWER_THROTTLING_STATE();
            state.Version = Native.PROCESS_POWER_THROTTLING_CURRENT_VERSION;
            return GetProcessInformation(process, Native.ProcessPowerThrottling, ref state, Marshal.SizeOf(state));
        }

        internal static bool SetEco(IntPtr process, Native.PROCESS_POWER_THROTTLING_STATE state)
        {
            return Native.SetProcessInformation(process, Native.ProcessPowerThrottling, ref state, Marshal.SizeOf(state));
        }

        internal static string EncodeEco(Native.PROCESS_POWER_THROTTLING_STATE state)
        {
            return state.ControlMask.ToString(CultureInfo.InvariantCulture) + ":" + state.StateMask.ToString(CultureInfo.InvariantCulture);
        }

        internal static bool TryGetEcoState(string text, out Native.PROCESS_POWER_THROTTLING_STATE state)
        {
            state = new Native.PROCESS_POWER_THROTTLING_STATE();
            state.Version = Native.PROCESS_POWER_THROTTLING_CURRENT_VERSION;
            string[] parts = (text ?? "").Split(':');
            return parts.Length == 2
                && uint.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out state.ControlMask)
                && uint.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out state.StateMask);
        }
    }

    public static partial class BoostJournal
    {
        internal static bool ReadCpuSets(IntPtr process, out uint[] sets)
        {
            sets = new uint[0];
            uint count;
            try
            {
                bool done = Native.GetProcessDefaultCpuSets(process, null, 0, out count);
                if (count == 0) return done;
                if (count > 4096) return false;
                var ids = new uint[count];
                uint written;
                if (!Native.GetProcessDefaultCpuSets(process, ids, count, out written) || written > count) return false;
                if (written != count) Array.Resize(ref ids, (int)written);
                sets = ids;
                return true;
            }
            catch { return false; }
        }

        internal static string EncodeCpuSets(uint[] sets)
        {
            uint[] sorted = (uint[])sets.Clone();
            Array.Sort(sorted);
            string[] entries = new string[sorted.Length];
            for (int i = 0; i < sorted.Length; i++) entries[i] = sorted[i].ToString(CultureInfo.InvariantCulture);
            return string.Join(",", entries);
        }

        private static bool DecodeCpuSets(string text, out uint[] ids)
        {
            ids = new uint[0];
            if (string.IsNullOrEmpty(text)) return true;
            string[] items = text.Split(',');
            if (items.Length > 4096) return false;
            ids = new uint[items.Length];
            for (int i = 0; i < items.Length; i++)
                if (!uint.TryParse(items[i], NumberStyles.None, CultureInfo.InvariantCulture, out ids[i])) return false;
            return true;
        }

        private static void ReconcileCpuSets(JournalAction a, ReconcileReport report)
        {
            IntPtr p = OpenGuard(a.Target, Native.PROCESS_QUERY_LIMITED_INFORMATION | Native.PROCESS_SET_LIMITED_INFORMATION);
            if (p == IntPtr.Zero) { OpenFailed(a, report); return; }
            try
            {
                uint[] current, old;
                if (!ReadCpuSets(p, out current) || !DecodeCpuSets(a.Old, out old))
                { Fail(a, report, "CPU sets unreadable"); return; }
                string fingerprint = EncodeCpuSets(current);
                if (fingerprint == a.Old) { Noop(a, report, "CPU sets already restored"); return; }
                if (fingerprint != a.New) { Noop(a, report, "CPU sets changed externally"); return; }
                if (!Native.SetProcessDefaultCpuSets(p, old.Length == 0 ? null : old, (uint)old.Length)
                    || !ReadCpuSets(p, out current) || EncodeCpuSets(current) != a.Old)
                { Fail(a, report, "CPU sets restore not verified"); return; }
                Done(a, report);
            }
            finally { Native.CloseHandle(p); }
        }

        private static void ReconcileThreadCpu(JournalAction a, ReconcileReport report)
        {
            ProcessGuard guard = a.Target;
            IntPtr p = OpenGuard(guard, Native.PROCESS_QUERY_LIMITED_INFORMATION);
            if (p == IntPtr.Zero) { OpenFailed(a, report); return; }
            IntPtr thread = IntPtr.Zero;
            try
            {
                thread = Native.OpenThread(Native.THREAD_QUERY_LIMITED_INFORMATION | Native.THREAD_SET_INFORMATION, false, guard.Tid);
                if (thread == IntPtr.Zero)
                {
                    if (Marshal.GetLastWin32Error() == 87) Noop(a, report, "thread ended");
                    else Fail(a, report, "thread unavailable");
                    return;
                }
                BoostNativeState.ProcessorNumber current, old;
                long creation;
                if (BoostNativeState.GetProcessIdOfThread(thread) != guard.Pid)
                { Noop(a, report, "thread owner changed"); return; }
                if (!BoostNativeState.TryGetCpu(thread, out current, out creation))
                { Fail(a, report, "thread CPU state unreadable"); return; }
                if (creation != guard.ThreadStart)
                { Noop(a, report, "thread identity changed"); return; }
                string fingerprint = BoostNativeState.EncodeProcessor(current);
                if (fingerprint == a.Old) { Noop(a, report, "thread CPU already restored"); return; }
                if (fingerprint != a.New) { Noop(a, report, "thread CPU changed externally"); return; }
                if (!BoostNativeState.TryGetProcessor(a.Old, out old)
                    || !BoostNativeState.SetThreadIdealProcessorEx(thread, ref old, IntPtr.Zero)
                    || !BoostNativeState.TryGetCpu(thread, out current, out creation)
                    || BoostNativeState.EncodeProcessor(current) != a.Old)
                { Fail(a, report, "thread CPU restore not verified"); return; }
                Done(a, report);
            }
            finally
            {
                if (thread != IntPtr.Zero) Native.CloseHandle(thread);
                Native.CloseHandle(p);
            }
        }

        private static void ReconcileEco(JournalAction a, ReconcileReport report)
        {
            IntPtr p = OpenGuard(a.Target, Native.PROCESS_QUERY_LIMITED_INFORMATION | Native.PROCESS_SET_INFORMATION);
            if (p == IntPtr.Zero) { OpenFailed(a, report); return; }
            try
            {
                Native.PROCESS_POWER_THROTTLING_STATE current, old;
                if (!BoostNativeState.TryGetEco(p, out current))
                { Fail(a, report, "EcoQoS state unreadable"); return; }
                string fingerprint = BoostNativeState.EncodeEco(current);
                if (fingerprint == a.Old) { Noop(a, report, "EcoQoS state already restored"); return; }
                if (fingerprint != a.New) { Noop(a, report, "EcoQoS state changed externally"); return; }
                if (!BoostNativeState.TryGetEcoState(a.Old, out old) || !BoostNativeState.SetEco(p, old)
                    || !BoostNativeState.TryGetEco(p, out current) || BoostNativeState.EncodeEco(current) != a.Old)
                { Fail(a, report, "EcoQoS restore not verified"); return; }
                Done(a, report);
            }
            finally { Native.CloseHandle(p); }
        }
    }
}
