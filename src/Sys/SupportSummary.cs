using System;
using System.Globalization;

namespace FrameForge.Sys
{
    /// <summary>Local, opt-in summary. Only numeric values, flags and enums are allowed in the clipboard text.</summary>
    internal static class SupportSummary
    {
        private static string Flag(bool value) { return value ? "1" : "0"; }

        internal static string Build(AutostartResult startup, bool admin, bool settingsError, SysSample sample,
            bool? presentMon, FpsStatus capture, int lost, bool overlay, bool captureGuard)
        {
            string state = startup.State.ToString();
            if (startup.Issue != StartupIssue.None) state += "/" + startup.Issue;
            if (startup.ErrorCode != 0) state += "/0x" + startup.ErrorCode.ToString("X8");
            else if (startup.Failed) state += "/Unverified";
            string gpu = sample == null ? "unknown" : sample.GpuFromNvml ? "NVML" :
                sample.GpuFromAmd ? "ADL" : sample.GpuFromWindows ? "Windows" : "unknown";
            return string.Format(CultureInfo.InvariantCulture,
                "FrameForge {0} | Win {1} {2} | admin={3}\r\n" +
                "startup={4} settings={5} game={6} GPU={7}\r\n" +
                "PresentMon={8} capture={9} ETWlost={10} HUD={11} captureGuard={12}",
                UpdateCheck.CurrentVersion, Environment.OSVersion.Version, Environment.Is64BitProcess ? "x64" : "x86",
                Flag(admin), state, settingsError ? "error" : "ok", Flag(sample != null && sample.GamePid > 0), gpu,
                presentMon.HasValue ? (presentMon.Value ? "verified" : "unavailable") : "checking",
                capture, lost, Flag(overlay), Flag(captureGuard));
        }

        internal static bool SelfTest(out string note)
        {
            note = "compact report excludes task paths, names, raw errors and process IDs";
            var startup = new AutostartResult(AutostartState.Repair, @"C:\Users\PrivateName\FrameForge.exe",
                true, true, StartupIssue.Moved, unchecked((int)0x80070005));
            var sample = new SysSample { GamePid = 654321, GameName = "PrivateGame",
                ForegroundName = "PrivateProcess", GpuName = "PrivateAdapter", GpuFromWindows = true };
            string report = Build(startup, true, false, sample, null, FpsStatus.Waiting, 43, true, false);
            return !report.Contains("Private") && !report.Contains("654321") && !report.Contains(@"\")
                && report.Split('\n').Length == 3 && report.Length < 300 && report.Contains("Repair/Moved/0x80070005")
                && report.Contains("PresentMon=checking") && report.Contains("ETWlost=43") && report.Contains("GPU=Windows");
        }
    }
}
