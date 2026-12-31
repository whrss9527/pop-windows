namespace Pop.Core;

/// 按钮的尺寸和中心距均用 DIP。靠边时保持同样的按钮、字号和手势原点。
public sealed record RingLayout(double StartAngle, double Span, int VisibleLimit, double Radius,
    double ButtonWidth, double ButtonHeight, double CornerRadius)
{
    public const double HubRadius = 44;
    private const double Gap = 6;
    public bool IsArc => Span < 360;
    public double Angle(int index, int count) => AngleAt(StartAngle, Span, index, count);
    public (double X, double Y) Center(int index, int count) => Position(Radius, Angle(index, count));

    private static double AngleAt(double start, double span, int index, int count) =>
        span < 360 ? start + span * (index + 0.5) / count : RingGeometry.SectorAngle(index, count);

    private static (double X, double Y) Position(double radius, double angle)
    {
        var (sin, cos) = Math.SinCos(angle * Math.PI / 180);
        return (radius * sin, -radius * cos);
    }

    public int? HitTest(double dx, double dy, int count, double deadRadius)
    {
        // 可见圆心（含边线）始终属于取消区，避免旧调用传入较小半径后误触。
        deadRadius = Math.Max(HubRadius, deadRadius);
        if (count <= 0 || dx * dx + dy * dy <= deadRadius * deadRadius) return null;
        // 按钮外角可能跨扇区；直接点在按钮上时以看到的格子为准。
        for (var i = 0; i < count; i++)
        {
            var (x, y) = Center(i, count);
            if (Math.Abs(dx - x) <= ButtonWidth / 2 && Math.Abs(dy - y) <= ButtonHeight / 2)
                return i;
        }
        if (!IsArc) return RingGeometry.HitTest(dx, dy, count, deadRadius);
        var angle = Math.Atan2(dx, -dy) * 180 / Math.PI;
        var offset = ((angle - StartAngle) % 360 + 360) % 360;
        return offset < Span ? Math.Min(count - 1, (int)(offset / Span * count)) : null;
    }

    public static RingLayout Full(int count, RingAppearance appearance, double outerRadius = 150)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(count, RingItems.MaxSlots);
        var dense = Math.Max(0, count - 8);
        var width = (68 - dense * 3.5) * appearance.Scale;
        var height = appearance.Shape == RingButtonShape.RoundedRectangle ? (60 - dense * 2) * appearance.Scale : width;
        var corner = appearance.Shape switch
        {
            RingButtonShape.Circle => width / 2,
            RingButtonShape.Square => 0,
            _ => height * 0.27,
        };
        var radius = Math.Max((outerRadius - 42 + dense * 12) * appearance.Scale,
            HubRadius + Math.Sqrt(width * width + height * height) / 2 + Gap);
        // 调整相邻格子最挤的方向，保证大号、方形按钮也有间隔。
        while (!HasSpace(radius, 0, 360, count, width, height)) radius += 2;
        return new RingLayout(0, 360, count, radius, width, height, corner);
    }

    private static bool HasSpace(double radius, double start, double span, int count, double width, double height)
    {
        // 两个相邻格子的弧长都不够放下短边时，无需再计算各自坐标。
        if (count > 1 && radius * span * Math.PI / (180 * count) < Math.Min(width, height) + Gap) return false;
        Span<(double X, double Y)> centers = stackalloc (double, double)[RingItems.MaxSlots];
        for (var i = 0; i < count; i++)
        {
            var (x, y) = Position(radius, AngleAt(start, span, i, count));
            centers[i] = (x, y);
            for (var j = 0; j < i; j++)
            {
                var (u, v) = centers[j];
                if (Math.Abs(x - u) < width + Gap && Math.Abs(y - v) < height + Gap)
                    return false;
            }
        }
        return true;
    }

    // 半径间共用整度采样方向。跨过正上方时保留第二圈，确保边界取整和摆放角度一致。
    private static readonly (double X, double Y)[] Directions =
        Enumerable.Range(0, 720).Select(i => Position(1, i)).ToArray();

    public static RingLayout At(Rect work, double x, double y, double radius = 150, int count = 6, RingAppearance? appearance = null)
    {
        var full = Full(count, appearance ?? new(), radius);
        var left = work.Left - x + full.ButtonWidth / 2 + Gap;
        var right = work.Right - x - full.ButtonWidth / 2 - Gap;
        var top = work.Top - y + full.ButtonHeight / 2 + Gap;
        var bottom = work.Bottom - y - full.ButtonHeight / 2 - Gap;
        bool Fits((double X, double Y) p) => p.X >= left && p.X <= right && p.Y >= top && p.Y <= bottom;
        var fitsAll = true;
        for (var i = 0; i < count; i++)
            if (!Fits(full.Center(i, count))) { fitsAll = false; break; }
        if (fitsAll) return full;

        // 以 1° 为单位找出各段可用角度，跨 0° 的弧段合并计算。
        // 优先保留更多入口，同等数量取最小半径。最多放大到整圆的 1.5 倍。
        RingLayout? best = null;
        for (var step = 0; step <= 18; step++)
        {
            var arcRadius = full.Radius * (1 + step / 36d);
            bool FitsDegree(int degrees)
            {
                var (dx, dy) = Directions[degrees];
                return Fits((dx * arcRadius, dy * arcRadius));
            }
            var firstOutside = 0;
            while (firstOutside < 360 && FitsDegree(firstOutside)) firstOutside++;
            if (firstOutside == 360) return full;
            var start = firstOutside + 1;
            for (var end = start; end <= firstOutside + 360; end++)
            {
                if (FitsDegree(end)) continue;
                var sweep = end - 1 - start;
                if (sweep >= 0)
                {
                    for (var n = count; n > (best?.VisibleLimit ?? 0); n--)
                    {
                        var separation = n == 1 ? 72 : Math.Min(360d / n - 1, (double)sweep / (n - 1));
                        var span = Math.Min(359, separation * n);
                        var angle = start + (sweep - span) / 2;
                        if (span <= 0 || !HasSpace(arcRadius, angle, span, n, full.ButtonWidth, full.ButtonHeight)) continue;
                        best = full with { Radius = arcRadius, StartAngle = angle, Span = span, VisibleLimit = n };
                        if (n == count) return best;
                        break;
                    }
                }
                start = end + 1;
            }
        }
        // 极窄的工作区放不下任何标准按钮时仍保留键盘操作。
        return best ?? full;
    }
}
