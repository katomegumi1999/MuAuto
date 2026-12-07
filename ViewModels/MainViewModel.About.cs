using System;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.Input;
using MuAuto.Services;

namespace MuAuto.ViewModels;

/// <summary>
/// 关于页：软件名/版本、运行环境版本、作者与 B 站主页，外加一份实时内存读数。
/// 拆成 partial 文件，免得 MainViewModel.cs 继续长胖。
/// </summary>
public partial class MainViewModel
{
    private DispatcherTimer? _aboutTimer;

    private MemorySnapshot _memory = MemorySnapshot.Capture();

    public string AboutName => AppInfo.Name;

    public string AboutDescription => AppInfo.Description;

    public string AboutVersionText => "版本 " + AppInfo.Version;

    public string AboutAuthorText => AppInfo.Author;

    public string AboutBilibiliText => AppInfo.BilibiliDisplay;

    public string AboutWindowsText => AppInfo.WindowsVersion;

    public string AboutDotNetText => AppInfo.DotNetVersion;

    public string AboutAvaloniaText => AppInfo.AvaloniaVersion;

    /// <summary>"已运行 1 分 23 秒"——由定时器推动，所以和其它内存读数一起刷新。</summary>
    public string AboutUptimeText => "已运行 " + AppInfo.UptimeText;

    public string MemoryWorkingSetText => _memory.WorkingSetText;

    public string MemoryPrivateText => _memory.PrivateText;

    public string MemoryManagedHeapText => _memory.ManagedHeapText;

    public string MemoryPeakText => _memory.PeakWorkingSetText;

    public string MemoryThreadsText => _memory.ThreadsHandlesText;

    public string MemoryGcText => _memory.GcText;

    public string MemoryGcCollectionsText => _memory.GcCollectionsText;

    /// <summary>内存读数下面的那行解释。数字要给，但也得让人看得懂"这个数算不算大"。</summary>
    public string MemoryHintText =>
        "工作集 = 进程向系统实际占用的物理内存，其中包含 .NET 运行时、Avalonia/Skia 的渲染缓冲、"
        + "界面位图与字体缓存。空闲时 150~300 MB 属于正常区间；长时间挂机应基本持平而不是一路涨。"
        + "托管堆只是其中一小块，其余是原生内存与图形缓冲。";

    private void InitializeAboutPanel()
    {
        RefreshAboutInfo();

        _aboutTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _aboutTimer.Tick += (_, _) => RefreshAboutInfo();
        _aboutTimer.Start();
    }

    /// <summary>重新采一次内存读数。关于页每 2 秒自动调一次，也可以手动点刷新。</summary>
    [RelayCommand]
    private void RefreshAboutInfo()
    {
        _memory = MemorySnapshot.Capture();

        OnPropertyChanged(nameof(MemoryWorkingSetText));
        OnPropertyChanged(nameof(MemoryPrivateText));
        OnPropertyChanged(nameof(MemoryManagedHeapText));
        OnPropertyChanged(nameof(MemoryPeakText));
        OnPropertyChanged(nameof(MemoryThreadsText));
        OnPropertyChanged(nameof(MemoryGcText));
        OnPropertyChanged(nameof(MemoryGcCollectionsText));
        OnPropertyChanged(nameof(AboutUptimeText));
    }

    /// <summary>用默认浏览器打开 B 站主页。</summary>
    [RelayCommand]
    private void OpenBilibili() => AppInfo.TryOpenUrl(AppInfo.BilibiliUrl);
}
