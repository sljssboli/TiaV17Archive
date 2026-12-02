using System;

namespace TiaV17Archive.Core
{
    /// <summary>
    /// 定时备份的时间计算：以每日指定时刻为锚点，按周期（小时）向后排。
    /// 例：锚点 00:00、周期 24 → 每天 00:00；周期 12 → 每天 00:00 与 12:00。
    /// </summary>
    public static class SchedulePlanner
    {
        /// <summary>不大于 now 的最近一个周期锚点。</summary>
        public static DateTime LatestAnchor(DateTime now, TimeSpan timeOfDay, int cycleHours)
        {
            if (cycleHours < 1)
            {
                cycleHours = 1;
            }

            DateTime anchor = now.Date + timeOfDay;
            if (anchor > now)
            {
                anchor = anchor.AddDays(-1);
            }

            double elapsedHours = (now - anchor).TotalHours;
            if (elapsedHours <= 0)
            {
                return anchor;
            }

            long steps = (long)Math.Floor(elapsedHours / cycleHours);
            return anchor.AddHours(steps * (double)cycleHours);
        }

        public static DateTime NextAnchor(DateTime now, TimeSpan timeOfDay, int cycleHours)
        {
            if (cycleHours < 1)
            {
                cycleHours = 1;
            }

            return LatestAnchor(now, timeOfDay, cycleHours).AddHours(cycleHours);
        }

        /// <summary>该周期是否需要触发：本周期锚点之后还没有成功跑过整轮。</summary>
        public static bool IsDue(DateTime now, TimeSpan timeOfDay, int cycleHours, DateTime? lastRoundAt)
        {
            DateTime anchor = LatestAnchor(now, timeOfDay, cycleHours);

            if (!lastRoundAt.HasValue)
            {
                // 从未跑过：仅在已经越过锚点时才触发，避免程序刚启动就立刻备份。
                return now >= anchor;
            }

            return lastRoundAt.Value < anchor;
        }
    }
}
