namespace FrameForge.Sys
{
    internal static class UiRegressions
    {
        internal static bool SelfTest(out string note)
        {
            note = "screenshot/OSD output intent";
            if (!Overlay.SelfTestOutputGate()) return false;
            note = "RTSS legacy/extended bounds, failed publish, occupied slots and reclaim";
            if (!RtssOsdBuffer.SelfTest()) return false;
            note = "autostart serialization, readback, refusal, task path and ownership";
            if (!AutostartWorker.SelfTest()) return false;
            note = "single-instance open request retained through startup; minimized second launch ignored";
            if (!InstanceOpenRequests.SelfTest()) return false;
            note = "hotkey conflict, rollback, persisted replacements and release";
            if (!HotkeyBindings.SelfTest()) return false;
            note = "capture gate, RTSS layouts, serial autostart readback, startup signal, hotkey rebind";
            return true;
        }
    }
}
