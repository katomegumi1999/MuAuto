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
    private static void Verify17UiStructureAndMacroPanel()
    {
        // 17. 界面结构自检：两个日志区（右栏第一块 / 与左栏等宽 / 固定高度 / 具名滚动器）+ 核心宏控制 2×2
        // 布局是"编译完全通过、运行时只是没显示"的重灾区（改坏过两次），所以直接把结构验出来。
        var layoutWindow = new Views.MainWindow();

        var runtimeScroll = layoutWindow.FindControl<ScrollViewer>("RuntimeLogScroll");
        var clickerScroll = layoutWindow.FindControl<ScrollViewer>("AutoClickerLogScroll");
        if (runtimeScroll is null || clickerScroll is null)
        {
            throw new Exception(
                $"日志滚动器缺失 (runtime={runtimeScroll is not null}, clicker={clickerScroll is not null})：" +
                "日志刷出来不会自动滚到底，ScrollLogToEnd 也找不到目标");
        }

        (ScrollViewer Scroll, string Label)[] logPairs =
        [
            (runtimeScroll, "运行日志"),
            (clickerScroll, "连点日志"),
        ];

        foreach (var (scroll, label) in logPairs)
        {
            // 结构：Border（日志卡片）> Grid > ScrollViewer
            if (scroll.Parent is not Grid logGrid || logGrid.Parent is not Border logBorder)
            {
                throw new Exception($"{label}结构不是 Border > Grid > ScrollViewer");
            }

            if (!logBorder.Height.Equals(220d))
            {
                throw new Exception($"{label}固定高度不是 220，实际 {logBorder.Height}");
            }

            if (Grid.GetRow(scroll) != 1)
            {
                throw new Exception($"{label}正文应在日志卡片第 2 行，实际 row={Grid.GetRow(scroll)}");
            }

            // 必须挂在「右栏」StackPanel 里（响应式面板的第 2 个子元素），宽度才会和左栏一致
            if (logBorder.Parent is not StackPanel logColumn)
            {
                throw new Exception($"{label}不在 StackPanel 里（实际挂在 {logBorder.Parent?.GetType().Name}）");
            }

            if (logColumn.Parent is not Controls.ResponsiveTwoColumnPanel columnHost)
            {
                throw new Exception($"{label}所在的列不在响应式面板里（实际 {logColumn.Parent?.GetType().Name}）");
            }

            if (columnHost.Children.Count != 2 || !ReferenceEquals(columnHost.Children[1], logColumn))
            {
                throw new Exception($"{label}必须挂在右栏（响应式面板的第 2 个子元素）");
            }

            // 日志是右栏第一块，其它设置排在它下方
            if (logColumn.Children.Count == 0 || !ReferenceEquals(logColumn.Children[0], logBorder))
            {
                throw new Exception($"{label}不是右栏第一块，其它设置应该排在日志下方");
            }

            if (scroll.Content is not ItemsControl logItems || logItems.ItemTemplate is null)
            {
                throw new Exception($"{label}没有 ItemsControl 或丢了 LogEntryTemplate");
            }
        }

        var logicalNodes = Avalonia.LogicalTree.LogicalExtensions.GetLogicalDescendants(layoutWindow).ToList();

        TextBlock? FindTitle(string text)
        {
            foreach (var node in logicalNodes)
            {
                if (node is TextBlock tb && tb.Text == text) return tb;
            }

            return null;
        }

        // 核心宏控制：4 个按钮必须铺满 2×2
        var coreTitle = FindTitle("🎮 核心宏控制");
        if (coreTitle?.Parent is not StackPanel corePanel
            || corePanel.Children.FirstOrDefault(c => c is Grid) is not Grid buttonGrid)
        {
            throw new Exception("找不到「核心宏控制」卡片里的按钮网格");
        }

        if (buttonGrid.RowDefinitions.Count != 2 || buttonGrid.ColumnDefinitions.Count != 2)
        {
            throw new Exception(
                $"核心宏控制应为 2×2，实际 {buttonGrid.RowDefinitions.Count} 行 × {buttonGrid.ColumnDefinitions.Count} 列");
        }

        var slots = new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal);
        foreach (var child in buttonGrid.Children)
        {
            if (child is Button) slots.Add($"{Grid.GetRow(child)},{Grid.GetColumn(child)}");
        }

        if (!slots.SetEquals(new[] { "0,0", "0,1", "1,0", "1,1" }))
        {
            throw new Exception("核心宏控制 4 个按钮没有铺满 2×2：" + string.Join(" | ", slots));
        }

        // 连点控制必须留在左栏第一张卡片（用户要求"放在左上"）
        var clickerTitle = FindTitle("🎮 连点控制与运行状态");
        if (clickerTitle?.Parent is not StackPanel clickerInner
            || clickerInner.Parent is not Border clickerCard
            || clickerCard.Parent is not StackPanel clickerColumn)
        {
            throw new Exception("找不到「连点控制与运行状态」卡片");
        }

        if (clickerColumn.Children.Count == 0 || !ReferenceEquals(clickerColumn.Children[0], clickerCard))
        {
            throw new Exception("「连点控制与运行状态」不在连点页左栏第一张卡片");
        }

        // 延时录制 / 回放的输入必须还在（改布局时最容易连带删掉）
        if (FindTitle("延时录制 (秒):") is null || FindTitle("延时回放 (秒):") is null)
        {
            throw new Exception("核心宏控制里缺少延时录制 / 延时回放的输入框");
        }

        // 最小尺寸限制已移除，两个方向都能往小拖
        if (layoutWindow.MinWidth != 0 || layoutWindow.MinHeight != 0)
        {
            throw new Exception(
                $"最小尺寸限制应已移除，实际 MinWidth={layoutWindow.MinWidth}, MinHeight={layoutWindow.MinHeight}");
        }

        layoutWindow.Close();

        Console.WriteLine("[Verification] 17. 界面结构（日志在右栏首位 / 220 高 / 响应式两列 / 2×2 按钮 / 连点置顶 / 延时输入 / 无最小尺寸）通过。");
    }

    private static void Verify21ResponsiveLayout()
    {
        // 21. 响应式两列布局：宽窗口左右并排，窄窗口把右栏下移成单列
        // 布局行为最容易"看着对其实没生效"，这里直接量坐标。
        var respPanel = new Controls.ResponsiveTwoColumnPanel
        {
            ColumnMinWidth = 420,
            ColumnSpacing = 12,
            RowSpacing = 10,
        };
        var leftCard = new Border { MinHeight = 100 };
        var rightCard = new Border { MinHeight = 60 };
        respPanel.Children.Add(leftCard);
        respPanel.Children.Add(rightCard);

        // 宽：左右并排
        respPanel.Measure(new Size(1000, double.PositiveInfinity));
        respPanel.Arrange(new Rect(0, 0, 1000, 200));

        if (Math.Abs(leftCard.Bounds.Y - rightCard.Bounds.Y) > 0.5)
        {
            throw new Exception($"宽窗口应左右并排，实际 Y 不一致: {leftCard.Bounds.Y} / {rightCard.Bounds.Y}");
        }

        if (rightCard.Bounds.X <= leftCard.Bounds.X)
        {
            throw new Exception("宽窗口时右栏应排在左栏右侧");
        }

        // 窄：右栏下移
        respPanel.Measure(new Size(600, double.PositiveInfinity));
        respPanel.Arrange(new Rect(0, 0, 600, 400));

        if (Math.Abs(leftCard.Bounds.X - rightCard.Bounds.X) > 0.5)
        {
            throw new Exception("窄窗口时两栏应上下对齐（同一个 X）");
        }

        if (rightCard.Bounds.Y <= leftCard.Bounds.Y)
        {
            throw new Exception("窄窗口时右栏应下移到左栏下方");
        }

        double actualGap = rightCard.Bounds.Y - (leftCard.Bounds.Y + leftCard.Bounds.Height);
        if (Math.Abs(actualGap - 10) > 0.5)
        {
            throw new Exception($"窄窗口时行间距应为 10，实际 {actualGap}");
        }

        Console.WriteLine(
            $"[Verification] 21. 响应式布局（宽→并排 / 窄→右栏下移，Y={rightCard.Bounds.Y:0.#}，行距 {actualGap:0.#}）通过。");
    }

    private static void Verify23ScheduledTaskComboBinding()
    {
        // 23. 定时任务下拉框：枚举必须显示中文，且模板走编译期绑定
        //     这三处原本是 x:CompileBindings="False" + {Binding}，发布时会给
        //     IL2026/IL3050（ReflectionBinding 依赖动态代码），NativeAOT 裁剪后可能静默失效。
        //
        //     注意：不能按 ItemsSource 里的枚举类型去认 ComboBox —— 自检里 new MainWindow()
        //     没有 DataContext（那是 App.OnFrameworkInitializationCompleted 注入的），
        //     ItemsSource 全是 null。改成直接拿模板本身渲染探针值：x:DataType 的正确性由
        //     编译器保证，运行期只需要确认"空路径的编译期绑定真的产出了文本"。
        {
            var enumWindow = new Views.MainWindow();
            try
            {
                // 任务页有 4 个带模板的下拉框：脚本文件（ScriptEntry）+ 脚本类型/执行周期/星期（枚举）。
                // 脚本下拉按名字摘出来单独验，其余三个枚举框统一验。
                var scriptCombo = enumWindow.FindControl<ComboBox>("TaskScriptComboBox");

                if (scriptCombo is null)
                {
                    throw new Exception("找不到脚本下拉 TaskScriptComboBox");
                }

                List<ComboBox> templated = Avalonia.LogicalTree.LogicalExtensions
                    .GetLogicalDescendants(enumWindow)
                    .OfType<ComboBox>()
                    .Where(c => c.ItemTemplate is not null)
                    .ToList();

                if (templated.Count != 4)
                {
                    throw new Exception(
                        $"Tab4 应有 4 个带 ItemTemplate 的下拉框（脚本文件 / 脚本类型 / 执行周期 / 星期），" +
                        $"实际 {templated.Count} 个");
                }

                List<ComboBox> enumCombos = templated
                    .Where(c => !ReferenceEquals(c, scriptCombo))
                    .ToList();

                if (enumCombos.Count != 3)
                {
                    throw new Exception($"枚举下拉框应有 3 个，实际 {enumCombos.Count} 个");
                }

                (object Probe, string Expected)[] cases =
                [
                    (Models.TaskScriptType.Vbs, "VBScript (.vbs)"),
                    (Models.TaskRepeatMode.Interval, "按间隔"),
                    (DayOfWeek.Thursday, "周四"),
                ];

                var built = new List<(Control Ctrl, string Expected, string What)>();
                for (int i = 0; i < enumCombos.Count; i++)
                {
                    foreach (var (probe, expectedText) in cases)
                    {
                        // 空路径绑定：DataContext 就是枚举值本身
                        Control ctrl = enumCombos[i].ItemTemplate!.Build(probe) as Control
                            ?? throw new Exception($"第 {i + 1} 个下拉框的 ItemTemplate 没有产出控件");

                        ctrl.DataContext = probe;
                        built.Add((ctrl, expectedText, $"第 {i + 1} 个下拉框 / {probe.GetType().Name}"));
                    }
                }

                // 脚本下拉：根是 StackPanel，显示名 + 类型。没有模板时 ComboBox 会 ToString()，
                // 界面上直接显示 "MuAuto.Models.ScriptEntry"（用户截图里就是这个）。
                Models.ScriptEntry probeEntry = new(
                    "自检脚本.ps1", Models.TaskScriptType.Vbs, 128, new DateTime(2026, 11, 10, 10, 0, 0));

                Control scriptProbe = scriptCombo.ItemTemplate!.Build(probeEntry) as Control
                    ?? throw new Exception("脚本下拉的 ItemTemplate 没有产出控件");

                scriptProbe.DataContext = probeEntry;

                // 编译期绑定是延迟应用的（挂进逻辑树才激活），拿一个用完即关的小窗口当宿主
                var host = new Window { Width = 420, Height = 320 };
                var hostPanel = new StackPanel();
                foreach (var entry in built)
                {
                    hostPanel.Children.Add(entry.Ctrl);
                }

                hostPanel.Children.Add(scriptProbe);

                host.Content = hostPanel;
                host.Show();

                foreach (var entry in built)
                {
                    string? text = (entry.Ctrl as TextBlock)?.Text;
                    if (text != entry.Expected)
                    {
                        throw new Exception(
                            $"{entry.What} 渲染出 \"{text}\"，期望 \"{entry.Expected}\"：" +
                            "枚举自绑定的编译期绑定没生效（AOT 发布后会显示空白）");
                    }
                }

                List<string> scriptTexts = Avalonia.LogicalTree.LogicalExtensions
                    .GetLogicalDescendants(scriptProbe)
                    .OfType<TextBlock>()
                    .Select(static block => block.Text ?? string.Empty)
                    .ToList();

                if (!scriptTexts.Contains("自检脚本"))
                {
                    throw new Exception(
                        $"脚本下拉渲染成 [{string.Join(" | ", scriptTexts)}]，没显示脚本名" +
                        "（缺 ItemTemplate 时会退化成 MuAuto.Models.ScriptEntry）");
                }

                host.Close();
            }
            finally
            {
                enumWindow.Close();
            }

            Console.WriteLine("[Verification] 23. 定时任务下拉框（4 个模板 / 枚举中文渲染 / 脚本显示名而非类型名 / 编译期绑定无反射）通过。");
        }
    }

    private static void Verify24ControlBindingTypes()
    {
        // 24. 控件值类型必须和绑定源类型一致
        //     Avalonia 在"写回源属性"时不做宽松转换：DateTime → DateTimeOffset? 会抛
        //     "Could not convert '2026/11/10 00:00:00' (System.DateTime) to
        //      'System.Nullable`1[System.DateTimeOffset]'"，于是"一点新建就崩"。
        //     decimal? → int 是同一类问题（清空输入框写 null）。
        //     这里比对的是控件 DP 的真实类型，不是手抄的字符串，改 XAML 或改模型都能撞出来。
        {
            void AssertType(string what, Type controlValueType, Type sourceType, string sourceProp)
            {
                if (controlValueType != sourceType)
                {
                    throw new Exception(
                        $"{what}：控件值类型是 {controlValueType}，绑定源 {sourceProp} 是 {sourceType}" +
                        "——类型不一致会在赋值瞬间抛 InvalidCastException");
                }
            }

            var taskType = typeof(Models.ScheduledTask);

            AssertType(
                "Calendar.SelectedDate",
                Calendar.SelectedDateProperty.PropertyType,
                taskType.GetProperty(nameof(Models.ScheduledTask.StartDateCalendar))!.PropertyType,
                nameof(Models.ScheduledTask.StartDateCalendar));

            AssertType(
                "Calendar.DisplayDate",
                Calendar.DisplayDateProperty.PropertyType,
                taskType.GetProperty(nameof(Models.ScheduledTask.StartDate))!.PropertyType,
                nameof(Models.ScheduledTask.StartDate));

            AssertType(
                "NumericUpDown.Value（间隔分钟）",
                NumericUpDown.ValueProperty.PropertyType,
                taskType.GetProperty(nameof(Models.ScheduledTask.IntervalMinutesValue))!.PropertyType,
                nameof(Models.ScheduledTask.IntervalMinutesValue));

            AssertType(
                "NumericUpDown.Value（超时秒）",
                NumericUpDown.ValueProperty.PropertyType,
                taskType.GetProperty(nameof(Models.ScheduledTask.TimeoutSecondsValue))!.PropertyType,
                nameof(Models.ScheduledTask.TimeoutSecondsValue));

            // 语义：DatePicker 只决定日期，时刻归 TimeOfDay；清空（null）不能把任务改成 0001 年
            var proxyTask = new Models.ScheduledTask { StartDate = new DateTime(2026, 11, 10) };

            proxyTask.StartDateCalendar = new DateTime(2027, 3, 5, 18, 42, 0);
            if (proxyTask.StartDate != new DateTime(2027, 3, 5))
            {
                throw new Exception($"StartDateCalendar 没有把日期写回 StartDate，实际 {proxyTask.StartDate:O}");
            }

            proxyTask.StartDateCalendar = null;
            if (proxyTask.StartDate != new DateTime(2027, 3, 5))
            {
                throw new Exception($"StartDateCalendar 收到 null 时不应改动日期，实际变成了 {proxyTask.StartDate:O}");
            }

            // 手输文本 → StartDate；非法输入保持原值并置描红标记
            proxyTask.StartDateText = "2028/7/9";
            if (proxyTask.StartDate != new DateTime(2028, 7, 9) || proxyTask.IsStartDateTextInvalid)
            {
                throw new Exception($"StartDateText 没把 \"2028/7/9\" 解析进 StartDate，实际 {proxyTask.StartDate:O}");
            }

            proxyTask.StartDateText = "2028年13月40日";
            if (proxyTask.StartDate != new DateTime(2028, 7, 9))
            {
                throw new Exception($"非法日期文本不应改动 StartDate，实际变成了 {proxyTask.StartDate:O}");
            }

            if (!proxyTask.IsStartDateTextInvalid)
            {
                throw new Exception("非法日期文本没有置起 IsStartDateTextInvalid（输入框不会描红）");
            }

            proxyTask.StartDateText = "2029-01-02";
            if (proxyTask.IsStartDateTextInvalid || proxyTask.StartDate != new DateTime(2029, 1, 2))
            {
                throw new Exception("改回合法日期后应清除描红并更新 StartDate");
            }

            // 日历改日期后，手输框文本要跟着刷新（通知链要通）
            proxyTask.StartDateCalendar = new DateTime(2030, 6, 7);
            if (proxyTask.StartDateText != "2030-06-07")
            {
                throw new Exception($"日历改日期后 StartDateText 没跟着刷新，还是 \"{proxyTask.StartDateText}\"");
            }

            // 语义：清空 NumericUpDown 回落到下限，而不是 0（0 分钟的间隔会疯狂连跑）
            proxyTask.IntervalMinutes = 60;
            proxyTask.IntervalMinutesValue = null;
            if (proxyTask.IntervalMinutes != Models.ScheduledTask.IntervalMinutesMin)
            {
                throw new Exception($"间隔清空应回落到下限 {Models.ScheduledTask.IntervalMinutesMin}，实际 {proxyTask.IntervalMinutes}");
            }

            proxyTask.IntervalMinutesValue = 0m;
            if (proxyTask.IntervalMinutes != Models.ScheduledTask.IntervalMinutesMin)
            {
                throw new Exception($"间隔下限没夹住，实际 {proxyTask.IntervalMinutes}");
            }

            proxyTask.TimeoutSeconds = 120;
            proxyTask.TimeoutSecondsValue = null;
            if (proxyTask.TimeoutSeconds != Models.ScheduledTask.TimeoutSecondsMin)
            {
                throw new Exception($"超时清空应回落到下限 {Models.ScheduledTask.TimeoutSecondsMin}，实际 {proxyTask.TimeoutSeconds}");
            }

            // 关键回归：新建任务（默认值）三个视图都要能立刻读出值，且不抛异常
            var freshTask = new Models.ScheduledTask();
            if (freshTask.StartDateCalendar != DateTime.Today)
            {
                throw new Exception("新建任务的 StartDateCalendar 应为今天");
            }

            if (freshTask.StartDateText != Services.ScheduledDateText.FormatDate(DateTime.Today))
            {
                throw new Exception($"新建任务的 StartDateText 应为今天，实际 \"{freshTask.StartDateText}\"");
            }

            if (freshTask.IsStartDateTextInvalid)
            {
                throw new Exception("新建任务的日期文本不应是非法状态");
            }

            Console.WriteLine("[Verification] 24. 控件类型对齐（Calendar/DateTime?、NumericUpDown/decimal?、日期文本解析与描红、清空回落下限）通过。");
        }
    }

    private static void Verify25RealWindowTaskBinding()
    {
        // 25. 真窗口 + 真 ViewModel 走一遍"选中任务 → 设置面板出现 → 控件绑定求值"
        //     第 24 项只比类型，这里走用户实际踩的那条路径。类型不匹配时异常就发生在
        //     DatePicker 求值这一刻（用户报的"一点新建就提示这个"）。
        //     不用 AddScheduledTaskCommand：它会 SaveConfigAsync，往 config.json 里留测试数据。
        {
            var realWindow = new Views.MainWindow();
            ViewModels.MainViewModel? realVm = null;
            Models.ScheduledTask? probeTask = null;
            try
            {
                realVm = new ViewModels.MainViewModel();
                realWindow.DataContext = realVm;

                probeTask = new Models.ScheduledTask
                {
                    Name = "自检任务",
                    StartDate = new DateTime(2026, 12, 24),
                    IntervalMinutes = 30,
                    TimeoutSeconds = 45,
                    RepeatMode = Models.TaskRepeatMode.Interval,
                };

                realVm.ScheduledTasks.Add(probeTask);
                realVm.SelectedTask = probeTask;

                var nodes = Avalonia.LogicalTree.LogicalExtensions
                    .GetLogicalDescendants(realWindow)
                    .ToList();

                TextBox? yearBox = realWindow.FindControl<TextBox>("TaskStartYearBox");
                TextBox? monthBox = realWindow.FindControl<TextBox>("TaskStartMonthBox");
                TextBox? dayBox = realWindow.FindControl<TextBox>("TaskStartDayBox");

                if (yearBox is null || monthBox is null || dayBox is null)
                {
                    throw new Exception(
                        $"窗口里找不到年/月/日三个输入框 (年={yearBox is not null}, 月={monthBox is not null}, 日={dayBox is not null})");
                }

                if (yearBox.Text != "2026" || monthBox.Text != "12" || dayBox.Text != "24")
                {
                    throw new Exception(
                        $"选中任务后日期框显示 {yearBox.Text}-{monthBox.Text}-{dayBox.Text}，期望 2026-12-24 —— " +
                        "绑定没激活或格式没规范化");
                }

                // 手输：直接改模型（等价于输入框失焦提交），三段文本应跟着规范化
                probeTask.StartDateText = "2027/5/6";
                if (probeTask.StartDate != new DateTime(2027, 5, 6))
                {
                    throw new Exception($"手输 2027/5/6 没生效，模型是 {probeTask.StartDate:O}");
                }

                if (yearBox.Text != "2027" || monthBox.Text != "05" || dayBox.Text != "06")
                {
                    throw new Exception(
                        $"手输后日期框应显示 2027-05-06，实际 {yearBox.Text}-{monthBox.Text}-{dayBox.Text}");
                }

                // 非法输入：模型日期不动，三个框都描红（Classes.invalid）
                probeTask.StartDateText = "不是日期";
                if (!probeTask.IsStartDateTextInvalid)
                {
                    throw new Exception("非法日期没有置起 IsStartDateTextInvalid");
                }

                if (probeTask.StartDate != new DateTime(2027, 5, 6))
                {
                    throw new Exception($"非法日期把 StartDate 改坏了：{probeTask.StartDate:O}");
                }

                if (!yearBox.Classes.Contains("invalid")
                    || !monthBox.Classes.Contains("invalid")
                    || !dayBox.Classes.Contains("invalid"))
                {
                    throw new Exception("非法日期时三个日期框没有全部描红");
                }

                probeTask.StartDateText = "2028-01-02";
                if (yearBox.Classes.Contains("invalid") || yearBox.Text != "2028")
                {
                    throw new Exception($"改回合法日期后描红应消失、文本应更新，实际 \"{yearBox.Text}\"");
                }

                // 📅 按钮必须挂着一个 Calendar，否则日历选择这条路就断了
                var calendarButton = realWindow.FindControl<Button>("TaskCalendarButton");

                if (calendarButton?.Flyout is not Flyout calendarFlyout
                    || calendarFlyout.Content is not Calendar)
                {
                    throw new Exception("📅 按钮没挂 Calendar 弹出面板");
                }

                // 按名字找，不按 Maximum 找：最小进程模式的空闲秒数框上限也是 86400，
                // 跟"超时(秒)"撞了，用 Maximum 当指纹会摸错控件（真踩过）。
                NumericUpDown? intervalBox = nodes.OfType<NumericUpDown>()
                    .FirstOrDefault(n => n.Maximum == Models.ScheduledTask.IntervalMinutesMax);

                NumericUpDown? timeoutBox = realWindow.FindControl<NumericUpDown>("TaskTimeoutBox")
                    ?? nodes.OfType<NumericUpDown>()
                        .FirstOrDefault(n => n.Maximum == Models.ScheduledTask.TimeoutSecondsMax);

                if (timeoutBox is not null && timeoutBox.Maximum != Models.ScheduledTask.TimeoutSecondsMax)
                {
                    throw new Exception(
                        $"超时(秒)输入框的上限被改成了 {timeoutBox.Maximum}，应为 {Models.ScheduledTask.TimeoutSecondsMax}");
                }

                if (intervalBox is null || timeoutBox is null)
                {
                    throw new Exception(
                        $"间隔/超时输入框缺失 (interval={intervalBox is not null}, timeout={timeoutBox is not null})");
                }

                if (intervalBox.Value != 30m)
                {
                    throw new Exception($"间隔输入框显示 {intervalBox.Value?.ToString() ?? "null"}，期望 30");
                }

                if (timeoutBox.Value != 45m)
                {
                    throw new Exception($"超时输入框显示 {timeoutBox.Value?.ToString() ?? "null"}，期望 45");
                }

                // 反向：控件改值要能写回模型（TwoWay 是否真的成立）
                intervalBox.Value = 90m;
                if (probeTask.IntervalMinutes != 90)
                {
                    throw new Exception($"间隔输入框写回失败，模型仍是 {probeTask.IntervalMinutes}");
                }

                // 清空输入框：这条以前会抛 '(null)' → Int32
                intervalBox.Value = null;
                if (intervalBox.Value != Models.ScheduledTask.IntervalMinutesMin
                    || probeTask.IntervalMinutes != Models.ScheduledTask.IntervalMinutesMin)
                {
                    throw new Exception(
                        $"清空间隔后应回落到 {Models.ScheduledTask.IntervalMinutesMin}，" +
                        $"控件={intervalBox.Value?.ToString() ?? "null"} 模型={probeTask.IntervalMinutes}");
                }
            }
            finally
            {
                // 注意：这里刻意不调用 realWindow.Close()。
                // MainWindow.OnClosing 会 await SaveConfigAsync()，而自检往 ScheduledTasks 里
                // 加过探针任务 —— 一关窗就会把它写进 exe 同目录的 config.json（实测踩过）。
                // 这个窗口从头到尾没 Show，process 随即退出，不关它没有任何副作用。
                if (probeTask is not null)
                {
                    realVm?.ScheduledTasks.Remove(probeTask);
                }

                realVm?.Dispose();
            }

            Console.WriteLine("[Verification] 25. 任务设置面板真绑定（日期框规范化 / 非法描红 / 数值双向 / 清空不崩）通过。");
        }
    }

    private static void Verify26DateTextParsing()
    {
        // 26. 日期文本解析：认哪些写法、拒哪些写法
        //     拒绝"日月在前"的写法（05/03/2027）是刻意的 —— 开了 InvariantGlobalization 后
        //     短日期是美式顺序，让用户去猜"3月5日还是5月3日"就是埋雷，不如直接不认。
        {
            (string Input, DateTime? Expected)[] cases =
            [
                ("2026-11-10", new DateTime(2026, 11, 10)),
                ("2026/11/10", new DateTime(2026, 11, 10)),
                ("2026.11.10", new DateTime(2026, 11, 10)),
                ("20261110", new DateTime(2026, 11, 10)),
                ("2026年11月10日", new DateTime(2026, 11, 10)),
                ("  2026-1-5  ", new DateTime(2026, 1, 5)),
                ("２０２６－１１－１０", new DateTime(2026, 11, 10)),   // 全角（中文输入法常见）
                ("", null),
                ("   ", null),
                ("abc", null),
                ("2026-13-01", null),      // 没有 13 月
                ("2026-02-30", null),      // 2 月没有 30 号
                ("1899-12-31", null),      // 早于下限
                ("2201-01-01", null),      // 晚于上限
                ("05/03/2027", null),      // 日月在前：有歧义，不认
            ];

            foreach (var (input, expected) in cases)
            {
                bool ok = Services.ScheduledDateText.TryParse(input, out DateTime parsed);

                if (expected is null)
                {
                    if (ok)
                    {
                        throw new Exception($"\"{input}\" 应该解析失败，却得到了 {parsed:yyyy-MM-dd}");
                    }
                }
                else if (!ok || parsed != expected.Value)
                {
                    throw new Exception(
                        $"\"{input}\" 应解析为 {expected.Value:yyyy-MM-dd}，实际" +
                        (ok ? parsed.ToString("yyyy-MM-dd") : "失败"));
                }
            }

            // 回填格式固定 yyyy-MM-dd（补零）
            if (Services.ScheduledDateText.FormatDate(new DateTime(2026, 1, 5)) != "2026-01-05")
            {
                throw new Exception("FormatDate 应该补零成 2026-01-05");
            }

            // 往返：格式化出来的文本必须能被自己解析回去
            foreach (DateTime sample in new[]
                     {
                         new DateTime(2026, 1, 1),
                         new DateTime(2026, 12, 31),
                         new DateTime(2200, 6, 15),
                         new DateTime(1900, 2, 28),
                     })
            {
                string text = Services.ScheduledDateText.FormatDate(sample);
                if (!Services.ScheduledDateText.TryParse(text, out DateTime back) || back != sample)
                {
                    throw new Exception($"{sample:yyyy-MM-dd} 格式化后 ({text}) 解析不回去");
                }
            }

            Console.WriteLine("[Verification] 26. 日期文本解析（5 种写法 + 全角 / 拒绝歧义与越界 / 往返一致）通过。");
        }
    }

}
