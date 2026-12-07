using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using MuAuto.Models;

namespace MuAuto.Services;

/// <summary>
/// 启动自检 + 系统版本报告，输出到界面日志区。
///
/// 与 `--verify` 的分工：`--verify` 是开发期的回归测试（会真的注入输入、跑计时断言），
/// 这里只做"能在启动瞬间安全做完"的轻量检查：**纯只读 —— 不注入任何输入、不改配置、不写任何文件**。
/// 所以"目录能不能写"这类结论这里不下，交给真正保存录制时的异常去报。
/// </summary>
public static class StartupDiagnostics
{
    public sealed record Line(LogLevel Level, string Message);

    public static IReadOnlyList<Line> Collect(
        int registeredHotkeys,
        int totalHotkeys,
        int recordingFileCount,
        string configPath,
        string recordingsPath)
    {
        var lines = new List<Line>(8);

        // 1. 软件版本 + 运行形态
        string version = typeof(StartupDiagnostics).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? typeof(StartupDiagnostics).Assembly.GetName().Version?.ToString()
            ?? "未知";

        // InformationalVersion 在 SourceLink 打开了仓库信息时形如 "1.0.0+abcdef"，只留数字部分
        int plus = version.IndexOf('+');
        if (plus > 0) version = version[..plus];

        bool isAot = !RuntimeFeature.IsDynamicCodeSupported;
        lines.Add(new Line(LogLevel.Info,
            $"MuAuto v{version} · .NET {Environment.Version} · {(isAot ? "NativeAOT 编译" : "JIT 运行时")} · {RuntimeInformation.ProcessArchitecture}"));

        // 2. 系统版本
        lines.Add(new Line(LogLevel.Info,
            $"系统 {RuntimeInformation.OSDescription.Trim()} · {(Environment.Is64BitOperatingSystem ? "64 位" : "32 位")} OS · {(Environment.IsPrivilegedProcess ? "已提权 (管理员)" : "普通用户权限")}"));

        // 3. 配置文件
        try
        {
            if (File.Exists(configPath))
            {
                using var fs = File.OpenRead(configPath);
                lines.Add(new Line(LogLevel.Success, $"自检 配置 config.json 可读取 ({fs.Length} 字节)"));
            }
            else
            {
                lines.Add(new Line(LogLevel.Warn, "自检 config.json 不存在，将使用默认配置并在保存时创建"));
            }
        }
        catch (Exception ex)
        {
            lines.Add(new Line(LogLevel.Error, $"自检 配置文件读取失败: {ex.Message}"));
        }

        // 4. 录制目录状态（纯只读检查：不往目录里写任何探测文件）
        try
        {
            var dir = new DirectoryInfo(recordingsPath);
            if (!dir.Exists)
            {
                lines.Add(new Line(LogLevel.Warn,
                    "自检 recordings/ 尚不存在，首次录制时会自动创建"));
            }
            else if ((dir.Attributes & FileAttributes.ReadOnly) != 0)
            {
                lines.Add(new Line(LogLevel.Error,
                    "自检 recordings/ 被标记为只读，录制文件将无法保存"));
            }
            else
            {
                lines.Add(new Line(LogLevel.Success,
                    $"自检 recordings/ 就绪，现有 {recordingFileCount} 个录制文件"));
            }
        }
        catch (Exception ex)
        {
            lines.Add(new Line(LogLevel.Error, $"自检 recordings/ 状态读取失败: {ex.Message}"));
        }

        // 5. 全局热键注册结果
        bool allHotkeysOk = totalHotkeys > 0 && registeredHotkeys >= totalHotkeys;
        lines.Add(new Line(allHotkeysOk ? LogLevel.Success : LogLevel.Warn,
            allHotkeysOk
                ? $"自检 全局热键 {registeredHotkeys}/{totalHotkeys} 全部注册成功"
                : $"自检 全局热键仅 {registeredHotkeys}/{totalHotkeys} 注册成功，冲突项见设置页状态"));

        int passed = 0;
        int total = lines.Count;
        foreach (var line in lines)
        {
            if (line.Level != LogLevel.Error) passed++;
        }

        lines.Add(new Line(passed == total ? LogLevel.Success : LogLevel.Warn,
            $"自检完成：{passed}/{total} 项通过" + (passed == total ? "，可以正常工作" : "，请检查上面的失败项")));

        return lines;
    }
}
