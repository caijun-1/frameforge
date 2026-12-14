using System;
using System.Globalization;

namespace FrameForge.Sys
{
    /// <summary>
    /// 一个 PresentMon --process_id / --v1_metrics 读取线程独享一个实例。
    /// 地址只是进程内的交换链标识，并不能直接告诉我们哪个窗口是主画面。
    /// 选举只看各链最近的活跃度，统计和波形只收被选中的那条链。
    /// </summary>
    internal sealed class FpsSwapChains
    {
        private sealed class Chain
        {
            internal ulong Address;
            internal double Last = -1;
            internal int Presents;
            internal int Visible;
        }

        private readonly int targetPid;
        private int pidCol = -1, chainCol = -1, timeCol = -1, msCol = -1, droppedCol = -1, lastCol;
        // 限制频繁重建交换链时的状态量；正常游戏通常只有一两条。
        private readonly Chain[] chains = new Chain[16];
        private Chain primary, challenger, confirmed, published;
        private bool applicationFirst;
        private double roundStart = -1, lastPublished = -1;

        internal FpsSwapChains(int targetPid)
        {
            this.targetPid = targetPid;
        }

        internal bool TryAccept(string csvLine, out double t, out double ms, out bool changed)
        {
            t = ms = 0;
            changed = false;
            if (string.IsNullOrEmpty(csvLine)) return false;
            if (csvLine.IndexOf("TimeInSeconds", StringComparison.OrdinalIgnoreCase) >= 0
                && ReadHeader(csvLine)) return false;
            if (timeCol < 0 || msCol < 0) return false;

            // 旧表头缺少 PID 时依赖命令行的 --process_id；缺少地址时保留单链模式。
            // OpenGL / Vulkan 可能明确给 0，不能因此丢掉整场。列存在但数据损坏则跳过。
            ulong address = 0;
            bool dropped = false;
            int cursor = 0;
            for (int i = 0; i <= lastCol; i++)
            {
                int start, end;
                if (!Field(csvLine, ref cursor, out start, out end)) return false;
                // PresentMon 2.6 的 v1 CSV 不给可执行文件名加引号。若文件名本身带逗号，
                // 跳过剩下的文件名再读 PID，而非把文件名的后半段当作另一列。
                if (i == 0 && applicationFirst && csvLine[0] != '"' && cursor < csvLine.Length
                    && (end - start < 4 || string.Compare(csvLine, end - 4, ".exe", 0, 4,
                        StringComparison.OrdinalIgnoreCase) != 0))
                {
                    int suffix = csvLine.IndexOf(".exe,", cursor, StringComparison.OrdinalIgnoreCase);
                    if (suffix >= 0) cursor = suffix + 5;
                }
                if (i == timeCol || i == msCol)
                {
                    double value;
                    if (!double.TryParse(csvLine.Substring(start, end - start), NumberStyles.Float,
                        CultureInfo.InvariantCulture, out value)) return false;
                    if (i == timeCol) t = value; else ms = value;
                }
                else if (i == pidCol)
                {
                    int pid;
                    if (!int.TryParse(csvLine.Substring(start, end - start), NumberStyles.None,
                        CultureInfo.InvariantCulture, out pid) || pid != targetPid) return false;
                }
                else if (i == chainCol)
                {
                    bool hex = end - start > 2 && csvLine[start] == '0'
                        && (csvLine[start + 1] == 'x' || csvLine[start + 1] == 'X');
                    if (hex) start += 2;
                    if (!ulong.TryParse(csvLine.Substring(start, end - start),
                        hex ? NumberStyles.AllowHexSpecifier : NumberStyles.None,
                        CultureInfo.InvariantCulture, out address)) return false;
                }
                else if (i == droppedCol) dropped = end - start == 1 && csvLine[start] == '1';
            }
            if (!(t >= 0 && t < double.MaxValue && ms > 0 && ms <= 5000)) return false;

            Chain row = Find(address);
            if (t <= row.Last) return false; // 同链时间倒退或重复，不能倒灌进有序环形队列。
            if (roundStart < 0) roundStart = t;
            if (t - roundStart >= 0.25 - 1e-7) Elect(t);
            // 必须等候选链在下一轮确实又提交一帧，再交接。否则跨轮边界的
            // 瞬时弹窗可能刚好连赢两轮、随即消失，留下没有任何帧的“主链”。
            // 主链静默则允许持续出帧的低频菜单直接接管，不要求它达到最低帧率。
            if (primary == null || (primary != row && (row == confirmed || t - primary.Last > 5.0
                || (t - primary.Last >= 0.8 && row.Last > primary.Last))))
            {
                primary = row;
                challenger = confirmed = null;
            }
            row.Last = t;
            row.Presents++;
            if (!dropped) row.Visible++;
            if (row != primary) return false;

            // 切链或整个五秒窗口已过期时，第一行前必须连同旧图表一起清空。
            changed = published != null && (row != published || t - lastPublished > 5.0);
            published = row;
            lastPublished = t;
            return true;
        }

        private Chain Find(ulong address)
        {
            int oldest = -1;
            for (int i = 0; i < chains.Length; i++)
            {
                Chain entry = chains[i];
                if (entry == null) { oldest = i; break; }
                if (entry.Address == address) return entry;
                if (entry != primary && (oldest < 0 || entry.Last < chains[oldest].Last)) oldest = i;
            }
            return chains[oldest] = new Chain { Address = address };
        }

        private void Elect(double t)
        {
            // 只用 Dropped 作为选择主画面的线索；选定后仍按所有 Present 统计，
            // 不是仅统计扫描到屏幕的帧。若无显示信息，则比较实际提交量。
            Chain best = primary;
            bool anyVisible = false;
            for (int i = 0; i < chains.Length && chains[i] != null; i++)
                if (chains[i].Visible > 0) anyVisible = true;
            int incumbent = anyVisible ? primary.Visible : primary.Presents;
            int score = incumbent;
            for (int i = 0; i < chains.Length && chains[i] != null; i++)
            {
                Chain c = chains[i];
                int value = anyVisible ? c.Visible : c.Presents;
                if (value > score && t - c.Last <= 0.4) { best = c; score = value; }
                c.Presents = c.Visible = 0;
            }

            // 至少连续两轮领先 20% 且每轮领先两帧；同频、偶发弹窗和短暂卡顿不抢主链。
            if (best != primary && score >= incumbent * 1.2 && score >= incumbent + 2)
            {
                confirmed = best == challenger ? best : null;
                challenger = best;
            }
            else challenger = confirmed = null;
            roundStart = t;
        }

        // 仅表头做一次切分，取列时兼容引号、BOM、大小写和旧版帧时间列名。
        private bool ReadHeader(string line)
        {
            string[] cols = line.Split(',');
            for (int i = 0; i < cols.Length; i++) cols[i] = cols[i].Trim().TrimStart('\uFEFF').Trim('"').Trim();
            int time = Column(cols, "TimeInSeconds");
            if (time < 0) return false;
            timeCol = time;
            msCol = Column(cols, "MsBetweenPresents");
            if (msCol < 0) msCol = Column(cols, "MsBetweenDisplayChange");
            pidCol = Column(cols, "ProcessID");
            chainCol = Column(cols, "SwapChainAddress");
            droppedCol = Column(cols, "Dropped");
            applicationFirst = Column(cols, "Application") == 0 && pidCol == 1 && chainCol == 2;
            lastCol = Math.Max(Math.Max(timeCol, msCol), Math.Max(Math.Max(pidCol, chainCol), droppedCol));
            // 新的表头可能改变了列语义；保留 published 以通知外层重置。
            Array.Clear(chains, 0, chains.Length);
            primary = challenger = confirmed = null;
            roundStart = -1;
            return true;
        }

        private static int Column(string[] cols, string key)
        {
            for (int i = 0; i < cols.Length; i++)
                if (string.Equals(cols[i], key, StringComparison.OrdinalIgnoreCase)) return i;
            return -1;
        }

        // 每帧只取所需列，不 Split 整行。应用名可含逗号及转义双引号。
        private static bool Field(string line, ref int cursor, out int start, out int end)
        {
            start = end = cursor;
            if (cursor >= line.Length) return false;
            bool quoted = false;
            while (cursor < line.Length)
            {
                char c = line[cursor];
                if (c == '"') quoted = !quoted;
                else if (c == ',' && !quoted) break;
                cursor++;
            }
            if (quoted) return false;
            end = cursor++;
            while (start < end && char.IsWhiteSpace(line[start])) start++;
            while (end > start && char.IsWhiteSpace(line[end - 1])) end--;
            if (end - start >= 2 && line[start] == '"' && line[end - 1] == '"') { start++; end--; }
            return true;
        }

        // 输入是可复用的排序缓冲区，不改变按时间排列的五秒原始环。
        // 整秒按 (t-1,t] 数帧；预热期间 n 个时间点只有 n-1 个时间间隔。
        internal static void Aggregate(double[] unsortedMs, int count, int framesLastSecond, double span,
            out double fps, out double low1, out double low01)
        {
            fps = low1 = low01 = -1;
            if (count <= 0) return;
            if (span >= 1.0 - 1e-7) fps = framesLastSecond;
            else if (count > 1 && span > 0.05) fps = (count - 1) / span;
            else
            {
                double sum = 0;
                for (int i = 0; i < count; i++) sum += unsortedMs[i];
                if (sum > 0) fps = 1000.0 * count / sum;
            }
            Array.Sort(unsortedMs, 0, count);
            // nearest-rank: ceil(.99*n)-1 = n-1-floor(n/100)；0.1% 同理。
            // 少于 1000 个样本时 P99.9 不能跳过唯一的长帧。
            double p99 = unsortedMs[count - 1 - count / 100];
            double p999 = unsortedMs[count - 1 - count / 1000];
            if (p99 > 0) low1 = 1000.0 / p99;
            if (p999 > 0) low01 = 1000.0 / p999;
        }

        internal static bool SelfTest(out string detail)
        {
            var stream = new FpsSwapChains(42);
            double t, ms;
            bool reset;
            detail = "CSV header / PID / swap-chain / stale record";
            const string header = "\uFEFF\"Application\",ProcessID,SwapChainAddress,Dropped,TimeInSeconds,msBetweenPresents";
            if (stream.TryAccept(header, out t, out ms, out reset)
                || stream.TryAccept("x,421,0x1,0,0.01,10", out t, out ms, out reset)
                || stream.TryAccept("x,42,0x,0,0.01,10", out t, out ms, out reset)
                || stream.TryAccept("x,42,0x1,0,NaN,10", out t, out ms, out reset)
                || stream.TryAccept("x,42,0x1,0,0.1,NaN", out t, out ms, out reset)) return false;

            // 副链先出现，并和主链交错；统计切换后最后一秒只能有 60 帧。
            int accepted = 0, switched = 0;
            for (int i = 0; i < 180; i++)
            {
                string stamp = (i / 60.0).ToString("F7", CultureInfo.InvariantCulture);
                if ((i & 1) == 0 && stream.TryAccept("x,42,0x2,0," + stamp + ",33.333",
                    out t, out ms, out reset) && i >= 60) return false;
                if (stream.TryAccept("\"g,\"\"ame.exe\",42,0x0001,0," + stamp + ",16.6667",
                    out t, out ms, out reset))
                {
                    if (reset) switched++;
                    if (i >= 120) accepted++;
                }
                // 200ms 的高频副窗口从 2.15s 出现，恰好跨过 2.25s 的选举边界。
                if (i >= 129 && i < 141)
                    for (int j = 0; j < 4; j++)
                    {
                        double burst = i / 60.0 + j / 240.0;
                        if (stream.TryAccept("pop,42,3,0," + burst.ToString("F7", CultureInfo.InvariantCulture)
                            + ",4.1667", out t, out ms, out reset)) return false;
                    }
            }
            detail = "60+30=" + accepted + ", switches=" + switched;
            if (accepted != 60 || switched != 1
                || stream.TryAccept("x,42,1,0,2.9,12", out t, out ms, out reset)) return false;

            detail = "main chain disappears / five-second gap";
            bool moved = false;
            for (int i = 0; i < 36; i++)
            {
                string stamp = (3 + i / 30.0).ToString("F7", CultureInfo.InvariantCulture);
                if (stream.TryAccept("x,42,2,0," + stamp + ",33.333", out t, out ms, out reset) && reset)
                    moved = true;
            }
            if (!moved || !stream.TryAccept("x,42,2,0,12.0,33.333", out t, out ms, out reset) || !reset)
                return false;

            detail = "low-rate replacement / unquoted application name";
            if (stream.TryAccept("menu,42,3,0,12.5,500", out t, out ms, out reset)
                || !stream.TryAccept("menu,part.exe,42,3,0,13.0,500", out t, out ms, out reset) || !reset)
                return false;

            detail = "zero address and legacy headers";
            stream.TryAccept("TimeInSeconds,SwapChainAddress,msBetweenPresents", out t, out ms, out reset);
            if (!stream.TryAccept("0.5,0x0,16", out t, out ms, out reset) || !reset) return false;
            stream.TryAccept("TimeInSeconds,msBetweenDisplayChange", out t, out ms, out reset);
            if (!stream.TryAccept("0.6,16", out t, out ms, out reset) || !reset || ms != 16) return false;

            double[] values = new double[300];
            for (int i = 0; i < values.Length; i++) values[i] = 1000.0 / 60.0;
            double fps, low1, low01;
            Aggregate(values, 31, 31, 0.5, out fps, out low1, out low01);
            detail = "warmup intervals";
            if (Math.Abs(fps - 60) > 0.001) return false;
            values[0] = 250;
            Aggregate(values, values.Length, accepted, 299.0 / 60.0, out fps, out low1, out low01);
            detail = string.Format(CultureInfo.InvariantCulture,
                "60+30={0:0.0}, 1%={1:0.0}, 0.1%={2:0.0}, switch/gap/PID/legacy OK", fps, low1, low01);
            return fps == 60 && Math.Abs(low1 - 60) < 0.001 && Math.Abs(low01 - 4) < 0.001;
        }
    }
}
