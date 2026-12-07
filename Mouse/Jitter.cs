using System;

namespace MuAuto.Mouse;

/// <summary>
/// 落点随机噪音（端点抖动）。
///
/// 宏回放（<see cref="HumanMouseTrajectoryGenerator"/>）与极速连点器共用这一份实现，
/// 保证两条链路的"最后一击"行为完全一致：X / Y 两轴各自在 [-radius, +radius]
/// 闭区间内独立取整偏移，因此落点分布是一个边长 2*radius+1 的正方形区域，
/// 而不是圆形——与宏录制原生算法保持逐位一致。
///
/// 设计约束：
/// - radius &lt;= 0 时原样返回，调用方不必额外判断开关；
/// - 不做边界裁剪（多显示器环境下屏幕坐标允许为负，裁剪会破坏副屏落点）。
/// </summary>
public static class Jitter
{
    public static Point2D Apply(Point2D target, int radius, Random random)
    {
        if (radius <= 0)
        {
            return target;
        }

        int jx = random.Next(-radius, radius + 1);
        int jy = random.Next(-radius, radius + 1);
        return new Point2D(target.X + jx, target.Y + jy);
    }
}
