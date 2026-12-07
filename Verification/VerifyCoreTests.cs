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
    private static void Verify01HotkeyParser()
    {
        // 1. Hotkey parsing test
        uint f6 = Windows.Win32KeyboardHook.ParseKeyToVkCode("F6");
        uint f7 = Windows.Win32KeyboardHook.ParseKeyToVkCode("F7");
        uint f8 = Windows.Win32KeyboardHook.ParseKeyToVkCode("F8");
        uint f9 = Windows.Win32KeyboardHook.ParseKeyToVkCode("F9");
        uint f10 = Windows.Win32KeyboardHook.ParseKeyToVkCode("F10");
        uint esc = Windows.Win32KeyboardHook.ParseKeyToVkCode("ESC");

        if (f6 != 0x75 || f7 != 0x76 || f8 != 0x77 || f9 != 0x78 || f10 != 0x79 || esc != 0x1B)
        {
            throw new Exception($"Hotkey parsing failed! F6={f6:X}, F7={f7:X}, F8={f8:X}, F9={f9:X}, F10={f10:X}, ESC={esc:X}");
        }
        Console.WriteLine("[Verification] 1. Hotkey parser verified (F6, F7, F8, F9, F10, ESC).");
    }

    private static void Verify02TrajectoryGenerators()
    {
        // 2. Trajectory generators test
        var opt = new Mouse.MouseTrajectoryOptions
        {
            Randomness = 0.25,
            ControlPointOffset = 80,
            SpeedRandomness = 0.15,
            EndpointJitter = false
        };

        var linearGen = new Mouse.LinearTrajectoryGenerator();
        var linearPoints = linearGen.Generate(new Mouse.Point2D(0, 0), new Mouse.Point2D(100, 100), opt);
        if (linearPoints.Count < 2 || linearPoints[^1] != new Mouse.Point2D(100, 100))
        {
            throw new Exception("LinearTrajectoryGenerator test failed!");
        }

        var bezierGen = new Mouse.BezierTrajectoryGenerator();
        var bezierPoints = bezierGen.Generate(new Mouse.Point2D(10, 20), new Mouse.Point2D(500, 400), opt);
        if (bezierPoints.Count < 5 || bezierPoints[^1] != new Mouse.Point2D(500, 400))
        {
            throw new Exception("BezierTrajectoryGenerator test failed!");
        }

        var humanGen = new Mouse.HumanMouseTrajectoryGenerator();
        var humanPoints = humanGen.Generate(new Mouse.Point2D(0, 0), new Mouse.Point2D(300, 300), opt);
        if (humanPoints.Count < 5 || humanPoints[^1] != new Mouse.Point2D(300, 300))
        {
            throw new Exception("HumanMouseTrajectoryGenerator test failed!");
        }
        Console.WriteLine("[Verification] 2. Trajectory generators verified (Linear, Bezier, HumanMouse).");
    }

    private static void Verify03JsonSerialization()
    {
        // 3. JSON Serialization & Deserialization test
        var actionFile = new Models.MouseActionFile
        {
            Version = 1,
            Name = "Unit Test Actions",
            CreatedAt = DateTimeOffset.Now,
            Actions =
            [
                Models.MouseAction.CreateMove(100, 200, 0),
                Models.MouseAction.CreateButtonDown(Models.MouseButton.Left, 120),
                Models.MouseAction.CreateButtonUp(Models.MouseButton.Left, 60),
                Models.MouseAction.CreateWheel(-120, 80),
                Models.MouseAction.CreateKeyDown(0x41, "A", 50),
                Models.MouseAction.CreateKeyUp(0x41, "A", 30)
            ]
        };

        string json = System.Text.Json.JsonSerializer.Serialize(actionFile, Models.MuAutoJsonContext.Default.MouseActionFile);
        var deserialized = System.Text.Json.JsonSerializer.Deserialize(json, Models.MuAutoJsonContext.Default.MouseActionFile);

        if (deserialized == null || deserialized.Actions.Count != 6 ||
            deserialized.Actions[0].Type != Models.MouseActionType.MouseMove ||
            deserialized.Actions[1].Button != Models.MouseButton.Left ||
            deserialized.Actions[3].Delta != -120 ||
            deserialized.Actions[4].Type != Models.MouseActionType.KeyDown ||
            deserialized.Actions[4].Key != "A" ||
            deserialized.Actions[4].VkCode != 0x41)
        {
            throw new Exception("JSON serialization round-trip failed!");
        }
        Console.WriteLine("[Verification] 3. JSON serialization round-trip verified (AOT-compatible).");
    }

    private static void Verify04AppConfigSerialization()
    {
        // 4. Config test
        var config = new Models.AppConfig();
        string configJson = System.Text.Json.JsonSerializer.Serialize(config, Models.MuAutoJsonContext.Default.AppConfig);
        var deserializedConfig = System.Text.Json.JsonSerializer.Deserialize(configJson, Models.MuAutoJsonContext.Default.AppConfig);
        if (deserializedConfig == null || deserializedConfig.Hotkeys.Record != "F6")
        {
            throw new Exception("Config serialization test failed!");
        }
        Console.WriteLine("[Verification] 4. AppConfig serialization round-trip verified.");
    }

    private static void Verify05SingleInstanceMutex()
    {
        // 5. Single-instance Mutex test
        const string TestMutexName = @"Local\MuAuto_Test_SingleInstance_Mutex";
        using (var m1 = new Mutex(true, TestMutexName, out bool created1))
        {
            if (!created1) throw new Exception("First test mutex should be acquired!");
            using (var m2 = new Mutex(true, TestMutexName, out bool created2))
            {
                if (created2) throw new Exception("Second test mutex should NOT be acquired!");
            }
        }
        Console.WriteLine("[Verification] 5. Single-instance Mutex mechanism verified.");
    }

    private static void Verify06AutoClickerConfig()
    {
        // 6. AutoClicker Config & Hotkeys test
        var clickerConfig = new Models.AutoClickerConfig
        {
            TargetX = 640,
            TargetY = 360,
            ClicksPerCycle = 5,
            ClickIntervalMs = 20,
            CycleIntervalMs = 0
        };
        string clickerJson = System.Text.Json.JsonSerializer.Serialize(clickerConfig, Models.MuAutoJsonContext.Default.AutoClickerConfig);
        var deserializedClicker = System.Text.Json.JsonSerializer.Deserialize(clickerJson, Models.MuAutoJsonContext.Default.AutoClickerConfig);
        if (deserializedClicker == null || deserializedClicker.TargetX != 640 || deserializedClicker.CycleIntervalMs != 0)
        {
            throw new Exception("AutoClickerConfig serialization test failed!");
        }
        Console.WriteLine("[Verification] 6. AutoClickerConfig & Hotkeys (F9, F10) verified.");
    }

    private static void Verify07NativeHotkeyParser()
    {
        // 7. Windows Native HotKey string parsing and exe-relative config test
        bool parsedCtrl = Windows.Win32NativeHotKeyManager.ParseHotkey("Ctrl+F6", out uint modCtrl, out uint vkCtrl);
        if (!parsedCtrl || vkCtrl != 0x75 || (modCtrl & Windows.NativeMethods.MOD_CONTROL) == 0)
        {
            throw new Exception("Native hotkey parser failed on Ctrl+F6!");
        }

        bool parsedAltShift = Windows.Win32NativeHotKeyManager.ParseHotkey("Alt+Shift+F8", out uint modAltShift, out uint vkAltShift);
        if (!parsedAltShift || vkAltShift != 0x77 || (modAltShift & Windows.NativeMethods.MOD_ALT) == 0 || (modAltShift & Windows.NativeMethods.MOD_SHIFT) == 0)
        {
            throw new Exception("Native hotkey parser failed on Alt+Shift+F8!");
        }

        var configService = new Services.ConfigService();
        if (!configService.ConfigFilePath.StartsWith(AppContext.BaseDirectory, StringComparison.OrdinalIgnoreCase))
        {
            throw new Exception($"Config file path is not inside AppContext.BaseDirectory! Path: {configService.ConfigFilePath}");
        }
        Console.WriteLine("[Verification] 7. Windows Native HotKey parser & exe-relative config path verified.");
    }

    private static void Verify10EndpointJitter()
    {
        // 10. 落点随机噪音 (Jitter) + 拾取 ESC 常量 + 连点配置往返
        // Jitter 是宏回放与连点器共用的实现，这里锁死它的边界语义：
        // radius=0 必须原样返回；radius>0 必须完全落在 ±radius 内且端点取遍。
        Console.WriteLine("[Verification] 10. Verifying endpoint jitter, ESC cancel & clicker jitter config...");
        {
            var rnd = new Random(20261102);
            var origin = new Mouse.Point2D(640, 360);

            var zero = Mouse.Jitter.Apply(origin, 0, rnd);
            if (zero != origin)
            {
                throw new Exception($"Jitter radius=0 must return target unchanged, got ({zero.X},{zero.Y}).");
            }

            int minDx = int.MaxValue, maxDx = int.MinValue;
            int minDy = int.MaxValue, maxDy = int.MinValue;
            int outside = 0;
            const int radius = 7;
            for (int i = 0; i < 20000; i++)
            {
                var p = Mouse.Jitter.Apply(origin, radius, rnd);
                int dx = p.X - origin.X;
                int dy = p.Y - origin.Y;
                if (Math.Abs(dx) > radius || Math.Abs(dy) > radius) outside++;
                minDx = Math.Min(minDx, dx);
                maxDx = Math.Max(maxDx, dx);
                minDy = Math.Min(minDy, dy);
                maxDy = Math.Max(maxDy, dy);
            }

            if (outside > 0)
            {
                throw new Exception($"Jitter produced {outside}/20000 offsets outside ±{radius}.");
            }
            if (minDx != -radius || maxDx != radius || minDy != -radius || maxDy != radius)
            {
                throw new Exception($"Jitter range not fully covered: dx[{minDx},{maxDx}] dy[{minDy},{maxDy}] (expected ±{radius}).");
            }
            Console.WriteLine($"[Verification] Jitter radius=±{radius}: dx[{minDx},{maxDx}] dy[{minDy},{maxDy}], 0 outliers.");

            // 拾取取消用的 VK 必须和热键解析器认的 ESC 一致
            if (!Windows.Win32NativeHotKeyManager.ParseHotkey("ESC", out _, out uint vkEsc) || vkEsc != 0x1B)
            {
                throw new Exception("ESC virtual-key mismatch between hotkey parser (0x1B) and coordinate picker.");
            }

            var jitterConfig = new Models.AutoClickerConfig { TargetX = 1, TargetY = 2, RandomJitter = true, JitterRadius = 9 };
            string jitterJson = System.Text.Json.JsonSerializer.Serialize(jitterConfig, Models.MuAutoJsonContext.Default.AutoClickerConfig);
            var jitterRoundTrip = System.Text.Json.JsonSerializer.Deserialize(jitterJson, Models.MuAutoJsonContext.Default.AutoClickerConfig);
            if (jitterRoundTrip == null || !jitterRoundTrip.RandomJitter || jitterRoundTrip.JitterRadius != 9)
            {
                throw new Exception("AutoClickerConfig jitter fields failed JSON round-trip!");
            }
            Console.WriteLine("[Verification] Jitter config round-trip & ESC(0x1B) verified.");
        }
    }

    private static void Verify13HotkeyFormatter()
    {
        // 13. 自定义热键：按键 → 热键字符串（捕获框的核心逻辑）
        if (!Windows.HotkeyFormatter.TryBuild(Avalonia.Input.Key.F6, Avalonia.Input.KeyModifiers.None, out string hkF6, out _)
            || hkF6 != "F6")
        {
            throw new Exception($"F6 应格式化为 \"F6\"，实际 \"{hkF6}\"");
        }

        if (!Windows.HotkeyFormatter.TryBuild(
                Avalonia.Input.Key.A,
                Avalonia.Input.KeyModifiers.Control | Avalonia.Input.KeyModifiers.Alt,
                out string hkCtrlAltA, out _) || hkCtrlAltA != "Ctrl+Alt+A")
        {
            throw new Exception($"Ctrl+Alt+A 格式化错误，实际 \"{hkCtrlAltA}\"");
        }

        // 裸字母会被全局抢走，必须拒绝
        if (Windows.HotkeyFormatter.TryBuild(Avalonia.Input.Key.A, Avalonia.Input.KeyModifiers.None, out _, out _))
        {
            throw new Exception("裸字母 A 不该被接受为热键（会抢走正常输入）");
        }

        // 小键盘没有 VK 映射，必须拒绝，否则是"设置成功但按了没反应"
        if (Windows.HotkeyFormatter.TryBuild(Avalonia.Input.Key.NumPad1, Avalonia.Input.KeyModifiers.Control, out _, out _))
        {
            throw new Exception("小键盘 NumPad1 不该被接受为热键");
        }

        if (!Windows.HotkeyFormatter.IsModifierKey(Avalonia.Input.Key.LeftCtrl)
            || Windows.HotkeyFormatter.IsModifierKey(Avalonia.Input.Key.F6))
        {
            throw new Exception("修饰键判定错误");
        }

        if (Windows.HotkeyFormatter.Normalize("  ctrl+f6 ") != "Ctrl+F6")
        {
            throw new Exception($"Normalize 应把 \"ctrl+f6\" 规范成 \"Ctrl+F6\"，实际 \"{Windows.HotkeyFormatter.Normalize("  ctrl+f6 ")}\"");
        }

        if (!Windows.Win32NativeHotKeyManager.ParseHotkey(Windows.HotkeyFormatter.Normalize("ctrl+f6"), out uint modFromCapture, out uint vkFromCapture)
            || vkFromCapture != 0x75
            || (modFromCapture & Windows.NativeMethods.MOD_CONTROL) == 0)
        {
            throw new Exception($"规范化后的 Ctrl+F6 解析失败 (vk={vkFromCapture:X}, mod={modFromCapture})");
        }

        Console.WriteLine("[Verification] 13. 自定义热键格式化 / 拒绝裸字母与小键盘 / 规范化 全部通过。");
    }

    private static void Verify18LoopProgressLog()
    {
        // 18. 循环进度日志判据
        // 旧实现只在「第 1 轮 / 最后一轮 / 每 10 轮」写，11 轮的循环中间一行都不出，
        // 看起来就像卡死。这里把判据钉死：首末必写，其余按最小间隔。
        DateTime t0 = new(2026, 11, 10, 12, 0, 0, DateTimeKind.Utc);
        const int gate = 300;

        if (!ViewModels.MainViewModel.ShouldLogProgress(1, 11, t0, t0, gate))
        {
            throw new Exception("循环进度：第 1 轮必须写日志");
        }

        if (!ViewModels.MainViewModel.ShouldLogProgress(11, 11, t0, t0, gate))
        {
            throw new Exception("循环进度：最后一轮必须写日志（不受最小间隔限制）");
        }

        if (ViewModels.MainViewModel.ShouldLogProgress(2, 11, t0, t0.AddMilliseconds(100), gate))
        {
            throw new Exception("循环进度：距上一条仅 100ms 时不该再写（零间隔无限循环会刷屏）");
        }

        if (!ViewModels.MainViewModel.ShouldLogProgress(2, 11, t0, t0.AddMilliseconds(400), gate))
        {
            throw new Exception("循环进度：间隔够了必须写 —— 旧逻辑在这里会漏，进度看起来就卡住了");
        }

        if (ViewModels.MainViewModel.ShouldLogProgress(5, 0, t0, t0.AddMilliseconds(50), gate))
        {
            throw new Exception("循环进度：无限循环也要受最小间隔限制");
        }

        if (!ViewModels.MainViewModel.ShouldLogProgress(5, 0, t0, t0.AddMilliseconds(500), gate))
        {
            throw new Exception("循环进度：无限循环间隔到了就要写");
        }

        // 这是本次 bug 的核心对照：第 5 轮在旧实现里既不满足 %10 也不是首末轮，被整条吞掉
        bool oldWouldLog = 5 == 1 || 5 == 11 || 5 % 10 == 0;
        bool nowWouldLog = ViewModels.MainViewModel.ShouldLogProgress(5, 11, t0, t0.AddSeconds(5), gate);
        if (oldWouldLog || !nowWouldLog)
        {
            throw new Exception($"循环进度第 5 轮：旧={oldWouldLog}(应为 false) 新={nowWouldLog}(应为 true)，回归未生效");
        }

        Console.WriteLine("[Verification] 18. 循环进度日志判据（首末必写 / 中间按 300ms 节流 / 第 5 轮不再漏）通过。");
    }

    private static void Verify19DropPointFormat()
    {
        // 19. 落点输出格式（每轮落点与最终落点共用同一套格式化）
        // 重点是负数坐标：副屏挂在主屏左边时 X 是负的，格式串写错就会变成 "X: (1920)" 之类。
        if (ViewModels.MainViewModel.FormatPoint(0, 0) != "X: 0, Y: 0")
        {
            throw new Exception($"落点格式错误: {ViewModels.MainViewModel.FormatPoint(0, 0)}");
        }

        if (ViewModels.MainViewModel.FormatPoint(-1920, 1080) != "X: -1920, Y: 1080")
        {
            throw new Exception($"落点负坐标格式错误: {ViewModels.MainViewModel.FormatPoint(-1920, 1080)}");
        }

        string realPoint = ViewModels.MainViewModel.CaptureCursorPoint();
        if (string.IsNullOrWhiteSpace(realPoint))
        {
            throw new Exception("取真实光标位置返回了空值");
        }

        if (realPoint != "读取失败" && !realPoint.StartsWith("X: ", StringComparison.Ordinal))
        {
            throw new Exception($"取真实光标位置返回了意外格式: {realPoint}");
        }

        Console.WriteLine($"[Verification] 19. 落点格式化（每轮 / 最终共用，含负坐标 / 真实光标 {realPoint}）通过。");
    }

}
