using System;
using System.Management;
using System.Runtime.InteropServices;

namespace FrameForge.Sys
{
    /// <summary>
    /// 显示器硬件亮度。外接显示器走 DDC/CI 的 VCP 0x10;
    /// 笔记本内置屏普遍不实现 DDC/CI,改走 WMI(WmiMonitorBrightness)调背光。
    /// 直接调硬件亮度,不改画面颜色,也不进录屏/截图;不支持时明确返回失败。
    /// </summary>
    public static class Display
    {
        private const uint MonitorDefaultToNearest = 2;

        // ---------------- HDR / 自动颜色管理（FF-038） ----------------
        // HDR 或 ACM 开启时，DWM 用线性 scRGB 合成，SetDeviceGammaRamp 与
        // MAGCOLOREFFECT 的 SDR 色调都会被绕过；不检测的话用户只看到「开了没用」。

        private const uint QdcOnlyActivePaths = 0x00000002;
        private const uint DcInfoGetAdvancedColorInfo = 9;

        [StructLayout(LayoutKind.Sequential)]
        private struct Luid
        {
            public uint Low;
            public int High;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PathSourceInfo
        {
            public Luid AdapterId;
            public uint Id;
            public uint ModeInfoIdx;
            public uint StatusFlags;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PathTargetInfo
        {
            public Luid AdapterId;
            public uint Id;
            public uint ModeInfoIdx;
            public uint OutputTechnology;
            public uint Rotation;
            public uint Scaling;
            public uint RefreshNum;
            public uint RefreshDen;
            public uint ScanLineOrdering;
            public int TargetAvailable;
            public uint StatusFlags;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PathInfo
        {
            public PathSourceInfo Source;
            public PathTargetInfo Target;
            public uint Flags;
        }

        /// <summary>DISPLAYCONFIG_MODE_INFO 固定 64 字节，内容用不到，只占位。</summary>
        [StructLayout(LayoutKind.Sequential, Size = 64)]
        private struct ModeInfo
        {
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct DeviceInfoHeader
        {
            public uint Type;
            public uint Size;
            public Luid AdapterId;
            public uint Id;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct AdvancedColorInfo
        {
            public DeviceInfoHeader Header;
            public uint Value;          // bit0 支持 / bit1 已启用 / bit3 被策略禁用
            public int ColorEncoding;   // 0 SDR / 1 WCG / 2 HDR
            public uint BitsPerColorChannel;
        }

        [DllImport("user32.dll")]
        private static extern int GetDisplayConfigBufferSizes(uint flags, out uint numPath, out uint numMode);

        [DllImport("user32.dll")]
        private static extern int QueryDisplayConfig(uint flags, ref uint numPath, [In, Out] PathInfo[] paths,
            ref uint numMode, [In, Out] ModeInfo[] modes, IntPtr currentTopologyId);

        [DllImport("user32.dll")]
        private static extern int DisplayConfigGetDeviceInfo(ref AdvancedColorInfo info);

        private static bool hdrChecked;
        private static bool hdrActive;
        private static string hdrDetail = "off";

        /// <summary>当前是否有显示器开着 HDR 或自动颜色管理(ACM)。</summary>
        public static bool HdrOrAcmActive()
        {
            ProbeAdvancedColor(false);
            return hdrActive;
        }

        /// <summary>诊断用:off / supported / hdr / acm。</summary>
        public static string AdvancedColorDetail
        {
            get { ProbeAdvancedColor(false); return hdrDetail; }
        }

        /// <summary>切换显示器、开关 HDR 后调用，丢掉缓存重新探测。</summary>
        public static void RefreshAdvancedColor()
        {
            ProbeAdvancedColor(true);
        }

        private static void ProbeAdvancedColor(bool force)
        {
            if (hdrChecked && !force) return;
            hdrChecked = true;
            hdrActive = false;
            hdrDetail = "off";
            try
            {
                uint numPath, numMode;
                if (GetDisplayConfigBufferSizes(QdcOnlyActivePaths, out numPath, out numMode) != 0) return;
                if (numPath == 0 || numPath > 64) return;

                var paths = new PathInfo[numPath];
                var modes = new ModeInfo[numMode];
                uint pc = numPath, mc = numMode;
                if (QueryDisplayConfig(QdcOnlyActivePaths, ref pc, paths, ref mc, modes, IntPtr.Zero) != 0) return;

                for (uint i = 0; i < pc; i++)
                {
                    var info = new AdvancedColorInfo();
                    info.Header.Type = DcInfoGetAdvancedColorInfo;
                    info.Header.Size = (uint)Marshal.SizeOf(typeof(AdvancedColorInfo));
                    info.Header.AdapterId = paths[i].Target.AdapterId;
                    info.Header.Id = paths[i].Target.Id;
                    if (DisplayConfigGetDeviceInfo(ref info) != 0) continue;

                    bool supported = (info.Value & 0x1) != 0;
                    bool enabled = (info.Value & 0x2) != 0;
                    if (enabled)
                    {
                        hdrActive = true;
                        // 颜色编码 2 = HDR，其它情况就是 ACM/SDR 广色域。
                        hdrDetail = info.ColorEncoding == 2 ? "hdr" : "acm";
                        return;
                    }
                    if (supported) hdrDetail = "supported";
                }
            }
            catch (Exception ex) { hdrDetail = "probe failed: " + ex.Message; }
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct PhysicalMonitor
        {
            public IntPtr Handle;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string Description;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Point
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct MonitorInfoEx
        {
            public int Size;
            public int MonitorLeft, MonitorTop, MonitorRight, MonitorBottom;
            public int WorkLeft, WorkTop, WorkRight, WorkBottom;
            public uint Flags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string Device;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        internal struct DisplayDevice
        {
            public int Size;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string DeviceName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string DeviceString;
            public uint StateFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string DeviceID;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string DeviceKey;
        }

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromPoint(Point pt, uint flags);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MonitorInfoEx info);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        internal static extern bool EnumDisplayDevices(string device, uint devNum, ref DisplayDevice dev, uint flags);

        [DllImport("dxva2.dll", SetLastError = true)]
        private static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(IntPtr hMonitor, out uint count);

        [DllImport("dxva2.dll", SetLastError = true)]
        private static extern bool GetPhysicalMonitorsFromHMONITOR(IntPtr hMonitor, uint count,
            [Out] PhysicalMonitor[] monitors);

        [DllImport("dxva2.dll", SetLastError = true)]
        private static extern bool DestroyPhysicalMonitors(uint count, [In] PhysicalMonitor[] monitors);

        [DllImport("dxva2.dll", SetLastError = true)]
        private static extern bool GetMonitorBrightness(IntPtr monitor, out uint min, out uint cur, out uint max);

        [DllImport("dxva2.dll", SetLastError = true)]
        private static extern bool SetMonitorBrightness(IntPtr monitor, uint value);

        private static IntPtr window;
        private static IntPtr target;
        private static PhysicalMonitor[] monitors = new PhysicalMonitor[0];
        private static bool probed;
        private static bool ready;
        private static bool wmiReady;
        private static string wmiInstance = "";
        private static int index = -1;
        private static int lo, hi, cur;
        private static string name = "";
        private static long route;
        private static string targetInterface = "";

        /// <summary>当前显示器名称,给界面做提示用。</summary>
        public static string MonitorName
        {
            get { Ensure(); return name; }
        }

        public static bool Supported
        {
            get { Ensure(); return ready; }
        }

        /// <summary>告诉硬件亮度要跟着哪个窗口所在的显示器走。</summary>
        public static void Attach(IntPtr hwnd)
        {
            if (hwnd != IntPtr.Zero) window = hwnd;
            Ensure();
        }

        /// <summary>读当前亮度与范围;不支持时返回 false。</summary>
        public static bool TryGet(out int value, out int min, out int max)
        {
            Ensure();
            value = cur;
            min = lo;
            max = hi;
            if (!ready) return false;

            if (wmiReady)
            {
                int v = WmiGet();
                if (v < 0) return false;
                cur = v;
                lo = 0;
                hi = 100;
                value = cur;
                min = lo;
                max = hi;
                return true;
            }

            uint l, c, h;
            if (!GetMonitorBrightness(monitors[index].Handle, out l, out c, out h)) return false;
            lo = (int)l;
            hi = (int)h;
            cur = (int)c;
            value = cur;
            min = lo;
            max = hi;
            return true;
        }

        /// <summary>写硬件亮度;失败返回 false,由界面提示不支持。</summary>
        public static bool TrySet(int value, long expectedRoute)
        {
            if (!CanWrite(expectedRoute)) return false;
            if (value < lo) value = lo;
            if (value > hi) value = hi;
            if (wmiReady) return WmiSet(value, expectedRoute);

            try
            {
                if (!SetMonitorBrightness(monitors[index].Handle, (uint)value))
                {
                    Log.Warn("ddc set brightness failed: " + Marshal.GetLastWin32Error());
                    return false;
                }
            }
            catch (Exception ex)
            {
                Log.Warn("ddc set brightness: " + ex.Message);
                return false;
            }
            cur = value;
            return true;
        }

        internal static long BrightnessRoute { get { return route; } }

        internal static bool RouteChanged(long expectedRoute)
        {
            return !RouteMatches(expectedRoute, route, CurrentMonitor(), target);
        }

        private static bool RouteMatches(long expected, long current, IntPtr monitor, IntPtr previous)
        {
            return expected == current && monitor != IntPtr.Zero && monitor == previous;
        }

        private static bool CanWrite(long expectedRoute)
        {
            return ready && !RouteChanged(expectedRoute) && targetInterface.Length != 0
                && string.Equals(targetInterface, TargetInterface(target), StringComparison.OrdinalIgnoreCase);
        }

        internal static void InvalidateBrightness()
        {
            unchecked { route++; }
            probed = false;
        }

        public static void Shutdown()
        {
            InvalidateBrightness();
            Release();
            window = IntPtr.Zero;
        }

        private static IntPtr CurrentMonitor()
        {
            try { return window == IntPtr.Zero ? IntPtr.Zero : MonitorFromWindow(window, 0); }
            catch { return IntPtr.Zero; }
        }

        private static void Ensure()
        {
            IntPtr hmon = CurrentMonitor();
            if (probed && hmon == target) return;
            Release();
            target = hmon;
            unchecked { route++; }
            probed = true;
            targetInterface = TargetInterface(target);
            Probe();
        }

        private static void Probe()
        {
            ready = false;
            wmiReady = false;
            wmiInstance = "";
            index = -1;
            name = "";
            try
            {
                if (target == IntPtr.Zero || targetInterface.Length == 0) return;

                uint count;
                if (GetNumberOfPhysicalMonitorsFromHMONITOR(target, out count) && count == 1)
                {
                    var list = new PhysicalMonitor[count];
                    if (GetPhysicalMonitorsFromHMONITOR(target, count, list))
                    {
                        monitors = list;
                        if (list.Length > 0) name = list[0].Description == null ? "" : list[0].Description;

                        for (int i = 0; i < list.Length; i++)
                        {
                            uint l, c, h;
                            if (GetMonitorBrightness(list[i].Handle, out l, out c, out h) && h > 0)
                            {
                                index = i;
                                lo = (int)l;
                                hi = (int)h;
                                cur = (int)c;
                                ready = true;
                                break;
                            }
                        }
                    }
                }

                // 内置屏:DDC/CI 通常读不到亮度,改用 WMI 的背光接口。
                if (!ready && ProbeWmi())
                {
                    wmiReady = true;
                    ready = true;
                }
            }
            catch (Exception ex)
            {
                Log.Write("ddc probe: " + ex.Message);
            }
        }

        // EDD_GET_DEVICE_INTERFACE_NAME maps the current GDI source to the PnP monitor
        // instance. Never guess from a model name or enumerate-and-pick-first.
        private static string TargetInterface(IntPtr monitor)
        {
            if (monitor == IntPtr.Zero) return "";
            try
            {
                var mi = new MonitorInfoEx();
                mi.Size = Marshal.SizeOf(typeof(MonitorInfoEx));
                if (!GetMonitorInfo(monitor, ref mi)) return "";
                string id = "";
                for (uint i = 0; i < 64; i++)
                {
                    var dd = new DisplayDevice();
                    dd.Size = Marshal.SizeOf(typeof(DisplayDevice));
                    if (!EnumDisplayDevices(mi.Device, i, ref dd, 1)) return id;
                    if ((dd.StateFlags & 1) == 0) continue;
                    if (id.Length > 0) return ""; // cloned / ambiguous targets
                    id = InterfaceInstance(dd.DeviceID);
                    if (id.Length == 0) return "";
                }
            }
            catch (Exception ex) { Log.Write("ddc device id: " + ex.Message); }
            return "";
        }

        private static string InterfaceInstance(string name)
        {
            const string prefix = @"\\?\";
            if (string.IsNullOrEmpty(name) || !name.StartsWith(prefix, StringComparison.Ordinal)) return "";
            string[] fields = name.Substring(prefix.Length).Split('#');
            Guid interfaceId;
            if (fields.Length != 4 || !string.Equals(fields[0], "DISPLAY", StringComparison.OrdinalIgnoreCase)
                || fields[1].Length == 0 || fields[2].Length == 0
                || !Guid.TryParse(fields[3], out interfaceId)) return "";
            return fields[0] + "\\" + fields[1] + "\\" + fields[2];
        }

        private static bool SameInstance(string wmi, string pnp)
        {
            if (string.IsNullOrEmpty(wmi) || string.IsNullOrEmpty(pnp)) return false;
            if (string.Equals(wmi, pnp, StringComparison.OrdinalIgnoreCase)) return true;
            int tail = wmi.LastIndexOf('_');
            if (tail != pnp.Length || tail + 1 == wmi.Length
                || !wmi.StartsWith(pnp, StringComparison.OrdinalIgnoreCase)) return false;
            for (int i = tail + 1; i < wmi.Length; i++) if (wmi[i] < '0' || wmi[i] > '9') return false;
            return true;
        }

        private static bool ProbeWmi()
        {
            if (targetInterface.Length == 0) return false;
            string match = "";
            int level = -1;
            try
            {
                using (var s = new ManagementObjectSearcher(@"root\wmi",
                    "SELECT Active, InstanceName, CurrentBrightness FROM WmiMonitorBrightness"))
                using (ManagementObjectCollection col = s.Get())
                {
                    foreach (ManagementBaseObject o in col)
                    {
                        string inst = Convert.ToString(o["InstanceName"]);
                        if (!object.Equals(true, o["Active"]) || !SameInstance(inst, targetInterface)
                            || o["CurrentBrightness"] == null) continue;
                        if (match.Length != 0) return false; // multiple active methods for this panel
                        level = Convert.ToInt32(o["CurrentBrightness"]);
                        match = inst;
                    }
                }
            }
            catch (Exception ex) { Log.Write("wmi brightness probe: " + ex.Message); return false; }
            if (match.Length == 0 || level < 0 || level > 100) return false;
            cur = level;
            lo = 0;
            hi = 100;
            wmiInstance = match;
            name = "Internal display";
            return true;
        }

        internal static bool SelfTestRouting(out string detail)
        {
            string panel = InterfaceInstance(@"\\?\DISPLAY#MODEL-A#SERIAL1#{e6f07b5f-ee97-4a90-b076-33f57bf4eaa7}");
            bool ok = SameInstance(@"display\model-a\serial1_0", panel)
                && SameInstance(@"DISPLAY\MODEL-A\SERIAL1_12", panel)
                && !SameInstance(@"DISPLAY\MODEL-A\SERIAL2_0", panel)
                && !SameInstance(@"DISPLAY\MODEL-A\SERIAL1_x", panel)
                && !SameInstance(@"DISPLAY\MODEL-A\SERIAL1_0", "")
                && InterfaceInstance(@"\\.\DISPLAY1").Length == 0
                && RouteMatches(1, 1, new IntPtr(5), new IntPtr(5))
                && !RouteMatches(1, 1, new IntPtr(6), new IntPtr(5))
                && !RouteMatches(1, 2, new IntPtr(5), new IntPtr(5))
                && !RouteMatches(0, 0, IntPtr.Zero, IntPtr.Zero);
            detail = ok ? "10 exact target/epoch checks; no hardware calls" : "physical target matching or stale route accepted";
            return ok;
        }

        private static int WmiGet()
        {
            try
            {
                using (var s = new ManagementObjectSearcher(@"root\wmi",
                    "SELECT Active, InstanceName, CurrentBrightness FROM WmiMonitorBrightness"))
                // FF-038：WMI 查询结果集合是 IDisposable，不释放会在每次轮询后留下
                // 一个 COM 集合，长时间运行后 WMI 服务内存持续上涨。
                using (ManagementObjectCollection col = s.Get())
                {
                    foreach (ManagementBaseObject o in col)
                    {
                        string inst = Convert.ToString(o["InstanceName"]);
                        if (!object.Equals(true, o["Active"]) || !string.Equals(inst, wmiInstance, StringComparison.OrdinalIgnoreCase))
                            continue;
                        object v = o["CurrentBrightness"];
                        if (v != null) return Convert.ToInt32(v);
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Write("wmi brightness read: " + ex.Message);
            }
            return -1;
        }

        private static bool WmiSet(int value, long expectedRoute)
        {
            try
            {
                using (var s = new ManagementObjectSearcher(@"root\wmi",
                    "SELECT Active, InstanceName FROM WmiMonitorBrightnessMethods"))
                using (ManagementObjectCollection col = s.Get())
                {
                    foreach (ManagementBaseObject o in col)
                    {
                        using (var mo = (ManagementObject)o)
                        {
                            string inst = Convert.ToString(mo["InstanceName"]);
                            if (!object.Equals(true, mo["Active"])
                                || !string.Equals(inst, wmiInstance, StringComparison.OrdinalIgnoreCase)) continue;
                            if (!CanWrite(expectedRoute)) return false;
                            object result = mo.InvokeMethod("WmiSetBrightness", new object[] { (uint)0, (byte)value });
                            if (result == null || Convert.ToUInt32(result) != 0) return false;
                            cur = value;
                            return true;
                        }
                    }
                }
            }
            catch (Exception ex) { Log.Write("wmi brightness set: " + ex.Message); }
            return false;
        }

        private static void Release()
        {
            wmiReady = false;
            wmiInstance = "";
            ready = false;
            index = -1;
            if (monitors.Length == 0) return;
            try { DestroyPhysicalMonitors((uint)monitors.Length, monitors); }
            catch (Exception ex) { Log.Write("ddc release: " + ex.Message); }
            monitors = new PhysicalMonitor[0];
            ready = false;
            index = -1;
        }
    }
}