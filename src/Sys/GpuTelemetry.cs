using System;
using System.Collections.Generic;

namespace FrameForge.Sys
{
    // PDH 的 % 是单引擎的利用率。仅同一 LUID/phys/eng 内可以跨进程相加，
    // 独立引擎或独立显卡之间取最大活动值，而不是把并行活动相加成“满载”。
    internal static class GpuTelemetry
    {
        internal static double BusiestEngine(string[] names, double[] values)
        {
            if (names == null || values == null) return -1;
            var engines = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            double max = -1;
            for (int i = 0; i < names.Length && i < values.Length; i++)
            {
                string n = names[i];
                double v = values[i];
                if (string.IsNullOrEmpty(n) || !(v >= 0 && v <= 100)) continue;
                int start = n.IndexOf("luid_", StringComparison.OrdinalIgnoreCase);
                if (start < 0) continue;
                int end = n.IndexOf("_engtype_", start, StringComparison.OrdinalIgnoreCase);
                if (end < 0 || n.IndexOf("_eng_", start, StringComparison.OrdinalIgnoreCase) < 0) continue;
                string key = n.Substring(start, end - start);
                double sum;
                engines.TryGetValue(key, out sum);
                sum = Math.Min(100, sum + v);
                engines[key] = sum;
                if (sum > max) max = sum;
            }
            return max;
        }

        internal static void Fill(SysSample target, GpuSample vendor, bool nvidia, string fallbackName,
            string[] names, double[] engines, double[] dedicated)
        {
            if (vendor != null)
            {
                target.GpuName = string.IsNullOrEmpty(vendor.Name) ? fallbackName : vendor.Name;
                if (vendor.Util >= 0 && vendor.Util <= 100) target.Gpu = vendor.Util;
                target.GpuTemp = vendor.Temp;
                target.GpuClock = vendor.ClockCore;
                target.GpuPower = vendor.Power;
                target.GpuPowerLimit = vendor.PowerLimit;
                // 只有已识别的同一厂商适配器，才可显示其成对的已用/总显存。
                // 0 B 是有效读数，不能作为尚未采样的标记。
                if (vendor.MemTotal > 0 && vendor.MemUsed <= vendor.MemTotal)
                {
                    target.VramUsed = vendor.MemUsed;
                    target.VramTotal = vendor.MemTotal;
                    target.VramKnown = true;
                }
                bool sensed = target.Gpu >= 0 || target.GpuTemp >= 0 || target.GpuClock >= 0
                    || target.GpuPower >= 0 || target.GpuPowerLimit >= 0 || target.VramKnown;
                target.GpuFromNvml = nvidia && sensed;
                target.GpuFromAmd = !nvidia && sensed;
                if (vendor.ThrottleThermal) target.GpuThrottle = "THRM";
                else if (vendor.ThrottlePower) target.GpuThrottle = "PWR";
            }
            else target.GpuName = fallbackName;

            if (target.Gpu < 0)
            {
                target.Gpu = BusiestEngine(names, engines);
                target.GpuFromWindows = target.Gpu >= 0;
            }
            if (!target.VramKnown && dedicated != null)
            {
                double sum = 0;
                bool known = false;
                foreach (double v in dedicated)
                {
                    if (!(v >= 0 && v <= (double)(1UL << 50))) continue;
                    known = true;
                    sum += v;
                }
                if (known && sum < ulong.MaxValue)
                {
                    target.VramUsed = (ulong)sum;
                    target.VramKnown = true;
                    target.VramAllAdapters = true;
                }
            }
        }

        internal static bool SelfTest(out string note)
        {
            const ulong gb = 1UL << 30;
            string[] engines = {
                "pid_10_luid_0x00000000_0x1_phys_0_eng_0_engtype_3D",
                "pid_20_luid_0x00000000_0x1_phys_0_eng_0_engtype_3D",
                "pid_10_luid_0x00000000_0x1_phys_0_eng_1_engtype_Copy",
                "pid_10_luid_0x00000000_0x2_phys_0_eng_0_engtype_3D"
            };
            var s = new SysSample();
            Fill(s, new GpuSample { Util = -1, Temp = -1, ClockCore = -1, Power = -1, PowerLimit = -1 },
                true, "fixture", engines, new double[] { 35, 30, 45, 40 }, new double[] { 6.0 * gb, 4.0 * gb });
            bool ok = s.Gpu == 65 && !s.GpuFromNvml && s.GpuFromWindows
                && s.VramKnown && s.VramAllAdapters && s.VramUsed == 10 * gb && s.VramTotal == 0;
            var idle = new SysSample();
            Fill(idle, new GpuSample { Util = 0, Temp = 55, MemTotal = 8 * gb, MemUsed = 0 },
                true, "fixture", engines, new double[] { 20, 40, 50, 60 }, new double[] { 12.0 * gb });
            ok &= idle.Gpu == 0 && !idle.GpuFromWindows && idle.GpuFromNvml
                && idle.VramKnown && !idle.VramAllAdapters && idle.VramUsed == 0 && idle.VramTotal == 8 * gb;
            ok &= BusiestEngine(engines, new double[4]) == 0 && BusiestEngine(null, null) == -1;
            note = "per-engine 65%, fallback 10 GB aggregate without unmatched total, vendor zero valid";
            return ok;
        }
    }
}
