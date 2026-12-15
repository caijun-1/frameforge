using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace FrameForge.Sys
{
    /// <summary>一局游戏的性能记录,对应「战绩」页和退出游戏后的报告卡。</summary>
    public sealed class SessionRecord
    {
        public string Id = "";
        public string Exe = "";
        public string Title = "";
        /// <summary>exe 全路径,读程序图标用;老记录没有这个字段时按进程名现找。</summary>
        public string ExePath = "";
        public DateTime Start;
        public DateTime End;
        public int Seconds;

        public double FpsAvg;
        public double FpsMax;
        public double FpsMin;
        public double Low1;
        public double Low01;
        public int StutterCount;
        public double CpuAvg = -1;
        public double CpuMax = -1;
        public double GpuAvg = -1;
        public double GpuMax = -1;
        public bool GpuSystemScope;
        public bool VramSystemScope;
        public double GpuTempAvg = -1;
        public double GpuTempMax = -1;
        public double RamAvg;      // MB
        public double RamMax;      // MB
        public double VramMax = -1; // MB; -1 = no sample
        public double Power;       // 平均整机功耗估算 W

        // 本局帧率曲线:每 FpsStep 秒一个采样点,报告卡里画折线图用。
        public double[] FpsSeries = new double[0];
        public int FpsStep = 4;
        // 新档案：每个桶实际覆盖的 4 秒采样单元数。0 代表无数据；旧档没有这个字段。
        public int[] FpsObserved = new int[0];

        public double Wh { get { return Power * Seconds / 3600.0; } }
        /// <summary>按中国电网约 0.581 kg CO₂/kWh 估算,和游戏加加的算法口径接近。</summary>
        public double Co2 { get { return Wh * 0.581; } }

        public string Duration
        {
            get
            {
                int s = Seconds;
                int h = s / 3600;
                int m = (s % 3600) / 60;
                if (h > 0) return h + "h " + m + "m";
                return m + "m " + (s % 60) + "s";
            }
        }

        /// <summary>
        /// 展示用名字:存档里已经识别出游戏名就直接用;旧记录或识别失败时存的是进程名,
        /// 再用内置库重认一次,保证报告和历史战绩看到的是同一个名字。
        /// </summary>
        public string DisplayName
        {
            get
            {
                string t = Title == null ? "" : Title.Trim();
                if (t.Length == 0) t = Exe == null ? "" : Exe;
                if (Exe != null && Exe.Length > 0 && LooksLikeProcess(t, Exe))
                {
                    string g = GameDb.Title(Exe);
                    if (g.Length > 0 && !LooksLikeProcess(g, Exe)) return g;
                }
                return t;
            }
        }

        private static bool LooksLikeProcess(string name, string exe)
        {
            string a = Strip(name);
            string b = Strip(exe);
            return b.Length > 0 && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        }

        private static string Strip(string s)
        {
            if (s == null) return "";
            string t = s.Trim();
            if (t.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                t = t.Substring(0, t.Length - 4);
            return t.Trim();
        }

        /// <summary>读程序图标用的 exe 路径:存档里有就用,老记录按进程名现找。</summary>
        public string IconPath
        {
            get
            {
                if (ExePath != null && ExePath.Length > 0 && File.Exists(ExePath)) return ExePath;
                return Exe != null && Exe.Length > 0 ? GameDb.PathFor(Exe) : "";
            }
        }

        public string Serialize()
        {
            var sb = new StringBuilder();
            sb.Append(Id).Append('|');
            sb.Append(Start.Ticks.ToString(CultureInfo.InvariantCulture)).Append('|');
            sb.Append(Seconds.ToString(CultureInfo.InvariantCulture)).Append('|');
            sb.Append(Safe(Exe)).Append('|');
            sb.Append(Safe(Title)).Append('|');
            sb.Append(N(FpsAvg)).Append('|').Append(N(FpsMax)).Append('|').Append(N(FpsMin)).Append('|').Append(N(Low1)).Append('|');
            sb.Append(N(CpuAvg)).Append('|').Append(N(CpuMax)).Append('|');
            sb.Append(N(GpuAvg)).Append('|').Append(N(GpuMax)).Append('|');
            sb.Append(N(GpuTempAvg)).Append('|').Append(N(GpuTempMax)).Append('|');
            sb.Append(N(RamAvg)).Append('|').Append(N(RamMax)).Append('|').Append(N(VramMax)).Append('|');
            sb.Append(N(Power)).Append('|');
            sb.Append(FpsStep.ToString(CultureInfo.InvariantCulture)).Append('|');
            for (int i = 0; i < FpsSeries.Length; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append(FpsSeries[i].ToString("0.#", CultureInfo.InvariantCulture));
            }
            sb.Append('|').Append(Safe(ExePath));
            sb.Append('|').Append(N(Low01)).Append('|').Append(StutterCount.ToString(CultureInfo.InvariantCulture));
            sb.Append('|');
            if (FpsObserved != null && FpsObserved.Length == FpsSeries.Length && FpsObserved.Length > 0)
            {
                for (int i = 0; i < FpsObserved.Length; i++)
                {
                    if (i > 0) sb.Append(',');
                    sb.Append(FpsObserved[i].ToString(CultureInfo.InvariantCulture));
                }
            }
            sb.Append('|').Append(GpuSystemScope ? '1' : '0').Append('|').Append(VramSystemScope ? '1' : '0');
            return sb.ToString();
        }

        public static SessionRecord Parse(string line)
        {
            if (line == null) return null;
            string[] p = line.Split('|');
            if (p.Length < 18) return null;
            try
            {
                var r = new SessionRecord();
                r.Id = p[0];
                long ticks;
                if (!long.TryParse(p[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out ticks)) return null;
                r.Start = new DateTime(ticks);
                r.Seconds = I(p[2]);
                r.End = r.Start.AddSeconds(r.Seconds);
                r.Exe = p[3];
                r.Title = p[4];
                r.FpsAvg = D(p[5]); r.FpsMax = D(p[6]); r.FpsMin = D(p[7]); r.Low1 = D(p[8]);
                r.CpuAvg = D(p[9]); r.CpuMax = D(p[10]);
                r.GpuAvg = D(p[11]); r.GpuMax = D(p[12]);
                r.GpuTempAvg = D(p[13]); r.GpuTempMax = D(p[14]);
                r.RamAvg = D(p[15]); r.RamMax = D(p[16]); r.VramMax = D(p[17]);
                if (p.Length > 18) r.Power = D(p[18]);
                if (p.Length > 19) r.FpsStep = I(p[19]);
                if (r.FpsStep <= 0) r.FpsStep = 4;
                if (p.Length > 20 && p[20].Length > 0)
                {
                    string[] parts = p[20].Split(',');
                    r.FpsSeries = new double[parts.Length];
                    for (int i = 0; i < parts.Length; i++) r.FpsSeries[i] = D(parts[i]);
                }
                if (p.Length > 21) r.ExePath = p[21];
                if (p.Length > 22) r.Low01 = D(p[22]);
                if (p.Length > 23) r.StutterCount = I(p[23]);
                if (p.Length > 24 && p[24].Length > 0)
                {
                    string[] counts = p[24].Split(',');
                    if (counts.Length == r.FpsSeries.Length)
                    {
                        r.FpsObserved = new int[counts.Length];
                        for (int i = 0; i < counts.Length; i++) r.FpsObserved[i] = I(counts[i]);
                    }
                }
                if (p.Length > 25) r.GpuSystemScope = p[25] == "1";
                if (p.Length > 26) r.VramSystemScope = p[26] == "1";
                if (r.Title.Length == 0) r.Title = r.Exe;
                return r;
            }
            catch { return null; }
        }

        private static string Safe(string s)
        {
            if (s == null) return "";
            return s.Replace('|', '/').Replace('\r', ' ').Replace('\n', ' ');
        }

        private static string N(double v)
        {
            return v.ToString("0.##", CultureInfo.InvariantCulture);
        }

        private static int I(string s)
        {
            int v;
            return int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out v) ? v : 0;
        }

        private static double D(string s)
        {
            double v;
            return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v) ? v : 0;
        }
    }

    /// <summary>战绩存储:一行一局,放在 %LOCALAPPDATA%\FrameForge\sessions.dat。</summary>
    public sealed class SessionStore
    {
        public const int MaxRecords = 300;

        public static string FilePath { get { return Path.Combine(Settings.Dir, "sessions.dat"); } }

        private readonly List<SessionRecord> all = new List<SessionRecord>();
        public List<SessionRecord> All { get { return all; } }

        public void Load()
        {
            all.Clear();
            try
            {
                if (!File.Exists(FilePath)) return;
                foreach (string raw in File.ReadAllLines(FilePath, Encoding.UTF8))
                {
                    string line = raw.Trim();
                    if (line.Length == 0 || line.StartsWith("#")) continue;
                    SessionRecord r = SessionRecord.Parse(line);
                    // 旧版本把 BattlEye Launcher 这类反作弊组件误判成游戏记了下来,
                    // 读取时直接丢掉,不用等用户手动删。
                    if (r != null && !GameDb.AntiCheatName(r.Exe)) all.Add(r);
                }
            }
            catch (Exception ex) { Log.Write("sessions load: " + ex.Message); }
            Sort();
        }

        public void Add(SessionRecord r)
        {
            if (r == null) return;
            all.Insert(0, r);
            Sort();
            while (all.Count > MaxRecords) all.RemoveAt(all.Count - 1);
            Save();
        }

        public void Remove(string id)
        {
            for (int i = all.Count - 1; i >= 0; i--)
                if (all[i].Id == id) all.RemoveAt(i);
            Save();
        }

        public void Clear()
        {
            all.Clear();
            Save();
        }

        public SessionRecord Find(string id)
        {
            for (int i = 0; i < all.Count; i++) if (all[i].Id == id) return all[i];
            return null;
        }

        public SessionBaseline BaselineFor(string exe, string excludeId, int maxRecent)
        {
            // Compatibility for callers using old pathless archives.
            return Baseline(exe, "", "", excludeId, maxRecent);
        }

        public SessionBaseline BaselineFor(SessionRecord r, int maxRecent)
        {
            return r == null ? new SessionBaseline() : Baseline(r.Exe, r.ExePath, r.Title, r.Id, maxRecent);
        }

        private SessionBaseline Baseline(string exe, string path, string title, string excludeId, int maxRecent)
        {
            var b = new SessionBaseline();
            if (string.IsNullOrEmpty(exe) || maxRecent <= 0) return b;
            string target = NormalizeExe(exe);
            string identity = GameIdentity.FullPath(path);
            if (target.Length == 0) return b;

            double fpsSum = 0, lowSum = 0, tempSum = 0, stutterSum = 0;
            int fpsN = 0, lowN = 0, tempN = 0;
            for (int i = 0; i < all.Count && b.Count < maxRecent; i++)
            {
                SessionRecord r = all[i];
                if (r == null) continue;
                if (!string.IsNullOrEmpty(excludeId) && r.Id == excludeId) continue;
                if (r.Seconds < 60) continue;
                if (!string.Equals(NormalizeExe(r.Exe), target, StringComparison.OrdinalIgnoreCase)) continue;
                string candidate = GameIdentity.FullPath(r.ExePath);
                if (identity.Length > 0)
                {
                    if (identity != candidate) continue;
                }
                else if (candidate.Length > 0 || (!string.IsNullOrEmpty(title)
                    && !string.Equals(title, r.Title, StringComparison.OrdinalIgnoreCase))) continue;

                b.Count++;
                if (r.FpsAvg > 0) { fpsSum += r.FpsAvg; fpsN++; }
                if (r.Low1 > 0) { lowSum += r.Low1; lowN++; }
                if (r.GpuTempAvg > 0) { tempSum += r.GpuTempAvg; tempN++; }
                stutterSum += r.StutterCount;
            }
            if (fpsN > 0) b.AvgFps = fpsSum / fpsN;
            if (lowN > 0) b.AvgLow1 = lowSum / lowN;
            if (tempN > 0) b.AvgTemp = tempSum / tempN;
            if (b.Count > 0) b.AvgStutters = stutterSum / b.Count;
            return b;
        }

        private static string NormalizeExe(string exe)
        {
            if (string.IsNullOrEmpty(exe)) return "";
            string s = exe.Trim();
            if (s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                s = s.Substring(0, s.Length - 4);
            return s;
        }

        private void Sort()
        {
            all.Sort(delegate(SessionRecord a, SessionRecord b) { return b.Start.CompareTo(a.Start); });
        }

        public void Save()
        {
            try
            {
                if (!Directory.Exists(Settings.Dir)) Directory.CreateDirectory(Settings.Dir);
                var sb = new StringBuilder();
                sb.AppendLine("# FrameForge 战绩记录,一行一局,可直接删除");
                for (int i = 0; i < all.Count; i++) sb.AppendLine(all[i].Serialize());
                SafeFile.WriteAllText(FilePath, sb.ToString(), new UTF8Encoding(false));
            }
            catch (Exception ex) { Log.Write("sessions save: " + ex.Message); }
        }

        /// <summary>导出成 CSV,方便在 Excel 里回看。</summary>
        public void Export(string path)
        {
            var sb = new StringBuilder();
            sb.AppendLine("game,exe,start,seconds,fps_avg,fps_max,fps_min,fps_1low,cpu_avg,cpu_max,gpu_avg,gpu_max,gpu_temp_avg,gpu_temp_max,ram_avg_mb,ram_max_mb,vram_max_mb,power_w,wh,co2_g,fps_series,fps_01low,stutters,fps_series_step_s,fps_series_observed_4s,gpu_scope,vram_scope");
            for (int i = 0; i < all.Count; i++)
            {
                SessionRecord r = all[i];
                sb.Append(Csv(r.Title)).Append(',').Append(Csv(r.Exe)).Append(',')
                  .Append(r.Start.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)).Append(',')
                  .Append(r.Seconds).Append(',')
                  .Append(N(r.FpsAvg)).Append(',').Append(N(r.FpsMax)).Append(',').Append(N(r.FpsMin)).Append(',').Append(N(r.Low1)).Append(',')
                  .Append(Sensor(r.CpuAvg)).Append(',').Append(Sensor(r.CpuMax)).Append(',')
                  .Append(Sensor(r.GpuAvg)).Append(',').Append(Sensor(r.GpuMax)).Append(',')
                  .Append(Sensor(r.GpuTempAvg)).Append(',').Append(Sensor(r.GpuTempMax)).Append(',')
                  .Append(N(r.RamAvg)).Append(',').Append(N(r.RamMax)).Append(',').Append(Sensor(r.VramMax)).Append(',')
                  .Append(N(r.Power)).Append(',').Append(N(r.Wh)).Append(',').Append(N(r.Co2)).Append(',')
                  .Append(Csv(SeriesText(r.FpsSeries))).Append(',')
                  .Append(N(r.Low01)).Append(',').Append(r.StutterCount).Append(',')
                  .Append(r.FpsStep).Append(',');
                for (int j = 0; j < r.FpsObserved.Length; j++)
                {
                    if (j > 0) sb.Append(';');
                    sb.Append(r.FpsObserved[j].ToString(CultureInfo.InvariantCulture));
                }
                sb.Append(',').Append(r.GpuAvg < 0 ? "" : r.GpuSystemScope ? "system_busiest_engine" : "adapter")
                    .Append(',').Append(r.VramMax < 0 ? "" : r.VramSystemScope ? "all_adapters" : "adapter");
                sb.AppendLine();
            }
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(true));
        }

        private static string Sensor(double v) { return v >= 0 ? N(v) : ""; }

        private static string SeriesText(double[] series)
        {
            if (series == null || series.Length == 0) return "";
            var sb = new StringBuilder();
            for (int i = 0; i < series.Length; i++)
            {
                if (i > 0) sb.Append(';');
                sb.Append(series[i].ToString("0.#", CultureInfo.InvariantCulture));
            }
            return sb.ToString();
        }

        private static string Csv(string s)
        {
            if (s == null) return "";
            if (s.IndexOf(',') < 0 && s.IndexOf('"') < 0 && s.IndexOf('\r') < 0 && s.IndexOf('\n') < 0) return s;
            return "\"" + s.Replace("\"", "\"\"") + "\"";
        }

        private static string N(double v)
        {
            return v.ToString("0.##", CultureInfo.InvariantCulture);
        }
    }

    public class SessionBaseline
    {
        public int Count;
        public double AvgFps;
        public double AvgLow1;
        public double AvgTemp;
        public double AvgStutters;
    }

    /// <summary>把每秒采样攒成一局:检测到游戏开始计时,进程退出后完成记录并触发回调。</summary>
    public sealed class SessionTracker
    {
        private readonly SessionStore store;
        private int pid = -1;
        private string exe = "";
        private string title = "";
        private string exePath = "";
        private DateTime start;

        private double fpsSum, fpsMax, fpsMin;
        private int fpsN;
        private double lowSum;
        private int lowN;
        private double low01Sum;
        private int low01N;
        private int stutterCount, lastStutterCount;
        private long lastStutterEpoch;
        private double cpuSum, cpuMax, gpuSum, gpuMax, gpuSystemSum, gpuSystemMax;
        private int cpuN, gpuN, gpuSystemN;
        private double tempSum, tempMax;
        private int tempN;
        private double ramSum, ramMax, vramMax, vramSystemMax;
        private int ramN;
        private double powerSum;
        private int powerN;

        private readonly SessionTimeline timeline = new SessionTimeline();
        // 最近一次确认"游戏还在"的时刻,给检测抖动留宽限。
        private DateTime lastSeenAt = DateTime.MinValue;

        public event Action<SessionRecord> Completed;

        /// <summary>短于该秒数的对局不记录。</summary>
        public int MinSeconds = 30;

        public SessionTracker(SessionStore store)
        {
            this.store = store;
        }

        public bool Active { get { return pid > 0; } }
        public string Title { get { return title.Length > 0 ? title : exe; } }
        public int GamePid { get { return pid; } }
        public TimeSpan Elapsed { get { return pid > 0 ? DateTime.Now - start : TimeSpan.Zero; } }

        public void Feed(SysSample s, double fps, double low1)
        {
            Feed(s, fps, low1, -1, 0);
        }

        public void Feed(SysSample s, double fps, double low1, double low01, int stutterCount, long stutterEpoch = 0)
        {
            FeedAt(s, fps, low1, low01, stutterCount, DateTime.Now, stutterEpoch);
        }

        internal void FeedAt(SysSample s, double fps, double low1, double low01, int stutterCount, DateTime now, long stutterEpoch = 0)
        {
            if (s == null) return;

            if (s.GamePid > 0)
            {
                lastSeenAt = now;
                if (pid != s.GamePid)
                {
                    Finish(now);
                    Begin(s, now);
                }
                else if (s.GameTitle.Length > 0)
                {
                    title = s.GameTitle;
                    exe = s.GameName.Length > 0 ? s.GameName : exe;
                }
            }
            else
            {
                // 切全屏、UAC 弹窗、启动器抢焦点都会让检测短暂掉成"没有游戏"。
                // 以前一掉就结算,一局会被拆成两段、帧率曲线也跟着重来;
                // 这里留 3 秒宽限,同一个进程回来就继续算同一局。
                if (pid > 0 && (now - lastSeenAt).TotalSeconds >= 3) Finish(now);
                return;
            }

            if (fps > 0)
            {
                fpsSum += fps;
                fpsN++;
                if (now - start > TimeSpan.FromSeconds(3))
                {
                    if (fps > fpsMax) fpsMax = fps;
                    if (fpsMin <= 0 || fps < fpsMin) fpsMin = fps;
                }
                timeline.Feed((now - start).TotalSeconds, fps);
            }
            if (low1 > 0) { lowSum += low1; lowN++; }
            if (low01 > 0) { low01Sum += low01; low01N++; }
            if (stutterCount >= 0 && stutterEpoch >= lastStutterEpoch)
            {
                int prior = stutterEpoch == lastStutterEpoch ? lastStutterCount : 0;
                int delta = Math.Max(0, stutterCount - prior);
                this.stutterCount += Math.Min(delta, int.MaxValue - this.stutterCount);
                lastStutterCount = Math.Max(prior, stutterCount);
                lastStutterEpoch = stutterEpoch;
            }

            if (s.Cpu >= 0) { cpuSum += s.Cpu; if (s.Cpu > cpuMax) cpuMax = s.Cpu; cpuN++; }
            if (s.Gpu >= 0)
            {
                if (s.GpuFromWindows)
                {
                    gpuSystemSum += s.Gpu;
                    gpuSystemMax = Math.Max(gpuSystemMax, s.Gpu);
                    gpuSystemN++;
                }
                else { gpuSum += s.Gpu; gpuMax = Math.Max(gpuMax, s.Gpu); gpuN++; }
            }

            if (s.GpuTemp >= 0) { tempSum += s.GpuTemp; if (s.GpuTemp > tempMax) tempMax = s.GpuTemp; tempN++; }

            if (s.RamUsed > 0)
            {
                double mb = s.RamUsed / 1048576.0;
                ramSum += mb;
                if (mb > ramMax) ramMax = mb;
                ramN++;
            }
            if (s.VramKnown)
            {
                double vram = s.VramUsed / 1048576.0;
                if (s.VramAllAdapters) vramSystemMax = Math.Max(vramSystemMax, vram);
                else vramMax = Math.Max(vramMax, vram);
            }

            if (s.GpuPower > 0) { powerSum += s.GpuPower; powerN++; }
        }

        /// <summary>应用退出前把当前这局也存下来。</summary>
        public void Flush()
        {
            Finish(DateTime.Now);
        }

        private void Begin(SysSample s, DateTime now)
        {
            pid = s.GamePid;
            exe = s.GameName;
            title = s.GameTitle.Length > 0 ? s.GameTitle : GameDb.Title(pid, exe);
            // 进程还活着时先记下路径,退出后就能靠它读出游戏图标。
            exePath = GameDb.PathOf(pid);
            // Never assign another process/install's image path from a name lookup.
            ResetAt(now);
        }

        // Fixtures bypass native process discovery and a disk-backed SessionStore.
        internal void StartFixture(SysSample s, DateTime now)
        {
            if (store != null) throw new InvalidOperationException("session fixture requires no store");
            pid = s.GamePid;
            exe = s.GameName;
            title = s.GameTitle;
            exePath = "";
            ResetAt(now);
        }

        internal void EndFixture(DateTime now)
        {
            if (store != null) throw new InvalidOperationException("session fixture requires no store");
            Finish(now);
        }

        private void ResetAt(DateTime now)
        {
            start = now;
            lastSeenAt = now;
            fpsSum = fpsMax = fpsMin = 0; fpsN = 0;
            lowSum = 0; lowN = 0;
            low01Sum = 0; low01N = 0;
            stutterCount = lastStutterCount = 0;
            lastStutterEpoch = long.MinValue;
            cpuSum = cpuMax = gpuSum = gpuMax = gpuSystemSum = gpuSystemMax = 0; cpuN = gpuN = gpuSystemN = 0;
            tempSum = tempMax = 0; tempN = 0;
            ramSum = ramMax = 0; ramN = 0;
            vramMax = vramSystemMax = -1;
            powerSum = 0; powerN = 0;
            timeline.Reset();
        }

        private void Finish(DateTime now)
        {
            if (pid <= 0) return;
            int sec = (int)Math.Round((now - start).TotalSeconds);
            int min = MinSeconds;

            var r = new SessionRecord();
            r.Id = start.Ticks.ToString(CultureInfo.InvariantCulture);
            r.Exe = exe;
            r.Title = title.Length > 0 ? title : GameDb.Title(exe);
            r.ExePath = exePath;
            r.Start = start;
            r.Seconds = sec;
            r.End = now;
            if (fpsN > 0) r.FpsAvg = fpsSum / fpsN;
            r.FpsMax = fpsMax;
            r.FpsMin = fpsMin;
            if (lowN > 0) r.Low1 = lowSum / lowN;
            if (low01N > 0) r.Low01 = low01Sum / low01N;
            r.StutterCount = stutterCount;
            if (cpuN > 0) { r.CpuAvg = cpuSum / cpuN; r.CpuMax = cpuMax; }
            if (gpuN > 0) { r.GpuAvg = gpuSum / gpuN; r.GpuMax = gpuMax; }
            else if (gpuSystemN > 0)
            {
                r.GpuAvg = gpuSystemSum / gpuSystemN;
                r.GpuMax = gpuSystemMax;
                r.GpuSystemScope = true;
            }
            if (tempN > 0) { r.GpuTempAvg = tempSum / tempN; r.GpuTempMax = tempMax; }
            if (ramN > 0) r.RamAvg = ramSum / ramN;
            r.RamMax = ramMax;
            r.VramSystemScope = vramMax < 0 && vramSystemMax >= 0;
            r.VramMax = r.VramSystemScope ? vramSystemMax : vramMax;
            double cpuEstimate = Math.Max(0, r.CpuAvg);
            if (powerN > 0) r.Power = powerSum / powerN + 20 + 0.55 * cpuEstimate + 25;
            else r.Power = 20 + 0.55 * cpuEstimate + 60;
            timeline.Finish(r);

            pid = -1;
            exePath = "";
            Action<SessionRecord> cb = Completed;
            if (sec >= min)
            {
                if (store != null) store.Add(r);
                if (cb != null)
                {
                    try { cb(r); }
                    catch (Exception ex) { Log.Write("session complete: " + ex.Message); }
                }
            }
        }
    }
}