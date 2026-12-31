using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using Pop.Core;
using Path = System.Windows.Shapes.Path;
using Rect = System.Windows.Rect;

namespace Pop;

/// 圆盘和靠边的弧形菜单共用一张屏幕快照，按按钮轮廓一次裁剪、模糊。
internal sealed class RingWindow : OverlayWindow
{
    public const double DeadRadius = RingLayout.HubRadius;
    private const double Pad = Theme.ShadowPad;
    private readonly Canvas canvas = new();
    private readonly ScaleTransform scale = new();
    private readonly TextBlock status = new()
    {
        FontFamily = Theme.TextFont, FontSize = Theme.Caption, LineHeight = 17,
        TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis,
        Width = 72, MaxHeight = 52, VerticalAlignment = VerticalAlignment.Center,
    };
    private readonly List<(Border Box, Wpf.Ui.Controls.SymbolIcon Icon, TextBlock Title)> labels = [];
    private IReadOnlyList<PopAction> items = [];
    private RingAppearance appearance = new();
    private ClassifiedContent? content;
    private ActionAvailability? availability;
    private string summary = "";
    private int? highlighted;
    private (int X, int Y)? keyboardPointer;
    private Theme theme = Theme.Current();
    private double centerX, centerY;
    private bool compactHub;
    private int showing;
    public RingLayout Layout { get; private set; } = RingLayout.Full(6, new());
    public bool HasOverflow { get; private set; }

    public RingWindow() : base(clickThrough: true)
    {
        Title = "Pop 圆盘";
        canvas.RenderTransform = scale;
        // 分层窗口完全透明的像素会让点击落到原应用，按钮之间也要接收指针。
        canvas.Background = theme.Brush(Color.FromArgb(1, 0, 0, 0));
        Content = canvas;
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        MouseMove += (_, e) => Highlight(PointerIndex(e));
        MouseLeftButtonUp += (_, e) => Clicked?.Invoke(PointerIndex(e));
        MouseRightButtonUp += (_, _) => Clicked?.Invoke(null);
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) return;
            canvas.Children.Clear();
            labels.Clear();
            content = null;
            availability = null;
            status.Text = summary = "";
            AutomationProperties.SetName(status, "");
        };
    }

    public IReadOnlyList<PopAction> Items => items;
    public event Action<int?>? Clicked;
    public int? Highlighted => highlighted;
    public double Scale { get; private set; } = 1;

    public void SetClickable(bool clickable)
    {
        var style = Native.GetWindowLongPtr(Handle, Native.GWL_EXSTYLE).ToInt64();
        Native.SetWindowLongPtr(Handle, Native.GWL_EXSTYLE, new IntPtr(clickable
            ? style & ~Native.WS_EX_TRANSPARENT : style | Native.WS_EX_TRANSPARENT));
    }

    private int? PointerIndex(System.Windows.Input.MouseEventArgs e)
    {
        var p = e.GetPosition(canvas);
        var dx = p.X - centerX;
        var dy = p.Y - centerY;
        var reach = Layout.Radius + Layout.ButtonWidth * 0.75;
        return dx * dx + dy * dy > reach * reach ? null : Layout.HitTest(dx, dy, items.Count, DeadRadius);
    }

    public void ShowAt(int x, int y, IReadOnlyList<PopAction> ringItems, RingAppearance? style = null)
    {
        SetClickable(false);
        content = null;
        availability = null;
        highlighted = KeyboardSelection = null;
        keyboardPointer = null;
        summary = "读取中…";
        theme = Theme.Current();
        appearance = style ?? new();
        var (work, monitorScale) = Native.MonitorAt(x, y);
        Scale = monitorScale;
        var bounds = new Pop.Core.Rect((work.Left - x) / Scale, (work.Top - y) / Scale,
            (work.Right - x) / Scale, (work.Bottom - y) / Scale);
        Layout = RingLayout.At(bounds, 0, 0, count: ringItems.Count, appearance: appearance);
        HasOverflow = ringItems.Count > Layout.VisibleLimit;
        items = VisibleItems(ringItems);

        // 靠边时只为可见按钮分配窗口，唤起点仍在原来的物理像素。
        var hub = RingLayout.HubRadius;
        compactHub = -bounds.Left < hub || bounds.Right < hub || -bounds.Top < hub || bounds.Bottom < hub;
        var hubBox = new Rect(-hub, -hub, 2 * hub, 2 * hub);
        if (compactHub)
        {
            var (cx, cy) = RingGeometry.ClampCenter(bounds, 0, 0, 14);
            hubBox = new Rect(cx - 12, cy - 12, 24, 24);
        }
        var boxes = new Rect[items.Count];
        var frame = hubBox;
        for (var i = 0; i < items.Count; i++)
        {
            var (dx, dy) = Layout.Center(i, items.Count);
            boxes[i] = new Rect(dx - Layout.ButtonWidth / 2, dy - Layout.ButtonHeight / 2, Layout.ButtonWidth, Layout.ButtonHeight);
            frame.Union(boxes[i]);
        }
        frame.Inflate(Pad, Pad);
        centerX = scale.CenterX = Math.Ceiling(-frame.X);
        centerY = scale.CenterY = Math.Ceiling(-frame.Y);
        Width = canvas.Width = Math.Ceiling(frame.Right + centerX);
        Height = canvas.Height = Math.Ceiling(frame.Bottom + centerY);
        var left = x - (int)Math.Round(centerX * Scale);
        var top = y - (int)Math.Round(centerY * Scale);
        var width = (int)Math.Ceiling(Width * Scale);
        var height = (int)Math.Ceiling(Height * Scale);
        Build(Frost.Capture(left, top, width, height, Scale), left, top, boxes, hubBox);
        PlacePhysical(left, top, width, height);

        var version = ++showing;
        MarkShowing();
        canvas.BeginAnimation(OpacityProperty, null);
        canvas.Opacity = 0;
        Show();
        Dispatcher.BeginInvoke(() =>
        {
            if (version == showing && IsVisible) PlacePhysical(left, top, width, height);
        }, System.Windows.Threading.DispatcherPriority.Loaded);
        var spring = new BackEase { Amplitude = 0.2, EasingMode = EasingMode.EaseOut };
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.82, 1, Ms(215)) { EasingFunction = spring });
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.82, 1, Ms(215)) { EasingFunction = spring });
        canvas.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, Ms(125)));
    }

    public void Dismiss()
    {
        if (!IsVisible) return;
        showing++;
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.95, Ms(100)));
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.95, Ms(100)));
        FadeOutAndHide(canvas, 100);
    }

    public void SetContent(ClassifiedContent selected, IReadOnlyList<PopAction> ringItems)
    {
        content = selected;
        availability = new(selected);
        items = VisibleItems(ringItems);
        summary = selected.IsEmpty ? "没有选中文字" : CenterText(selected);
        RefreshLabels();
    }

    private IReadOnlyList<PopAction> VisibleItems(IReadOnlyList<PopAction> original) =>
        !HasOverflow ? original : [.. original.Take(Layout.VisibleLimit - 1), Actions.All with { Title = "更多" }];

    private static string CenterText(ClassifiedContent content) =>
        content.Kinds is ContentKind.Text or (ContentKind.Text | ContentKind.ChineseText) or (ContentKind.Text | ContentKind.ForeignText)
            ? Preview(content.Text)
            : content.Summary;

    public bool IsAvailable(int index) => availability?.IsAvailable(items[index]) ?? true;
    private bool Overflow(int index) => HasOverflow && index == items.Count - 1;

    public int? KeyboardSelection { get; private set; }

    public void Highlight(int? index, bool keyboard = false)
    {
        // 窗口移动、动画和视觉树变化也会让 WPF 重新派发 MouseMove。
        // 键盘选择后，只有屏幕上的指针实际移动才把高亮交回鼠标。
        if (keyboard)
            keyboardPointer = Native.GetCursorPos(out var point) ? (point.X, point.Y) : null;
        else if (keyboardPointer is { } origin)
        {
            if (Native.GetCursorPos(out var cursor) && origin == (cursor.X, cursor.Y)) return;
            keyboardPointer = null;
        }
        KeyboardSelection = keyboard ? index : null;
        if (index == highlighted) return;
        var previous = highlighted;
        highlighted = index;
        if (previous is { } old && old < labels.Count) Paint(old);
        if (index is { } current && current < labels.Count) Paint(current);
        UpdateHub();
    }

    internal static string Preview(string text) => TextPreview.SingleLine(text, 36);

    private void Build(Frost.Shot? shot, int left, int top, Rect[] boxes, Rect hub)
    {
        canvas.Children.Clear();
        labels.Clear();
        var shapes = new GeometryGroup();
        var inner = new GeometryGroup();
        void Surface(Rect box, double radius)
        {
            box.Offset(centerX, centerY);
            shapes.Children.Add(new RectangleGeometry(box, radius, radius));
            box.Inflate(-1, -1);
            var inset = Math.Max(0, radius - 1);
            inner.Children.Add(new RectangleGeometry(box, inset, inset));
        }
        Surface(hub, hub.Width / 2);
        foreach (var box in boxes) Surface(box, Layout.CornerRadius);
        shapes.Freeze();
        inner.Freeze();
        canvas.Children.Add(new Path
        {
            Data = shapes, Fill = theme.Brush(theme.Tint),
            Effect = new DropShadowEffect { BlurRadius = 15, ShadowDepth = 4, Direction = 270, Opacity = theme.ShadowOpacity },
        });
        canvas.Children.Add(Frost.Layer(shot, left, top, Width, Height, shapes, theme));
        canvas.Children.Add(new Path { Data = shapes, Stroke = theme.Brush(theme.Stroke), StrokeThickness = 1 });
        canvas.Children.Add(new Path { Data = inner, Stroke = theme.Brush(theme.InnerStroke), StrokeThickness = 1 });

        if (status.Parent is Panel old) old.Children.Remove(status);
        var hubBox = new Grid { Width = hub.Width, Height = hub.Height };
        // 贴边时保留同一个读屏区域，只在原有的取消按钮内显示关闭符号。
        status.Width = compactHub ? hub.Width : 72;
        status.FontSize = compactHub ? Theme.BodyLarge : Theme.Caption;
        status.LineHeight = compactHub ? 22 : 17;
        hubBox.Children.Add(status);
        Place(hubBox, hub);

        var circle = appearance.Shape == RingButtonShape.Circle;
        var fontScale = Math.Clamp(Layout.ButtonHeight / 60, 0.8, 1.5);
        foreach (var box in boxes)
        {
            var icon = Icons.Make("Apps24", 21 * fontScale, theme.Brush(theme.Text));
            icon.HorizontalAlignment = HorizontalAlignment.Center;
            var title = new TextBlock
            {
                FontFamily = Theme.TextFont, FontWeight = FontWeights.Medium,
                Margin = new Thickness(0, 3 * fontScale, 0, 0), HorizontalAlignment = HorizontalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = box.Width * (circle ? 0.75 : 0.94),
            };
            var panel = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
            panel.Children.Add(icon);
            panel.Children.Add(title);
            var button = new Border
            {
                Width = box.Width, Height = box.Height, CornerRadius = new CornerRadius(Layout.CornerRadius),
                Child = panel, RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = new ScaleTransform(),
            };
            Place(button, box);
            labels.Add((button, icon, title));
        }
        RefreshLabels();
    }

    private void RefreshLabels()
    {
        var caption = Theme.Caption * Math.Clamp(Layout.ButtonHeight / 60, 0.8, 1.5);
        for (var i = 0; i < labels.Count; i++)
        {
            var label = labels[i];
            var action = items[i];
            label.Icon.Symbol = Icons.Parse(Overflow(i) ? "MoreHorizontal24" : action.Glyph);
            label.Title.Text = Overflow(i) ? "更多" : appearance.Title(action);
            // 给「全部功能」「剪贴板历史」等常用名称留足全角字宽，长名称仍在圆心展示。
            var size = (label.Title.MaxWidth - 0.5) / Math.Clamp(label.Title.Text.Length, 1, 5);
            label.Title.FontSize = Math.Max(10, Math.Min(caption, size));
            AutomationProperties.SetAcceleratorKey(label.Title, Overflow(i) || !IsAvailable(i) ? "" : RingNavigation.KeyLabel(i));
            Paint(i);
        }
        UpdateHub();
    }

    private void Paint(int index)
    {
        var (box, icon, title) = labels[index];
        var available = IsAvailable(index);
        var active = highlighted == index;
        var selected = active && available;
        box.Background = active ? theme.Brush(selected ? theme.Accent : theme.Selected) : Brushes.Transparent;
        icon.Foreground = title.Foreground = theme.Brush(selected ? theme.AccentText : theme.Text);
        icon.Filled = selected;
        icon.Opacity = title.Opacity = available && (content is not null || Overflow(index)) ? 1 : 0.45;
        if (box.RenderTransform is ScaleTransform transform && (active || transform.HasAnimatedProperties))
        {
            var animation = new DoubleAnimation(selected ? 1.05 : 1, Ms(95)) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } };
            transform.BeginAnimation(ScaleTransform.ScaleXProperty, animation);
            transform.BeginAnimation(ScaleTransform.ScaleYProperty, animation);
        }
    }

    private void UpdateHub()
    {
        var text = summary;
        if (highlighted is { } i && i < labels.Count)
        {
            text = Overflow(i) ? "更多功能" : labels[i].Title.Text;
            if (content is not null && !IsAvailable(i)) text += "\n" + RingNavigation.UnavailableHint(items[i], content);
        }
        status.Text = compactHub ? "×" : text;
        AutomationProperties.SetName(status, compactHub && highlighted is null ? "取消" : text);
        status.Foreground = theme.Brush(highlighted is null ? theme.SecondaryText : theme.Text);
        status.FontWeight = highlighted is null ? FontWeights.Normal : FontWeights.Medium;
        if (IsVisible && AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged))
            UIElementAutomationPeer.CreatePeerForElement(status)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private void Place(UIElement element, Rect box)
    {
        Canvas.SetLeft(element, centerX + box.X);
        Canvas.SetTop(element, centerY + box.Y);
        canvas.Children.Add(element);
    }
}
