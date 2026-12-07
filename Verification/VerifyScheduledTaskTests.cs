using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;

namespace MuAuto;

// 内置自检（--verify）的一部分，按测试域拆分；入口见 Program.RunVerificationTests。
sealed partial class Program
{
    private static void Verify22ScheduledTaskTiming()
    {
        // 22. 定时任务：时间计算 / 脚本落盘编码 / 配置往返
        // 时间计算最容易在"跨天、跨周、起始日还没到"上出错，逐条钉死。
        DateTime baseDay = new(2026, 11, 10);   // 2026-11-10 是周二

        // 22.1 时刻解析
        if (Services.ScheduledTaskSchedule.ParseTimeOfDay("09:30") != TimeSpan.FromHours(9.5)
            || Services.ScheduledTaskSchedule.ParseTimeOfDay("25:00") != TimeSpan.FromHours(9)
            || Services.ScheduledTaskSchedule.ParseTimeOfDay(null) != TimeSpan.FromHours(9)
            || Services.ScheduledTaskSchedule.ParseTimeOfDay("abc") != TimeSpan.FromHours(9))
        {
            throw new Exception("TimeOfDay 解析错误：非法值应退回 09:00");
        }

        DateTime? Compute(Models.ScheduledTask t, DateTime at)
            => Services.ScheduledTaskSchedule.ComputeNextRun(t, at);

        // 22.2 一次性：到点前有下次，过点后不再运行
        var onceTask = new Models.ScheduledTask
        {
            Enabled = true,
            RepeatMode = Models.TaskRepeatMode.Once,
            StartDate = baseDay,
            TimeOfDay = "09:00",
        };

        if (Compute(onceTask, baseDay.AddHours(8)) != baseDay.AddHours(9))
        {
            throw new Exception("一次性任务：到点前应算出今天 09:00");
        }

        if (Compute(onceTask, baseDay.AddHours(10)) is not null)
        {
            throw new Exception("一次性任务：过点后应不再运行");
        }

        // 22.3 每天：过了今天的点就顺延到明天，起始日没到就等到起始日
        var dailyTask = new Models.ScheduledTask
        {
            Enabled = true,
            RepeatMode = Models.TaskRepeatMode.Daily,
            StartDate = baseDay,
            TimeOfDay = "09:00",
        };

        if (Compute(dailyTask, baseDay.AddHours(10)) != baseDay.AddDays(1).AddHours(9))
        {
            throw new Exception("每天任务：过了今天的时刻应顺延到明天 09:00");
        }

        var futureDaily = new Models.ScheduledTask
        {
            Enabled = true,
            RepeatMode = Models.TaskRepeatMode.Daily,
            StartDate = baseDay.AddDays(5),
            TimeOfDay = "09:00",
        };

        if (Compute(futureDaily, baseDay.AddHours(10)) != baseDay.AddDays(5).AddHours(9))
        {
            throw new Exception("每天任务：起始日还没到时应等到起始日");
        }

        // 22.4 每周：本周还没到的星期几 / 已经过去的星期几
        var weeklyFriday = new Models.ScheduledTask
        {
            Enabled = true,
            RepeatMode = Models.TaskRepeatMode.Weekly,
            StartDate = baseDay,
            TimeOfDay = "09:00",
            WeekDay = DayOfWeek.Friday,
        };

        if (Compute(weeklyFriday, baseDay.AddHours(10)) != baseDay.AddDays(3).AddHours(9))
        {
            throw new Exception("每周任务：周二应算出本周五 09:00");
        }

        var weeklyTuesday = new Models.ScheduledTask
        {
            Enabled = true,
            RepeatMode = Models.TaskRepeatMode.Weekly,
            StartDate = baseDay,
            TimeOfDay = "09:00",
            WeekDay = DayOfWeek.Tuesday,
        };

        if (Compute(weeklyTuesday, baseDay.AddHours(10)) != baseDay.AddDays(7).AddHours(9))
        {
            throw new Exception("每周任务：今天就是该星期几但时刻已过，应顺延一周");
        }

        // 22.5 间隔：上次 + N 分钟；错过太多就现在补一次；从没跑过则等一个周期
        DateTime intervalNow = baseDay.AddHours(12);
        var intervalTask = new Models.ScheduledTask
        {
            Enabled = true,
            RepeatMode = Models.TaskRepeatMode.Interval,
            StartDate = baseDay,
            TimeOfDay = "09:00",
            IntervalMinutes = 60,
        };

        intervalTask.LastRunTime = intervalNow.AddMinutes(-30);
        if (Compute(intervalTask, intervalNow) != intervalNow.AddMinutes(30))
        {
            throw new Exception("间隔任务：应算出上次 + 60 分钟");
        }

        intervalTask.LastRunTime = intervalNow.AddHours(-2);
        if (Compute(intervalTask, intervalNow) != intervalNow)
        {
            throw new Exception("间隔任务：错过太多应现在就补一次");
        }

        intervalTask.LastRunTime = null;
        if (Compute(intervalTask, intervalNow) != intervalNow.AddMinutes(60))
        {
            throw new Exception("间隔任务：从没跑过且首次时间已过，应等一个周期");
        }

        // 22.6 停用
        intervalTask.Enabled = false;
        if (Compute(intervalTask, intervalNow) is not null)
        {
            throw new Exception("停用的任务不该有下次运行时间");
        }

        // 22.7 脚本落盘编码：PS 必须 UTF-8 with BOM，VBS 必须 UTF-16 LE with BOM
        string tempTasksDir = Path.Combine(Path.GetTempPath(), "muauto_verify_" + Guid.NewGuid().ToString("N")[..8]);

        try
        {
            var psLibrary = new Services.ScriptLibrary(tempTasksDir);
            const string psSource = "Write-Output '中文'";
            Models.ScriptEntry psEntry = psLibrary.Create("编码测试", Models.TaskScriptType.PowerShell, psSource);
            string psPath = psLibrary.GetPath(psEntry.FileName);
            byte[] psBytes = File.ReadAllBytes(psPath);

            if (psBytes.Length < 3 || psBytes[0] != 0xEF || psBytes[1] != 0xBB || psBytes[2] != 0xBF)
            {
                throw new Exception("PowerShell 脚本必须以 UTF-8 BOM 落盘，否则 PS 5.1 会把中文按 ANSI 读成乱码");
            }

            if (psLibrary.ReadContent(psEntry.FileName) != psSource)
            {
                throw new Exception("落盘后的脚本读回来和写进去的不一致");
            }

            if (!psPath.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase))
            {
                throw new Exception($"PowerShell 脚本扩展名错误: {psPath}");
            }

            var vbsLibrary = new Services.ScriptLibrary(tempTasksDir);
            const string vbsSource = "WScript.Echo \"中文\"";
            Models.ScriptEntry vbsEntry = vbsLibrary.Create("编码测试", Models.TaskScriptType.Vbs, vbsSource);
            string vbsPath = vbsLibrary.GetPath(vbsEntry.FileName);
            byte[] vbsBytes = File.ReadAllBytes(vbsPath);

            if (vbsBytes.Length < 2 || vbsBytes[0] != 0xFF || vbsBytes[1] != 0xFE)
            {
                throw new Exception("VBScript 必须以 UTF-16 LE BOM 落盘，WSH 才认");
            }

            if (!vbsPath.EndsWith(".vbs", StringComparison.OrdinalIgnoreCase))
            {
                throw new Exception($"VBScript 扩展名错误: {vbsPath}");
            }

            if (vbsLibrary.ReadContent(vbsEntry.FileName) != vbsSource)
            {
                throw new Exception("VBScript 读回来的内容和写进去的不一致（编码探测有问题）");
            }
        }
        finally
        {
            try
            {
                if (Directory.Exists(tempTasksDir)) Directory.Delete(tempTasksDir, recursive: true);
            }
            catch
            {
                // 临时目录删不掉不影响验证结论
            }
        }

        // 22.8 配置往返
        var taskConfig = new Models.AppConfig();
        taskConfig.ScheduledTasks.Add(new Models.ScheduledTask
        {
            Id = "cfg1",
            Name = "每日备份",
            Enabled = true,
            RepeatMode = Models.TaskRepeatMode.Daily,
            TimeOfDay = "02:30",
        });

        string taskJson = System.Text.Json.JsonSerializer.Serialize(taskConfig, Models.MuAutoJsonContext.Default.AppConfig);
        var taskBack = System.Text.Json.JsonSerializer.Deserialize(taskJson, Models.MuAutoJsonContext.Default.AppConfig);

        if (taskBack?.ScheduledTasks.Count != 1
            || taskBack.ScheduledTasks[0].Name != "每日备份"
            || taskBack.ScheduledTasks[0].TimeOfDay != "02:30"
            || !taskBack.ScheduledTasks[0].Enabled)
        {
            throw new Exception("定时任务配置往返失败（源生成上下文可能漏了 ScheduledTask）");
        }

        if (!taskJson.Contains("scheduledTasks"))
        {
            throw new Exception("定时任务没有写进 JSON");
        }

        Console.WriteLine("[Verification] 22. 定时任务（时刻解析 / 一次性·每天·每周·间隔 / PS+VBS 编码 / 配置往返）通过。");
    }

    private static void Verify38ScheduledTaskDueAndState()
    {
        // 38. 定时任务的"到点判定"与运行状态
        //     用户报"定时完全不起作用"。根因不是配置，是调度器拿 ComputeNextRun
        //     （语义＝"下次什么时候跑"，对 Once/Daily/Weekly 永远返回未来时刻）
        //     去跟 now 比大小决定要不要跑，于是恒为"不触发"——四种模式里只有 Interval 能跑。
        //     这里把两种语义的差异钉死，顺便验状态显示。
        {
            // 钉住一个"现在"，不依赖真实时钟（否则这条自检会在某些时刻假过）。
            // 声明必须在两个 local function 之前：它们体内要捕获 now。
            var now = new DateTime(2026, 11, 12, 10, 30, 0);
            var longAgo = new DateTime(2026, 11, 1);

            void AssertDue(string what, DateTime? actual, DateTime? expected)
            {
                if (actual != expected)
                {
                    throw new Exception(
                        $"{what}：实际 {(actual?.ToString("MM-dd HH:mm:ss") ?? "null")}，" +
                        $"期望 {(expected?.ToString("MM-dd HH:mm:ss") ?? "null")}");
                }
            }

            void AssertState(string what, Models.ScheduledTask task, bool running, string expected)
            {
                task.RefreshRunState(now, running);
                if (!string.Equals(task.StateText, expected, StringComparison.Ordinal))
                {
                    throw new Exception($"{what}：状态显示 \"{task.StateText}\"，期望 \"{expected}\"");
                }
            }

            // ---- Daily ----
            var daily = new Models.ScheduledTask
            {
                Enabled = true,
                RepeatMode = Models.TaskRepeatMode.Daily,
                TimeOfDay = "10:00:00",
                StartDate = longAgo,
                ScriptFileName = "x.ps1",
            };

            AssertDue("Daily 今天已过点、没跑过", Services.ScheduledTaskSchedule.ComputeDueRun(daily, now),
                new DateTime(2026, 11, 12, 10, 0, 0));

            // 对照：旧写法用的 ComputeNextRun 对 Daily 恒返回未来时刻。
            // 也就是说 `if (next > now) continue;` 永远成立 —— 这就是 bug 本身。
            // 有人把调度器改回 ComputeNextRun 时，这条断言会先提醒他为什么不行。
            DateTime? nextOfDaily = Services.ScheduledTaskSchedule.ComputeNextRun(daily, now);
            if (nextOfDaily is null || nextOfDaily.Value <= now)
            {
                throw new Exception("前提变了：ComputeNextRun 对 Daily 应返回未来时刻（它是「下次」而不是「到点」）");
            }

            daily.TimeOfDay = "11:00:00";
            AssertDue("Daily 今天还没到点", Services.ScheduledTaskSchedule.ComputeDueRun(daily, now), null);

            daily.TimeOfDay = "10:00:00";
            daily.LastRunTime = new DateTime(2026, 11, 12, 10, 0, 5);
            AssertDue("Daily 今天的点已经跑过", Services.ScheduledTaskSchedule.ComputeDueRun(daily, now), null);

            daily.LastRunTime = new DateTime(2026, 11, 11, 10, 0, 5);
            AssertDue("Daily 昨天跑过、今天照跑", Services.ScheduledTaskSchedule.ComputeDueRun(daily, now),
                new DateTime(2026, 11, 12, 10, 0, 0));

            daily.LastRunTime = null;
            daily.StartDate = new DateTime(2026, 11, 20);
            AssertDue("Daily 起始日还没到", Services.ScheduledTaskSchedule.ComputeDueRun(daily, now), null);

            // ---- Once ----
            var once = new Models.ScheduledTask
            {
                Enabled = true,
                RepeatMode = Models.TaskRepeatMode.Once,
                TimeOfDay = "10:00:00",
                StartDate = new DateTime(2026, 11, 12),
                ScriptFileName = "x.ps1",
            };

            AssertDue("Once 今天已过点、没跑过", Services.ScheduledTaskSchedule.ComputeDueRun(once, now),
                new DateTime(2026, 11, 12, 10, 0, 0));

            once.LastRunTime = new DateTime(2026, 11, 12, 10, 0, 3);
            AssertDue("Once 已经跑过", Services.ScheduledTaskSchedule.ComputeDueRun(once, now), null);

            once.LastRunTime = null;
            once.StartDate = new DateTime(2026, 11, 10);
            AssertDue("Once 错过超过 24 小时不补", Services.ScheduledTaskSchedule.ComputeDueRun(once, now), null);

            once.StartDate = new DateTime(2026, 11, 13);
            AssertDue("Once 还没到", Services.ScheduledTaskSchedule.ComputeDueRun(once, now), null);

            // ---- Weekly（不硬编码星期几，用 now 自己的 DayOfWeek 推） ----
            var weekly = new Models.ScheduledTask
            {
                Enabled = true,
                RepeatMode = Models.TaskRepeatMode.Weekly,
                WeekDay = now.DayOfWeek,
                TimeOfDay = "10:00:00",
                StartDate = longAgo,
                ScriptFileName = "x.ps1",
            };

            AssertDue("Weekly 今天就是该跑的那天", Services.ScheduledTaskSchedule.ComputeDueRun(weekly, now),
                new DateTime(2026, 11, 12, 10, 0, 0));

            weekly.WeekDay = (DayOfWeek)(((int)now.DayOfWeek + 1) % 7);
            AssertDue("Weekly 今天不是该跑的那天", Services.ScheduledTaskSchedule.ComputeDueRun(weekly, now), null);

            weekly.WeekDay = now.DayOfWeek;
            weekly.TimeOfDay = "11:00:00";
            AssertDue("Weekly 今天但还没到点", Services.ScheduledTaskSchedule.ComputeDueRun(weekly, now), null);

            // ---- Interval ----
            var interval = new Models.ScheduledTask
            {
                Enabled = true,
                RepeatMode = Models.TaskRepeatMode.Interval,
                IntervalMinutes = 60,
                TimeOfDay = "09:00:00",
                StartDate = longAgo,
                ScriptFileName = "x.ps1",
            };

            AssertDue("Interval 从没跑过、首次点已过太久", Services.ScheduledTaskSchedule.ComputeDueRun(interval, now), null);

            interval.StartDate = new DateTime(2026, 11, 12);
            AssertDue("Interval 从没跑过、首次点在宽限内", Services.ScheduledTaskSchedule.ComputeDueRun(interval, now), now);

            interval.StartDate = longAgo;
            interval.LastRunTime = new DateTime(2026, 11, 12, 10, 0, 0);
            AssertDue("Interval 还没到下一次（60 分钟后）",
                Services.ScheduledTaskSchedule.ComputeDueRun(interval, now), null);

            interval.LastRunTime = new DateTime(2026, 11, 12, 9, 0, 0);
            AssertDue("Interval 已过下一次", Services.ScheduledTaskSchedule.ComputeDueRun(interval, now), now);

            // ---- 停用的一律不跑 ----
            daily.Enabled = false;
            AssertDue("停用任务不触发", Services.ScheduledTaskSchedule.ComputeDueRun(daily, now), null);

            // ---- 状态机 ----
            var stateTask = new Models.ScheduledTask
            {
                Enabled = false,
                RepeatMode = Models.TaskRepeatMode.Daily,
                TimeOfDay = "10:00:00",
                StartDate = longAgo,
                ScriptFileName = "x.ps1",
            };

            AssertState("停用", stateTask, false, "⏸ 已停用");

            stateTask.Enabled = true;
            stateTask.ScriptFileName = "";
            AssertState("缺少脚本", stateTask, false, "⚠ 缺少脚本");

            stateTask.ScriptFileName = "x.ps1";
            AssertState("待执行", stateTask, false, "◷ 待执行");

            // 执行中优先于一切（包括缺脚本——正在跑就是正在跑）
            AssertState("执行中", stateTask, true, "▶ 执行中");

            stateTask.LastSucceeded = false;
            AssertState("上次失败", stateTask, false, "✕ 上次失败");

            stateTask.RepeatMode = Models.TaskRepeatMode.Once;
            stateTask.LastRunTime = new DateTime(2026, 11, 12, 10, 0, 5);
            stateTask.LastSucceeded = true;
            AssertState("一次性已完成", stateTask, false, "✓ 已完成");

            stateTask.LastRunTime = null;
            stateTask.StartDate = new DateTime(2026, 11, 1);
            AssertState("一次性已过期", stateTask, false, "⌛ 已过期");

            // ---- 界面：任务行真的把状态渲染出来了 ----
            ViewModels.MainViewModel? stateVm = null;

            try
            {
                stateVm = new ViewModels.MainViewModel();

                var stateWindow = new Views.MainWindow { DataContext = stateVm };

                var rowTask = new Models.ScheduledTask
                {
                    Name = "状态自检",
                    Enabled = false,
                    RepeatMode = Models.TaskRepeatMode.Daily,
                    TimeOfDay = "10:00:00",
                    StartDate = longAgo,
                    ScriptFileName = "x.ps1",
                };
                rowTask.RefreshRunState(now, false);

                var taskList = stateWindow.FindControl<ListBox>("TaskListBox");
                if (taskList?.ItemTemplate is null)
                {
                    throw new Exception("任务列表没有 ItemTemplate，状态徽标不会显示");
                }

                Control row = taskList.ItemTemplate.Build(rowTask) as Control
                    ?? throw new Exception("任务行的模板没有产出控件");
                row.DataContext = rowTask;

                // 编译期绑定是延迟应用的（挂进逻辑树才激活），拿个临时窗口当宿主
                var rowHost = new Window { Width = 520, Height = 220 };
                rowHost.Content = row;
                rowHost.Show();

                List<string> rowTexts = Avalonia.LogicalTree.LogicalExtensions
                    .GetLogicalDescendants(row)
                    .OfType<TextBlock>()
                    .Select(static block => block.Text ?? string.Empty)
                    .ToList();

                if (!rowTexts.Any(static text => text.Contains("已停用", StringComparison.Ordinal)))
                {
                    throw new Exception(
                        $"任务行渲染成 [{string.Join(" | ", rowTexts)}]，没显示运行状态");
                }

                if (!rowTexts.Any(static text => text.Contains("状态自检", StringComparison.Ordinal)))
                {
                    throw new Exception("任务行没显示任务名");
                }

                rowHost.Close();
            }
            finally
            {
                stateVm?.Dispose();
            }

            Console.WriteLine("[Verification] 38. 定时触发判定（Once/Daily/Weekly/Interval 到点与去重 / 24 小时补跑窗口 / 停用不跑）+ 运行状态（待执行·执行中·已停用·缺少脚本·已完成·已过期·上次失败 / 列表渲染）通过。");
        }
    }

}
