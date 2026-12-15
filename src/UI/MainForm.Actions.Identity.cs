using System;
using FrameForge.Sys;

namespace FrameForge.UI
{
    public sealed partial class MainForm
    {
        private int lastOtherFgPid = -1;

        private int FindPinnedProcess(out string name)
        {
            return FrameForge.Sys.Monitor.FindPinnedProcess(out name);
        }

        internal string PinnedGamePath()
        {
            if (St == null) return "";
            if (GameIdentity.FullPath(St.BoostPin).Length > 0) return GameIdentity.FullPath(St.BoostPin);
            InstalledGame legacy = GameIdentity.UniqueNamed(St.BoostPin, St.MyGameList());
            return legacy != null ? GameIdentity.FullPath(legacy.ExePath) : "";
        }

        private string ManualPinPath()
        {
            string proc = ManualTarget();
            if (proc.Length == 0) return "";
            SysSample s = Mon != null ? Mon.Current : null;
            int pid = Boost != null && Boost.Active ? Boost.GamePid
                : s != null && s.GamePid > 0 ? s.GamePid : lastOtherFgPid;
            string path = GameIdentity.FullPath(Native.ProcessPath(pid));
            if (GameIdentity.FileStem(path) != GameIdentity.FileStem(proc)) return "";
            InstalledGame match = GameIdentity.Registered(path, St.MyGameList());
            return match != null ? GameIdentity.FullPath(match.ExePath) : path;
        }

        private GameProfile FindGameProfile(int pid, string name, string exePath, SysSample s)
        {
            if (Profiles == null) return null;
            InstalledGame[] library = St.MyGameList();
            return Profiles.FindForGame(name, exePath, ProfileDisplayName(pid, name, exePath, s, library), library);
        }

        private static string ProfileDisplayName(int pid, string name, string path, SysSample s, InstalledGame[] library)
        {
            InstalledGame g = GameIdentity.Registered(path, library);
            if (g != null && !string.IsNullOrEmpty(g.Name)) return g.Name;
            if (s != null && s.GamePid == pid && s.GameTitle.Length > 0) return s.GameTitle;
            return GameDb.Title(pid, name);
        }

        private void SaveProfile(int pid, string game, string path, BoostPlan plan, SysSample s)
        {
            if (Profiles == null || plan == null || GameIdentity.FullPath(path).Length == 0) return;
            InstalledGame[] library = St.MyGameList();
            string display = ProfileDisplayName(pid, game, path, s, library);
            GameProfile existing = Profiles.FindForGame(game, path, display, library);
            GameProfile p = existing != null ? existing.Copy() : new GameProfile();
            p.DisplayName = display;
            p.Priority = plan.Priority;
            p.PowerPlan = plan.PowerPlan;
            p.Timer = plan.Timer;
            p.Dvr = plan.Dvr;
            p.Memory = plan.Memory;
            p.Background = plan.Background;
            p.Affinity = plan.Affinity;
            p.Irq = plan.Irq;
            p.Cores = plan.Cores;
            p.PriorityLevel = Math.Max(0, Math.Min(4, plan.PriorityLevel));
            Profiles.SaveForGame(p, game, path, display, library);
        }
    }
}
