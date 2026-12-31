using System;
using Avalonia;
using Avalonia.Controls;
using MuAuto.Services;

namespace MuAuto;

// 内置自检（--verify）的一部分，按测试域拆分；入口见 Program.RunVerificationTests。
sealed partial class Program
{
    /// <summary>自检用的假开机自启服务：不碰真实注册表，可模拟写入失败。</summary>
    private sealed class FakeAutoStartService : IAutoStartService
    {
        public string ExecutablePath { get; set; } = @"C:\Fake\MuAuto.exe";

        public bool Enabled { get; set; }

        public bool FailNext { get; set; }

        public int SetCalls { get; private set; }

        public bool IsEnabled() => Enabled;

        public bool TrySetEnabled(bool enabled, out string? error)
        {
            SetCalls++;

            if (FailNext)
            {
                FailNext = false;
                error = "模拟被安全软件拦截";
                return false;
            }

            error = null;
            Enabled = enabled;
            return true;
        }
    }

    private static void Verify40AutoStartAndAdaptiveWindowSize()
    {
        // 40. 开机自启设置项 + 主窗口按屏幕缩放比例自适应尺寸
        //     · 窗口尺寸：纯函数覆盖 1080p@100%/125%/150%/200%、1366×768、4K、小屏，
        //       必须保证算出的窗口永远不超出工作区，且高度不够时不会把宽度也压窄；
        //     · 开机自启：命令行拼装/解析、注册表读写往返（独立探针值名，跑完清理）、
        //       VM 切换/失败回滚/状态文案、设置页复选框双向绑定。
        {
            // ---- A. 自适应尺寸纯函数 ----
            void AssertSize(string label, double workWidth, double workHeight, double expectWidth, double expectHeight)
            {
                AdaptiveWindowSize size = AdaptiveWindowSizing.Compute(workWidth, workHeight);

                if (Math.Abs(size.Width - expectWidth) > 0.5 || Math.Abs(size.Height - expectHeight) > 0.5)
                {
                    throw new Exception($"{label}：算出 {size.Width}×{size.Height}，期望 {expectWidth}×{expectHeight}");
                }

                if (size.Width > workWidth + 0.5 || size.Height > workHeight + 0.5)
                {
                    throw new Exception($"{label}：{size.Width}×{size.Height} 超出了工作区 {workWidth}×{workHeight}");
                }
            }

            // 1920×1080@100%（任务栏 48px）：可用 1872×984 → 等比放大到上限 1.3 倍
            AssertSize("1080p@100%", 1920, 1032, 1534, 936);

            // 1920×1080@150%：逻辑工作区 1280×688 → 宽保持设计值，高夹到 640
            AssertSize("1080p@150%", 1280, 688, 1180, 640);

            // 1920×1080@200%：逻辑工作区 960×520 → 宽高都夹到工作区内
            AssertSize("1080p@200%", 960, 520, 912, 472);

            // 1366×768@100%：高不够，宽仍保留 1180（不能因为高不够把宽度也压窄）
            AssertSize("1366×768@100%", 1366, 728, 1180, 680);

            // 4K@100%：放大有上限，不能撑满整块屏幕
            AssertSize("4K@100%", 3840, 2064, 1534, 936);

            // 极小屏：夹到工作区内，不出现负数/零
            AssertSize("640×480", 640, 480, 592, 432);

            // 物理像素工作区 + 缩放换算：1920×1032 物理 @150% → 1280×688 DIP
            AdaptiveWindowSize physical = AdaptiveWindowSizing.ComputeForScreen(new PixelRect(0, 0, 1920, 1032), 1.5);
            if (physical.Width != 1180 || physical.Height != 640)
            {
                throw new Exception($"物理工作区换算不对：{physical.Width}×{physical.Height}，期望 1180×640");
            }

            // 缩放值为 0 / 非法时按 1.0 兜底
            AdaptiveWindowSize fallback = AdaptiveWindowSizing.ComputeForScreen(new PixelRect(0, 0, 1920, 1032), 0);
            if (fallback.Width <= 0 || fallback.Height <= 0)
            {
                throw new Exception("缩放为 0 时应按 1.0 兜底");
            }

            if (!AdaptiveWindowSizing.ExceedsWorkArea(1180, 720, 1280, 688))
            {
                throw new Exception("1180×720 在 1280×688 工作区里应判定为超出");
            }

            if (AdaptiveWindowSizing.ExceedsWorkArea(1180, 640, 1280, 688))
            {
                throw new Exception("1180×640 在 1280×688 工作区里不应判定为超出");
            }

            // 真窗口：FitToScreen 之后不应超出当前屏幕工作区（拿不到屏幕信息时跳过）
            var fitWindow = new Views.MainWindow();
            try
            {
                fitWindow.FitToScreen();

                var primary = fitWindow.Screens?.Primary;
                if (primary is not null && fitWindow.Width > 0 && fitWindow.Height > 0)
                {
                    double scale = primary.Scaling > 0 ? primary.Scaling : 1.0;
                    double workWidth = primary.WorkingArea.Width / scale;
                    double workHeight = primary.WorkingArea.Height / scale;

                    if (fitWindow.Width > workWidth + 0.5 || fitWindow.Height > workHeight + 0.5)
                    {
                        throw new Exception(
                            $"FitToScreen 后窗口 {fitWindow.Width}×{fitWindow.Height} 仍超出工作区 {workWidth}×{workHeight}");
                    }
                }
            }
            finally
            {
                fitWindow.Close();
            }

            // ---- B. 开机自启命令行拼装 / 解析 ----
            const string exeWithSpaces = @"C:\Program Files\MuAuto\MuAuto.exe";
            string command = AutoStartService.BuildCommand(exeWithSpaces);

            if (command != "\"" + exeWithSpaces + "\"")
            {
                throw new Exception($"Run 项命令行应给路径加引号，实际 {command}");
            }

            if (AutoStartService.ParseExecutablePath(command) != exeWithSpaces)
            {
                throw new Exception($"解析带引号命令行失败：{AutoStartService.ParseExecutablePath(command)}");
            }

            if (AutoStartService.ParseExecutablePath(@"C:\MuAuto\MuAuto.exe") != @"C:\MuAuto\MuAuto.exe")
            {
                throw new Exception("解析无引号命令行失败");
            }

            if (AutoStartService.ParseExecutablePath("   ") is not null)
            {
                throw new Exception("空命令行应解析为 null");
            }

            if (AutoStartService.RunKeyPath != @"Software\Microsoft\Windows\CurrentVersion\Run")
            {
                throw new Exception($"Run 项路径不对：{AutoStartService.RunKeyPath}");
            }

            // ---- C. 注册表读写往返（独立探针值名，跑完清理，不碰真正的 MuAuto 项） ----
            string probeName = "MuAuto_VerifyProbe_" + Environment.ProcessId;
            var probeService = new AutoStartService(@"C:\Verify\MuAuto\MuAuto.exe", probeName);
            var otherService = new AutoStartService(@"D:\Elsewhere\MuAuto.exe", probeName);

            try
            {
                probeService.TrySetEnabled(false, out _);

                if (probeService.IsEnabled())
                {
                    throw new Exception("探针项还没写入就判定为已开启");
                }

                if (!probeService.TrySetEnabled(true, out string? writeError))
                {
                    throw new Exception($"写入探针自启项失败：{writeError}");
                }

                if (!probeService.IsEnabled())
                {
                    throw new Exception("写入后 IsEnabled 仍为 false");
                }

                if (otherService.IsEnabled())
                {
                    throw new Exception("exe 路径不同不应判定为已开启（搬家后旧项不能算数）");
                }

                string? registered = probeService.ReadRegisteredCommand();
                if (registered != "\"C:\\Verify\\MuAuto\\MuAuto.exe\"")
                {
                    throw new Exception($"注册表里写入的命令行不对：{registered}");
                }

                if (!probeService.TrySetEnabled(false, out string? deleteError))
                {
                    throw new Exception($"删除探针自启项失败：{deleteError}");
                }

                if (probeService.IsEnabled() || probeService.ReadRegisteredCommand() is not null)
                {
                    throw new Exception("删除后探针项仍在");
                }
            }
            finally
            {
                probeService.TrySetEnabled(false, out _);
            }

            // ---- D. VM：切换开关写服务 / 失败回滚 / 状态文案；界面复选框双向绑定 ----
            var fake = new FakeAutoStartService();
            ViewModels.MainViewModel? autoVm = null;

            try
            {
                autoVm = new ViewModels.MainViewModel(autoStartService: fake);

                if (autoVm.AutoStartEnabled || fake.SetCalls != 0)
                {
                    throw new Exception("初始化只读状态，不应写注册表");
                }

                if (!autoVm.AutoStartStatusText.Contains("已关闭", StringComparison.Ordinal))
                {
                    throw new Exception($"默认状态文案不对：{autoVm.AutoStartStatusText}");
                }

                autoVm.AutoStartEnabled = true;
                if (!fake.Enabled || fake.SetCalls != 1)
                {
                    throw new Exception($"勾选后没有写入自启：enabled={fake.Enabled}, calls={fake.SetCalls}");
                }

                if (!autoVm.AutoStartStatusText.Contains("已开启", StringComparison.Ordinal)
                    || !autoVm.AutoStartStatusText.Contains(fake.ExecutablePath, StringComparison.OrdinalIgnoreCase))
                {
                    throw new Exception($"开启后的状态文案不对：{autoVm.AutoStartStatusText}");
                }

                // 设置页必须有这张卡片和复选框（x:Name 定位，不靠文案猜）
                var autoWindow = new Views.MainWindow { DataContext = autoVm };
                var autoCheck = autoWindow.FindControl<CheckBox>("AutoStartCheckBox");
                if (autoCheck is null)
                {
                    throw new Exception("设置页找不到开机自启复选框 AutoStartCheckBox");
                }

                if (autoCheck.IsChecked != true)
                {
                    throw new Exception($"开机自启复选框没有反映 VM 状态：{autoCheck.IsChecked}");
                }

                // 反向：点复选框 → 写回 VM → 调服务
                autoCheck.IsChecked = false;
                if (autoVm.AutoStartEnabled || fake.Enabled || fake.SetCalls != 2)
                {
                    throw new Exception(
                        $"复选框取消勾选没有写回：vm={autoVm.AutoStartEnabled}, enabled={fake.Enabled}, calls={fake.SetCalls}");
                }

                // 写失败：复选框退回、文案说明失败原因，不能显示"已开启"
                fake.FailNext = true;
                autoVm.AutoStartEnabled = true;
                if (autoVm.AutoStartEnabled)
                {
                    throw new Exception("写注册表失败后复选框应回滚为关闭");
                }

                if (!autoVm.AutoStartStatusText.Contains("失败", StringComparison.Ordinal))
                {
                    throw new Exception($"失败文案不对：{autoVm.AutoStartStatusText}");
                }

                if (autoCheck.IsChecked == true)
                {
                    throw new Exception("写失败后界面复选框应回到未勾选");
                }
            }
            finally
            {
                autoVm?.Dispose();
            }

            Console.WriteLine(
                "[Verification] 40. 开机自启与自适应窗口尺寸（分辨率×缩放夹取 / 注册表读写往返 / 失败回滚 / 复选框双向绑定）通过。");
        }
    }
}
