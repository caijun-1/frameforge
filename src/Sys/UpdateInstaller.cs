using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Threading;

namespace FrameForge.Sys
{
    // A copy of the currently installed, trusted app hosts the transaction. It never runs
    // the main UI/monitor/boost path, and the launch target is always beside the staging folder.
    internal static class UpdateInstaller
    {
        private const string StagePrefix = ".frameforge-update-";
        private const string ApplyFlag = "--apply-frameforge-update";
        private const string ReadyFlag = "--frameforge-update-ready";
        private const string ResultFlag = "--frameforge-update-reverted";
        private const string HelperName = "apply.exe";
        private const string StageName = "candidate.exe";
        private const string PreviousSuffix = ".previous";

        internal static bool Launch(string downloaded, string tag, string wanted, out string error)
        {
            error = "";
            string stage = null;
            bool acknowledged = false;
            try
            {
                string exe = Executable();
                string dir = Path.GetDirectoryName(exe);
                string token = Guid.NewGuid().ToString("N");
                stage = Path.Combine(dir, StagePrefix + token);
                Directory.CreateDirectory(stage);
                string originalHash = Hash(exe);
                string candidate = Path.Combine(stage, StageName);
                string helper = Path.Combine(stage, HelperName);
                CopyNew(downloaded, candidate);
                CopyNew(exe, helper);
                RequireHash(candidate, wanted);
                RequireHash(helper, originalHash);

                using (Process owner = Process.GetCurrentProcess())
                using (var entered = new EventWaitHandle(false, EventResetMode.ManualReset, EventName("Entered", token)))
                using (Process installer = Start(helper, ApplyFlag + " " + owner.Id.ToString(CultureInfo.InvariantCulture) + " "
                    + owner.StartTime.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture) + " "
                    + Quote(exe) + " " + Quote(tag) + " " + wanted + " " + originalHash + " "
                    + (I18n.IsEn ? "en" : "zh"), dir))
                {
                    var timer = Stopwatch.StartNew();
                    while (timer.ElapsedMilliseconds < 8000 && !installer.HasExited)
                    {
                        if (!entered.WaitOne(100)) continue;
                        acknowledged = true;
                        return true;
                    }
                    // This is exclusively our own staging helper; don't let an unacknowledged
                    // request replace anything at a future, unrelated exit.
                    StopOwnChild(installer);
                    error = I18n.T("upd.err.helper");
                    return false;
                }
            }
            catch (Exception ex)
            {
                Log.Warn("update staging: " + ex.Message);
                error = ex is UnauthorizedAccessException ? I18n.T("upd.err.perm") : ex.Message;
                return false;
            }
            finally { if (!acknowledged && stage != null) CleanStage(stage); }
        }

        internal static bool TryRun(string[] args, out int result)
        {
            result = 0;
            if (args == null || args.Length == 0 || !string.Equals(args[0], ApplyFlag, StringComparison.Ordinal)) return false;
            result = 2;
            int pid;
            long ticks;
            if (args.Length != 8 || !int.TryParse(args[1], NumberStyles.None, CultureInfo.InvariantCulture, out pid)
                || pid <= 0 || !long.TryParse(args[2], NumberStyles.None, CultureInfo.InvariantCulture, out ticks)
                || ticks <= 0 || !UpdateCheck.IsHash(args[5]) || !UpdateCheck.IsHash(args[6])) return true;
            I18n.Lang = args[7] == "en" ? "en" : "zh";

            string target, stage, token, candidate;
            try
            {
                string helper = Executable();
                stage = Path.GetDirectoryName(helper);
                string leaf = Path.GetFileName(stage);
                if (!string.Equals(Path.GetFileName(helper), HelperName, StringComparison.OrdinalIgnoreCase)
                    || !leaf.StartsWith(StagePrefix, StringComparison.OrdinalIgnoreCase)
                    || !IsToken(leaf.Substring(StagePrefix.Length))) return true;
                token = leaf.Substring(StagePrefix.Length);
                target = Path.GetFullPath(args[3]);
                if (!string.Equals(Path.GetExtension(target), ".exe", StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(Path.GetDirectoryName(target), Path.GetDirectoryName(stage), StringComparison.OrdinalIgnoreCase))
                    return true;
                candidate = Path.Combine(stage, StageName);
                RequireHash(helper, args[6]);
                RequireHash(candidate, args[5]);
                string found;
                if (!UpdateCheck.PackageMatches(candidate, args[4], out found))
                    throw new IOException("staged package version does not match " + args[4]);

                using (Process owner = Process.GetProcessById(pid))
                using (var entered = EventWaitHandle.OpenExisting(EventName("Entered", token)))
                {
                    // Materialize the OS handle before acknowledging; PID reuse cannot then
                    // make us wait on another process. Timeout never allows replacement.
                    IntPtr handle = owner.Handle;
                    if (owner.HasExited || owner.StartTime.ToUniversalTime().Ticks != ticks) return true;
                    GC.KeepAlive(handle);
                    entered.Set();
                    if (!owner.WaitForExit(120000))
                    {
                        Log.Warn("update cancelled: owner did not close in time");
                        return true;
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Warn("update staging rejected: " + ex.Message);
                return true;
            }

            string failure;
            bool ok = Commit(target, candidate, target + PreviousSuffix, args[5], args[6],
                delegate { return LaunchReady(target, token); }, out failure);
            if (ok) { result = 0; return true; }

            Log.Warn("update failed: " + failure);
            try
            {
                // Never relaunch an unverified or partially replaced executable.
                RequireHash(target, args[6]);
                using (Process restored = Start(target, ResultFlag + " " + token, Path.GetDirectoryName(target))) { }
            }
            catch (Exception ex)
            {
                Log.Warn("update rollback restart failed: " + ex.Message);
                System.Windows.Forms.MessageBox.Show(I18n.T("upd.err.rollback", target + PreviousSuffix),
                    "FrameForge", System.Windows.Forms.MessageBoxButtons.OK, System.Windows.Forms.MessageBoxIcon.Warning);
            }
            result = 1;
            return true;
        }

        private static bool LaunchReady(string target, string token)
        {
            using (var ready = new EventWaitHandle(false, EventResetMode.ManualReset, EventName("Ready", token)))
            using (Process next = Start(target, ReadyFlag + " " + token, Path.GetDirectoryName(target)))
            {
                var timer = Stopwatch.StartNew();
                while (timer.ElapsedMilliseconds < 90000)
                {
                    if (next.HasExited) return false;
                    if (ready.WaitOne(100))
                    {
                        // Give a just-started process a brief chance to surface a startup crash.
                        if (next.WaitForExit(750)) return false;
                        return true;
                    }
                }
                StopOwnChild(next);
                return false;
            }
        }

        // Both replacements are same-volume, atomic and verified. No in-place writes,
        // no fallback copy over the live EXE. Keep a known-good backup if rollback cannot finish.
        private static bool Commit(string target, string candidate, string backup, string wanted, string original,
            Func<bool> launchAndWait, out string failure)
        {
            failure = "";
            bool replaced = false;
            try
            {
                RequireHash(target, original);
                RequireHash(candidate, wanted);
                File.Replace(candidate, target, backup);
                replaced = true;
                RequireHash(backup, original);
                RequireHash(target, wanted);
                if (!launchAndWait()) throw new IOException("new FrameForge did not complete startup");
                RequireHash(target, wanted);
                return true;
            }
            catch (Exception ex)
            {
                failure = ex.Message;
                try
                {
                    if (HasHash(target, original)) return false;
                    RequireHash(backup, original);
                    if (replaced || HasHash(target, wanted)) File.Replace(backup, target, null);
                    else if (!File.Exists(target)) File.Move(backup, target);
                    else throw new IOException("unexpected executable left untouched");
                    RequireHash(target, original);
                }
                catch (Exception rollback) { failure += "; rollback: " + rollback.Message; }
                return false;
            }
        }

        internal static string AppReady(string[] args)
        {
            if (args == null || args.Length != 2 || !IsToken(args[1])) return "";
            string token = args[1];
            if (args[0] == ReadyFlag)
            {
                try { using (var ready = EventWaitHandle.OpenExisting(EventName("Ready", token))) ready.Set(); }
                catch (WaitHandleCannotBeOpenedException) { return ""; }
            }
            else if (args[0] != ResultFlag) return "";
            string stage = Path.Combine(Path.GetDirectoryName(Executable()), StagePrefix + token);
            ThreadPool.QueueUserWorkItem(delegate
            {
                // Windows retains the helper image until it returns. Delete only the two
                // files we created, never recurse into a user's installation directory.
                for (int i = 0; i < 24 && Directory.Exists(stage); i++)
                {
                    CleanStage(stage);
                    if (Directory.Exists(stage)) Thread.Sleep(500);
                }
            });
            return args[0] == ResultFlag ? I18n.T("upd.reverted") : "";
        }

        private static bool IsToken(string key)
        {
            Guid id;
            return key != null && key.Length == 32 && Guid.TryParseExact(key, "N", out id);
        }

        private static string EventName(string phase, string token)
        {
            return "Local\\FrameForge.Update." + phase + "." + token;
        }

        private static string Executable()
        {
            using (var proc = Process.GetCurrentProcess()) return Path.GetFullPath(proc.MainModule.FileName);
        }

        private static Process Start(string exe, string args, string directory)
        {
            var info = new ProcessStartInfo(exe, args) { UseShellExecute = false, WorkingDirectory = directory };
            Process child = Process.Start(info);
            if (child == null) throw new IOException("process could not start");
            return child;
        }

        private static void StopOwnChild(Process child)
        {
            if (child.HasExited) return;
            child.Kill();
            if (!child.WaitForExit(5000)) throw new IOException("update process did not stop");
        }

        private static string Quote(string arg)
        {
            // Windows paths cannot contain quotes; the validated tag is numeric.
            if (arg.IndexOf('"') >= 0 || arg.EndsWith("\\", StringComparison.Ordinal)) throw new ArgumentException("invalid path or tag");
            return "\"" + arg + "\"";
        }

        private static void CopyNew(string from, string to)
        {
            using (var input = File.OpenRead(from))
            using (var file = new FileStream(to, FileMode.CreateNew, FileAccess.Write, FileShare.None, 8192, FileOptions.WriteThrough))
            {
                input.CopyTo(file);
                file.Flush(true);
            }
        }

        internal static string Hash(string name)
        {
            using (var sha = SHA256.Create())
            using (var input = File.OpenRead(name))
                return BitConverter.ToString(sha.ComputeHash(input)).Replace("-", "").ToLowerInvariant();
        }

        private static bool HasHash(string file, string wanted)
        {
            if (!File.Exists(file)) return false;
            return string.Equals(Hash(file), wanted, StringComparison.OrdinalIgnoreCase);
        }

        private static void RequireHash(string file, string wanted)
        {
            if (!HasHash(file, wanted)) throw new IOException("update checksum mismatch");
        }

        private static void CleanStage(string stage)
        {
            try
            {
                if ((File.GetAttributes(stage) & FileAttributes.ReparsePoint) != 0) return;
                File.Delete(Path.Combine(stage, StageName));
                File.Delete(Path.Combine(stage, HelperName));
                Directory.Delete(stage);
            }
            catch { }
        }

        internal static bool SelfTest(out string note)
        {
            var dir = Path.Combine(Path.GetTempPath(), "frameforge-update-test-" + Guid.NewGuid().ToString("N"));
            var exe = Path.Combine(dir, "installed.exe");
            var stage = Path.Combine(dir, "candidate.exe");
            var backup = Path.Combine(dir, "previous.exe");
            try
            {
                Directory.CreateDirectory(dir);
                File.WriteAllText(exe, "old");
                File.WriteAllText(stage, "new");
                string oldHash = Hash(exe), newHash = Hash(stage);
                string why;
                int launches = 0;
                if (Commit(exe, stage, backup, oldHash, oldHash, delegate { launches++; return true; }, out why)
                    || launches != 0 || !HasHash(exe, oldHash)) throw new Exception("wrong hash did not leave old EXE intact");
                using (File.Open(exe, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    if (Commit(exe, stage, backup, newHash, oldHash, delegate { launches++; return true; }, out why)
                        || launches != 0 || !HasHash(exe, oldHash)) throw new Exception("locked target did not leave old EXE intact");
                }
                if (Commit(exe, stage, backup, newHash, oldHash, delegate { launches++; return false; }, out why)
                    || launches != 1 || !HasHash(exe, oldHash)) throw new Exception("startup failure did not roll back");
                File.WriteAllText(stage, "new");
                if (!Commit(exe, stage, backup, newHash, oldHash, delegate { launches++; return true; }, out why)
                    || launches != 2 || !HasHash(exe, newHash) || !HasHash(backup, oldHash)) throw new Exception("final/backup hash mismatch");
                note = "same-volume replacement, locked file, launch failure rollback, exact final/backup SHA-256";
                return true;
            }
            catch (Exception ex) { note = ex.Message; return false; }
            finally
            {
                foreach (string f in new[] { exe, stage, backup }) try { File.Delete(f); } catch { }
                try { Directory.Delete(dir); } catch { }
            }
        }
    }
}
