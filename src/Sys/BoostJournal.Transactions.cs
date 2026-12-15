using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using Microsoft.Win32;

namespace FrameForge.Sys
{
    public static partial class BoostJournal
    {
        private enum JournalReadState { Missing, Ready, Unreadable }
        internal enum RestoreDecision { Already, Restore, Preserve }
        private static readonly object FixtureJournalGate = new object();

        private static JournalReadState ArchivedOrMissing(OwnerKind owner)
        {
            try
            {
                foreach (string file in Directory.EnumerateFiles(Settings.Dir, Path.GetFileName(FilePathFor(owner)) + ".*"))
                {
                    string suffix = Path.GetFileName(file).Substring(Path.GetFileName(FilePathFor(owner)).Length);
                    if (suffix.StartsWith(".bad.", StringComparison.OrdinalIgnoreCase)
                        || suffix.StartsWith(".unknown.", StringComparison.OrdinalIgnoreCase)
                        || suffix.StartsWith(".unverified.", StringComparison.OrdinalIgnoreCase))
                        return JournalReadState.Unreadable;
                }
            }
            catch (DirectoryNotFoundException) { }
            catch { return JournalReadState.Unreadable; }
            return JournalReadState.Missing;
        }

        internal static bool HasPending(OwnerKind owner) { return JournalPresent(owner); }

        private static bool JournalPresent(OwnerKind owner)
        {
            try { File.GetAttributes(FilePathFor(owner)); return true; }
            catch (DirectoryNotFoundException) { return false; }
            catch (FileNotFoundException) { return ArchivedOrMissing(owner) == JournalReadState.Unreadable; }
            catch { return true; }
        }

        private static bool WithJournalLock(Func<bool> use)
        {
            try
            {
                if (Settings.SelfTestDir != null)
                {
                    lock (FixtureJournalGate) return use();
                }
                using (var mutex = new Mutex(false, RecoveryMutexName))
                {
                    bool held = false;
                    try
                    {
                        try { held = mutex.WaitOne(15000); }
                        catch (AbandonedMutexException) { held = true; }
                        if (!held) { Log.Warn("boost journal lock unavailable"); return false; }
                        return use();
                    }
                    finally { if (held) mutex.ReleaseMutex(); }
                }
            }
            catch (Exception ex) { Log.Warn("boost journal transaction: " + ex.Message); return false; }
        }

        internal static bool SameTransaction(Transaction expected, Transaction actual)
        {
            return expected != null && actual != null && expected.Owner == actual.Owner
                && expected.TxId.Length > 0 && string.Equals(expected.TxId, actual.TxId, StringComparison.Ordinal);
        }

        private static bool IsHostLive(JournalHost host)
        {
            if (host == null || host.AppPid <= 0) return false;
            try
            {
                using (Process p = Process.GetProcessById(host.AppPid))
                {
                    if (p.HasExited) return false;
                    if (p.SessionId != host.SessionId) return false;
                    if (host.AppStartUtc > 0)
                        return p.StartTime.ToUniversalTime().Ticks == host.AppStartUtc;
                    // v1.7.3 has no process birth certificate. Defer a compatible live process;
                    // a PID recycled to an unrelated image can safely be ruled out.
                    if (host.ExePath.Length == 0) return true;
                    string current = Native.ProcessPath(host.AppPid);
                    return current.Length == 0 || string.Equals(current, host.ExePath, StringComparison.OrdinalIgnoreCase);
                }
            }
            catch (ArgumentException) { return false; }
            catch { return true; }  // Uncertain owner identity: preserve the record, do not restore over it.
        }

        private static bool CanReconcile(Transaction tx, ReconcileContext ctx)
        {
            if (ctx.ExpectedPid > 0)
            {
                // A watchdog is authorized only for the exact parent it was launched for.
                if (tx.Host.AppPid != ctx.ExpectedPid) return false;
                if (ctx.ExpectedStartUtc > 0 && tx.Host.AppStartUtc != ctx.ExpectedStartUtc) return false;
            }
            if (ctx.IsSameProcess)
            {
                using (Process p = Process.GetCurrentProcess())
                    return tx.Host.AppPid == p.Id
                        && (tx.Host.AppStartUtc == 0 || tx.Host.AppStartUtc == p.StartTime.ToUniversalTime().Ticks);
            }
            return !IsHostLive(tx.Host);
        }

        // Files are staged on the same volume and flushed before they become visible. No
        // streaming overwrite fallback: losing the old transaction is worse than refusing a boost.
        private static bool WriteCore(Transaction tx, bool update)
        {
            if (tx == null || tx.Actions.Count == 0 || tx.TxId.Length == 0 || MacKey() == null) return false;
            Directory.CreateDirectory(Settings.Dir);
            string path = FilePathFor(tx.Owner);
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
                using (var writer = new StreamWriter(stream, new UTF8Encoding(false)))
                {
                    writer.Write(Serialize(tx));
                    writer.Flush();
                    stream.Flush(true);
                }
                if (update) File.Replace(temp, path, null);
                else File.Move(temp, path);
                JournalReadState state;
                Transaction reread = ReadCurrent(tx.Owner, out state);
                return state == JournalReadState.Ready && SameTransaction(tx, reread)
                    && string.Equals(tx.Checksum, reread.Checksum, StringComparison.Ordinal);
            }
            finally { try { File.Delete(temp); } catch { } }
        }

        internal static bool PrepareGuarded(Transaction tx, Func<bool> ready, out string error)
        {
            if (!Begin(tx)) { error = "journal-write"; return false; }
            bool watcherReady = false;
            try { watcherReady = ready != null && ready(); }
            catch (Exception ex) { Log.Warn("boost watchdog readiness: " + ex.Message); }
            if (!watcherReady)
            {
                CancelPrepared(tx);
                error = "watchdog-unavailable";
                return false;
            }
            tx.State = TxState.APPLYING;
            if (!BoostEngine.SaveRequired(tx))
            {
                CancelPrepared(tx);
                error = "journal-write";
                return false;
            }
            error = "";
            return true;
        }

        public static bool Begin(Transaction tx)
        {
            if (tx == null || (tx.Owner != OwnerKind.ONE_SHOT && tx.Owner != OwnerKind.REALTIME)) return false;
            return WithJournalLock(delegate
            {
                JournalReadState state, other;
                ReadCurrent(tx.Owner, out state);
                ReadCurrent(tx.Owner == OwnerKind.REALTIME ? OwnerKind.ONE_SHOT : OwnerKind.REALTIME, out other);
                return state == JournalReadState.Missing && other != JournalReadState.Unreadable && WriteCore(tx, false);
            });
        }

        public static bool Save(Transaction tx)
        {
            if (tx == null) return false;
            return WithJournalLock(delegate { return SaveCurrent(tx); });
        }

        internal static bool StageTimer(Transaction tx)
        {
            if (tx == null) return false;
            foreach (JournalAction action in tx.Actions)
                if (action.Kind == ActionKind.TIMER_RESOLUTION)
                {
                    action.Attempted = true;
                    return BoostEngine.SaveRequired(tx);
                }
            return false;
        }

        internal static bool CancelPrepared(Transaction tx)
        {
            return WithJournalLock(delegate
            {
                JournalReadState state;
                Transaction current = ReadCurrent(tx.Owner, out state);
                return SameTransaction(tx, current) && current.State == TxState.PREPARED && ClearCurrent(tx);
            });
        }

        internal static bool ReconcileLivePriority(Transaction tx, int pid, long birth)
        {
            if (tx == null || pid <= 0 || birth <= 0) return false;
            return WithJournalLock(delegate
            {
                JournalReadState state;
                Transaction current = ReadCurrent(tx.Owner, out state);
                if (!SameTransaction(tx, current)
                    || !CanReconcile(current, new ReconcileContext { IsSameProcess = true })) return false;
                for (int i = current.Actions.Count - 1; i >= 0; i--)
                {
                    JournalAction a = current.Actions[i];
                    if (!a.Attempted || a.Kind != ActionKind.PRIORITY_CLASS || a.Status == ActionStatus.REVERTED
                        || a.Target == null || a.Target.Pid != pid || a.Target.StartTime != birth) continue;
                    var report = new ReconcileReport();
                    ReconcilePriority(a, new ReconcileContext { IsSameProcess = true }, report);
                    return report.Clean && SaveCurrent(current);
                }
                return false;
            });
        }

        private static bool SaveCurrent(Transaction tx)
        {
            JournalReadState state;
            return SameTransaction(tx, ReadCurrent(tx.Owner, out state)) && WriteCore(tx, true);
        }

        private static bool ClearCurrent(Transaction tx)
        {
            JournalReadState state;
            if (!SameTransaction(tx, ReadCurrent(tx.Owner, out state))) return false;
            File.Delete(FilePathFor(tx.Owner));
            return true;
        }

        internal static RestoreDecision CompareDvr(object current, RegistryValueKind? kind, bool existed, int old, int written)
        {
            if (current == null) return existed ? RestoreDecision.Preserve : RestoreDecision.Already;
            if (!(current is int) || kind != RegistryValueKind.DWord) return RestoreDecision.Preserve;
            int value = (int)current;
            if (existed && value == old) return RestoreDecision.Already;
            return value == written ? RestoreDecision.Restore : RestoreDecision.Preserve;
        }

        internal static RestoreDecision CompareOverlay(Guid current, Guid old, Guid written)
        {
            if (current == old) return RestoreDecision.Already;
            return current == written ? RestoreDecision.Restore : RestoreDecision.Preserve;
        }

        private static void ReconcilePowerOverlay(JournalAction action, ReconcileReport report)
        {
            Guid old, written, current;
            if (!Guid.TryParse(action.Old, out old) || !Guid.TryParse(action.New, out written)
                || Native.PowerGetEffectiveOverlayScheme(out current) != 0)
            { Fail(action, report, "power mode unreadable"); return; }
            RestoreDecision decision = CompareOverlay(current, old, written);
            if (decision == RestoreDecision.Already) { Noop(action, report, "current power mode matches original"); return; }
            if (decision == RestoreDecision.Preserve)
            { Noop(action, report, "power mode changed externally; kept current choice"); return; }
            if (Native.PowerSetActiveOverlayScheme(old) != 0
                || Native.PowerGetEffectiveOverlayScheme(out current) != 0 || current != old)
            { Fail(action, report, "power mode restore not verified"); return; }
            Done(action, report);
        }
    }
}
