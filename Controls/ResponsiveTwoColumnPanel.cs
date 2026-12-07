using System;
using Avalonia;
using Avalonia.Controls;

namespace MuAuto.Controls;

/// <summary>
/// 响应式两列布局：宽度够就左右并排，不够就把第二列（右栏）整体下移，变成单列堆叠。
///
/// 为什么不做两套 XAML 用 IsVisible 切换：那样内容要复制一份，改一处就得记得改另一处，
/// 迟早不一致（这个项目已经因为脚本改布局吃过大亏）。这里由面板自己在 Measure/Arrange
/// 里决定排法，XAML 只写一次。
///
/// 子元素约定：第 0 个 = 左栏，第 1 个 = 右栏，多出来的按顺序继续排。
/// </summary>
public class ResponsiveTwoColumnPanel : Panel
{
    /// <summary>
    /// 每一列至少要有多宽。窗口宽度小于「2 × 该值 + 列间距」时切成单列。
    /// 420 是这套卡片布局在 12px 字号下不至于折行过度的下限。
    /// </summary>
    public static readonly StyledProperty<double> ColumnMinWidthProperty =
        AvaloniaProperty.Register<ResponsiveTwoColumnPanel, double>(nameof(ColumnMinWidth), 420d);

    /// <summary>两列时的水平间距。</summary>
    public static readonly StyledProperty<double> ColumnSpacingProperty =
        AvaloniaProperty.Register<ResponsiveTwoColumnPanel, double>(nameof(ColumnSpacing), 12d);

    /// <summary>单列堆叠时的垂直间距。</summary>
    public static readonly StyledProperty<double> RowSpacingProperty =
        AvaloniaProperty.Register<ResponsiveTwoColumnPanel, double>(nameof(RowSpacing), 10d);

    public double ColumnMinWidth
    {
        get => GetValue(ColumnMinWidthProperty);
        set => SetValue(ColumnMinWidthProperty, value);
    }

    public double ColumnSpacing
    {
        get => GetValue(ColumnSpacingProperty);
        set => SetValue(ColumnSpacingProperty, value);
    }

    public double RowSpacing
    {
        get => GetValue(RowSpacingProperty);
        set => SetValue(RowSpacingProperty, value);
    }

    /// <summary>
    /// 宽度未知（∞）时按两列处理 —— 这是"还没有约束"的初始状态，
    /// 等父级给出真实宽度后会重新量一遍。
    /// </summary>
    private bool UseTwoColumns(double width)
        => double.IsInfinity(width) || width >= ColumnMinWidth * 2 + ColumnSpacing;

    protected override Size MeasureOverride(Size availableSize)
    {
        if (Children.Count == 0) return default;

        double width = availableSize.Width;

        if (UseTwoColumns(width))
        {
            double columnWidth = double.IsInfinity(width)
                ? double.PositiveInfinity
                : (width - ColumnSpacing) / 2;

            double maxHeight = 0;
            for (int i = 0; i < Children.Count; i++)
            {
                Control child = Children[i];
                child.Measure(new Size(columnWidth, double.PositiveInfinity));
                maxHeight = Math.Max(maxHeight, child.DesiredSize.Height);
            }

            return new Size(double.IsInfinity(width) ? 0 : width, maxHeight);
        }

        double stackedHeight = 0;
        for (int i = 0; i < Children.Count; i++)
        {
            Control child = Children[i];
            child.Measure(new Size(width, double.PositiveInfinity));
            stackedHeight += child.DesiredSize.Height;
        }

        stackedHeight += RowSpacing * Math.Max(0, Children.Count - 1);
        return new Size(double.IsInfinity(width) ? 0 : width, stackedHeight);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (Children.Count == 0) return finalSize;

        if (UseTwoColumns(finalSize.Width))
        {
            double columnWidth = (finalSize.Width - ColumnSpacing) / 2;
            double maxHeight = 0;

            for (int i = 0; i < Children.Count; i++)
            {
                Control child = Children[i];
                double x = i * (columnWidth + ColumnSpacing);
                child.Arrange(new Rect(x, 0, columnWidth, child.DesiredSize.Height));
                maxHeight = Math.Max(maxHeight, child.DesiredSize.Height);
            }

            return new Size(finalSize.Width, maxHeight);
        }

        double y = 0;
        for (int i = 0; i < Children.Count; i++)
        {
            Control child = Children[i];
            child.Arrange(new Rect(0, y, finalSize.Width, child.DesiredSize.Height));
            y += child.DesiredSize.Height + RowSpacing;
        }

        return new Size(finalSize.Width, Math.Max(0, y - RowSpacing));
    }
}
