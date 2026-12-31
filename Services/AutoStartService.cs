using System;
using System.IO;
using Microsoft.Win32;

namespace MuAuto.Services;

/// <summary>
/// 开机自启服务。抽成接口是为了让自检能注入假实现，不去碰真实注册表。
/// </summary>
public interface IAutoStartService
{
    /// <summary>注册表里要写入的可执行文件路径（当前程序 exe）。</summary>
    string ExecutablePath { get; }

    /// <summary>当前用户的开机自启项是否指向本程序。</summary>
    bool IsEnabled();

    /// <summary>写入（enabled=true）或删除（false）开机自启项。失败时返回 false 并给出原因。</summary>
    bool TrySetEnabled(bool enabled, out string? error);
}

/// <summary>
/// 开机自启：写入/删除当前用户注册表 Run 项
/// （HKCU\Software\Microsoft\Windows\CurrentVersion\Run）。
///
/// 为什么用 HKCU 的 Run 而不是任务计划/服务：
///   · 不需要管理员权限，普通用户勾选即生效；
///   · 登录当前用户后由资源管理器拉起，和手动双击 exe 完全等价（单实例锁照常工作）；
///   · 取消勾选直接删值，不留任何残留。
/// </summary>
public sealed class AutoStartService : IAutoStartService
{
    public const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public const string DefaultValueName = "MuAuto";

    private readonly string _valueName;

    public string ExecutablePath { get; }

    public AutoStartService(string? executablePath = null, string? valueName = null)
    {
        ExecutablePath = NormalizeExecutablePath(executablePath ?? ResolveCurrentExecutablePath());
        _valueName = string.IsNullOrWhiteSpace(valueName) ? DefaultValueName : valueName!;
    }

    /// <summary>
    /// 当前进程对应的 exe 路径。通过 `dotnet MuAuto.dll` 启动时 Environment.ProcessPath 是 dotnet.exe，
    /// 这时回落到程序目录下的 apphost（MuAuto.exe），否则自启项会变成"开机启动 dotnet"。
    /// </summary>
    public static string ResolveCurrentExecutablePath()
    {
        string? processPath = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(processPath)
            && !Path.GetFileName(processPath).Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase))
        {
            return processPath;
        }

        return Path.Combine(AppContext.BaseDirectory, "MuAuto.exe");
    }

    /// <summary>注册表 Run 项里写的命令行：路径一律加双引号，避免带空格的目录被拆成 exe + 参数。</summary>
    public static string BuildCommand(string executablePath) => "\"" + NormalizeExecutablePath(executablePath) + "\"";

    /// <summary>从 Run 项的命令行里取回 exe 路径（去掉包裹的双引号与后面的参数）。</summary>
    public static string? ParseExecutablePath(string? command)
    {
        if (string.IsNullOrWhiteSpace(command)) return null;

        string trimmed = command.Trim();
        if (trimmed[0] == '"')
        {
            int end = trimmed.IndexOf('"', 1);
            return end > 1 ? trimmed.Substring(1, end - 1) : trimmed.Trim('"');
        }

        // 没有引号：本项目写入的永远带引号，这里只为兼容用户手工改过的值
        int space = trimmed.IndexOf(' ');
        return space > 0 ? trimmed.Substring(0, space) : trimmed;
    }

    public static string NormalizeExecutablePath(string path)
    {
        string trimmed = path.Trim().Trim('"');
        try
        {
            return Path.GetFullPath(trimmed);
        }
        catch
        {
            return trimmed;
        }
    }

    /// <summary>读取当前注册的开机自启命令行（没有则返回 null）。只读，不创建键。</summary>
    public string? ReadRegisteredCommand()
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            return key?.GetValue(_valueName) as string;
        }
        catch
        {
            return null;
        }
    }

    public bool IsEnabled()
    {
        string? registeredPath = ParseExecutablePath(ReadRegisteredCommand());
        if (registeredPath is null) return false;

        // 必须指向当前这个 exe：exe 搬家后旧项指向不存在的路径，不能算"已开启"
        return string.Equals(
            NormalizeExecutablePath(registeredPath),
            ExecutablePath,
            StringComparison.OrdinalIgnoreCase);
    }

    public bool TrySetEnabled(bool enabled, out string? error)
    {
        error = null;

        try
        {
            using RegistryKey key = Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true)
                ?? throw new InvalidOperationException("无法打开当前用户注册表 Run 项");

            if (enabled)
            {
                string command = BuildCommand(ExecutablePath);
                key.SetValue(_valueName, command, RegistryValueKind.String);

                // 读回校验：部分安全软件会静默拦截写入，不校验的话界面显示"已开启"实际没生效
                string? written = key.GetValue(_valueName) as string;
                if (!string.Equals(written, command, StringComparison.Ordinal))
                {
                    error = "写入注册表后校验失败（可能被安全软件拦截）";
                    return false;
                }
            }
            else
            {
                key.DeleteValue(_valueName, throwOnMissingValue: false);
            }

            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }
}
