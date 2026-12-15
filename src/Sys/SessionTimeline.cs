using System;
using System.Collections.Generic;

namespace FrameForge.Sys
{
    /// <summary>
    /// 从整局开始计时的固定桶统计。容量满时两两合并并加倍周期，而不是截断尾部。
    /// 多保留一个计数，区分未观察到的时间和确实采到低帧率。
    /// </summary>
    internal sealed class SessionTimeline
    {
        internal const int BaseStep = 4;
        private const int Capacity = 300;
        private struct Bin
        {
            internal double Sum;
            internal int Count, Seen;
        }
        private readonly List<Bin> bins = new List<Bin>();
        private int lastSeen = -1;
        private int step = BaseStep;

        internal void Reset()
        {
            bins.Clear();
            lastSeen = -1;
            step = BaseStep;
        }

        internal void Feed(double elapsedSeconds, double fps)
        {
            if (!(elapsedSeconds >= 0 && elapsedSeconds <= int.MaxValue) || !(fps > 0 && fps <= 100000)) return;
            int sec = (int)elapsedSeconds;
            int i = Extend(sec);
            Bin b = bins[i];
            b.Sum += fps;
            b.Count++;
            int observed = sec / BaseStep;
            if (observed > lastSeen) { b.Seen++; lastSeen = observed; }
            bins[i] = b;
        }

        private int Extend(int sec)
        {
            while (sec / step >= Capacity)
            {
                int end = (bins.Count + 1) / 2;
                for (int i = 0; i < end; i++)
                {
                    Bin b = bins[2 * i];
                    if (2 * i + 1 < bins.Count)
                    {
                        Bin next = bins[2 * i + 1];
                        b.Sum += next.Sum;
                        b.Count += next.Count;
                        b.Seen += next.Seen;
                    }
                    bins[i] = b;
                }
                if (bins.Count > end) bins.RemoveRange(end, bins.Count - end);
                step *= 2;
            }
            int target = sec / step;
            while (bins.Count <= target) bins.Add(new Bin());
            return target;
        }

        internal void Finish(SessionRecord r)
        {
            if (lastSeen < 0) return;
            Extend(Math.Max(0, r.Seconds - 1));
            r.FpsStep = step;
            r.FpsSeries = new double[bins.Count];
            r.FpsObserved = new int[bins.Count];
            for (int i = 0; i < bins.Count; i++)
            {
                Bin b = bins[i];
                r.FpsSeries[i] = b.Count > 0 ? b.Sum / b.Count : 0;
                r.FpsObserved[i] = b.Seen;
            }
        }

        internal static bool SelfTest(out string note)
        {
            var tracker = new SessionTracker(null);
            var sample = new SysSample { GamePid = 701, GameName = "fixture", GameTitle = "fixture", Cpu = 40 };
            DateTime t = new DateTime(2025, 1, 1);
            // 测试入口为自己的 Feed/Finish，注入虚拟时钟并禁止真实 PID/配置查询。
            tracker.StartFixture(sample, t);
            for (int i = 0; i < 3600; i++)
            {
                if (i == 0) sample.Gpu = 80;
                else sample.Gpu = -1;
                double fps = i >= 1000 && i < 1400 ? -1 : i < 1600 ? 100 : 25;
                // Same playing PID after a temporary detector drop: 3 before reset and 4 after.
                // Repeated publishes are cumulative, not new events on every UI tick.
                int stutters = i < 1200 ? (i >= 400 ? 3 : 0) : (i >= 1600 ? 4 : 0);
                if (i == 1200)
                    tracker.FeedAt(new SysSample(), -1, -1, -1, -1, t.AddSeconds(i));
                tracker.FeedAt(sample, fps, fps, fps > 0 ? fps / 2 : -1, stutters, t.AddSeconds(i), i < 1200 ? 7 : 9);
            }
            SessionRecord record = null;
            tracker.Completed += delegate(SessionRecord r) { record = r; };
            tracker.EndFixture(t.AddHours(1));
            if (record == null) { note = "fixture not saved"; return false; }

            SessionRecord round = SessionRecord.Parse(record.Serialize());
            bool ok = round != null && round.FpsStep > BaseStep && round.FpsSeries.Length <= Capacity
                && round.FpsSeries.Length > 2 && round.FpsSeries[0] == 100 && round.FpsSeries[round.FpsSeries.Length - 1] == 25
                && round.FpsObserved.Length == round.FpsSeries.Length
                && round.FpsSeries[round.FpsSeries.Length / 3] == 0
                && round.FpsObserved[round.FpsSeries.Length / 3] == 0
                && round.GpuAvg == 80 && round.GpuMax == 80 && round.CpuAvg == 40
                && round.StutterCount == 7 && round.Low01 > 0;
            note = "one hour, 25 FPS tail and gap, independent GPU denominator, same-PID capture epochs 3+4 stutters";
            return ok;
        }
    }
}
