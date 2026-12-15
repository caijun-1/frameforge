using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using FrameForge.Sys;

namespace FrameForge
{
    /// <summary>用户设置:纯文本 ini,便于手改、备份与逐行排查。</summary>
    public class Settings
    {
        private static readonly string userDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FrameForge");

        // Only --selftest opts in, before any service starts. Never accept a path from the CLI.
        internal static string SelfTestDir { get; private set; }
        public static string Dir { get { return SelfTestDir ?? userDir; } }

        internal static string BeginSelfTest()
        {
            string dir = Path.Combine(Path.GetTempPath(), "FrameForge.Selftest." + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            SelfTestDir = dir;
            return dir;
        }

        public static string FilePath { get { return Path.Combine(Dir, "settings.ini"); } }

        public string Language = "zh";
        public bool Dark = true;

        // 叠加层
        public bool OverlayOn = false;
        // 默认竖向 + 左上:和小飞机一样是贴角的窄条,占地最小。
        public string OverlayStyle = "v";     // h | v | mini
        // auto = 按样式默认摆位(可拖动)| tl/tr/bl/br = 固定在屏幕四角
        public string OverlayCorner = "tl";
        public int OverlayX = -1;             // -1 = 自动放右上角
        public int OverlayY = -1;
        public double OverlayScale = 1.0;
        public bool OverlayLocked = true;
        // 底板风格：hud = 现代半透明毛玻璃 HUD（默认）；subtle = 轻透暗底；none = 纯文字无底板。
        public string OverlayBackdrop = "hud";
        // 叠加层配色主题：cinnabar | green | pink | cyan | mono | custom(自定义颜色)
        public string OverlayTheme = "cinnabar";
        // 自定义配色的八个角色色（#RRGGBB），仅在 OverlayTheme=custom 时生效。
        public string OvFps = "#FF6B5B";
        public string OvLow = "#FFB4A8";
        public string OvFrame = "#F4C97A";
        public string OvLabel = "#C6CBD4";
        public string OvAmbient = "#8E96A4";
        public string OvValue = "#F7F9FC";
        public string OvWarn = "#FFD166";
        public string OvHot = "#FF5252";
        // 自定义配色的命名预设：name|#RRGGBB|…共 8 色，多条用 ; 分隔。
        public string OvPresets = "";
        // 当前套用的预设名；为空表示手调颜色。
        public string OvPresetActive = "";
        // 是否已经用某个预设初始化过自定义色，避免每次切回“调色”都被当前主题覆盖。
        public bool OvCustomReady = false;
        // 温度告警：>= warn 变黄，> hot 变浅红；0 表示关闭该档。
        public int OverlayTempWarn = 70;
        public int OverlayTempHot = 83;
        // 切换样式/贴角时是否保留用户拖动后的位置（默认恢复默认摆位）。
        public bool OverlayKeepPos = false;
        // RTSS 在运行时,叠加层整个交给它的 OSD 画(独占全屏也能显示);
        // 没运行还是由 FrameForge 自己的分层窗口画。关掉这一项就始终自己画。
        public bool RtssOsd = true;
        // RTSS 在跑的时候叠加层整个交给它画,下面是它的 OSD 样式。
        // 这些值会作为内嵌标签写进 OSD 文字,用户不用再打开 RTSS 单独设置。
        public int RtssScale = 100;           // 字号百分比 50..200
        public string RtssColor = "white";    // white | pink | green | yellow | cyan
        public bool RtssStacked = true;       // true = 一项一行;false = 单行横排
        public bool ShowFps = true;
        public bool ShowCpu = false;
        public bool ShowGpu = true;
        public bool ShowGpuTemp = true;       // GPU 温度(NVML)
        public bool ShowRam = false;
        public bool ShowRamPct = false;       // 内存占用百分比
        public bool ShowLow = false;          // 1% Low(5 秒)
        public bool ShowFrameTime = false;    // 帧时间 ms
        public bool ShowClock = false;        // 当前时间
        public bool ShowSession = false;      // 已游戏时长
        public bool ShowFrameGraph = true;    // 帧时间曲线图
        public bool InGameOsdToast = true;    // 游戏内 OSD 提示

        // 加速
        public bool BoostPriority = true;
        public bool BoostPowerPlan = true;
        public bool BoostTimer = true;
        public bool BoostDvr = true;
        public bool BoostMem = true;
        public bool BoostBackground = false;
        public bool BoostAffinity = false;
        public bool BoostIrq = false;
        public bool BoostProfile = true;
        public bool AutoBoost = true;         // 检测到游戏就自动套用加速(安全项)
        public int AffinityCores = 0;         // 0 = 全部核心(不限制)
        public string BoostMode = "balanced"; // balanced | beast | custom
        // 保护名单:这些进程永远不会被「暂停后台进程」选中。逗号分隔,不含 .exe。
        public string BoostWhitelist = "";
        // 锁定的游戏进程名(小写、不含 .exe)。非空时只加速它,切屏不再跟着前台跑。
        public string BoostPin = "";
        // 加速排除名单:这些程序不会被当作目标加速。逗号分隔,不含 .exe。
        public string BoostExclude = BoostEngine.DefaultExclude;
        // 识别排除名单:用户点过「不是游戏」的程序。逗号分隔,不含 .exe。
        public string GameBlock = "";
        // 「我的游戏」:自动扫描结果 + 手动添加的 exe。每行一个,存成 myGame=名称|exe路径|来源。
        public readonly List<InstalledGame> MyGames = new List<InstalledGame>();
        // 上次完整扫描的时间。有记录就不再每次开程序都重扫,列表直接用本地存的结果。
        public DateTime GamesScannedAt = DateTime.MinValue;
        // 优先级档位:0 低 / 1 低于正常 / 2 正常 / 3 高于正常 / 4 高。
        public int BoostPriorityLevel = 4;
        // 实验项:只调整游戏线程的理想处理器,不改亲和性掩码。默认关闭。
        public bool BoostIdealCpu = false;
        // 实时加速:常驻提升前台程序与同名进程优先级,并叠加系统级基础加速。
        public bool RealBoost = false;

        // 核心调度全局策略（boost-core §B3.2 第 4 条）：v1.4.7 只做全局级，
        // 不扩 GameProfile、不加 IdealCpu 落库；按游戏仍沿用已有 Affinity + Cores。
        private string corePolicy = "auto";
        private int coreRebalanceSeconds = 120;
        private double coreHysteresis = 0.02;
        private bool coreSingleCcd;

        /// <summary>核心调度策略：auto / pcorefirst / singleccd，未知值回落 auto。</summary>
        public string CorePolicy
        {
            get { return corePolicy; }
            set { corePolicy = CorePolicyKey(value); }
        }

        /// <summary>再平衡周期（秒），15..120，缺省与 Boost.SteerSeconds 对齐。</summary>
        public int CoreRebalanceSeconds
        {
            get { return coreRebalanceSeconds; }
            set { coreRebalanceSeconds = Math.Max(15, Math.Min(120, value)); }
        }

        /// <summary>负载差滞后阈值，0..1，缺省 0.02。</summary>
        public double CoreHysteresis
        {
            get { return coreHysteresis; }
            set
            {
                if (double.IsNaN(value) || double.IsInfinity(value)) value = 0.02;
                coreHysteresis = Math.Max(0.0, Math.Min(1.0, value));
            }
        }

        /// <summary>SingleCcd 高级项总开关，缺省关闭。</summary>
        public bool CoreSingleCcd
        {
            get { return coreSingleCcd; }
            set { coreSingleCcd = value; }
        }

        // 画面滤镜
        public int FilterMode = 0;            // 0 关 | 1 仅游戏 | 2 始终
        public int FilterPreset = 0;
        public int FilterIntensity = 100;
        public int FilterContrast = 0;
        public int FilterSaturation = 0;
        public int FilterWarmth = 0;
        public int FilterTint = 0;            // 色调:负值偏绿、正值偏洋红 -100..100
        public int FilterDark = 35;           // 暗部场景平衡 0..100(35 为默认)
        public bool FilterDarkOn = false;     // 暗部场景平衡开关
        public int FilterVibrance = 35;       // 数字振动 0..100(35 为默认)
        public bool FilterVibranceOn = false; // 数字振动开关
        public string FilterIcc = "";         // 当前生效的 ICC 配置文件路径,空 = 只用 sRGB

        /// <summary>导入过的 ICC 配置文件:路径固定,名字由用户自己起。</summary>
        public class IccEntry
        {
            public string Name;
            public string Path;
        }
        public readonly List<IccEntry> IccList = new List<IccEntry>();

        // 战绩报告
        public bool ReportAuto = true;        // 退出游戏后自动弹出本局报告
        public int ReportMinSec = 30;         // 短于该时长的对局不记录

        // 内存
        public bool MemAuto = false;
        public string MemAutoMode = "threshold";  // threshold 按阈值 | interval 按时间
        public int MemThreshold = 88;
        public int MemIntervalMin = 15;           // 按时间模式的整理间隔(分钟)

        // 常规
        public bool Autostart = false;
        private const string DefaultBoostHotkey = "Ctrl+Alt+B", DefaultOverlayHotkey = "Ctrl+Alt+O", DefaultFilterHotkey = "Ctrl+Alt+F";
        private string boostHotkey = DefaultBoostHotkey, overlayHotkey = DefaultOverlayHotkey, filterHotkey = DefaultFilterHotkey;

        internal string Hotkey(int action)
        { return action == 1 ? boostHotkey : action == 2 ? overlayHotkey : filterHotkey; }

        internal void SetHotkey(int action, string value)
        {
            if (action == 1) boostHotkey = HotkeyGesture.Normalize(value, DefaultBoostHotkey);
            else if (action == 2) overlayHotkey = HotkeyGesture.Normalize(value, DefaultOverlayHotkey);
            else if (action == 3) filterHotkey = HotkeyGesture.Normalize(value, DefaultFilterHotkey);
        }
        public bool CheckUpdates = false;      // 启动时检查 GitHub 新版本(默认关,避免后台联网)
        public bool CloseToTray = true;
        public bool AskedElevation = false;

        private static readonly Encoding SettingsUtf8 = new UTF8Encoding(false, true);
        private const int MaxSettingsBytes = 8 * 1024 * 1024;
        private byte[] diskSettings;
        private string settingsPath;
        private bool writeBlocked;

        public string PersistenceError { get; private set; }
        internal event Action PersistenceWarning;

        public static Settings Load() { return LoadFrom(FilePath, Log.Warn); }

        private static Settings LoadFrom(string path, Action<string> warn)
        {
            try
            {
                var s = new Settings { settingsPath = path, diskSettings = ReadSettingsBytes(path) };
                if (s.diskSettings == null) return s; // 新安装可以稍后创建文件。
                string document = DecodeSettings(s.diskSettings);
                if (document.IndexOf('\0') >= 0) throw new InvalidDataException("settings contain zero bytes");
                bool hasOverlayTheme = false;
                using (var reader = new StringReader(document))
                {
                    string raw;
                    while ((raw = reader.ReadLine()) != null)
                    {
                        string line = raw.Trim();
                        if (line.Length == 0 || line.StartsWith(";") || line.StartsWith("#")) continue;
                        int eq = line.IndexOf('=');
                        if (eq <= 0)
                        {
                            if (line.StartsWith("[") && line.EndsWith("]")) continue;
                            throw new InvalidDataException("invalid settings line");
                        }
                        string k = line.Substring(0, eq).Trim();
                        string v = line.Substring(eq + 1).Trim();
                        if (string.Equals(k, "overlayTheme", StringComparison.OrdinalIgnoreCase))
                            hasOverlayTheme = true;
                        s.Apply(k, v);
                    }
                }
                // 旧版配置只有 rtssColor（无 overlayTheme）：将粉/绿/青无损迁移到新主题键。
                if (!hasOverlayTheme && (s.RtssColor == "pink" || s.RtssColor == "green" || s.RtssColor == "cyan"))
                    s.OverlayTheme = s.RtssColor;
                s.Sanitize();
                s.EnsureIccEntry();
                return s;
            }
            catch (Exception ex)
            {
                // 一次读失败不等于新安装。即使锁已释放，也不允许这份临时默认值覆盖用户设置。
                warn("settings load, read-only: " + ex.Message);
                return new Settings { settingsPath = path, writeBlocked = true, PersistenceError = ex.Message };
            }
        }

        private static byte[] ReadSettingsBytes(string path)
        {
            try
            {
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    if (stream.Length > MaxSettingsBytes) throw new InvalidDataException("settings file too large");
                    var data = new byte[(int)stream.Length];
                    int offset = 0;
                    while (offset < data.Length)
                    {
                        int n = stream.Read(data, offset, data.Length - offset);
                        if (n == 0) throw new EndOfStreamException("settings file changed during read");
                        offset += n;
                    }
                    if (stream.ReadByte() != -1) throw new IOException("settings file changed during read");
                    return data;
                }
            }
            catch (FileNotFoundException) { return null; }
            catch (DirectoryNotFoundException) { return null; }
        }

        private static string DecodeSettings(byte[] bytes)
        {
            int skip = 0;
            Encoding encoding = SettingsUtf8;
            if (bytes.Length >= 4 && bytes[0] == 255 && bytes[1] == 254 && bytes[2] == 0 && bytes[3] == 0)
            { encoding = new UTF32Encoding(false, false, true); skip = 4; }
            else if (bytes.Length >= 4 && bytes[0] == 0 && bytes[1] == 0 && bytes[2] == 254 && bytes[3] == 255)
            { encoding = new UTF32Encoding(true, false, true); skip = 4; }
            else if (bytes.Length >= 3 && bytes[0] == 239 && bytes[1] == 187 && bytes[2] == 191) skip = 3;
            else if (bytes.Length >= 2 && bytes[0] == 255 && bytes[1] == 254)
            { encoding = new UnicodeEncoding(false, false, true); skip = 2; }
            else if (bytes.Length >= 2 && bytes[0] == 254 && bytes[1] == 255)
            { encoding = new UnicodeEncoding(true, false, true); skip = 2; }
            return encoding.GetString(bytes, skip, bytes.Length - skip);
        }

        private static bool SameBytes(byte[] a, byte[] b)
        {
            if (a == null || b == null) return a == b;
            if (a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }

        /// <summary>
        /// 把手工编辑过的 ini 收进合法范围。滤波参数越界会直接算坏矩阵;
        /// ICC 写 UNC/相对路径会让界面线程卡在网络或工作目录上,这里统一挡掉。
        /// </summary>
        public void Sanitize()
        {
            if (FilterMode < 0 || FilterMode > 2) FilterMode = 0;
            if (FilterPreset < 0 || FilterPreset > 22) FilterPreset = 0;
            FilterIntensity = Math.Max(0, Math.Min(100, FilterIntensity));
            FilterContrast = Math.Max(-100, Math.Min(100, FilterContrast));
            FilterSaturation = Math.Max(-100, Math.Min(100, FilterSaturation));
            FilterWarmth = Math.Max(-100, Math.Min(100, FilterWarmth));
            FilterTint = Math.Max(-100, Math.Min(100, FilterTint));
            FilterDark = Math.Max(0, Math.Min(100, FilterDark));
            FilterVibrance = Math.Max(0, Math.Min(100, FilterVibrance));

            FilterIcc = SafeIccPath(FilterIcc);
            for (int i = IccList.Count - 1; i >= 0; i--)
            {
                string p = SafeIccPath(IccList[i].Path);
                if (p.Length == 0) IccList.RemoveAt(i);
                else IccList[i].Path = p;
            }
            if (IccList.Count > 32) IccList.RemoveRange(32, IccList.Count - 32);

            if (double.IsNaN(OverlayScale) || double.IsInfinity(OverlayScale)) OverlayScale = 1.0;
            OverlayScale = Math.Max(0.5, Math.Min(3.0, OverlayScale));
            OverlayBackdrop = BackdropKey(OverlayBackdrop);
            OverlayTheme = ThemeKey(OverlayTheme);
            if (OverlayTempWarn < 0 || OverlayTempWarn > 120) OverlayTempWarn = 70;
            if (OverlayTempHot < 0 || OverlayTempHot > 120) OverlayTempHot = 83;
            if (OverlayTempWarn > 0 && OverlayTempHot > 0 && OverlayTempHot < OverlayTempWarn)
                OverlayTempHot = OverlayTempWarn;
        }

        private static string SafeIccPath(string p)
        {
            if (string.IsNullOrEmpty(p)) return "";
            p = p.Trim();
            if (p.Length > 260) return "";
            // UNC(\\server\share)会让 FileInfo/ReadAllBytes 阻塞在网络上。
            if (p.StartsWith(@"\\", StringComparison.Ordinal)) return "";
            if (!Path.IsPathRooted(p)) return "";
            string ext = Path.GetExtension(p).ToLowerInvariant();
            if (ext != ".icc" && ext != ".icm") return "";
            return p;
        }

        /// <summary>旧配置里只存了路径:补一条默认名字的条目,列表里才看得到在用的 profile。</summary>
        public void EnsureIccEntry()
        {
            if (string.IsNullOrEmpty(FilterIcc)) return;
            for (int i = 0; i < IccList.Count; i++)
                if (string.Equals(IccList[i].Path, FilterIcc, StringComparison.OrdinalIgnoreCase)) return;
            IccList.Insert(0, new IccEntry { Name = CleanIccName(Path.GetFileNameWithoutExtension(FilterIcc)), Path = FilterIcc });
        }

        /// <summary>名字写进 ini 的一行,去掉分隔符与换行,并限长。</summary>
        public static string CleanIccName(string n)
        {
            if (n == null) return "";
            n = n.Replace('|', ' ').Replace('\r', ' ').Replace('\n', ' ').Trim();
            if (n.Length > 40) n = n.Substring(0, 40).Trim();
            return n;
        }

        private void AddIccProfile(string v)
        {
            int bar = v.IndexOf('|');
            if (bar <= 0) return;
            string name = CleanIccName(v.Substring(0, bar));
            string path = SafeIccPath(v.Substring(bar + 1).Trim());
            if (name.Length == 0 || path.Length == 0) return;
            for (int i = 0; i < IccList.Count; i++)
                if (string.Equals(IccList[i].Path, path, StringComparison.OrdinalIgnoreCase)) return;
            if (IccList.Count >= 32) IccList.RemoveAt(IccList.Count - 1);
            IccList.Add(new IccEntry { Name = name, Path = path });
        }

        private void Apply(string k, string v)
        {
            switch (k.ToLowerInvariant())
            {
                case "language": Language = v == "en" ? "en" : "zh"; break;
                case "dark": Dark = Bool(v, true); break;
                case "overlayon": OverlayOn = Bool(v, false); break;
                case "overlaystyle": OverlayStyle = v; break;
                case "overlaycorner": OverlayCorner = CornerKey(v); break;
                case "overlayx": OverlayX = Int(v, -1); break;
                case "overlayy": OverlayY = Int(v, -1); break;
                case "overlayscale": OverlayScale = Dbl(v, 1.0); break;
                case "overlaylocked": OverlayLocked = Bool(v, true); break;
                case "rtssosd": RtssOsd = Bool(v, true); break;
                case "rtssscale": RtssScale = Math.Max(50, Math.Min(200, Int(v, 100))); break;
                case "rtsscolor":
                    // 只认设置页给出的几种颜色,手改 ini 写了别的就回到白色。
                    RtssColor = (v == "pink" || v == "green" || v == "yellow" || v == "cyan") ? v : "white";
                    break;
                case "rtssstacked": RtssStacked = Bool(v, true); break;
                case "overlaybackdrop":
                    OverlayBackdrop = BackdropKey(v);
                    break;
                case "overlaytheme":
                    OverlayTheme = ThemeKey(v);
                    break;
                case "ovfps": OvFps = HexColor(v, OvFps); break;
                case "ovlow": OvLow = HexColor(v, OvLow); break;
                case "ovframe": OvFrame = HexColor(v, OvFrame); break;
                case "ovlabel": OvLabel = HexColor(v, OvLabel); break;
                case "ovambient": OvAmbient = HexColor(v, OvAmbient); break;
                case "ovvalue": OvValue = HexColor(v, OvValue); break;
                case "ovwarn": OvWarn = HexColor(v, OvWarn); break;
                case "ovhot": OvHot = HexColor(v, OvHot); break;
                case "ovpresets": OvPresets = v ?? ""; break;
                case "ovpresetactive": OvPresetActive = v ?? ""; break;
                case "ovcustomready": OvCustomReady = v == "1"; break;
                case "overlaytempwarn": OverlayTempWarn = Math.Max(0, Math.Min(120, Int(v, 70))); break;
                case "overlaytemphot": OverlayTempHot = Math.Max(0, Math.Min(120, Int(v, 83))); break;
                case "overlaykeeppos": OverlayKeepPos = Bool(v, false); break;
                case "showfps": ShowFps = Bool(v, true); break;
                case "showcpu": ShowCpu = Bool(v, false); break;
                case "showgpu": ShowGpu = Bool(v, true); break;
                case "showtemp":
                    // 旧版本只有一个"温度"项,现在只剩 GPU 温度,直接按它处理。
                    ShowGpuTemp = Bool(v, true);
                    break;
                case "showgputemp": ShowGpuTemp = Bool(v, true); break;
                case "showram": ShowRam = Bool(v, false); break;
                case "showrampct": ShowRamPct = Bool(v, false); break;
                case "showlow": ShowLow = Bool(v, false); break;
                case "showframetime": ShowFrameTime = Bool(v, false); break;
                case "showclock": ShowClock = Bool(v, false); break;
                case "showsession": ShowSession = Bool(v, false); break;
                case "showframegraph": ShowFrameGraph = Bool(v, true); break;
                case "ingameosdtoast": InGameOsdToast = Bool(v, true); break;
                case "boostpriority": BoostPriority = Bool(v, true); break;
                case "boostpowerplan": BoostPowerPlan = Bool(v, true); break;
                case "boosttimer": BoostTimer = Bool(v, true); break;
                case "boostdvr": BoostDvr = Bool(v, true); break;
                case "boostmem": BoostMem = Bool(v, true); break;
                case "boostbackground": BoostBackground = Bool(v, false); break;
                case "boostaffinity": BoostAffinity = Bool(v, false); break;
                case "boostirq": BoostIrq = Bool(v, false); break;
                case "boostprofile": BoostProfile = Bool(v, true); break;
                case "autoboost": AutoBoost = Bool(v, true); break;
                case "affinitycores": AffinityCores = Int(v, 0); break;
                case "boostmode": BoostMode = ModeKey(v); break;
                case "boostwhitelist": BoostWhitelist = v; break;
                case "boostpin": BoostPin = (v ?? "").Trim().ToLowerInvariant(); break;
                case "boostexclude": BoostExclude = v ?? ""; break;
                case "gameblock": GameBlock = v ?? ""; break;
                case "mygame": AddMyGame(v); break;
                case "gamesscannedat": GamesScannedAt = Time(v); break;
                case "boostprioritylevel": BoostPriorityLevel = Math.Max(0, Math.Min(4, Int(v, 4))); break;
                case "boostidealcpu": BoostIdealCpu = Bool(v, false); break;
                case "realboost": RealBoost = Bool(v, false); break;
                // §B3.2：四个核心调度键缺一行就用字段默认值，老 settings.ini 无需迁移。
                case "corepolicy": CorePolicy = v; break;
                case "corerebalanceseconds": CoreRebalanceSeconds = Int(v, 120); break;
                case "corehysteresis": CoreHysteresis = Dbl(v, 0.02); break;
                case "coresingleccd": CoreSingleCcd = Bool(v, false); break;
                case "filtermode": FilterMode = Int(v, 0); break;
                case "filterpreset": FilterPreset = Int(v, 0); break;
                case "filterintensity": FilterIntensity = Int(v, 100); break;
                case "filtercontrast": FilterContrast = Int(v, 0); break;
                case "filtersaturation": FilterSaturation = Int(v, 0); break;
                case "filterwarmth": FilterWarmth = Int(v, 0); break;
                case "filtertint": FilterTint = Int(v, 0); break;
                case "filterdark": FilterDark = Int(v, 35); break;
                case "filterdarkon": FilterDarkOn = Bool(v, false); break;
                case "filtervibrance": FilterVibrance = Int(v, 35); break;
                case "filtervibranceon": FilterVibranceOn = Bool(v, false); break;
                case "filtericc": FilterIcc = v; break;
                case "iccprofile": AddIccProfile(v); break;
                case "reportauto": ReportAuto = Bool(v, true); break;
                case "reportminsec": ReportMinSec = Int(v, 30); break;
                case "memauto": MemAuto = Bool(v, false); break;
                case "memautomode": MemAutoMode = v == "interval" ? "interval" : "threshold"; break;
                case "memthreshold": MemThreshold = Int(v, 88); break;
                case "memintervalmin": MemIntervalMin = Int(v, 15); break;
                case "autostart": Autostart = Bool(v, false); break;
                case "boosthotkey": SetHotkey(1, v); break;
                case "overlayhotkey": SetHotkey(2, v); break;
                case "filterhotkey": SetHotkey(3, v); break;
                case "checkupdates": CheckUpdates = Bool(v, false); break;
                case "closetotray": CloseToTray = Bool(v, true); break;
                case "askedelevation": AskedElevation = Bool(v, false); break;
            }
        }

        public void Save() { SaveSettings(Log.Warn); }

        private readonly object saveGate = new object();

        private void SaveSettings(Action<string> warn)
        {
            lock (saveGate) SaveSettingsLocked(warn);
        }

        private void SaveSettingsLocked(Action<string> warn)
        {
            if (writeBlocked) return;
            try
            {
                var sb = new StringBuilder();
                sb.AppendLine("; FrameForge settings. Delete this file to reset.");
                sb.AppendLine("language=" + Language);
                sb.AppendLine("dark=" + B(Dark));
                sb.AppendLine("overlayOn=" + B(OverlayOn));
                sb.AppendLine("overlayStyle=" + OverlayStyle);
                sb.AppendLine("overlayCorner=" + OverlayCorner);
                sb.AppendLine("overlayX=" + OverlayX.ToString(CultureInfo.InvariantCulture));
                sb.AppendLine("overlayY=" + OverlayY.ToString(CultureInfo.InvariantCulture));
                sb.AppendLine("overlayScale=" + OverlayScale.ToString("0.##", CultureInfo.InvariantCulture));
                sb.AppendLine("overlayLocked=" + B(OverlayLocked));
                sb.AppendLine("rtssOsd=" + B(RtssOsd));
                sb.AppendLine("rtssScale=" + RtssScale.ToString(CultureInfo.InvariantCulture));
                sb.AppendLine("rtssColor=" + RtssColor);
                sb.AppendLine("rtssStacked=" + B(RtssStacked));
                sb.AppendLine("overlayBackdrop=" + OverlayBackdrop);
                sb.AppendLine("overlayTheme=" + OverlayTheme);
                sb.AppendLine("ovFps=" + OvFps);
                sb.AppendLine("ovLow=" + OvLow);
                sb.AppendLine("ovFrame=" + OvFrame);
                sb.AppendLine("ovLabel=" + OvLabel);
                sb.AppendLine("ovAmbient=" + OvAmbient);
                sb.AppendLine("ovValue=" + OvValue);
                sb.AppendLine("ovWarn=" + OvWarn);
                sb.AppendLine("ovHot=" + OvHot);
                sb.AppendLine("ovPresets=" + OvPresets);
                sb.AppendLine("ovPresetActive=" + OvPresetActive);
                sb.AppendLine("ovCustomReady=" + B(OvCustomReady));
                sb.AppendLine("overlayTempWarn=" + OverlayTempWarn.ToString(CultureInfo.InvariantCulture));
                sb.AppendLine("overlayTempHot=" + OverlayTempHot.ToString(CultureInfo.InvariantCulture));
                sb.AppendLine("overlayKeepPos=" + B(OverlayKeepPos));
                sb.AppendLine("showFps=" + B(ShowFps));
                sb.AppendLine("showCpu=" + B(ShowCpu));
                sb.AppendLine("showGpu=" + B(ShowGpu));
                sb.AppendLine("showGpuTemp=" + B(ShowGpuTemp));
                sb.AppendLine("showRam=" + B(ShowRam));
                sb.AppendLine("showRamPct=" + B(ShowRamPct));
                sb.AppendLine("showLow=" + B(ShowLow));
                sb.AppendLine("showFrameTime=" + B(ShowFrameTime));
                sb.AppendLine("showClock=" + B(ShowClock));
                sb.AppendLine("showSession=" + B(ShowSession));
                sb.AppendLine("showFrameGraph=" + B(ShowFrameGraph));
                sb.AppendLine("inGameOsdToast=" + B(InGameOsdToast));
                sb.AppendLine("boostPriority=" + B(BoostPriority));
                sb.AppendLine("boostPowerPlan=" + B(BoostPowerPlan));
                sb.AppendLine("boostTimer=" + B(BoostTimer));
                sb.AppendLine("boostDvr=" + B(BoostDvr));
                sb.AppendLine("boostMem=" + B(BoostMem));
                sb.AppendLine("boostBackground=" + B(BoostBackground));
                sb.AppendLine("boostAffinity=" + B(BoostAffinity));
                sb.AppendLine("boostIrq=" + B(BoostIrq));
                sb.AppendLine("boostProfile=" + B(BoostProfile));
                sb.AppendLine("autoBoost=" + B(AutoBoost));
                sb.AppendLine("boostMode=" + BoostMode);
                sb.AppendLine("boostWhitelist=" + BoostWhitelist);
                sb.AppendLine("boostPin=" + BoostPin);
                sb.AppendLine("boostExclude=" + BoostExclude);
                sb.AppendLine("gameBlock=" + GameBlock);
                for (int i = 0; i < MyGames.Count; i++)
                {
                    InstalledGame g = MyGames[i];
                    if (g == null || string.IsNullOrEmpty(g.ExePath)) continue;
                    string line = "myGame=" + CleanGameName(g.Name) + "|" + g.ExePath + "|" + g.Source;
                    if (!string.IsNullOrEmpty(g.LaunchUri))
                        line += "|" + CleanLaunchUri(g.LaunchUri);
                    sb.AppendLine(line);
                }
                if (GamesScannedAt != DateTime.MinValue)
                    sb.AppendLine("gamesScannedAt=" + GamesScannedAt.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture));
                sb.AppendLine("boostPriorityLevel=" + BoostPriorityLevel.ToString(CultureInfo.InvariantCulture));
                sb.AppendLine("boostIdealCpu=" + B(BoostIdealCpu));
                sb.AppendLine("realBoost=" + B(RealBoost));
                // §B3.2：只写全局级核心调度键，不往 profiles.ini 扩字段。
                sb.AppendLine("corePolicy=" + CorePolicy);
                sb.AppendLine("coreRebalanceSeconds=" + CoreRebalanceSeconds.ToString(CultureInfo.InvariantCulture));
                sb.AppendLine("coreHysteresis=" + CoreHysteresis.ToString("0.###", CultureInfo.InvariantCulture));
                sb.AppendLine("coreSingleCcd=" + B(CoreSingleCcd));
                sb.AppendLine("affinityCores=" + AffinityCores.ToString(CultureInfo.InvariantCulture));
                sb.AppendLine("filterMode=" + FilterMode.ToString(CultureInfo.InvariantCulture));
                sb.AppendLine("filterPreset=" + FilterPreset.ToString(CultureInfo.InvariantCulture));
                sb.AppendLine("filterIntensity=" + FilterIntensity.ToString(CultureInfo.InvariantCulture));
                sb.AppendLine("filterContrast=" + FilterContrast.ToString(CultureInfo.InvariantCulture));
                sb.AppendLine("filterSaturation=" + FilterSaturation.ToString(CultureInfo.InvariantCulture));
                sb.AppendLine("filterWarmth=" + FilterWarmth.ToString(CultureInfo.InvariantCulture));
                sb.AppendLine("filterTint=" + FilterTint.ToString(CultureInfo.InvariantCulture));
                sb.AppendLine("filterDark=" + FilterDark.ToString(CultureInfo.InvariantCulture));
                sb.AppendLine("filterDarkOn=" + B(FilterDarkOn));
                sb.AppendLine("filterVibrance=" + FilterVibrance.ToString(CultureInfo.InvariantCulture));
                sb.AppendLine("filterVibranceOn=" + B(FilterVibranceOn));
                sb.AppendLine("filterIcc=" + FilterIcc);
                for (int i = 0; i < IccList.Count; i++)
                    sb.AppendLine("iccProfile=" + IccList[i].Name + "|" + IccList[i].Path);
                sb.AppendLine("reportAuto=" + B(ReportAuto));
                sb.AppendLine("reportMinSec=" + ReportMinSec.ToString(CultureInfo.InvariantCulture));
                sb.AppendLine("memAuto=" + B(MemAuto));
                sb.AppendLine("memAutoMode=" + MemAutoMode);
                sb.AppendLine("memThreshold=" + MemThreshold.ToString(CultureInfo.InvariantCulture));
                sb.AppendLine("memIntervalMin=" + MemIntervalMin.ToString(CultureInfo.InvariantCulture));
                sb.AppendLine("autostart=" + B(Autostart));
                sb.AppendLine("boostHotkey=" + boostHotkey);
                sb.AppendLine("overlayHotkey=" + overlayHotkey);
                sb.AppendLine("filterHotkey=" + filterHotkey);
                sb.AppendLine("checkUpdates=" + B(CheckUpdates));
                sb.AppendLine("closeToTray=" + B(CloseToTray));
                sb.AppendLine("askedElevation=" + B(AskedElevation));
                string path = settingsPath ?? FilePath;
                byte[] next = SettingsUtf8.GetBytes(sb.ToString());
                if (next.Length > MaxSettingsBytes) throw new InvalidDataException("settings file too large");
                if (SameBytes(diskSettings, next))
                {
                    // Normal exit is a no-op if nothing changed; keep the distinct last-good backup.
                    if (!SameBytes(diskSettings, ReadSettingsBytes(path)))
                        throw new IOException("settings file changed since load; restart before saving");
                    return;
                }
                SafeFile.WriteAtomic(path, next, diskSettings != null, path + ".bak", delegate
                {
                    // 在同目录暂存完成后再次检查，避免加载后手工编辑的文件被覆盖。
                    if (!SameBytes(diskSettings, ReadSettingsBytes(path)))
                        throw new IOException("settings file changed since load; restart before saving");
                });
                diskSettings = next;
                PersistenceError = null;
                CoreConfig.Invalidate();
            }
            catch (Exception ex)
            {
                writeBlocked = true;
                PersistenceError = ex.Message;
                warn("settings save, read-only: " + ex.Message);
                Action notify = PersistenceWarning;
                if (notify != null) notify();
            }
        }

        internal static bool SelfTestPersistence(out string note)
        {
            var dir = Path.Combine(Path.GetTempPath(), "frameforge-settings-" + Guid.NewGuid().ToString("N"));
            var path = Path.Combine(dir, "settings.ini");
            Action<string> quiet = delegate { };
            try
            {
                Settings fresh = LoadFrom(path, quiet);
                fresh.Language = "en";
                fresh.SaveSettings(quiet);
                if (!File.Exists(path) || LoadFrom(path, quiet).Language != "en") throw new Exception("first save");
                byte[] original = File.ReadAllBytes(path);
                Settings locked;
                using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))
                    locked = LoadFrom(path, quiet);
                locked.Language = "zh";
                locked.SaveSettings(quiet);
                if (locked.PersistenceError == null || !SameBytes(original, File.ReadAllBytes(path)))
                    throw new Exception("process-exit save after transient read failure");
                var normal = LoadFrom(path, quiet);
                normal.Language = "zh";
                normal.SaveSettings(quiet);
                if (LoadFrom(path, quiet).Language != "zh" || !SameBytes(original, File.ReadAllBytes(path + ".bak")))
                    throw new Exception("atomic update/previous settings backup");
                normal.SaveSettings(quiet);
                if (!SameBytes(original, File.ReadAllBytes(path + ".bak"))) throw new Exception("no-op save replaced backup");
                var stale = LoadFrom(path, quiet);
                File.WriteAllText(path, "language=en\n; edited outside FrameForge\n", SettingsUtf8);
                byte[] edited = File.ReadAllBytes(path);
                stale.SaveSettings(quiet);
                if (stale.PersistenceError == null || !SameBytes(edited, File.ReadAllBytes(path)))
                    throw new Exception("external edit overwritten");
                byte[] malformed = new byte[] { 0xef, 0xbb, 0xbf, 0xc3, 0x28 };
                File.WriteAllBytes(path, malformed);
                var unreadable = LoadFrom(path, quiet);
                unreadable.SaveSettings(quiet);
                if (unreadable.PersistenceError == null || !SameBytes(malformed, File.ReadAllBytes(path)))
                    throw new Exception("invalid UTF-8 overwritten");
                note = "missing, read-lock/release, backup, external edit and invalid UTF-8";
                return true;
            }
            catch (Exception ex) { note = ex.Message; return false; }
            finally
            {
                foreach (string f in new[] { path, path + ".bak" })
                    try { File.Delete(f); } catch { }
                try { Directory.Delete(dir); } catch { }
            }
        }

        public BoostPlan Plan()
        {
            var p = new BoostPlan();
            p.Priority = BoostPriority;
            p.PowerPlan = BoostPowerPlan;
            p.Timer = BoostTimer;
            p.Dvr = BoostDvr;
            p.Memory = BoostMem;
            p.Background = BoostBackground;
            p.Affinity = BoostAffinity;
            p.Irq = BoostIrq;
            p.Cores = AffinityCores;
            p.PriorityLevel = BoostPriorityLevel;
            p.IdealCpu = BoostIdealCpu;
            return p;
        }

        // Read-only view used for a game's temporary profile. Never persist this view.
        internal Settings RuntimeFilter(int preset, int intensity)
        {
            if (preset < 0) return this;
            var view = (Settings)MemberwiseClone();
            view.writeBlocked = true;
            if (preset == 0) view.FilterMode = 0;
            else
            {
                view.FilterPreset = preset;
                if (intensity >= 0) view.FilterIntensity = intensity;
                if (view.FilterMode == 0) view.FilterMode = 1;
            }
            return view;
        }

        public static string ModeKey(string v)
        {
            if (v == "beast" || v == "custom") return v;
            return "balanced";
        }

        /// <summary>核心调度策略键：只认三种已知值，手改 ini 写错就回到 auto。</summary>
        public static string CorePolicyKey(string v)
        {
            if (v == "pcorefirst" || v == "singleccd") return v;
            return "auto";
        }

        /// <summary>叠加层位置键:auto 或屏幕四角,未知值一律回到 auto。</summary>
        public static string CornerKey(string v)
        {
            if (v == "tl" || v == "tr" || v == "bl" || v == "br") return v;
            return "auto";
        }

        /// <summary>套用模式预设:均衡只开可回滚的安全项,野兽全开,自定义保留用户勾选。</summary>
        public void ApplyMode(string mode)
        {
            BoostMode = ModeKey(mode);
            if (BoostMode == "balanced") SetSafeItems();
            else if (BoostMode == "beast") SetAllItems();
        }

        /// <summary>自定义优化项:数组顺序为 priority/power/timer/dvr/mem/bg/affinity/irq/ideal。</summary>
        public void ApplyCustom(bool[] v)
        {
            if (v == null || v.Length < 9) return;
            BoostPriority = v[0];
            BoostPowerPlan = v[1];
            BoostTimer = v[2];
            BoostDvr = v[3];
            BoostMem = v[4];
            BoostBackground = v[5];
            BoostAffinity = v[6];
            BoostIrq = v[7];
            BoostIdealCpu = v[8];
            BoostMode = "custom";
        }

        public bool MatchesBalanced()
        {
            return BoostPriority && BoostPowerPlan && BoostTimer && BoostDvr && BoostMem
                && !BoostBackground && !BoostAffinity && !BoostIrq && !BoostIdealCpu;
        }

        public bool MatchesBeast()
        {
            return BoostPriority && BoostPowerPlan && BoostTimer && BoostDvr && BoostMem
                && BoostBackground && BoostAffinity && BoostIrq && !BoostIdealCpu;
        }

        private void SetSafeItems()
        {
            BoostPriority = true;
            BoostPowerPlan = true;
            BoostTimer = true;
            BoostDvr = true;
            BoostMem = true;
            BoostBackground = false;
            BoostAffinity = false;
            BoostIrq = false;
            BoostIdealCpu = false;
        }

        private void SetAllItems()
        {
            BoostPriority = true;
            BoostPowerPlan = true;
            BoostTimer = true;
            BoostDvr = true;
            BoostMem = true;
            BoostBackground = true;
            BoostAffinity = true;
            BoostIrq = true;
            BoostIdealCpu = false;
        }

        /// <summary>拆出保护名单里的进程名(逗号、分号或空白分隔)。</summary>
        public string[] WhitelistNames()
        {
            if (string.IsNullOrEmpty(BoostWhitelist)) return new string[0];
            return BoostWhitelist.Split(new char[] { ',', ';', ' ', '\t', '\r', '\n' },
                StringSplitOptions.RemoveEmptyEntries);
        }

        /// <summary>拆出加速排除名单里的进程名。</summary>
        public string[] ExcludeNames()
        {
            if (string.IsNullOrEmpty(BoostExclude)) return new string[0];
            return BoostExclude.Split(new char[] { ',', ';', ' ', '\t', '\r', '\n' },
                StringSplitOptions.RemoveEmptyEntries);
        }

        /// <summary>拆出「不是游戏」名单里的进程名。</summary>
        public string[] BlockNames()
        {
            if (string.IsNullOrEmpty(GameBlock)) return new string[0];
            return GameBlock.Split(new char[] { ',', ';', ' ', '\t', '\r', '\n' },
                StringSplitOptions.RemoveEmptyEntries);
        }

        /// <summary>「我的游戏」列表(按名称排序的副本,页面直接拿去用)。</summary>
        public InstalledGame[] MyGameList()
        {
            var arr = new InstalledGame[MyGames.Count];
            MyGames.CopyTo(arr);
            Array.Sort(arr, delegate(InstalledGame a, InstalledGame b)
            {
                return string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase);
            });
            return arr;
        }

        /// <summary>加入一款游戏(同路径已存在就跳过)。返回是否新增。</summary>
        public bool UpsertMyGame(string name, string exePath, string source)
        {
            return UpsertMyGame(name, exePath, source, "");
        }

        /// <summary>加入一款游戏(同路径已存在就跳过),支持可选启动 URI。</summary>
        public bool UpsertMyGame(string name, string exePath, string source, string launchUri)
        {
            if (string.IsNullOrEmpty(exePath)) return false;
            // 名字统一走 GameDb:平台名优先,机器名(exe / client-win64-shipping)换成真名。
            string pretty = CleanGameName(GameDb.DisplayName(name, exePath));
            string cleanUri = CleanLaunchUri(launchUri);
            for (int i = 0; i < MyGames.Count; i++)
            {
                if (!string.Equals(MyGames[i].ExePath, exePath, StringComparison.OrdinalIgnoreCase)) continue;
                // 老版本存下来的机器名,下次保存时顺手修掉。
                if (pretty.Length > 0) MyGames[i].Name = pretty;
                if (cleanUri.Length > 0) MyGames[i].LaunchUri = cleanUri;
                return false;
            }

            var g = new InstalledGame();
            g.Name = pretty;
            if (g.Name.Length == 0)
            {
                try { g.Name = Path.GetFileNameWithoutExtension(exePath); }
                catch { g.Name = exePath; }
            }
            g.ExePath = exePath;
            g.Source = source ?? "";
            g.LaunchUri = cleanUri;
            MyGames.Add(g);
            return true;
        }

        public bool RemoveMyGame(string exePath)
        {
            if (string.IsNullOrEmpty(exePath)) return false;
            for (int i = 0; i < MyGames.Count; i++)
            {
                if (!string.Equals(MyGames[i].ExePath, exePath, StringComparison.OrdinalIgnoreCase)) continue;
                MyGames.RemoveAt(i);
                return true;
            }
            return false;
        }

        /// <summary>「我的游戏」里的进程名,启动时交给识别器,省得再靠启发式猜。</summary>
        public string[] MyGameNames()
        {
            var names = new List<string>();
            for (int i = 0; i < MyGames.Count; i++)
            {
                string n = MyGames[i].ProcName;
                if (n.Length == 0) continue;
                bool dup = false;
                for (int k = 0; k < names.Count; k++)
                    if (string.Equals(names[k], n, StringComparison.OrdinalIgnoreCase)) { dup = true; break; }
                if (!dup) names.Add(n);
            }
            return names.ToArray();
        }

        /// <summary>用户明确添加了一个程序:把旧的「不是游戏」标记撤掉。</summary>
        public bool UnblockName(string procName)
        {
            string n = (procName ?? "").Trim().ToLowerInvariant();
            if (n.EndsWith(".exe", StringComparison.Ordinal)) n = n.Substring(0, n.Length - 4);
            if (n.Length == 0) return false;

            string[] old = BlockNames();
            var keep = new List<string>();
            bool changed = false;
            for (int i = 0; i < old.Length; i++)
            {
                if (string.Equals(old[i], n, StringComparison.OrdinalIgnoreCase)) { changed = true; continue; }
                keep.Add(old[i]);
            }
            if (changed) GameBlock = string.Join(",", keep.ToArray());
            return changed;
        }

        private void AddMyGame(string v)
        {
            if (string.IsNullOrEmpty(v)) return;
            string[] parts = v.Split('|');
            if (parts.Length < 2) return;
            string source = parts.Length > 2 ? parts[2].Trim() : "";
            string launchUri = parts.Length > 3 ? parts[3].Trim() : "";
            UpsertMyGame(parts[0], parts[1].Trim(), source, launchUri);
        }

        /// <summary>启动 URI 写进 ini 的一行,去掉分隔符与换行。</summary>
        private static string CleanLaunchUri(string u)
        {
            if (u == null) return "";
            return u.Replace('|', ' ').Replace('\r', ' ').Replace('\n', ' ').Trim();
        }

        /// <summary>显示名写进 ini 的一行,去掉分隔符与换行,并限长。</summary>
        public static string CleanGameName(string n)
        {
            if (n == null) return "";
            n = n.Replace('|', ' ').Replace('\r', ' ').Replace('\n', ' ').Trim();
            if (n.Length > 64) n = n.Substring(0, 64).Trim();
            return n;
        }

        private static string BackdropKey(string s)
        {
            if (string.Equals(s, "none", StringComparison.OrdinalIgnoreCase)) return "none";
            if (string.Equals(s, "subtle", StringComparison.OrdinalIgnoreCase)) return "subtle";
            return "hud";
        }

        private static string ThemeKey(string s)
        {
            if (string.Equals(s, "green", StringComparison.OrdinalIgnoreCase)) return "green";
            if (string.Equals(s, "pink", StringComparison.OrdinalIgnoreCase)) return "pink";
            if (string.Equals(s, "cyan", StringComparison.OrdinalIgnoreCase)) return "cyan";
            if (string.Equals(s, "mono", StringComparison.OrdinalIgnoreCase)) return "mono";
            if (string.Equals(s, "custom", StringComparison.OrdinalIgnoreCase)) return "custom";
            return "cinnabar";
        }

        private static string B(bool v) { return v ? "1" : "0"; }

        /// <summary>手改 ini 时只接受 #RRGGBB,其他值一律回落默认色。</summary>
        private static string HexColor(string v, string fallback)
        {
            if (string.IsNullOrEmpty(v)) return fallback;
            string s = v.Trim();
            if (s.Length != 7 || s[0] != '#') return fallback;
            for (int i = 1; i < 7; i++)
            {
                char c = s[i];
                bool hex = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
                if (!hex) return fallback;
            }
            return s.ToUpperInvariant();
        }

        private static bool Bool(string v, bool fallback)
        {
            if (v == "1" || v.Equals("true", StringComparison.OrdinalIgnoreCase)) return true;
            if (v == "0" || v.Equals("false", StringComparison.OrdinalIgnoreCase)) return false;
            return fallback;
        }

        private static int Int(string v, int fallback)
        {
            int r;
            return int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out r) ? r : fallback;
        }

        private static DateTime Time(string v)
        {
            DateTime t;
            if (DateTime.TryParseExact(v, "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out t)) return t;
            return DateTime.MinValue;
        }

        private static double Dbl(string v, double fallback)
        {
            double r;
            return double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out r) ? r : fallback;
        }
    }
}