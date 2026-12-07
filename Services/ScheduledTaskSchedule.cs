using System;
using System.Globalization;
using MuAuto.Models;

namespace MuAuto.Services;

/// <summary>
/// 任务时间计算。全部是纯函数，不碰文件、不碰进程 —— 这样才能在 --verify 里直接验。
/// </summary>
public static class ScheduledTaskSchedule
{
    /// <summary>
    /// 错过执行点之后还愿意补跑的窗口。
    ///
    /// 程序不是 7×24 开着的（关机、重启、更新都会中断），所以"到点了但当时没开"必须能补。
    /// 但补跑不能无限追溯——23 小时后把昨天的任务翻出来跑一遍通常不是用户想要的，
    /// 所以卡在 24 小时内：跨一夜开机还能补上，跨天就不补了。
    /// </summary>
    public static readonly TimeSpan MissedGracePeriod = TimeSpan.FromHours(24);

    /// <summary>解析 "HH:mm:ss"。非法值退回 09:00，不抛异常（配置是手改过的也有可能）。</summary>
    public static TimeSpan ParseTimeOfDay(string? raw)
    {
        if (!string.IsNullOrWhiteSpace(raw)
            && TimeSpan.TryParse(raw.Trim(), CultureInfo.InvariantCulture, out TimeSpan parsed)
            && parsed >= TimeSpan.Zero
            && parsed < TimeSpan.FromDays(1))
        {
            return parsed;
        }

        return new TimeSpan(9, 0, 0);
    }

    /// <summary>
    /// 算出 <paramref name="now"/> 之后的下一次运行时刻。null = 不会再运行。
    ///
    /// 各模式语义：
    /// - Once      指定日期时间，过了就不再跑；
    /// - Daily     每天 TimeOfDay，但不早于 StartDate；
    /// - Weekly    每周 WeekDay 的 TimeOfDay，但不早于 StartDate；
    /// - Interval  跑过就 LastRunTime + N 分钟；没跑过就从 StartDate+TimeOfDay 起，
    ///             那个点已经过了的话等一个周期再跑（避免一开机就把所有间隔任务全跑一遍）。
    /// </summary>
    public static DateTime? ComputeNextRun(ScheduledTask task, DateTime now)
    {
        if (!task.Enabled) return null;

        TimeSpan timeOfDay = ParseTimeOfDay(task.TimeOfDay);
        DateTime startDate = task.StartDate.Date;

        switch (task.RepeatMode)
        {
            case TaskRepeatMode.Once:
            {
                DateTime at = startDate + timeOfDay;
                return at > now ? at : null;
            }

            case TaskRepeatMode.Daily:
            {
                DateTime candidate = now.Date + timeOfDay;
                if (candidate <= now) candidate = candidate.AddDays(1);
                if (candidate.Date < startDate) candidate = startDate + timeOfDay;
                return candidate;
            }

            case TaskRepeatMode.Weekly:
            {
                int offset = ((int)task.WeekDay - (int)now.DayOfWeek + 7) % 7;
                DateTime candidate = now.Date.AddDays(offset) + timeOfDay;
                if (candidate <= now) candidate = candidate.AddDays(7);

                if (candidate.Date < startDate)
                {
                    int offsetFromStart = ((int)task.WeekDay - (int)startDate.DayOfWeek + 7) % 7;
                    candidate = startDate.AddDays(offsetFromStart) + timeOfDay;
                }

                return candidate;
            }

            case TaskRepeatMode.Interval:
            {
                int minutes = task.IntervalMinutes < 1 ? 1 : task.IntervalMinutes;

                if (task.LastRunTime is DateTime last)
                {
                    DateTime due = last.AddMinutes(minutes);
                    // 到点时间已经过去了（比如程序当时没开着），就现在补一次
                    return due <= now ? now : due;
                }

                DateTime first = startDate + timeOfDay;
                return first > now ? first : now.AddMinutes(minutes);
            }

            default:
                return null;
        }
    }

    /// <summary>
    /// 判断"此刻有没有一个到点且还没跑过的执行点"，有就返回那个时刻，没有返回 null。
    ///
    /// <para>
    /// **这个方法和 <see cref="ComputeNextRun"/> 的语义不同，不能互相替代。**
    /// 那是"下次什么时候跑"（永远返回未来时刻或 null），这是"现在该不该跑"。
    /// 调度器曾经拿 ComputeNextRun 的返回值跟 now 比大小来决定是否触发，
    /// 结果对 Once / Daily / Weekly 三种模式恒为"不触发"——定时功能整体失效，
    /// 只有 Interval 因为会返回 now 才侥幸能跑。改这里之前先想清楚这两者的区别。
    /// </para>
    ///
    /// <para>
    /// 去重用 <see cref="ScheduledTask.LastRunTime"/>：同一天的点跑过之后就不再返回，
    /// 所以 1 秒一次的 tick 不会重复触发。
    /// </para>
    /// </summary>
    public static DateTime? ComputeDueRun(ScheduledTask task, DateTime now)
    {
        if (!task.Enabled) return null;

        TimeSpan timeOfDay = ParseTimeOfDay(task.TimeOfDay);
        DateTime startDate = task.StartDate.Date;
        DateTime? lastRun = task.LastRunTime;

        switch (task.RepeatMode)
        {
            case TaskRepeatMode.Once:
            {
                DateTime at = startDate + timeOfDay;
                if (at > now) return null;                          // 还没到
                if (now - at > MissedGracePeriod) return null;      // 错过太久，不补
                if (lastRun is DateTime last && last >= at) return null;  // 已经跑过
                return at;
            }

            case TaskRepeatMode.Daily:
            {
                DateTime todayAt = now.Date + timeOfDay;
                if (todayAt > now) return null;                     // 今天的点还没到
                if (todayAt.Date < startDate) return null;          // 起始日之前
                if (lastRun is DateTime last && last >= todayAt) return null;
                return todayAt;
            }

            case TaskRepeatMode.Weekly:
            {
                if (now.DayOfWeek != task.WeekDay) return null;     // 今天不是这个星期几
                DateTime todayAt = now.Date + timeOfDay;
                if (todayAt > now) return null;
                if (todayAt.Date < startDate) return null;
                if (lastRun is DateTime last && last >= todayAt) return null;
                return todayAt;
            }

            case TaskRepeatMode.Interval:
            {
                int minutes = task.IntervalMinutes < 1 ? 1 : task.IntervalMinutes;

                if (lastRun is DateTime last)
                {
                    return last.AddMinutes(minutes) <= now ? now : null;
                }

                // 从没跑过：起始点到了就跑一次。
                // （旧实现返回 "now + 周期" 想表达"等一个周期"，但那个 now 每次 tick 都在变，
                //   等于永远等下去，这条分支从来没触发过。）
                DateTime first = startDate + timeOfDay;
                if (first > now) return null;
                return now - first > MissedGracePeriod ? null : now;
            }

            default:
                return null;
        }
    }

    /// <summary>给界面显示"下次 15:30"用；不会再运行时返回"不再运行"。</summary>
    public static string DescribeNextRun(ScheduledTask task, DateTime now)
    {
        DateTime? next = ComputeNextRun(task, now);
        if (next is null) return task.Enabled ? "不再运行" : "已停用";

        TimeSpan span = next.Value - now;
        if (span.TotalMinutes < 1) return "马上";
        if (span.TotalHours < 1) return $"{span.TotalMinutes:0} 分钟后";
        if (span.TotalDays < 1) return $"{span.TotalHours:0.#} 小时后";
        return next.Value.ToString("MM-dd HH:mm", CultureInfo.InvariantCulture);
    }
}
