namespace Pop.Core;

/// 按钮的尺寸和中心距均用 DIP。靠边时保持同样的按钮、字号和手势原点。
public sealed record RingLayout(double StartAngle, double Span, int VisibleLimit, double Radius,
    double ButtonWidth, double ButtonHeight, double CornerRadius)
{
    public const double HubRadius = 44;
    private const double Gap = 6;
    public bool IsArc => Span < 360;
    public double Angle(int index, int count) => IsArc ? StartAngle + Span * (index + 0.5) / count : RingGeometry.SectorAngle(index, count);
    public (double X, double Y) Center(int index, int count)
    {
        var radians = Angle(index, count) * Math.PI / 180;
        return (Radius * Math.Sin(radians), -Radius * Math.Cos(radians));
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
        var layout = new RingLayout(0, 360, count, radius, width, height, corner);
        // 调整相邻格子最挤的方向，保证大号、方形按钮也有间隔。
        while (!layout.HasSpace()) layout = layout with { Radius = layout.Radius + 2 };
        return layout;
    }

    private bool HasSpace()
    {
        for (var i = 0; i < VisibleLimit; i++)
        {
            var (x, y) = Center(i, VisibleLimit);
            for (var j = 0; j < i; j++)
            {
                var (u, v) = Center(j, VisibleLimit);
                if (Math.Abs(x - u) < ButtonWidth + Gap && Math.Abs(y - v) < ButtonHeight + Gap)
                    return false;
            }
        }
        return true;
    }

    public static RingLayout At(Rect work, double x, double y, double radius = 150, int count = 6, RingAppearance? appearance = null)
    {
        var full = Full(count, appearance ?? new(), radius);
        var left = work.Left - x + full.ButtonWidth / 2 + Gap;
        var right = work.Right - x - full.ButtonWidth / 2 - Gap;
        var top = work.Top - y + full.ButtonHeight / 2 + Gap;
        var bottom = work.Bottom - y - full.ButtonHeight / 2 - Gap;
        bool Fits((double X, double Y) p) => p.X >= left && p.X <= right && p.Y >= top && p.Y <= bottom;
        if (Enumerable.Range(0, count).All(i => Fits(full.Center(i, count)))) return full;

        // 以 1° 为单位找出各段可用角度，跨 0° 的弧段合并计算。
        // 优先保留更多入口，同等数量取最小半径。最多放大到整圆的 1.5 倍。
        RingLayout? best = null;
        for (var step = 0; step <= 18; step++)
        {
            var arc = full with { Radius = full.Radius * (1 + step / 36d) };
            var firstOutside = 0;
            while (firstOutside < 360 && Fits(arc.Center(firstOutside, 360))) firstOutside++;
            var start = firstOutside + 1;
            for (var end = start; end <= firstOutside + 360; end++)
            {
                if (Fits(arc.Center(end, 360))) continue;
                var sweep = end - 1 - start;
                if (sweep >= 0)
                {
                    for (var n = count; n > (best?.VisibleLimit ?? 0); n--)
                    {
                        var separation = n == 1 ? 72 : Math.Min(360d / n - 1, (double)sweep / (n - 1));
                        var span = Math.Min(359, separation * n);
                        var candidate = arc with { StartAngle = start + (sweep - span) / 2, Span = span, VisibleLimit = n };
                        if (span <= 0 || !candidate.HasSpace()) continue;
                        best = candidate;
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
