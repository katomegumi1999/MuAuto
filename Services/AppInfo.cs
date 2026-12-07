using System;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace MuAuto.Services;

/// <summary>
/// 关于页要显示的静态信息。全部取自运行时（而不是抄一份写死的字符串）——
/// 换了 SDK、升了 Avalonia、换了机器，页面上跟着变，不会出现"关于页说是 12.1.6、实际跑的是别的版本"。
/// </summary>
public static class AppInfo
{
    public const string Name = "MuAuto";

    public const string Description = "智能鼠标录制、回放与高速连点引擎";

    public const string Author = "沐洵羽";

    public const string BilibiliUrl = "https://space.bilibili.com/192158726";

    public const string BilibiliDisplay = "space.bilibili.com/192158726";

    /// <summary>进程启动时刻，用来算"已运行多久"。用静态字段而不是 Process.StartTime：后者对某些进程会抛。</summary>
    public static DateTime StartedAt { get; } = DateTime.Now;

    /// <summary>程序版本，来自 csproj 的 &lt;Version&gt;（AOT 下 <c>GetName()</c> 依然可靠）。</summary>
    public static string Version
    {
        get
        {
            Version? version = typeof(AppInfo).Assembly.GetName().Version;

            if (version is null) return "未知";

            // 1.0.0.0 → 1.0.0（末尾那个恒为 0 的修订号没必要给用户看）
            return version.Revision > 0 ? version.ToString(4) : version.ToString(3);
        }
    }

    /// <summary>.NET 运行时（AOT 发布后这里会显示 SDK/运行时的具体版本）。</summary>
    public static string DotNetVersion => RuntimeInformation.FrameworkDescription;

    /// <summary>Avalonia 程序集版本。</summary>
    public static string AvaloniaVersion
    {
        get
        {
            Version? version = typeof(Avalonia.Application).Assembly.GetName().Version;
            return version is null ? "未知" : version.ToString(3);
        }
    }

    /// <summary>Windows 版本：人话 + 内部版本号 + 架构。</summary>
    public static string WindowsVersion
    {
        get
        {
            OperatingSystem os = Environment.OSVersion;
            int build = os.Version.Build;

            string family = build >= 22000 ? "Windows 11"
                : build >= 10240 ? "Windows 10"
                : "Windows";

            return $"{family} · {os.Version.Major}.{build} · {RuntimeInformation.OSArchitecture}";
        }
    }

    /// <summary>当前已运行时长，例如 "1 分 23 秒"。</summary>
    public static string UptimeText
    {
        get
        {
            TimeSpan span = DateTime.Now - StartedAt;

            return span.TotalHours >= 1
                ? $"{span.TotalHours:0} 小时 {span.Minutes} 分"
                : span.TotalMinutes >= 1
                    ? $"{span.Minutes} 分 {span.Seconds} 秒"
                    : $"{span.Seconds} 秒";
        }
    }

    /// <summary>用系统默认浏览器打开 URL（AOT 下 Process.Start + UseShellExecute 可用）。</summary>
    public static bool TryOpenUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            return true;
        }
        catch
        {
            return false;
        }
    }
}

/// <summary>
/// 内存快照。都是只读的即时读数，用来回答"这个软件吃多少内存、合不合理"。
/// </summary>
public readonly record struct MemorySnapshot(
    long WorkingSetBytes,
    long PrivateBytes,
    long ManagedHeapBytes,
    long PeakWorkingSetBytes,
    int ThreadCount,
    int HandleCount,
    int Gen0Collections,
    int Gen2Collections,
    bool ServerGC)
{
    public static MemorySnapshot Capture()
    {
        using Process process = Process.GetCurrentProcess();
        process.Refresh();

        return new MemorySnapshot(
            WorkingSetBytes: process.WorkingSet64,
            PrivateBytes: process.PrivateMemorySize64,
            ManagedHeapBytes: GC.GetTotalMemory(forceFullCollection: false),
            PeakWorkingSetBytes: process.PeakWorkingSet64,
            ThreadCount: process.Threads.Count,
            HandleCount: process.HandleCount,
            Gen0Collections: GC.CollectionCount(0),
            Gen2Collections: GC.CollectionCount(2),
            ServerGC: System.Runtime.GCSettings.IsServerGC);
    }

    /// <summary>把字节数写成人看的大小。</summary>
    public static string Format(long bytes)
    {
        const double Kilo = 1024d;

        if (bytes >= Kilo * Kilo * Kilo)
        {
            return (bytes / Kilo / Kilo / Kilo).ToString("0.00", CultureInfo.InvariantCulture) + " GB";
        }

        if (bytes >= Kilo * Kilo)
        {
            return (bytes / Kilo / Kilo).ToString("0.0", CultureInfo.InvariantCulture) + " MB";
        }

        return (bytes / Kilo).ToString("0", CultureInfo.InvariantCulture) + " KB";
    }

    public string WorkingSetText => Format(WorkingSetBytes);

    public string PrivateText => Format(PrivateBytes);

    public string ManagedHeapText => Format(ManagedHeapBytes);

    public string PeakWorkingSetText => Format(PeakWorkingSetBytes);

    public string ThreadsHandlesText => $"{ThreadCount} 线程 / {HandleCount} 句柄";

    public string GcText => ServerGC ? "服务器 GC" : "工作站 GC (非并发)";

    public string GcCollectionsText => $"Gen0 {Gen0Collections} 次 · Gen2 {Gen2Collections} 次";
}
