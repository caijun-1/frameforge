using System;
using FrameForge.Sys;

namespace FrameForge.UI
{
    internal sealed class GameRuntimeOverrides
    {
        internal static readonly GameRuntimeOverrides Empty = new GameRuntimeOverrides(-1, -1, -1);
        internal readonly int Preset;
        internal readonly int Intensity;
        internal readonly int Overlay;

        internal GameRuntimeOverrides(int preset, int intensity, int overlay)
        {
            Preset = preset;
            Intensity = intensity;
            Overlay = overlay;
        }

        internal static GameRuntimeOverrides For(GameProfile profile)
        {
            return profile == null ? Empty
                : new GameRuntimeOverrides(profile.FilterPreset, profile.FilterIntensity, profile.OverlayMode);
        }

        internal static CorePolicy? CorePolicyFor(GameProfile profile)
        {
            if (profile == null || string.IsNullOrEmpty(profile.CorePolicy)) return null;
            if (string.Equals(profile.CorePolicy, "pcore", StringComparison.OrdinalIgnoreCase)
                || string.Equals(profile.CorePolicy, "pcorefirst", StringComparison.OrdinalIgnoreCase))
                return CorePolicy.PCoreFirst;
            if (string.Equals(profile.CorePolicy, "singleccd", StringComparison.OrdinalIgnoreCase)) return CorePolicy.SingleCcd;
            return CorePolicy.Auto;
        }

        internal Settings Filter(Settings persistent) { return persistent.RuntimeFilter(Preset, Intensity); }
        internal bool OverlayOn(Settings persistent) { return Overlay < 0 ? persistent.OverlayOn : Overlay == 1; }
        internal GameRuntimeOverrides WithoutFilter() { return Preset < 0 ? this : new GameRuntimeOverrides(-1, -1, Overlay); }
        internal GameRuntimeOverrides WithoutOverlay() { return Overlay < 0 ? this : new GameRuntimeOverrides(Preset, Intensity, -1); }

        internal static bool SelfTest(out string detail)
        {
            var live = new Settings { CorePolicy = "auto", FilterMode = 0, FilterPreset = 2, FilterIntensity = 75, OverlayOn = false };
            var profile = new GameProfile { CorePolicy = "singleccd", FilterPreset = 3, FilterIntensity = 50, OverlayMode = 1 };
            GameRuntimeOverrides pending = For(profile);
            Settings effective = pending.Filter(live);
            bool projected = effective.FilterMode == 1 && effective.FilterPreset == 3 && effective.FilterIntensity == 50
                && pending.OverlayOn(live) && CorePolicyFor(profile) == CorePolicy.SingleCcd;
            bool untouched = live.CorePolicy == "auto" && live.FilterMode == 0 && live.FilterPreset == 2
                && live.FilterIntensity == 75 && !live.OverlayOn;
            live.FilterPreset = 4; // Another UI save while the override is active.
            bool resumesGlobal = pending.WithoutFilter().Filter(live).FilterPreset == 4
                && !pending.WithoutOverlay().OverlayOn(live) && Empty.Filter(live) == live;
            detail = "game visuals only projected, scheduler policy session-local, global edits survive override removal";
            return projected && untouched && resumesGlobal;
        }
    }

    public sealed partial class MainForm
    {
        private GameRuntimeOverrides runtimeOverrides = GameRuntimeOverrides.Empty;
        public bool EffectiveOverlayOn { get { return St != null && runtimeOverrides.OverlayOn(St); } }
        public Settings EffectiveFilterSettings() { return runtimeOverrides.Filter(St); }
        public void EndGameFilterOverride() { runtimeOverrides = runtimeOverrides.WithoutFilter(); }

        private void ApplyGameOverrides(GameProfile profile)
        {
            runtimeOverrides = GameRuntimeOverrides.For(profile);
            if (runtimeOverrides.Preset >= 0) ApplyFilter(true);
            if (runtimeOverrides.Overlay >= 0) SyncOverlay();
        }

        private void RestoreGameOverrides()
        {
            GameRuntimeOverrides previous = runtimeOverrides;
            runtimeOverrides = GameRuntimeOverrides.Empty;
            if (previous.Preset >= 0) ApplyFilter(true);
            if (previous.Overlay >= 0) SyncOverlay();
        }

        internal static string BoostFailureKey(string error)
        {
            if (error == "journal-write") return "boost.journal.write";
            if (error == "pending-recovery") return "boost.journal.unreadable";
            if (error == "watchdog-unavailable") return "boost.watchdog";
            if (error == "nogame") return "toast.nogame";
            return "boost.result.empty";
        }
    }
}
