using System;
using Avalonia;

namespace MuAuto.Services;

/// <summary>按屏幕工作区（DIP）算出的窗口尺寸。</summary>
public readonly record struct AdaptiveWindowSize(double Width, double Height);

/// <summary>
/// 主窗口自适应尺寸：固定 1180×720 在 1080p@150% 这类常见缩放下（逻辑分辨率只有 1280×720）
/// 会超出屏幕 —— 窗口底边/标题栏被挤出屏幕，设置页底部按钮点不到。
/// 这里按「屏幕工作区 ÷ 系统缩放」得到的 DIP 尺寸重新算窗口大小：
///   · 放得下：保持设计尺寸，大屏按比例放大（最多 1.3 倍），不至于在大显示器上显得太小；
///   · 放不下：宽高各自夹到工作区内（留出边距），不强行等比缩小导致宽度被白白压窄。
/// 纯函数，自检可以直接测各种分辨率 × 缩放比例的组合。
/// </summary>
public static class AdaptiveWindowSizing
{
    /// <summary>设计基准尺寸（DIP，与 XAML 里的 Width/Height 一致）。</summary>
    public const double DesignWidth = 1180;
    public const double DesignHeight = 720;

    /// <summary>窗口与工作区边缘保留的间距（DIP），给标题栏和视觉呼吸留余量。</summary>
    public const double ScreenMargin = 24;

    /// <summary>大屏放大的上限，避免 4K 上窗口大得离谱。</summary>
    public const double MaxGrowFactor = 1.3;

    private const double MinAvailableWidth = 320;
    private const double MinAvailableHeight = 240;

    /// <summary>
    /// 根据工作区尺寸（DIP）计算窗口宽高。宽度未知/非法时按设计尺寸处理。
    /// </summary>
    public static AdaptiveWindowSize Compute(double workAreaWidthDip, double workAreaHeightDip)
    {
        double availableWidth = Math.Max(MinAvailableWidth, workAreaWidthDip - ScreenMargin * 2);
        double availableHeight = Math.Max(MinAvailableHeight, workAreaHeightDip - ScreenMargin * 2);

        // 只有两轴都容得下设计尺寸时才放大，按较小的一轴等比放大（保持设计宽高比）
        double grow = Math.Min(MaxGrowFactor, Math.Min(availableWidth / DesignWidth, availableHeight / DesignHeight));
        if (grow >= 1.0)
        {
            return new AdaptiveWindowSize(Math.Round(DesignWidth * grow), Math.Round(DesignHeight * grow));
        }

        // 放不下：宽高各自夹到可用区域，避免"高度不够就把宽度也压窄"
        return new AdaptiveWindowSize(
            Math.Round(Math.Min(DesignWidth, availableWidth)),
            Math.Round(Math.Min(DesignHeight, availableHeight)));
    }

    /// <summary>
    /// 用物理像素工作区 + DPI 缩放算（Avalonia 的 <see cref="Avalonia.Platform.Screen.WorkingArea"/> 是物理像素，
    /// 而窗口 Width/Height 是 DIP）。
    /// </summary>
    public static AdaptiveWindowSize ComputeForScreen(PixelRect workingArea, double scaling)
    {
        double scale = scaling > 0 ? scaling : 1.0;
        return Compute(workingArea.Width / scale, workingArea.Height / scale);
    }

    /// <summary>窗口是否超出了工作区（改系统缩放 / 换显示器后用来决定要不要收拢）。</summary>
    public static bool ExceedsWorkArea(
        double windowWidthDip,
        double windowHeightDip,
        double workAreaWidthDip,
        double workAreaHeightDip)
    {
        return windowWidthDip > workAreaWidthDip + 0.5 || windowHeightDip > workAreaHeightDip + 0.5;
    }
}
