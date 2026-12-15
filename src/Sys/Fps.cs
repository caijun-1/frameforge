using System;
using System.Globalization;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;

namespace FrameForge.Sys
{
    public enum FpsStatus
    {
        Idle = 0,
        Running = 1,
        NotInstalled = 2,
        NeedAdmin = 3,
        Failed = 4,    // 自动退避中
        Waiting = 5,   // 已启动采集，等待第一帧
        Paused = 6     // 本局自动重试已达上限，等待回焦或手动重试
    }

    /// <summary>
    /// 帧率引擎:启动 Intel PresentMon 子进程读 ETW 呈现事件,解析 CSV 得到 FPS 与 1% Low。
    /// 全程不注入游戏进程。
    /// </summary>
    public sealed partial class FpsEngine : IDisposable
    {
        public const string Version = "2.6.0";

        // 连续这么多次拿不到一行数据就停手:带内核反作弊的游戏(鸣潮的 ACE/KRSDK)
        // 会挡住 ETW 呈现事件,无限重启只会白烧 CPU,还会让 ETW 会话反复被拆。
        private const int MaxFails = 6;
        private const string DownloadUrl =
            "https://github.com/GameTechDev/PresentMon/releases/download/v" + Version + "/PresentMon-" + Version + "-x64.exe";

        // GitHub 在国内经常连不上(部分用户会看到"无法连接到远程服务器"),
        // 按顺序依次尝试,前一个失败就换下一个,而不是让用户自己去捣鼓网络。
        private static readonly string[] DownloadUrls = new string[]
        {
            DownloadUrl,
            "https://gh-proxy.com/" + DownloadUrl,
            "https://ghfast.top/" + DownloadUrl
        };

        // 原始呈现事件逐条入环形缓冲,统计每 200ms 才聚合一次。
        // 不在每条事件上遍历并排序整个 5 秒窗口,避免高 FPS 时监控自身成为负载。
        private Frame[] window = new Frame[4096];
        private double[] sortBuffer = new double[4096];
        private int windowHead;
        private int windowCount;
        private double lastAggregateAt = double.MinValue;
        private double firstFrameT = double.MinValue;
        private double avgMs;

        private const int GraphBuckets = 90;
        private const double BucketSeconds = 0.033;
        private readonly float[] graphRing = new float[GraphBuckets];
        private int graphHead;
        private int graphCount;
        private double graphBucketStart = double.MinValue;
        private float graphBucketPeak;

        public volatile FpsStatus Status = FpsStatus.Idle;
        public string Message = "";

        internal struct Readings
        {
            internal double Fps, Low1, Low01, FrameTime;
            internal int StutterCount, TargetPid;
            internal long Generation, StutterEpoch;
        }

        private Readings readings = new Readings
            { Fps = -1, Low1 = -1, Low01 = -1, FrameTime = -1, TargetPid = -1 };
        internal Readings Snapshot() { lock (Gate) return readings; }
        public double Fps { get { return Snapshot().Fps; } }
        public double Low1 { get { return Snapshot().Low1; } }
        public double Low01 { get { return Snapshot().Low01; } }
        public double FrameTime { get { return Snapshot().FrameTime; } }
        public int StutterCount { get { return Snapshot().StutterCount; } }

        private struct Frame
        {
            public double T;
            public double Ms;
        }

        public static string BinDir
        {
            get { return Path.Combine(Settings.Dir, "bin"); }
        }

        public static string ExePath
        {
            get
            {
                string local = Path.Combine(BinDir, "presentmon.exe");
                if (File.Exists(local)) return local;
                string beside = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "presentmon.exe");
                if (File.Exists(beside)) return beside;
                return local;
            }
        }

        public static bool Installed
        {
            get
            {
                // 大小检查挡不住被替换的文件;可执行文件必须同时通过 Intel 验签。
                // 结果按路径 + 写时间缓存,避免界面轮询时反复调用 WinVerifyTrust。
                return VerifiedOurs(ExePath);
            }
        }

        private static readonly object VerifyGate = new object();
        private static string verifiedPath;
        private static long verifiedStamp;
        private static bool verifiedOk;

        private static bool VerifiedOurs(string path)
        {
            lock (VerifyGate)
            {
                try
                {
                    var f = new FileInfo(path);
                    if (!f.Exists) return false;
                    long stamp = f.LastWriteTimeUtc.Ticks;
                    if (string.Equals(path, verifiedPath, StringComparison.OrdinalIgnoreCase) && stamp == verifiedStamp)
                        return verifiedOk;
                    bool ok = f.Length > 200 * 1024 && SignedByIntel(path);
                    verifiedPath = path;
                    verifiedStamp = stamp;
                    verifiedOk = ok;
                    return ok;
                }
                catch { return false; }
            }
        }

        /// <summary>下载 PresentMon 到 %LOCALAPPDATA%\FrameForge\bin。返回空串表示成功。</summary>
        public static string Download(Action<int> progress)
        {
            string temp = Path.Combine(BinDir, "presentmon.exe.tmp");
            string last = "";
            try
            {
                if (!Directory.Exists(BinDir)) Directory.CreateDirectory(BinDir);
                string target = Path.Combine(BinDir, "presentmon.exe");
                ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072;

                for (int i = 0; i < DownloadUrls.Length; i++)
                {
                    try
                    {
                        Fetch(DownloadUrls[i], temp, progress);
                        // 代理站点出错时可能回一个网页,按大小和 PE 头挡掉,别把垃圾当引擎装进去。
                        var fi = new FileInfo(temp);
                        if (fi.Length < 200 * 1024) throw new Exception("downloaded file is too small (" + fi.Length + " bytes)");
                        using (var fs = new FileStream(temp, FileMode.Open, FileAccess.Read))
                        {
                            if (fs.ReadByte() != 'M' || fs.ReadByte() != 'Z') throw new Exception("downloaded file is not an exe");
                        }
                        // 大小和 MZ 头只能挡网页;镜像站被劫持时能给出同样大小的恶意 exe,
                        // 而它随后会以管理员身份启动,所以必须验 Intel 的代码签名。
                        if (!SignedByIntel(temp)) throw new Exception(I18n.T("err.sign"));
                        if (File.Exists(target)) File.Delete(target);
                        File.Move(temp, target);
                        lock (VerifyGate) { verifiedPath = null; }
                        installState = null;
                        Log.Write("presentmon downloaded from " + (i + 1) + ". source, " + fi.Length + " bytes");
                        return "";
                    }
                    catch (Exception ex)
                    {
                        last = ex.Message;
                        Log.Write("presentmon download try " + (i + 1) + ": " + ex.Message);
                        try { if (File.Exists(temp)) File.Delete(temp); } catch { }
                        if (progress != null) { try { progress(0); } catch { } }
                    }
                }
            }
            catch (Exception ex)
            {
                last = ex.Message;
            }
            if (last.Length == 0) last = I18n.T("err.net");
            Log.Write("presentmon download failed: " + last);
            return last;
        }

        /// <summary>下载单个地址。带超时,否则连不上的源会让按钮一直转圈。</summary>
        private static void Fetch(string url, string temp, Action<int> progress)
        {
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.UserAgent = "FrameForge/1.0";
            req.Timeout = 12000;
            req.ReadWriteTimeout = 20000;
            req.AllowAutoRedirect = true;
            using (var resp = (HttpWebResponse)req.GetResponse())
            using (Stream src = resp.GetResponseStream())
            using (var dst = new FileStream(temp, FileMode.Create, FileAccess.Write))
            {
                long total = resp.ContentLength;
                byte[] buf = new byte[65536];
                long got = 0;
                int n;
                while ((n = src.Read(buf, 0, buf.Length)) > 0)
                {
                    dst.Write(buf, 0, n);
                    got += n;
                    if (progress != null && total > 0)
                    {
                        try { progress((int)(got * 100 / total)); } catch { }
                    }
                }
            }
        }

        /// <summary>
        /// 判断文件是否是 Intel 签名的 exe:签名链完整可信,且签名方是 Intel。
        /// 只做 SHA256 比对的话,上游重发同一版本就会误伤用户;验签没有这个问题。
        /// </summary>
        public static bool SignedByIntel(string path)
        {
            // 先只查本机缓存,避免离线/墙内环境下 WinVerifyTrust 卡在取根证书上;
            // 缓存里没有中间证书时再允许联网补一次。
            if (!HasTrustedSignature(path)) return false;
            try
            {
                X509Certificate cert = X509Certificate.CreateFromSignedFile(path);
                if (cert.Subject.IndexOf("Intel Corporation", StringComparison.OrdinalIgnoreCase) >= 0) return true;
                Log.Write("presentmon signed by unexpected publisher: " + cert.Subject);
                return false;
            }
            catch (Exception ex)
            {
                Log.Write("presentmon signature inspect: " + ex.Message);
                return false;
            }
        }

        /// <summary>只校验签名链可信,不限定签名方;更新包与第三方安装包用它做完整性确认。</summary>
        public static bool HasTrustedSignature(string path)
        {
            try { return VerifyTrust(path, true) || VerifyTrust(path, false); }
            catch { return false; }
        }

        private static readonly Guid VerifyAction = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WintrustFileInfo
        {
            public uint cbStruct;
            public string pcwszFilePath;
            public IntPtr hFile;
            public IntPtr pgKnownSubject;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WintrustData
        {
            public uint cbStruct;
            public IntPtr pPolicyCallbackData;
            public IntPtr pSIPClientData;
            public uint dwUIChoice;
            public uint fdwRevocationChecks;
            public uint dwUnionChoice;
            public IntPtr pFile;
            public uint dwStateAction;
            public IntPtr hWVTStateData;
            public IntPtr pwszURLReference;
            public uint dwProvFlags;
            public uint dwUIContext;
        }

        [DllImport("wintrust.dll", CharSet = CharSet.Unicode, SetLastError = false)]
        private static extern uint WinVerifyTrust(IntPtr hwnd,
            [MarshalAs(UnmanagedType.LPStruct)] Guid actionId, IntPtr data);

        private static bool VerifyTrust(string path, bool cacheOnly)
        {
            IntPtr filePtr = IntPtr.Zero;
            IntPtr dataPtr = IntPtr.Zero;
            try
            {
                var file = new WintrustFileInfo();
                file.cbStruct = (uint)Marshal.SizeOf(typeof(WintrustFileInfo));
                file.pcwszFilePath = path;
                filePtr = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(WintrustFileInfo)));
                Marshal.StructureToPtr(file, filePtr, false);

                var data = new WintrustData();
                data.cbStruct = (uint)Marshal.SizeOf(typeof(WintrustData));
                data.dwUIChoice = 2;            // WTD_UI_NONE:不弹任何对话框
                data.fdwRevocationChecks = 0;   // WTD_REVOKE_NONE:不查吊销,免得离线时失败
                data.dwUnionChoice = 1;         // WTD_CHOICE_FILE
                data.pFile = filePtr;
                data.dwStateAction = 1;         // WTD_STATEACTION_VERIFY
                data.dwProvFlags = cacheOnly ? 0x1000u : 0u; // WTD_CACHE_ONLY_URL_RETRIEVAL
                dataPtr = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(WintrustData)));
                Marshal.StructureToPtr(data, dataPtr, false);

                uint result = WinVerifyTrust(IntPtr.Zero, VerifyAction, dataPtr);

                // 验完必须 CLOSE 一次,否则 wintrust 的内部状态会一直挂着。
                data = (WintrustData)Marshal.PtrToStructure(dataPtr, typeof(WintrustData));
                data.dwStateAction = 2;         // WTD_STATEACTION_CLOSE
                Marshal.StructureToPtr(data, dataPtr, false);
                WinVerifyTrust(IntPtr.Zero, VerifyAction, dataPtr);

                return result == 0;
            }
            catch (Exception ex)
            {
                Log.Write("presentmon verify trust: " + ex.Message);
                return false;
            }
            finally
            {
                if (dataPtr != IntPtr.Zero) Marshal.FreeHGlobal(dataPtr);
                if (filePtr != IntPtr.Zero) Marshal.FreeHGlobal(filePtr);
            }
        }

        // 换进程、换主交换链或采集终止时，数字、低帧、卡顿与图表一起失效。
        private void ResetReadings(bool targetChanged = false)
        {
            windowHead = windowCount = graphHead = graphCount = 0;
            lastAggregateAt = firstFrameT = graphBucketStart = double.MinValue;
            avgMs = graphBucketPeak = 0;
            readings = new Readings
            {
                Fps = -1, Low1 = -1, Low01 = -1, FrameTime = -1,
                TargetPid = wantedPid,
                Generation = readings.Generation + 1,
                // 采集/主链换代仍保留累计值；只有 Track 改目标才另起计数段。
                StutterEpoch = readings.StutterEpoch + (targetChanged ? 1 : 0),
                StutterCount = targetChanged ? 0 : readings.StutterCount
            };
        }

        // 供 --selftest 直接传入确定性样本，不需要启动 PresentMon。
        private void Push(double t, double ms)
        {
            lock (Gate) PushLocked(t, ms);
        }

        private void PushLocked(double t, double ms)
        {
            // 先剔除过期帧,再按容量追加。正常每条只做 O(1) 工作;
            // 极高帧率下容量不够时按倍数扩容,不会丢成固定窗口。
            while (windowCount > 0 && window[windowHead].T < t - 5.0)
            {
                windowHead = (windowHead + 1) % window.Length;
                windowCount--;
            }
            if (windowCount == window.Length) GrowWindow();
            int tail = (windowHead + windowCount) % window.Length;
            window[tail].T = t;
            window[tail].Ms = ms;
            windowCount++;
            readings.FrameTime = ms;

            if (firstFrameT == double.MinValue) firstFrameT = t;
            // 真正的 >500 ms 长帧仍算卡顿，但不让极端帧污染平滑基线。
            if (avgMs > 0 && (t - firstFrameT) >= 3.0 && ms > Math.Max(avgMs * 2.0, avgMs + 12.0)
                && readings.StutterCount < int.MaxValue)
                readings.StutterCount++;
            if (ms <= 500.0) avgMs = avgMs <= 0 ? ms : (avgMs * 0.95 + ms * 0.05);

            float msF = (float)ms;
            if (graphBucketStart == double.MinValue)
            {
                graphBucketStart = t;
                graphBucketPeak = msF;
            }
            else if (t - graphBucketStart < BucketSeconds)
            {
                if (msF > graphBucketPeak) graphBucketPeak = msF;
            }
            else
            {
                if (graphCount < GraphBuckets)
                {
                    graphRing[(graphHead + graphCount) % GraphBuckets] = graphBucketPeak;
                    graphCount++;
                }
                else
                {
                    graphRing[graphHead] = graphBucketPeak;
                    graphHead = (graphHead + 1) % GraphBuckets;
                }
                graphBucketStart = t;
                graphBucketPeak = msF;
            }

            if (windowCount < 2 || t - lastAggregateAt < 0.2) return;
            lastAggregateAt = t;
            Aggregate(t);
        }

        /// <summary>复制最近约 3 秒(最多 90 个 ~33ms 桶)的峰值帧时间曲线,零每帧堆分配。</summary>
        public void CopyFrameGraph(float[] dst, out int count, out float avgMs)
        {
            lock (Gate)
            {
                avgMs = (float)this.avgMs;
                if (dst == null || dst.Length == 0 || graphCount == 0)
                {
                    count = 0;
                    return;
                }
                int n = Math.Min(graphCount, dst.Length);
                int startOffset = graphCount - n;
                for (int i = 0; i < n; i++)
                    dst[i] = graphRing[(graphHead + startOffset + i) % GraphBuckets];
                count = n;
            }
        }

        private void GrowWindow()
        {
            int size = window.Length * 2;
            var next = new Frame[size];
            for (int i = 0; i < windowCount; i++)
                next[i] = window[(windowHead + i) % window.Length];
            window = next;
            sortBuffer = new double[size];
            windowHead = 0;
        }

        /// <summary>低频聚合:FPS 看最后一秒,1% Low 看 5 秒帧时间的 99 分位。</summary>
        private void Aggregate(double t)
        {
            int framesLastSecond = 0;
            for (int i = 0; i < windowCount; i++)
            {
                Frame f = window[(windowHead + i) % window.Length];
                if (f.T > t - 1.0 + 1e-7) framesLastSecond++;
                sortBuffer[i] = f.Ms;
            }
            FpsSwapChains.Aggregate(sortBuffer, windowCount, framesLastSecond, t - window[windowHead].T,
                out readings.Fps, out readings.Low1, out readings.Low01);
        }

        internal static bool SelfTestAggregation(out string note)
        {
            var engine = new FpsEngine();
            for (int i = 0; i < 2400; i++)
            {
                double t = i / 240.0;
                double ms = 1000.0 / 240.0 + (i % 480 == 0 ? 8 : 0);
                engine.Push(t, ms);
            }
            bool ok = engine.Fps >= 200 && engine.Fps <= 280 && engine.Low1 > 0 && engine.Low01 > 0
                && engine.FrameTime > 0 && engine.windowCount > 0 && engine.windowCount < 1300;
            note = "fps=" + engine.Fps.ToString("0.0", CultureInfo.InvariantCulture)
                + " low=" + engine.Low1.ToString("0.0", CultureInfo.InvariantCulture)
                + " low01=" + engine.Low01.ToString("0.0", CultureInfo.InvariantCulture)
                + " window=" + engine.windowCount;
            engine.Dispose();
            return ok;
        }
    }
}
