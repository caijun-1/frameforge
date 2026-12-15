using System;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;

namespace FrameForge.Sys
{
    /// <summary>A request is retained even if the first window/message loop does not exist yet.</summary>
    internal sealed class InstanceOpenRequests : IDisposable
    {
        private readonly EventWaitHandle signal;
        internal readonly bool NewChannel;

        private InstanceOpenRequests(EventWaitHandle signal, bool created)
        { this.signal = signal; NewChannel = created; }

        internal static InstanceOpenRequests Create()
        {
            try
            {
                using (WindowsIdentity identity = WindowsIdentity.GetCurrent())
                {
                    SecurityIdentifier user = identity.User;
                    var security = new EventWaitHandleSecurity();
                    security.AddAccessRule(new EventWaitHandleAccessRule(user,
                        EventWaitHandleRights.FullControl, AccessControlType.Allow));
                    bool created;
                    var wait = new EventWaitHandle(false, EventResetMode.AutoReset,
                        @"Local\FrameForge.Open." + user.Value, out created, security);
                    return new InstanceOpenRequests(wait, created);
                }
            }
            catch (Exception ex)
            {
                Log.Write("single instance activation: " + ex.Message);
                return new InstanceOpenRequests(null, false);
            }
        }

        internal bool Request(bool startMinimized)
        {
            // A scheduled or explicitly minimized **second** launch does not pop the tray app open.
            if (startMinimized) return true;
            return signal != null && signal.Set();
        }

        internal bool Take()
        { return signal != null && signal.WaitOne(0); }

        public void Dispose()
        { if (signal != null) signal.Dispose(); }

        internal static bool SelfTest()
        {
            using (var bus = new InstanceOpenRequests(new EventWaitHandle(false, EventResetMode.AutoReset), true))
            {
                if (!bus.Request(true) || bus.Take()) return false;
                // Open before constructor completion, coalesce, then accept later requests.
                return bus.Request(false) && bus.Request(false) && bus.Take() && !bus.Take()
                    && bus.Request(false) && bus.Take() && !bus.Take();
            }
        }
    }
}
