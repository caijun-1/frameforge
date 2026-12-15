using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace FrameForge.Sys
{
    /// <summary>同一游戏/采集代的近期连续帧率比较；没有可靠的前后样本就不显示收益。</summary>
    public sealed class PerfCompare
    {
        private const double BaseWindow = 10;
        private const double SettleDelay = 12;
        private const double PostWindow = 4;
        private const double MaxGap = 1.25;
        private const double FlatPct = 3;
        private static readonly Stopwatch Clock = Stopwatch.StartNew();

        private struct Sample
        {
            public double T, Fps, Low;
        }

        private readonly List<Sample> pre = new List<Sample>();
        private readonly List<Sample> post = new List<Sample>();
        private int pid = -1;
        private long generation;
        private bool active, invalid;
        private double start, last = double.NegativeInfinity, baseFps, baseLow;
        private string result = "";

        public bool Armed { get { return active && !invalid && result.Length == 0; } }

        public void Feed(int gamePid, long streamGeneration, bool boosting, double fps, double low)
        {
            FeedAt(gamePid, streamGeneration, boosting, fps, low, Clock.Elapsed.TotalSeconds);
        }

        private void FeedAt(int gamePid, long streamGeneration, bool boosting, double fps, double low, double t)
        {
            // 先接收进程/采集代变化和丢帧事件，再处理可用帧，避免复用无关基线。
            if (gamePid != pid || streamGeneration != generation || t < last)
            {
                Reset();
                pid = gamePid;
                generation = streamGeneration;
            }
            if (gamePid <= 0) { Reset(); return; }
            bool valid = fps > 1 && fps <= 100000;
            if (!boosting)
            {
                if (active || !valid || t - last > MaxGap) pre.Clear();
                active = invalid = false;
                result = "";
                post.Clear();
                if (valid)
                {
                    pre.Add(new Sample { T = t, Fps = fps, Low = low });
                    Trim(pre, t, BaseWindow);
                    last = t;
                }
                else last = double.NegativeInfinity;
                return;
            }

            if (!active)
            {
                active = true;
                start = t;
                result = "";
                post.Clear();
                Trim(pre, t, BaseWindow);
                invalid = !valid || !Enough(pre, t, 15, 5.0);
                if (!invalid)
                {
                    baseFps = Median(pre, true);
                    baseLow = Median(pre, false);
                }
                pre.Clear();
            }
            if (invalid) return;
            if (!valid || t - last > MaxGap)
            {
                invalid = true;
                post.Clear();
                result = "";
                return;
            }

            last = t;
            post.Add(new Sample { T = t, Fps = fps, Low = low });
            Trim(post, t, PostWindow);
            if (result.Length == 0 && t - start >= SettleDelay && Enough(post, t, 10, 3.0))
                result = Build();
        }

        public string Text() { return result; }

        public void Reset()
        {
            active = invalid = false;
            start = baseFps = baseLow = 0;
            last = double.NegativeInfinity;
            result = "";
            pre.Clear();
            post.Clear();
        }

        private static bool Enough(List<Sample> points, double now, int count, double span)
        {
            return points.Count >= count && now - points[points.Count - 1].T <= MaxGap
                && points[points.Count - 1].T - points[0].T >= span;
        }

        private string Build()
        {
            double nowFps = Median(post, true);
            double nowLow = Median(post, false);
            if (nowFps <= 0 || baseFps <= 0) return "";
            double pct = (nowFps - baseFps) / baseFps * 100.0;
            if (Math.Abs(pct) < FlatPct) return I18n.T("perf.flat", baseFps, nowFps);
            string delta = (pct >= 0 ? "+" : "") + pct.ToString("0") + "%";
            string s = I18n.T("perf.line", baseFps, nowFps, delta);
            if (baseLow > 0 && nowLow > 0) s += " · " + I18n.T("perf.low", baseLow, nowLow);
            return s;
        }

        private static void Trim(List<Sample> list, double now, double span)
        {
            int i = 0;
            while (i < list.Count && list[i].T < now - span) i++;
            if (i > 0) list.RemoveRange(0, i);
            if (list.Count > 600) list.RemoveRange(0, list.Count - 600);
        }

        private static double Median(List<Sample> list, bool fps)
        {
            var v = new List<double>(list.Count);
            foreach (Sample s in list)
            {
                double x = fps ? s.Fps : s.Low;
                if (x > 0 && x <= 100000) v.Add(x);
            }
            if (v.Count == 0) return 0;
            v.Sort();
            int mid = v.Count / 2;
            return (v.Count & 1) == 0 ? (v[mid - 1] + v[mid]) / 2 : v[mid];
        }

        internal static bool SelfTest(out string note)
        {
            var cmp = new PerfCompare();
            for (int i = 0; i < 30; i++) cmp.FeedAt(51, 7, false, 60, 50, i * 0.2);
            cmp.FeedAt(51, 7, false, -1, -1, 120);
            cmp.FeedAt(51, 7, true, 120, 100, 180);
            cmp.FeedAt(51, 7, true, 120, 100, 195);
            bool ok = cmp.Text().Length == 0;
            cmp.Reset();
            for (int i = 0; i < 40; i++) cmp.FeedAt(51, 7, false, 60, 50, i * 0.2);
            cmp.FeedAt(51, 7, true, 120, 100, 8);
            cmp.FeedAt(51, 7, true, 120, 100, 25);
            ok &= cmp.Text().Length == 0;
            cmp.Reset();
            for (int i = 0; i < 40; i++) cmp.FeedAt(51, 7, false, 60, 50, i * 0.2);
            for (int i = 40; i < 110; i++) cmp.FeedAt(51, 7, true, 90, 75, i * 0.2);
            ok &= cmp.Text().IndexOf("+50%", StringComparison.Ordinal) >= 0;
            cmp.FeedAt(51, 8, true, 90, 75, 22);
            ok &= cmp.Text().Length == 0;
            note = "stale/gapped/one-sample rejected; continuous fixture +50%; capture generation invalidates";
            return ok;
        }
    }
}
