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
    private static void Verify32MaskedDateTimeInput()
    {
        // 32. 掩码日期/时间输入：格式锁死 yyyy-MM-dd / HH:mm:ss，敲 5 → 05
        //     用户明确"不要自由输入框"。逻辑在 Services/MaskedEdit，纯函数，这里逐条验，
        //     最后再用真控件确认"外面塞进来的自由文本会被压成掩码"。
        {
            void AssertEqual(string what, string actual, string expected)
            {
                if (!string.Equals(actual, expected, StringComparison.Ordinal))
                {
                    throw new Exception($"{what}：实际 \"{actual}\"，期望 \"{expected}\"");
                }
            }

            // ---- 规范化：任意写法都压成掩码 ----
            AssertEqual("斜杠日期", Services.MaskedEdit.Normalize("2026/11/10", Services.MaskedShape.Date), "2026-11-10");
            AssertEqual("紧凑日期", Services.MaskedEdit.Normalize("20261110", Services.MaskedShape.Date), "2026-11-10");
            AssertEqual("全角日期", Services.MaskedEdit.Normalize("２０２６－１１－１０", Services.MaskedShape.Date), "2026-11-10");
            AssertEqual("空日期", Services.MaskedEdit.Normalize("", Services.MaskedShape.Date), "0000-00-00");
            AssertEqual("缺秒时间", Services.MaskedEdit.Normalize("16:05", Services.MaskedShape.Time), "16:05:00");
            AssertEqual("带垃圾字符", Services.MaskedEdit.Normalize("2026年11月10日", Services.MaskedShape.Date), "2026-11-10");

            // ---- 敲一位数字：能当十位就在原地等，当不了就补零跳段 ----
            var (text, caret, pending) = Services.MaskedEdit.TypeDigit("2026-11-10", 5, '5', Services.MaskedShape.Date);
            AssertEqual("月份敲 5", text, "2026-05-10");

            if (caret != 8 || pending != -1)
            {
                throw new Exception($"月份敲 5 后应跳到日段（caret=8）且无待定段，实际 caret={caret} pending={pending}");
            }

            var (text2, caret2, pending2) = Services.MaskedEdit.TypeDigit("2026-11-10", 5, '1', Services.MaskedShape.Date);
            AssertEqual("月份敲 1", text2, "2026-10-10");

            if (caret2 != 6 || pending2 != 1)
            {
                throw new Exception($"月份敲 1 后应停在月份第二位等输入，实际 caret={caret2} pending={pending2}");
            }

            var (text3, caret3, pending3) = Services.MaskedEdit.TypeDigit(text2, caret2, '2', Services.MaskedShape.Date);
            AssertEqual("月份再敲 2", text3, "2026-12-10");

            if (caret3 != 8 || pending3 != -1)
            {
                throw new Exception($"月份敲满两位后应跳到日段，实际 caret={caret3} pending={pending3}");
            }

            var (text4, _, _) = Services.MaskedEdit.TypeDigit("2026-11-10", 5, '0', Services.MaskedShape.Date);
            AssertEqual("月份敲 0", text4.Substring(5, 2), "00");

            // ---- 小时 >23 直接补零；分钟允许 50 这种，等失焦再翻成 05 ----
            var (hourText, hourCaret, hourPending) = Services.MaskedEdit.TypeDigit("16:05:00", 0, '9', Services.MaskedShape.Time);
            AssertEqual("小时敲 9", hourText.Substring(0, 2), "09");

            if (hourCaret != 3 || hourPending != -1)
            {
                throw new Exception($"小时敲 9 应补零并跳到分钟段，实际 caret={hourCaret} pending={hourPending}");
            }

            var (minuteText, minuteCaret, minutePending) = Services.MaskedEdit.TypeDigit("16:05:00", 3, '5', Services.MaskedShape.Time);
            AssertEqual("分钟敲 5 先按 50", minuteText.Substring(3, 2), "50");

            if (minuteCaret != 4 || minutePending != 1)
            {
                throw new Exception($"分钟敲 5 应停在第二位等输入，实际 caret={minuteCaret} pending={minutePending}");
            }

            AssertEqual("失焦补零", Services.MaskedEdit.PadPending(minuteText, minutePending, Services.MaskedShape.Time), "16:05:00");

            var (minuteText2, minuteCaret2, minutePending2) = Services.MaskedEdit.TypeDigit(minuteText, minuteCaret, '0', Services.MaskedShape.Time);
            AssertEqual("分钟敲满两位", minuteText2.Substring(3, 2), "50");
            AssertEqual("敲满两位不再补零", Services.MaskedEdit.PadPending(minuteText2, minutePending2, Services.MaskedShape.Time), "16:50:00");

            // ---- 第二位数字导致越界时夹到段上限（月份 19 → 12） ----
            var (clampText, clampCaret, clampPending) =
                Services.MaskedEdit.TypeDigit("2026-11-10", 5, '1', Services.MaskedShape.Date);

            var (clampText2, _, clampPending2) =
                Services.MaskedEdit.TypeDigit(clampText, clampCaret, '9', Services.MaskedShape.Date);

            AssertEqual("19 月夹到 12", clampText2.Substring(5, 2), "12");

            if (clampPending != 1 || clampPending2 != -1)
            {
                throw new Exception($"夹取前后待定段不对：{clampPending} → {clampPending2}");
            }

            // ---- 退格是按位清零，不左移 ----
            var (backText, backCaret) = Services.MaskedEdit.Backspace("2026-11-25", 10, Services.MaskedShape.Date);
            AssertEqual("退格清零", backText, "2026-11-20");

            if (backCaret != 9)
            {
                throw new Exception($"退格后光标应停在被清的那一位（9），实际 {backCaret}");
            }

            // ---- 真控件：外部塞进来的自由文本必须被压成掩码 ----
            var dateProbe = new Controls.MaskedDateBox { Shape = Services.MaskedShape.Date, Text = "2027/5/6" };

            if (dateProbe.Text != "2027-05-06")
            {
                throw new Exception($"日期掩码框没把 2027/5/6 压成 2027-05-06，实际 \"{dateProbe.Text}\"");
            }

            dateProbe.Text = "乱七八糟";
            AssertEqual("非数字文本", dateProbe.Text, "0000-00-00");

            var timeProbe = new Controls.MaskedDateBox { Shape = Services.MaskedShape.Time, Text = "9:7" };
            AssertEqual("时间掩码框", timeProbe.Text, "09:07:00");

            // ---- 模型侧：老配置 "16:05" 读出来显示成 16:05:00，写回也统一成带秒 ----
            var timeTask = new Models.ScheduledTask { Name = "时间自检", TimeOfDay = "16:05" };

            if (timeTask.TimeOfDayText != "16:05:00")
            {
                throw new Exception($"模型时间文本应是 16:05:00，实际 \"{timeTask.TimeOfDayText}\"");
            }

            timeTask.TimeOfDayText = "9:7:3";

            if (timeTask.TimeOfDay != "09:07:03")
            {
                throw new Exception($"9:7:3 应写回成 09:07:03，实际 \"{timeTask.TimeOfDay}\"");
            }

            if (!timeTask.SummaryText.Contains("09:07:03", StringComparison.Ordinal))
            {
                throw new Exception($"任务副标题应带完整时刻，实际 \"{timeTask.SummaryText}\"");
            }

            timeTask.TimeOfDayText = "不是时间";

            if (timeTask.TimeOfDay != "09:07:03")
            {
                throw new Exception($"解析不了的时间不该改坏原值，现在是 \"{timeTask.TimeOfDay}\"");
            }

            Console.WriteLine("[Verification] 32. 掩码日期/时间（格式锁死 / 敲 5 补 05 / 失焦补零 / 越界夹取 / 退格清零 / 老配置兼容）通过。");
        }
    }

    private static void Verify33AboutPage()
    {
        // 33. 关于页：名称 / logo / 版本 / 运行环境 / 作者 / B 站 / 实时内存
        //     用户要求把这些都摆在页面上，所以这里逐项确认"取值不是空的、不是占位符"。
        {
            var aboutWindow = new Views.MainWindow();
            ViewModels.MainViewModel? aboutVm = null;

            try
            {
                aboutVm = new ViewModels.MainViewModel();
                aboutWindow.DataContext = aboutVm;

                // ---- 运行时信息本身 ----
                if (!Services.AppInfo.Version.StartsWith("1.", StringComparison.Ordinal))
                {
                    throw new Exception($".NET 版本应为 csproj 里的 1.x，实际 \"{Services.AppInfo.Version}\"");
                }

                if (!Services.AppInfo.DotNetVersion.Contains(".NET", StringComparison.OrdinalIgnoreCase))
                {
                    throw new Exception($"运行时版本读出来是 \"{Services.AppInfo.DotNetVersion}\"，不像 .NET 描述");
                }

                if (!Services.AppInfo.AvaloniaVersion.StartsWith("12.", StringComparison.Ordinal))
                {
                    throw new Exception($"Avalonia 版本应为 12.x，实际 \"{Services.AppInfo.AvaloniaVersion}\"");
                }

                if (!Services.AppInfo.WindowsVersion.Contains("Windows", StringComparison.Ordinal))
                {
                    throw new Exception($"系统版本读出来是 \"{Services.AppInfo.WindowsVersion}\"");
                }

                if (Services.AppInfo.BilibiliUrl != "https://space.bilibili.com/192158726")
                {
                    throw new Exception("B 站链接不对：" + Services.AppInfo.BilibiliUrl);
                }

                // ---- 界面控件一个都不能少 ----
                string[] required =
                [
                    "AboutLogoImage", "AboutNameText", "AboutVersionTextBlock", "AboutAuthorTextBlock",
                    "AboutBilibiliButton", "AboutWindowsTextBlock", "AboutDotNetTextBlock",
                    "AboutAvaloniaTextBlock", "MemoryWorkingSetTextBlock", "MemoryPrivateTextBlock",
                    "MemoryManagedHeapTextBlock", "MemoryPeakTextBlock", "MemoryThreadsTextBlock",
                    "MemoryGcTextBlock", "MemoryGcCollectionsTextBlock", "AboutRefreshButton",
                ];

                foreach (string name in required)
                {
                    if (aboutWindow.FindControl<Control>(name) is null)
                    {
                        throw new Exception($"关于页缺少控件 {name}");
                    }
                }

                var aboutTabControl = Avalonia.LogicalTree.LogicalExtensions
                    .GetLogicalDescendants(aboutWindow)
                    .OfType<TabControl>()
                    .First();

                var aboutTabs = Avalonia.LogicalTree.LogicalExtensions
                    .GetLogicalDescendants(aboutTabControl)
                    .OfType<TabItem>()
                    .ToList();

                if (aboutTabs.Count != 6
                    || aboutTabs[^1].Header?.ToString() is not string aboutHeader
                    || !aboutHeader.Contains("关于", StringComparison.Ordinal))
                {
                    throw new Exception("最后一个页签不是「ℹ 关于」");
                }

                // ---- 绑定出来的文字 ----
                string nameText = aboutWindow.FindControl<TextBlock>("AboutNameText")!.Text ?? "";

                if (nameText != "MuAuto")
                {
                    throw new Exception($"关于页软件名是 \"{nameText}\"，期望 MuAuto");
                }

                string versionText = aboutWindow.FindControl<TextBlock>("AboutVersionTextBlock")!.Text ?? "";

                if (!versionText.StartsWith("版本 1.", StringComparison.Ordinal))
                {
                    throw new Exception($"关于页版本文本是 \"{versionText}\"");
                }

                string authorText = aboutWindow.FindControl<TextBlock>("AboutAuthorTextBlock")!.Text ?? "";

                if (authorText != "沐洵羽")
                {
                    throw new Exception($"作者是 \"{authorText}\"，期望 沐洵羽");
                }

                var bilibili = aboutWindow.FindControl<Button>("AboutBilibiliButton");

                if (bilibili?.Content?.ToString() != "space.bilibili.com/192158726")
                {
                    throw new Exception($"B 站按钮文本是 \"{bilibili?.Content}\"");
                }

                var logo = aboutWindow.FindControl<Image>("AboutLogoImage");

                if (logo?.Source is null)
                {
                    throw new Exception("关于页的 logo 没加载出来（AvaloniaResource 路径不对？）");
                }

                // ---- 内存读数必须是可解析的真实数字 ----
                static double ParseMegabytes(string text, string what)
                {
                    string number = text.Replace("MB", "", StringComparison.Ordinal)
                                        .Replace("GB", "", StringComparison.Ordinal)
                                        .Replace("KB", "", StringComparison.Ordinal)
                                        .Trim();

                    if (!double.TryParse(number, System.Globalization.NumberStyles.Float,
                            System.Globalization.CultureInfo.InvariantCulture, out double value))
                    {
                        throw new Exception($"{what} 读出来是 \"{text}\"，不是能解析的数字");
                    }

                    return text.Contains("GB", StringComparison.Ordinal) ? value * 1024 : value;
                }

                string workingSet = aboutWindow.FindControl<TextBlock>("MemoryWorkingSetTextBlock")!.Text ?? "";
                double workingSetMb = ParseMegabytes(workingSet, "工作集");

                if (workingSetMb < 20 || workingSetMb > 4096)
                {
                    throw new Exception($"工作集 {workingSet} 不在合理区间（20MB~4GB），统计口径可能错了");
                }

                foreach (string block in new[]
                         {
                             "MemoryPrivateTextBlock", "MemoryManagedHeapTextBlock", "MemoryPeakTextBlock",
                         })
                {
                    ParseMegabytes(aboutWindow.FindControl<TextBlock>(block)!.Text ?? "", block);
                }

                string managedHeap = aboutWindow.FindControl<TextBlock>("MemoryManagedHeapTextBlock")!.Text ?? "";

                if (ParseMegabytes(managedHeap, "托管堆") > workingSetMb + 1)
                {
                    throw new Exception($"托管堆 {managedHeap} 竟然比工作集 {workingSet} 还大，读数串了");
                }

                aboutVm.RefreshAboutInfoCommand.Execute(null);
            }
            finally
            {
                // 不 Close：OnClosing 会 SaveConfigAsync
                aboutVm?.Dispose();
            }

            Console.WriteLine("[Verification] 33. 关于页（名称 / logo / 版本 / 系统 / .NET / Avalonia / 作者 / B 站 / 内存读数可解析）通过。");
        }
    }

    private static void Verify34TimeThreeBoxes()
    {
        // 34. 时间改成"时 / 分 / 秒"三个两位框
        //     用户要求："时间这个输入框，直接改成三个框"。三段各自独立，离开框时补零 + 夹范围。
        {
            void AssertText(string what, string actual, string expected)
            {
                if (!string.Equals(actual, expected, StringComparison.Ordinal))
                {
                    throw new Exception($"{what}：实际 \"{actual}\"，期望 \"{expected}\"");
                }
            }

            // ---- 单段规范化 ----
            AssertText("敲 5 补零", Services.MaskedEdit.NormalizeSegment("5", 0, 59), "05");
            AssertText("空段归零", Services.MaskedEdit.NormalizeSegment("", 0, 59), "00");
            AssertText("分钟 99 夹到 59", Services.MaskedEdit.NormalizeSegment("99", 0, 59), "59");
            AssertText("小时 99 夹到 23", Services.MaskedEdit.NormalizeSegment("99", 0, 23), "23");
            AssertText("多于两位截断", Services.MaskedEdit.NormalizeSegment("050", 0, 59), "05");
            AssertText("全角数字", Services.MaskedEdit.NormalizeSegment("０７", 0, 59), "07");
            AssertText("非数字当空", Services.MaskedEdit.NormalizeSegment("ab", 0, 59), "00");

            // ---- 模型：三个框 ↔ TimeOfDay ----
            var segTask = new Models.ScheduledTask { Name = "三段自检", TimeOfDay = "07:08:09" };

            AssertText("小时初值", segTask.TimeHourText, "07");
            AssertText("分钟初值", segTask.TimeMinuteText, "08");
            AssertText("秒初值", segTask.TimeSecondText, "09");

            segTask.TimeHourText = "5";
            AssertText("改小时", segTask.TimeOfDay, "05:08:09");

            segTask.TimeMinuteText = "99";
            AssertText("分钟越界夹取", segTask.TimeOfDay, "05:59:09");

            segTask.TimeSecondText = "";
            AssertText("空输入保持原值", segTask.TimeOfDay, "05:59:09");

            segTask.TimeSecondText = "abcd";
            AssertText("非数字保持原值", segTask.TimeOfDay, "05:59:09");

            segTask.TimeSecondText = "30";
            AssertText("改秒", segTask.TimeOfDay, "05:59:30");

            segTask.TimeHourText = "5";
            AssertText("同一段再改一次", segTask.TimeOfDay, "05:59:30");

            segTask.TimeOfDay = "23:59:58";
            AssertText("整体改后小时框跟上", segTask.TimeHourText, "23");
            AssertText("整体改后分钟框跟上", segTask.TimeMinuteText, "59");
            AssertText("整体改后秒框跟上", segTask.TimeSecondText, "58");

            // ---- 界面：三个框都在，Max 对，绑定值对，旧单框已移除 ----
            var timeWindow = new Views.MainWindow();
            ViewModels.MainViewModel? timeVm = null;

            try
            {
                timeVm = new ViewModels.MainViewModel();
                timeWindow.DataContext = timeVm;

                var probeTask = new Models.ScheduledTask { Name = "时间框自检", TimeOfDay = "06:07:08" };
                timeVm.ScheduledTasks.Add(probeTask);
                timeVm.SelectedTask = probeTask;

                var hourBox = timeWindow.FindControl<Controls.NumberSegmentBox>("TaskHourBox");
                var minuteBox = timeWindow.FindControl<Controls.NumberSegmentBox>("TaskMinuteBox");
                var secondBox = timeWindow.FindControl<Controls.NumberSegmentBox>("TaskSecondBox");

                if (hourBox is null || minuteBox is null || secondBox is null)
                {
                    throw new Exception(
                        $"时间段三个框没找齐 (时={hourBox is not null}, 分={minuteBox is not null}, 秒={secondBox is not null})");
                }

                if (hourBox.Max != 23 || minuteBox.Max != 59 || secondBox.Max != 59)
                {
                    throw new Exception(
                        $"各段上限不对：时 {hourBox.Max} / 分 {minuteBox.Max} / 秒 {secondBox.Max}，应为 23 / 59 / 59");
                }

                AssertText("窗口里的小时框", hourBox.Text ?? "", "06");
                AssertText("窗口里的分钟框", minuteBox.Text ?? "", "07");
                AssertText("窗口里的秒框", secondBox.Text ?? "", "08");

                if (timeWindow.FindControl<Control>("TaskStartTimeBox") is not null)
                {
                    throw new Exception("旧的单框时间输入框 TaskStartTimeBox 还在，应该已经换成三个框");
                }

                // 改模型，三个框要跟着走
                probeTask.TimeOfDay = "18:45:30";
                AssertText("换时刻后小时框", hourBox.Text ?? "", "18");
                AssertText("换时刻后分钟框", minuteBox.Text ?? "", "45");
                AssertText("换时刻后秒框", secondBox.Text ?? "", "30");

                // ---- 聚焦不自动全选 ----
                //     曾经做过"点进去就全选"，用户明确否掉了：点进去往往只想改一位，
                //     一敲整个值都没了。现在想整段换值由用户自己双击 / 拖动 / Ctrl+A。
                //     这条守的是"聚焦不改变选区"，防止有人又把 SelectAll 加回构造函数。
                var plainBox = new Controls.NumberSegmentBox
                {
                    Text = "05",
                    Min = 0,
                    Max = 59,
                    Digits = 2,
                };

                var boxHost = new Window { Width = 220, Height = 120 };
                boxHost.Content = plainBox;
                boxHost.Show();

                plainBox.Focus();

                // 先确认真的聚焦上了，否则"没有选区"是句废话（没聚焦当然没选区）
                if (!plainBox.IsFocused)
                {
                    throw new Exception("数字段输入框没能获得焦点，这条「聚焦不全选」的检查没验到实处");
                }

                if (plainBox.SelectionEnd > plainBox.SelectionStart)
                {
                    throw new Exception(
                        $"聚焦时框里出现了选区（{plainBox.SelectionStart}~{plainBox.SelectionEnd}），"
                        + "说明又加回了「聚焦即全选」—— 用户要求点进去别自动全选");
                }

                boxHost.Close();
            }
            finally
            {
                // 不 Close：OnClosing 会 SaveConfigAsync
                timeVm?.Dispose();
            }

            Console.WriteLine("[Verification] 34. 时间三段框（时/分/秒各一个两位框 / 上限 23·59·59 / 补零夹取 / 模型双向 / 聚焦不全选）通过。");
        }
    }

    private static void Verify35DateThreeBoxes()
    {
        // 35. 日期改成"年 / 月 / 日"三个框
        //     和时间的三段框同一套机制，区别是年 4 位、且组合要过一个"这天存不存在"的校验。
        {
            void AssertText(string what, string actual, string expected)
            {
                if (!string.Equals(actual, expected, StringComparison.Ordinal))
                {
                    throw new Exception($"{what}：实际 \"{actual}\"，期望 \"{expected}\"");
                }
            }

            // ---- 四位数段（年）的规范化 ----
            AssertText("年补零", Services.MaskedEdit.NormalizeSegment("2026", 1, 9999, 4), "2026");
            AssertText("年不足四位", Services.MaskedEdit.NormalizeSegment("26", 1, 9999, 4), "0026");
            AssertText("年超四位截断", Services.MaskedEdit.NormalizeSegment("20261", 1, 9999, 4), "2026");
            AssertText("月夹取", Services.MaskedEdit.NormalizeSegment("13", 1, 12), "12");
            AssertText("月补零", Services.MaskedEdit.NormalizeSegment("5", 1, 12), "05");
            AssertText("日空回落下限", Services.MaskedEdit.NormalizeSegment("", 1, 31), "01");

            // ---- 模型：三段 ↔ StartDate ----
            var dateTask = new Models.ScheduledTask { Name = "日期自检", StartDate = new DateTime(2026, 12, 24) };

            AssertText("年初值", dateTask.StartYearText, "2026");
            AssertText("月初值", dateTask.StartMonthText, "12");
            AssertText("日初值", dateTask.StartDayText, "24");

            dateTask.StartYearText = "2028";
            AssertText("改年", dateTask.StartDate.ToString("yyyy-MM-dd"), "2028-12-24");

            dateTask.StartMonthText = "5";
            AssertText("改月", dateTask.StartDate.ToString("yyyy-MM-dd"), "2028-05-24");

            dateTask.StartDayText = "3";
            AssertText("改日", dateTask.StartDate.ToString("yyyy-MM-dd"), "2028-05-03");

            dateTask.StartDayText = "";
            AssertText("空输入保持原值", dateTask.StartDate.ToString("yyyy-MM-dd"), "2028-05-03");

            dateTask.StartDayText = "xx";
            AssertText("非数字保持原值", dateTask.StartDate.ToString("yyyy-MM-dd"), "2028-05-03");

            // 不存在的日期：正月 31 → 改月到 2 月，2 月没有 31 号
            var impossible = new Models.ScheduledTask { StartDate = new DateTime(2026, 1, 31) };
            impossible.StartMonthText = "2";

            if (!impossible.IsStartDateTextInvalid)
            {
                throw new Exception("2026-01-31 改成 2 月（等于 2 月 31 日）应判非法并描红");
            }

            AssertText("非法组合不动原日期", impossible.StartDate.ToString("yyyy-MM-dd"), "2026-01-31");

            // 被拒的那次改动不会留下痕迹：日改成 28（此时还是 1 月，合法）→ 描红消失
            impossible.StartDayText = "28";

            if (impossible.IsStartDateTextInvalid)
            {
                throw new Exception("把日改成 28 之后应恢复合法（2026-01-28）");
            }

            AssertText("改日后", impossible.StartDate.ToString("yyyy-MM-dd"), "2026-01-28");

            // 再改月，这次 2 月 28 日是存在的
            impossible.StartMonthText = "2";

            if (impossible.IsStartDateTextInvalid)
            {
                throw new Exception("2026-02-28 应合法");
            }

            AssertText("合法组合生效", impossible.StartDate.ToString("yyyy-MM-dd"), "2026-02-28");

            // 平年 2 月 29 也不合法
            var leap = new Models.ScheduledTask { StartDate = new DateTime(2026, 2, 28) };
            leap.StartDayText = "29";

            if (!leap.IsStartDateTextInvalid || leap.StartDate.Day != 28)
            {
                throw new Exception("2026 是平年，2 月 29 日应判非法且不改原日期");
            }

            // ---- 界面：三个框在、位数对、日历按钮还在 ----
            var dateWindow = new Views.MainWindow();
            ViewModels.MainViewModel? dateVm = null;

            try
            {
                dateVm = new ViewModels.MainViewModel();
                dateWindow.DataContext = dateVm;

                var probe = new Models.ScheduledTask { Name = "日期框自检", StartDate = new DateTime(2027, 3, 9) };
                dateVm.ScheduledTasks.Add(probe);
                dateVm.SelectedTask = probe;

                var yearBox = dateWindow.FindControl<Controls.NumberSegmentBox>("TaskStartYearBox");
                var monthBox = dateWindow.FindControl<Controls.NumberSegmentBox>("TaskStartMonthBox");
                var dayBox = dateWindow.FindControl<Controls.NumberSegmentBox>("TaskStartDayBox");

                if (yearBox is null || monthBox is null || dayBox is null)
                {
                    throw new Exception("年月日三个框没找齐");
                }

                if (yearBox.Digits != 4 || monthBox.Digits != 2 || dayBox.Digits != 2)
                {
                    throw new Exception(
                        $"位数不对：年 {yearBox.Digits} / 月 {monthBox.Digits} / 日 {dayBox.Digits}，应为 4 / 2 / 2");
                }

                if (monthBox.Max != 12 || dayBox.Max != 31)
                {
                    throw new Exception($"月/日上限不对：{monthBox.Max} / {dayBox.Max}");
                }

                AssertText("窗口里的年框", yearBox.Text ?? "", "2027");
                AssertText("窗口里的月框", monthBox.Text ?? "", "03");
                AssertText("窗口里的日框", dayBox.Text ?? "", "09");

                if (dateWindow.FindControl<Control>("TaskStartDateBox") is not null)
                {
                    throw new Exception("旧的整串日期框 TaskStartDateBox 还在，应已换成三个框");
                }

                // 📅 日历照样能改日期，三个框要跟着走
                probe.StartDateCalendar = new DateTime(2029, 6, 15);
                AssertText("日历改后年框", yearBox.Text ?? "", "2029");
                AssertText("日历改后月框", monthBox.Text ?? "", "06");
                AssertText("日历改后日框", dayBox.Text ?? "", "15");
            }
            finally
            {
                dateVm?.Dispose();
            }

            Console.WriteLine("[Verification] 35. 日期三段框（年 4 位/月 12/日 31 / 补零夹取 / 2 月 31 与平年 2 月 29 描红 / 日历联动）通过。");
        }
    }

}
