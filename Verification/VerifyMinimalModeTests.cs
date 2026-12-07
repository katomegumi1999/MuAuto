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
    private static void Verify36MinimalProcessMode()
    {
        // 36. 最小进程模式
        //     用户要求："后台一定时间后就自动进入，这个时候只要保留自动化任务的能力就行了"。
        //     这里钉三件事：① 阈值/配置能落盘；② 缩下去时该停的停了、该留的留着；
        //     ③ 不该进的时候不进（前台 / 自动化运行中 / 开关关掉）。
        {
            void AssertNum(string what, int actual, int expected)
            {
                if (actual != expected)
                {
                    throw new Exception($"{what}：实际 {actual}，期望 {expected}");
                }
            }

            // ---- 阈值夹取：0 或负数会让程序刚缩下去就弹回来，必须有下限 ----
            AssertNum("0 秒夹到下限", ViewModels.MainViewModel.ClampMinimalIdleSeconds(0), 30);
            AssertNum("负数夹到下限", ViewModels.MainViewModel.ClampMinimalIdleSeconds(-5), 30);
            AssertNum("29 秒夹到下限", ViewModels.MainViewModel.ClampMinimalIdleSeconds(29), 30);
            AssertNum("30 秒原样", ViewModels.MainViewModel.ClampMinimalIdleSeconds(30), 30);
            AssertNum("180 秒原样", ViewModels.MainViewModel.ClampMinimalIdleSeconds(180), 180);
            AssertNum("24 小时原样", ViewModels.MainViewModel.ClampMinimalIdleSeconds(86400), 86400);
            AssertNum("超过上限夹回", ViewModels.MainViewModel.ClampMinimalIdleSeconds(86401), 86400);
            AssertNum("极端值不炸", ViewModels.MainViewModel.ClampMinimalIdleSeconds(int.MaxValue), 86400);

            // ---- 配置默认值与 JSON 键名（键名写错会导致设置根本存不下来） ----
            var uiDefaults = new Models.UiConfig();
            if (!uiDefaults.MinimalModeEnabled)
            {
                throw new Exception("最小进程模式默认应为开启");
            }
            AssertNum("默认空闲阈值", uiDefaults.MinimalModeIdleSeconds, 180);

            string uiJson = System.Text.Json.JsonSerializer.Serialize(uiDefaults, Models.MuAutoJsonContext.Default.UiConfig);

            // 序列化器默认带缩进，比较前先把空白去掉，否则 "key": value 里的空格会把断言带偏
            string uiJsonCompact = uiJson.Replace(" ", "").Replace("\r", "").Replace("\n", "");

            if (!uiJsonCompact.Contains("\"minimalModeEnabled\":true", StringComparison.Ordinal)
                || !uiJsonCompact.Contains("\"minimalModeIdleSeconds\":180", StringComparison.Ordinal))
            {
                throw new Exception($"UiConfig 的 JSON 键名/默认值不对：{uiJson}");
            }

            // ---- 真 VM：缩下去 → 该停的停、该留的留，再退回来 ----
            ViewModels.MainViewModel? minimalVm = null;

            try
            {
                minimalVm = new ViewModels.MainViewModel();

                // 自检不许依赖用户配置里的值，先钉成已知状态
                minimalVm.MinimalModeEnabled = true;
                minimalVm.MinimalModeIdleSeconds = 180;

                int entered = 0, exited = 0;
                bool lastFlag = false;
                minimalVm.MinimalModeChanged += flag =>
                {
                    lastFlag = flag;
                    if (flag) entered++; else exited++;
                };

                // ① 空闲不够：不该进
                minimalVm.IsWindowBackground = true;
                minimalVm.FakeIdleFor(60_000); // 才 1 分钟
                minimalVm.CheckIdleForMinimalMode();
                if (minimalVm.IsMinimalMode)
                {
                    throw new Exception("后台只空闲 60 秒（阈值 180 秒）就进入了最小进程模式");
                }

                // ② 窗口在前台：空闲再久也不该进（用户正看着界面，收走窗口很糟糕）
                minimalVm.IsWindowBackground = false;
                minimalVm.FakeIdleFor(10 * 60_000);
                minimalVm.CheckIdleForMinimalMode();
                if (minimalVm.IsMinimalMode)
                {
                    throw new Exception("窗口在前台时不应进入最小进程模式");
                }

                // ③ 自动化运行中：不该进，且要重新开始计时
                minimalVm.IsWindowBackground = true;
                minimalVm.State = Models.AppState.Playing;
                minimalVm.FakeIdleFor(10 * 60_000);
                minimalVm.CheckIdleForMinimalMode();
                if (minimalVm.IsMinimalMode)
                {
                    throw new Exception("回放过程中不应进入最小进程模式");
                }
                minimalVm.State = Models.AppState.Idle;

                // ④ 开关关掉：不该进
                minimalVm.MinimalModeEnabled = false;
                minimalVm.FakeIdleFor(10 * 60_000);
                minimalVm.CheckIdleForMinimalMode();
                if (minimalVm.IsMinimalMode)
                {
                    throw new Exception("自动进入开关已关闭，仍进入了最小进程模式");
                }

                // ⑤ 正常路径：后台空闲够久 → 进入
                minimalVm.MinimalModeEnabled = true;
                minimalVm.IsWindowBackground = true;
                minimalVm.FakeIdleFor(181_000);

                if (!minimalVm.IsCursorTimerRunning || !minimalVm.IsAboutTimerRunning
                    || !minimalVm.IsLogFlushTimerRunning || !minimalVm.IsIdleWatchRunning)
                {
                    throw new Exception("进入最小进程模式之前，界面定时器应该都在跑");
                }

                minimalVm.CheckIdleForMinimalMode();

                if (!minimalVm.IsMinimalMode)
                {
                    throw new Exception("后台空闲 181 秒（阈值 180 秒）应进入最小进程模式");
                }
                if (entered != 1 || !lastFlag)
                {
                    throw new Exception($"进入时应只发一次 MinimalModeChanged(true)，实际 {entered} 次，末尾 {lastFlag}");
                }

                // 该停的：100ms 坐标刷新、2 秒内存读数、120ms 日志上屏、巡检自己
                if (minimalVm.IsCursorTimerRunning)
                {
                    throw new Exception("最小进程模式里 100ms 坐标刷新定时器还在跑");
                }
                if (minimalVm.IsAboutTimerRunning)
                {
                    throw new Exception("最小进程模式里 2 秒内存读数定时器还在跑");
                }
                if (minimalVm.IsLogFlushTimerRunning)
                {
                    throw new Exception("最小进程模式里日志批量刷新定时器还在跑");
                }
                if (minimalVm.IsIdleWatchRunning)
                {
                    throw new Exception("进入最小进程模式后巡检定时器应收起");
                }

                // 该留的：定时任务调度器。这是"只保留自动化能力"的核心，停了任务就不跑了
                if (!minimalVm.IsTaskSchedulerRunning)
                {
                    throw new Exception("最小进程模式把定时任务调度器停了 —— 任务将不再执行");
                }

                // ⑥ 退出：界面定时器全部接回来，调度器不受影响
                minimalVm.ExitMinimalMode();

                if (minimalVm.IsMinimalMode)
                {
                    throw new Exception("退出后 IsMinimalMode 仍为 true");
                }
                if (exited != 1 || lastFlag)
                {
                    throw new Exception($"退出时应只发一次 MinimalModeChanged(false)，实际 {exited} 次，末尾 {lastFlag}");
                }
                if (!minimalVm.IsCursorTimerRunning || !minimalVm.IsAboutTimerRunning
                    || !minimalVm.IsLogFlushTimerRunning || !minimalVm.IsIdleWatchRunning)
                {
                    throw new Exception("退出最小进程模式后，界面定时器没有全部恢复");
                }
                if (!minimalVm.IsTaskSchedulerRunning)
                {
                    throw new Exception("退出最小进程模式后，定时任务调度器反而不在跑了");
                }

                // ⑦ 幂等：重复退出 / 重复进入都不该重复发事件
                minimalVm.ExitMinimalMode();
                if (exited != 1)
                {
                    throw new Exception("重复退出又发了一次 MinimalModeChanged(false)");
                }

                minimalVm.EnterMinimalMode();
                minimalVm.EnterMinimalMode();
                if (entered != 2)
                {
                    throw new Exception($"重复进入应按幂等只发一次事件，实际累计 {entered} 次");
                }
                minimalVm.ExitMinimalMode();

                // ⑧ 用户一动手就要恢复界面刷新（否则人在窗口前，坐标一直是死的）
                minimalVm.EnterMinimalMode();
                if (!minimalVm.IsMinimalMode || minimalVm.IsCursorTimerRunning)
                {
                    throw new Exception("准备条件不成立：应处于最小进程模式且坐标定时器已停");
                }
                minimalVm.NotifyUserActivity();
                if (minimalVm.IsMinimalMode || !minimalVm.IsCursorTimerRunning)
                {
                    throw new Exception("用户操作后应自动退出最小进程模式并恢复坐标刷新");
                }

                // ---- 界面：设置页有这张卡片，数字框的上下限与绑定值都对 ----
                var minimalWindow = new Views.MainWindow { DataContext = minimalVm };

                var idleBox = minimalWindow.FindControl<NumericUpDown>("MinimalModeIdleBox");
                if (idleBox is null)
                {
                    throw new Exception("设置页找不到最小进程模式的空闲秒数输入框");
                }
                if (idleBox.Minimum != 30m || idleBox.Maximum != 86400m)
                {
                    throw new Exception($"空闲秒数框上下限不对：{idleBox.Minimum}~{idleBox.Maximum}，应为 30~86400");
                }
                if (idleBox.Value != 180m)
                {
                    throw new Exception($"空闲秒数框显示的绑定值不对：{idleBox.Value}，期望 180");
                }

                if (!minimalVm.MinimalModeStatusText.Contains("完整模式", StringComparison.Ordinal))
                {
                    throw new Exception($"完整模式的状态文案不对：{minimalVm.MinimalModeStatusText}");
                }
                if (!minimalVm.MinimalModeButtonText.Contains("立即进入", StringComparison.Ordinal))
                {
                    throw new Exception($"完整模式的按钮文案不对：{minimalVm.MinimalModeButtonText}");
                }

                // 180 秒要能被说成"3 分"，不能直接甩一个 180 给用户
                if (!minimalVm.MinimalModeIdleSummary.Contains("3 分", StringComparison.Ordinal))
                {
                    throw new Exception($"空闲摘要文案不对：{minimalVm.MinimalModeIdleSummary}");
                }

                // 关掉自动进入后，摘要要如实说明
                minimalVm.MinimalModeEnabled = false;
                if (!minimalVm.MinimalModeIdleSummary.Contains("已关闭", StringComparison.Ordinal))
                {
                    throw new Exception($"关掉自动进入后的摘要文案不对：{minimalVm.MinimalModeIdleSummary}");
                }
                minimalVm.MinimalModeEnabled = true;
            }
            finally
            {
                minimalVm?.Dispose();
            }

            Console.WriteLine("[Verification] 36. 最小进程模式（阈值夹取 / 前台·忙碌·关开关不进 / 停界面定时器留任务调度 / 幂等 / 用户操作即恢复）通过。");
        }
    }

}
