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
    private static void Verify08AppXamlPrecompilation()
    {
        // 8. Inspect App and XAML precompilation
        Console.WriteLine("[Verification] 8. Inspecting App type for XamlIlPopulate...");
        var appType = typeof(App);
        var declared = appType.GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.DeclaredOnly);
        Console.WriteLine($"[Verification] App declared method count: {declared.Length}");
        foreach (var m in declared)
        {
            Console.WriteLine($"[Verification] App declared method: {m.Name}");
        }
        var populateMethod = appType.GetMethod("!XamlIlPopulate", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        Console.WriteLine($"[Verification] !XamlIlPopulate method found: {populateMethod != null}");
        foreach (var m in appType.GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Instance))
        {
            if (m.Name.Contains("Xaml", StringComparison.OrdinalIgnoreCase) || m.Name.Contains("Populate", StringComparison.OrdinalIgnoreCase))
            {
                Console.WriteLine($"[Verification] App method: {m.Name}");
            }
        }
        foreach (var res in appType.Assembly.GetManifestResourceNames())
        {
            Console.WriteLine($"[Verification] Manifest resource: {res}");
        }
    }

    private static void Verify09ThemeAndXamlTree()
    {
        // 9. Theme resources & XAML tree construction under AOT trimming.
        // 这两项能抓到"裁剪过度"：程序集被裁得只剩能跑通的路径时，窗口仍能创建，
        // 但 DynamicResource 解析不到 Fluent 主题里的系统色，界面会变成透明/无样式。
        Console.WriteLine("[Verification] 9. Checking theme resources and MainWindow construction...");
        try
        {
            BuildAvaloniaApp().SetupWithoutStarting();

            string[] keys =
            [
                "SystemChromeLowColor",
                "SystemChromeMediumColor",
                "SystemChromeHighColor",
                "SystemAccentColor",
                "SystemControlBackgroundAltHighBrush",
            ];
            int missing = 0;
            foreach (var key in keys)
            {
                bool ok = Application.Current!.TryFindResource(key, out var value);
                if (!ok) missing++;
                Console.WriteLine($"[Verification] Theme resource {key}: {(ok ? "OK -> " + value : "MISSING")}");
            }

            var window = new Views.MainWindow();
            var content = window.Content;
            Console.WriteLine($"[Verification] MainWindow constructed: Title='{window.Title}', Content={content?.GetType().Name ?? "null"}");

            // 悬浮面板：同样是"裁剪过度就构造不出来"的高危面
            var floating = new Views.FloatingPanelWindow();
            bool hasDragArea = floating.FindControl<Avalonia.Controls.Grid>("DragArea") != null;
            bool hasHideButton = floating.FindControl<Avalonia.Controls.Button>("HideButton") != null;
            Console.WriteLine($"[Verification] FloatingPanel constructed: Content={floating.Content?.GetType().Name ?? "null"}, DragArea={hasDragArea}, HideButton={hasHideButton}");
            floating.AllowClose = true;
            floating.Close();

            window.Close();

            if (missing > 0)
            {
                throw new Exception($"Theme resources missing: {missing}/{keys.Length}. Trimming removed Fluent theme resources.");
            }

            if (!hasDragArea || !hasHideButton)
            {
                throw new Exception("FloatingPanelWindow lost its named parts (DragArea/HideButton) under trimming.");
            }
        }
        catch (Exception ex)
        {
            throw new Exception("Theme resource / MainWindow check failed: " + ex.Message, ex);
        }
    }

    private static void Verify11PauseGateAndFloatingPanel()
    {
        // 11. 回放暂停闸门 & 悬浮面板配置往返
        // 暂停语义的核心约束：没在播放时 Pause/Resume 必须是 no-op，
        // 否则会把闸门留在 Reset 状态，下一次播放直接卡死在起步。
        Console.WriteLine("[Verification] 11. Verifying playback pause gate & floating panel config...");
        {
            var player = new Services.ActionPlayer();
            if (player.IsPaused)
            {
                throw new Exception("ActionPlayer must not start in a paused state.");
            }

            player.Pause();  // 未播放 -> no-op
            player.Resume(); // 未暂停 -> no-op
            if (player.IsPaused)
            {
                throw new Exception("Pause() on an idle player must be a no-op, but IsPaused became true.");
            }
            Console.WriteLine("[Verification] Pause gate idle behavior verified (no-op, not stuck).");

            // 走 AppConfig + 源生成上下文，这才和真实保存路径一致（AOT 下反射序列化不可用）
            var floatingCfg = new Models.AppConfig();
            floatingCfg.Ui.ShowFloatingPanel = false;
            floatingCfg.Ui.FloatingPanelLeft = 1234.5;
            floatingCfg.Ui.FloatingPanelTop = -40;

            string uiJson = System.Text.Json.JsonSerializer.Serialize(floatingCfg, Models.MuAutoJsonContext.Default.AppConfig);
            var uiBack = System.Text.Json.JsonSerializer.Deserialize(uiJson, Models.MuAutoJsonContext.Default.AppConfig);
            if (uiBack == null
                || uiBack.Ui.ShowFloatingPanel
                || Math.Abs((uiBack.Ui.FloatingPanelLeft ?? 0) - 1234.5) > 0.01
                || Math.Abs((uiBack.Ui.FloatingPanelTop ?? 0) + 40) > 0.01)
            {
                throw new Exception($"Floating panel config failed round-trip. JSON: {uiJson}");
            }
            Console.WriteLine("[Verification] Floating panel config round-trip verified.");
        }
    }

    private static void Verify12PauseGateBlocksExecution()
    {
        // 12. 暂停闸门真的挡住了动作执行（非侵入式：全程只发零位移滚轮事件）
        // 只验证 IsPaused 标志是不够的——闸门到底拦没拦住执行，必须看时间。
        Console.WriteLine("[Verification] 12. Verifying playback pause gate actually blocks execution...");
        {
            var probeFile = new Models.MouseActionFile { Name = "pause-gate-probe" };
            for (int i = 0; i < 12; i++)
            {
                probeFile.Actions.Add(Models.MouseAction.CreateWheel(0, 300));
            }

            var gatePlayer = new Services.ActionPlayer();
            var gateCts = new CancellationTokenSource();
            var gateOptions = new Models.PlaybackOptions
            {
                LoopCount = 1,
                SpeedRate = 1.0,
                HumanMouseEnabled = false,
                ShowTrajectoryOverlay = false
            };

            var playTask = Task.Run(() => gatePlayer.PlayAsync(probeFile, gateOptions, gateCts.Token));
            Thread.Sleep(700);

            gatePlayer.Pause();
            if (!gatePlayer.IsPaused)
            {
                throw new Exception("Pause() did not set IsPaused while playing.");
            }

            Thread.Sleep(2000);
            if (playTask.IsCompleted)
            {
                throw new Exception("Playback finished while paused — the pause gate is not blocking execution.");
            }

            gatePlayer.Resume();
            bool finishedAfterResume = playTask.Wait(8000);
            gateCts.Cancel();

            if (!finishedAfterResume)
            {
                throw new Exception("Playback did not finish after Resume().");
            }

            Console.WriteLine("[Verification] Pause gate blocked execution while paused and resumed correctly.");

            var cfgHotkeys = new Models.AppConfig();
            cfgHotkeys.Hotkeys.Pause = "F11";
            string hkJson = System.Text.Json.JsonSerializer.Serialize(cfgHotkeys, Models.MuAutoJsonContext.Default.AppConfig);
            var hkBack = System.Text.Json.JsonSerializer.Deserialize(hkJson, Models.MuAutoJsonContext.Default.AppConfig);
            if (hkBack?.Hotkeys.Pause != "F11")
            {
                throw new Exception("Pause hotkey failed config round-trip.");
            }
        }
    }

    private static void Verify14RecordingTimestamp()
    {
        // 14. 录制文件名时间戳解析（自动清理的判据来源）
        DateTime? stamp = ViewModels.MainViewModel.TryParseRecordingTimeFromFileName("record_20261104_161500.json");
        if (stamp != new DateTime(2026, 11, 4, 16, 15, 0))
        {
            throw new Exception($"录制文件名时间戳解析错误: {stamp:O}");
        }

        if (ViewModels.MainViewModel.TryParseRecordingTimeFromFileName("latest_record.json") is not null)
        {
            throw new Exception("latest_record.json 不该被识别为录制文件");
        }

        if (ViewModels.MainViewModel.TryParseRecordingTimeFromFileName("record_bad.json") is not null)
        {
            throw new Exception("非法录制文件名不该解析出时间");
        }

        Console.WriteLine("[Verification] 14. 录制文件名时间戳解析（record_* / latest_record / 非法名）通过。");
    }

    private static void Verify15RecordingCleanupConfig()
    {
        // 15. 录制清理配置往返
        var cleanCfg = new Models.AppConfig();
        cleanCfg.Ui.AutoCleanRecordings = true;
        cleanCfg.Ui.RecordingRetentionDays = 14;
        string cleanJson = System.Text.Json.JsonSerializer.Serialize(cleanCfg, Models.MuAutoJsonContext.Default.AppConfig);
        var cleanBack = System.Text.Json.JsonSerializer.Deserialize(cleanJson, Models.MuAutoJsonContext.Default.AppConfig);
        if (cleanBack?.Ui.AutoCleanRecordings != true || cleanBack.Ui.RecordingRetentionDays != 14)
        {
            throw new Exception("录制清理配置（autoCleanRecordings / recordingRetentionDays）往返失败");
        }

        if (!cleanJson.Contains("autoCleanRecordings") || !cleanJson.Contains("recordingRetentionDays"))
        {
            throw new Exception("录制清理配置没有写进 JSON：源生成上下文可能漏了新属性");
        }

        Console.WriteLine("[Verification] 15. 录制清理配置往返 + JSON 键名 通过。");
    }

    private static void Verify16StartupDiagnostics()
    {
        // 16. 启动自检 + 日志条目（启动时输出到界面日志区的那套东西）
        var diagLines = Services.StartupDiagnostics.Collect(
            6, 6, 0,
            Path.Combine(AppContext.BaseDirectory, "config.json"),
            Path.Combine(AppContext.BaseDirectory, "recordings"));

        if (diagLines.Count < 5)
        {
            throw new Exception($"启动自检行数过少: {diagLines.Count}");
        }

        bool hasVersion = false, hasOs = false, hasSummary = false;
        foreach (var l in diagLines)
        {
            if (l.Message.Contains("MuAuto v")) hasVersion = true;
            if (l.Message.Contains("系统 ")) hasOs = true;
            if (l.Message.Contains("自检完成")) hasSummary = true;
        }

        if (!hasVersion || !hasOs || !hasSummary)
        {
            throw new Exception($"启动自检缺少关键行 (version={hasVersion}, os={hasOs}, summary={hasSummary})");
        }

        var warnEntry = new Models.RuntimeLogEntry(DateTime.Now, Models.LogLevel.Warn, "probe");
        var errEntry = new Models.RuntimeLogEntry(DateTime.Now, Models.LogLevel.Error, "probe");
        if (warnEntry.LevelBadge != "警告" || errEntry.LevelBadge != "错误")
        {
            throw new Exception($"日志级别徽标映射错误: {warnEntry.LevelBadge} / {errEntry.LevelBadge}");
        }

        if (warnEntry.BadgeBrush is null || ReferenceEquals(warnEntry.BadgeBrush, errEntry.BadgeBrush))
        {
            throw new Exception("日志级别徽标颜色没有按级别区分");
        }

        Console.WriteLine("[Verification] 16. 启动自检内容（版本 / 系统 / 汇总）+ 日志级别徽标 通过。");
    }

    private static void Verify20DelayRecordPlayback()
    {
        // 20. 延时录制 / 延时回放
        // null 是用户清空输入框时 NumericUpDown 写入的值，必须当 0（否则绑到 int 会抛 InvalidCastException）
        if (ViewModels.MainViewModel.ClampDelay(null) != 0m
            || ViewModels.MainViewModel.ClampDelay(-5m) != 0m
            || ViewModels.MainViewModel.ClampDelay(0m) != 0m
            || ViewModels.MainViewModel.ClampDelay(3600m) != 3600m
            || ViewModels.MainViewModel.ClampDelay(86400m) != 86400m
            || ViewModels.MainViewModel.ClampDelay(int.MaxValue) != int.MaxValue
            || ViewModels.MainViewModel.ClampDelay((decimal)int.MaxValue + 1) != int.MaxValue)
        {
            throw new Exception(
                $"延时规整错误: null→{ViewModels.MainViewModel.ClampDelay(null)}, " +
                $"-5→{ViewModels.MainViewModel.ClampDelay(-5m)}, " +
                $"86400→{ViewModels.MainViewModel.ClampDelay(86400m)}");
        }

        // 时长换算：长延时必须换成时 / 分 / 天，否则界面上会是"5400 秒后开始"这种读不动的数字
        (int Seconds, string Expected)[] durations =
        [
            (0, "0 秒"),
            (45, "45 秒"),
            (60, "1 分"),
            (90, "1 分 30 秒"),
            (3600, "1 小时"),
            (3700, "1 小时 1 分"),
            (5400, "1 小时 30 分"),
            (86400, "1 天"),
            (90000, "1 天 1 小时"),
            (100000, "1 天 3 小时"),
        ];

        foreach ((int seconds, string expected) in durations)
        {
            string actual = ViewModels.MainViewModel.FormatDuration(seconds);
            if (actual != expected)
            {
                throw new Exception($"时长换算错误: {seconds} 秒 → {actual}，应为 {expected}");
            }
        }

        var delayCfg = new Models.AppConfig();
        delayCfg.Ui.RecordDelaySeconds = 5;
        delayCfg.Ui.PlayDelaySeconds = 8;
        string delayJson = System.Text.Json.JsonSerializer.Serialize(delayCfg, Models.MuAutoJsonContext.Default.AppConfig);
        var delayBack = System.Text.Json.JsonSerializer.Deserialize(delayJson, Models.MuAutoJsonContext.Default.AppConfig);

        if (delayBack?.Ui.RecordDelaySeconds != 5 || delayBack.Ui.PlayDelaySeconds != 8)
        {
            throw new Exception("延时录制 / 回放配置往返失败");
        }

        if (!delayJson.Contains("recordDelaySeconds") || !delayJson.Contains("playDelaySeconds"))
        {
            throw new Exception("延时配置没有写进 JSON：源生成上下文可能漏了新属性");
        }

        // 老配置文件（这两个键还不存在）必须仍然能读出 0，不能因缺字段报错
        const string legacyUiJson = "{\"ui\":{\"autoSaveRecordings\":true}}";
        var legacyCfg = System.Text.Json.JsonSerializer.Deserialize(legacyUiJson, Models.MuAutoJsonContext.Default.AppConfig);
        if (legacyCfg is null || legacyCfg.Ui.RecordDelaySeconds != 0 || legacyCfg.Ui.PlayDelaySeconds != 0)
        {
            throw new Exception("老配置文件（无延时字段）读取异常，默认应为 0");
        }

        // 清空输入框 = 写 null。全局兜底把 null 拉回"允许的最小值"，否则绑到 int 属性会抛 InvalidCastException
        var delayBox = new NumericUpDown { Minimum = 0, Maximum = 2147483647 };
        delayBox.Value = 5m;
        delayBox.Value = null;
        if (delayBox.Value != 0m)
        {
            throw new Exception($"清空 NumericUpDown 后应回到 0，实际 {delayBox.Value?.ToString() ?? "null"}");
        }

        // Minimum > 0 的控件必须回落到 Minimum，不能变成 0（连点间隔的 Minimum 是 1，
        // 回落到 0 就是 0ms 疯狂连点）
        var minBox = new NumericUpDown { Minimum = 1, Maximum = 100 };
        minBox.Value = 20m;
        minBox.Value = null;
        if (minBox.Value != 1m)
        {
            throw new Exception($"Minimum=1 的 NumericUpDown 清空后应回到 1，实际 {minBox.Value?.ToString() ?? "null"}");
        }

        Console.WriteLine("[Verification] 20. 延时录制 / 回放（清空→0 / 无上限 / 时长换算 / 往返 / 老配置兼容）通过。");
    }

}
