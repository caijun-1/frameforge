using System;
using System.IO;
using Microsoft.Win32;

namespace FrameForge.Sys
{
    public static partial class BoostJournal
    {
        internal static bool SelfTestTransactions(out string detail)
        {
            detail = "fixture scope not available";
            if (Settings.SelfTestDir == null || Pending) return false;
            int checks = 0;
            string path = FilePathFor(OwnerKind.ONE_SHOT);
            string archive = path + ".bad.fixture";
            bool madeDirectory = false;
            try
            {
                Transaction blocked = FixtureTransaction();
                Directory.CreateDirectory(path);
                madeDirectory = true;
                bool watcherCalled = false;
                string error;
                if (PrepareGuarded(blocked, delegate { watcherCalled = true; return true; }, out error)
                    || watcherCalled || error != "journal-write")
                { detail = "read/write failure bypassed startup guard"; return false; }
                checks++;
                Directory.Delete(path, false);
                madeDirectory = false;

                Transaction a = FixtureTransaction();
                bool watcherSawPrepared = false;
                if (PrepareGuarded(a, delegate
                    {
                        Transaction committed = Load();
                        watcherSawPrepared = committed != null && SameTransaction(a, committed)
                            && committed.State == TxState.PREPARED;
                        return false;
                    }, out error)
                    || !watcherSawPrepared || error != "watchdog-unavailable" || Pending)
                { detail = "watchdog could bypass or leave a prepared record"; return false; }
                checks++;

                Transaction first = FixtureTransaction();
                if (!Begin(first) || !CancelPrepared(first))
                { detail = "expected prepared transaction did not clear"; return false; }
                Transaction newer = FixtureTransaction();
                if (!PrepareGuarded(newer, delegate { return SameTransaction(newer, Load()); }, out error)
                    || Load().State != TxState.APPLYING)
                { detail = "successful ready did not lead to a durable apply state"; return false; }
                checks++;

                var own = new ReconcileContext { IsSameProcess = true };
                ReconcileReport stale = Reconcile(first, own);
                if (Save(first) || CancelPrepared(first) || stale.Deferred != 1 || !SameTransaction(newer, Load()))
                { detail = "stale transaction affected replacement context"; return false; }
                checks++;

                var oldWatchdog = new ReconcileReport();
                RecoverStale(oldWatchdog, newer.Host.AppPid, newer.Host.AppStartUtc - 1);
                var liveWatchdog = new ReconcileReport();
                RecoverStale(liveWatchdog, newer.Host.AppPid, newer.Host.AppStartUtc);
                var foreignWatchdog = new ReconcileReport();
                RecoverStale(foreignWatchdog, newer.Host.AppPid + 1, newer.Host.AppStartUtc);
                if (oldWatchdog.Deferred != 1 || liveWatchdog.Deferred != 1 || foreignWatchdog.Deferred != 1
                    || !SameTransaction(newer, Load()))
                { detail = "stale watchdog or PID reuse crossed owner boundary"; return false; }
                checks++;

                if (!Reconcile(newer, own).Clean || Pending)
                { detail = "verified owner cannot finish its own transaction"; return false; }
                checks++;

                const string malformed = "unexpected file format\n";
                File.WriteAllText(path, malformed);
                var corrupt = new ReconcileReport();
                RestoreAll(corrupt);
                Transaction secondOwner = FixtureTransaction(OwnerKind.REALTIME);
                if (corrupt.Clean || corrupt.Unreadable != 1 || Load() != null || Begin(secondOwner)
                    || File.ReadAllText(path) != malformed)
                { detail = "corrupt recovery could look clean or be overwritten"; return false; }
                checks++;

                File.Move(path, archive);
                var archived = new ReconcileReport();
                RestoreAll(archived);
                if (archived.Clean || archived.Unreadable != 1 || Begin(FixtureTransaction()) || !File.Exists(archive))
                { detail = "old quarantine was treated as no recovery work"; return false; }
                checks++;

                if (CompareDvr(0, RegistryValueKind.DWord, false, 0, 0) != RestoreDecision.Restore
                    || CompareDvr(null, null, false, 0, 0) != RestoreDecision.Already
                    || CompareDvr(99, RegistryValueKind.DWord, true, 1, 2) != RestoreDecision.Preserve
                    || CompareDvr("2", RegistryValueKind.String, true, 1, 2) != RestoreDecision.Preserve
                    || CompareDvr(2, RegistryValueKind.DWord, true, 1, 2) != RestoreDecision.Restore
                    || CompareDvr(1, RegistryValueKind.DWord, true, 1, 2) != RestoreDecision.Already)
                { detail = "DVR baseline or user preference not preserved"; return false; }
                checks++;

                Guid high = new Guid(BoostEngine.OverlayHigh), original = Guid.Empty, other = Guid.NewGuid();
                if (CompareOverlay(high, original, high) != RestoreDecision.Restore
                    || CompareOverlay(original, original, high) != RestoreDecision.Already
                    || CompareOverlay(other, original, high) != RestoreDecision.Preserve)
                { detail = "power overlay baseline or third-party choice not preserved"; return false; }
                checks++;

                detail = checks + " journal/watchdog, host-ID, DVR and power-mode checks; isolated files and fake readiness only";
                return true;
            }
            finally
            {
                if (madeDirectory) Directory.Delete(path, false);
                if (File.Exists(path)) File.Delete(path);
                if (File.Exists(archive)) File.Delete(archive);
            }
        }

        private static Transaction FixtureTransaction(OwnerKind owner = OwnerKind.ONE_SHOT)
        {
            var tx = NewTransaction(owner, 0, "selftest", -1);
            JournalAction a = NewAction(tx, ActionKind.MEMORY_TRIM, null, "", "");
            a.Revertible = false;
            return tx;
        }
    }
}
