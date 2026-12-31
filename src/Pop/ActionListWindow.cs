using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Pop.Core;

namespace Pop;

/// 「全部功能」列表：不抢焦点，原来的 App 一直在前台（替换原文直接粘贴回去）。
/// 键盘输入由全局键盘钩子转过来：字母、数字改搜索词（名称的拼音首字母、英文），方向键选择，回车执行，Esc 关闭
internal sealed class ActionListWindow : SearchOverlay<PopAction>
{
    // 保留每行原来的排版和高亮，同时把点击和辅助功能 Invoke 交给同一个按钮。
    private static readonly ControlTemplate RowTemplate = new(typeof(Button))
    {
        VisualTree = new FrameworkElementFactory(typeof(ContentPresenter)),
    };
    private ClassifiedContent content = ClassifiedContent.Empty;
    private ActionAvailability availability = new(ClassifiedContent.Empty);
    private Func<string, bool> enabled = _ => true;
    public string[] Ranked { get; set; } = [];
    private bool canReturn;
    private IReadOnlyList<PopAction>? originalRing;
    private RingAppearance? style;
    private readonly Dictionary<string, int> slots = new(StringComparer.OrdinalIgnoreCase);
    private const int InitialRows = 12;
    private const double RowHeight = 38;
    private readonly List<int> selectableRows = [];
    private readonly List<(Button Button, PopAction Action)> actionRows = [];
    public bool CanReturnToRing => canReturn && SearchText.Length == 0;
    public event Action? BackRequested;
    /// 选了一个功能（回车或者鼠标点）
    public event Action<PopAction>? Chosen;

    public ActionListWindow() : base("Pop 全部功能")
    {
        AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(ShowVisibleRows));
        IsVisibleChanged += (_, _) => { if (!IsVisible) ClearRows(); };
    }

    private void ClearRows()
    {
        selectableRows.Clear();
        actionRows.Clear();
    }

    // 每行保留固定高度和完整的辅助功能按钮，只延后屏幕外的图标与文字。
    // 用实际布局坐标二分查找，分组标题、缩放取整都不会影响滚动定位。
    private void ShowVisibleRows(object sender, ScrollChangedEventArgs e)
    {
        if (actionRows.Count <= InitialRows || e.ViewportHeight <= 0 ||
            e.OriginalSource is not ScrollViewer { Content: FrameworkElement panel } ||
            !actionRows[0].Button.IsDescendantOf(panel)) return;
        double Top(int i) => actionRows[i].Button.TranslatePoint(new Point(), panel).Y;
        var start = 0;
        var end = actionRows.Count;
        while (start < end)
        {
            var mid = (start + end) / 2;
            if (Top(mid) < e.VerticalOffset - 3 * RowHeight) start = mid + 1;
            else end = mid;
        }
        for (var i = start; i < actionRows.Count && Top(i) <= e.VerticalOffset + e.ViewportHeight + 2 * RowHeight; i++)
        {
            var (button, action) = actionRows[i];
            button.Content ??= Line(action, false, button.IsEnabled, AutomationProperties.GetName(button), AutomationProperties.GetHelpText(button));
        }
    }

    protected override double PanelWidth => 380;
    // 「更多」最多十二项，空间足够时一次展示全部格号；小屏仍由 SearchOverlay 限高。
    protected override double ListHeight => (originalRing?.Count ?? 10) * RowHeight;
    protected override string Placeholder => originalRing is null ? "搜索：拼音 / 英文 · Ctrl+V 粘贴中文" : "搜索圆盘功能，或按对应键直接执行";

    protected override FrameworkElement? FilterControls()
    {
        if (!canReturn) return null;
        var back = new Button
        {
            Content = "←  返回圆盘", FontSize = Theme.Caption, Foreground = Palette.Brush(Palette.Text),
            Background = Palette.Brush(Palette.Field), BorderBrush = Palette.Brush(Palette.Divider),
            Padding = new Thickness(8, 3, 8, 3), Margin = new Thickness(0, 0, 0, 6),
            HorizontalAlignment = HorizontalAlignment.Left, Focusable = false, ToolTip = "← 或 Backspace",
        };
        back.Click += (_, _) => BackRequested?.Invoke();
        return back;
    }

    public void ChooseSlot(int index)
    {
        if (originalRing is null || index < 0 || index >= originalRing.Count || !CanReturnToRing) return;
        var action = originalRing[index];
        if (!Available(action)) return;
        Dismiss();
        OnChosen(action);
    }

    private bool Available(PopAction action) =>
        (!Actions.CanDisable(action) || enabled(action.Id)) && availability.IsAvailable(action);

    private string DisplayName(PopAction action) => style?.Title(action) ?? action.Title;

    protected override IReadOnlyList<(string Keys, string Action)> Hints => [("↑↓", "选择"), ("Enter", "执行"), ("Esc", "关闭")];

    public void ShowFor(ClassifiedContent selectedContent, int x, int y, Func<string, bool> isEnabled,
        bool canReturnToRing = false, IReadOnlyList<PopAction>? ringActions = null, RingAppearance? appearance = null)
    {
        canReturn = canReturnToRing;
        originalRing = ringActions;
        style = appearance;
        slots.Clear();
        if (ringActions is not null)
            for (var i = 0; i < ringActions.Count; i++) slots[ringActions[i].Id] = i;
        content = selectedContent;
        availability = new(selectedContent);
        enabled = isEnabled;
        Open(x, y);
        Log.Info("全部功能列表已显示");
    }

    protected override IEnumerable<Entry> Query(string text)
    {
        ClearRows();
        if (originalRing is { } original)
        {
            var search = new ActionQuery(text);
            foreach (var action in original)
                if (search.Matches(action) || DisplayName(action).Contains(text, StringComparison.OrdinalIgnoreCase))
                    yield return new Entry(null, action, Available(action));
            yield break;
        }
        var actions = Actions.Filter(text, content, out var availableCount, enabled, availability.IsAvailable);
        if (text.Length > 0)
        {
            for (var i = 0; i < actions.Count; i++) yield return new Entry(null, actions[i], i < availableCount);
            yield break;
        }
        // 没有搜索词时：能用的按分组列出，用不了的放在最后
        var available = actions.Take(availableCount).ToList();
        if (Ranked.Length > 0)
        {
            var byId = new Dictionary<string, PopAction>(StringComparer.Ordinal);
            foreach (var action in available) byId.TryAdd(action.Id, action);
            var top = new List<PopAction>(5);
            foreach (var id in Ranked)
            {
                if (byId.Remove(id, out var action)) top.Add(action);
                if (top.Count == 5) break;
            }
            if (top.Count > 0) yield return new Entry("常用功能", null);
            foreach (var action in top)
            {
                available.Remove(action);
                yield return new Entry(null, action);
            }
        }
        foreach (var category in Actions.Categories)
        {
            var group = available.Where(a => a.Category == category).ToList();
            if (group.Count == 0) continue;
            yield return new Entry(category, null);
            foreach (var action in group) yield return new Entry(null, action);
        }
        if (availableCount == actions.Count) yield break;
        yield return new Entry("当前内容用不了", null);
        for (var i = availableCount; i < actions.Count; i++) yield return new Entry(null, actions[i], false);
    }

    private DockPanel Line(PopAction action, bool selected, bool isEnabled, string name, string detail)
    {
        var theme = Palette;
        var line = new DockPanel { Height = 36, LastChildFill = true, Background = Brushes.Transparent };
        if (slots.TryGetValue(action.Id, out var slot))
        {
            line.Children.Add(new TextBlock
            {
                Text = (slot + 1).ToString(System.Globalization.CultureInfo.InvariantCulture),
                FontFamily = Theme.MonoFont, FontSize = Theme.Caption, Width = 22,
                Foreground = theme.Brush(theme.SecondaryText), VerticalAlignment = VerticalAlignment.Center,
            });
            if (isEnabled && SearchText.Length == 0)
            {
                var key = Keycap(RingNavigation.KeyLabel(slot), theme);
                key.Width = 24;
                key.HorizontalAlignment = HorizontalAlignment.Right;
                if (key.Child is TextBlock caption) caption.TextAlignment = TextAlignment.Center;
                key.Margin = new Thickness(8, 0, 0, 0);
                DockPanel.SetDock(key, Dock.Right);
                line.Children.Add(key);
            }
        }
        if (selected)
        {
            var enter = Keycap("↵", theme);
            enter.Margin = new Thickness(8, 0, 0, 0);
            DockPanel.SetDock(enter, Dock.Right);
            line.Children.Add(enter);
        }
        var icon = Icons.Make(action.Glyph, 18, theme.Brush(selected ? theme.Accent : theme.Text));
        icon.Width = 28;
        icon.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(icon, Dock.Left);
        line.Children.Add(icon);
        var title = new TextBlock
        {
            Text = name,
            MaxWidth = 130,
            TextTrimming = TextTrimming.CharacterEllipsis,
            ToolTip = name,
            FontSize = Theme.Body,
            FontWeight = selected ? FontWeights.Medium : FontWeights.Normal,
            Foreground = theme.Brush(theme.Text),
            VerticalAlignment = VerticalAlignment.Center,
        };
        DockPanel.SetDock(title, Dock.Left);
        line.Children.Add(title);
        line.Children.Add(new TextBlock
        {
            Text = detail,
            FontSize = Theme.Caption,
            Foreground = theme.Brush(theme.TertiaryText),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(12, 0, 0, 0),
        });
        return line;
    }

    protected override FrameworkElement Row(PopAction action, bool selected, bool isEnabled, int index)
    {
        var name = DisplayName(action);
        var detail = isEnabled ? action.Summary : RingNavigation.UnavailableHint(action, content);
        var button = new Button
        {
            Height = 36, Template = RowTemplate, Padding = new Thickness(0), BorderThickness = new Thickness(0),
            // 覆盖按钮主题的左对齐，让短描述行的键帽也靠右、整行都能点击。
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            IsEnabled = isEnabled,
            Focusable = false, IsTabStop = false, FontFamily = Theme.TextFont,
        };
        // 初次打开先画一屏并预留两行。选中、取消选中时会重建按钮，立刻画出新状态。
        // index 是可用项序号。按行定位，两个位置引用同一个功能时也不互相覆盖。
        var updating = index >= 0 && index < selectableRows.Count;
        if (updating) actionRows[selectableRows[index]] = (button, action);
        else
        {
            if (index >= 0) selectableRows.Add(actionRows.Count);
            actionRows.Add((button, action));
        }
        if (selected || updating || actionRows.Count <= InitialRows)
            button.Content = Line(action, selected, isEnabled, name, detail);
        AutomationProperties.SetAutomationId(button, "action-row-" + action.Id);
        AutomationProperties.SetName(button, name);
        AutomationProperties.SetHelpText(button, detail);
        AutomationProperties.SetItemStatus(button, selected ? "已选中" : "");
        if (isEnabled && SearchText.Length == 0 && slots.TryGetValue(action.Id, out var keySlot))
            AutomationProperties.SetAcceleratorKey(button, RingNavigation.KeyLabel(keySlot));
        button.Click += (_, _) =>
        {
            if (!button.IsVisible || !Available(action)) return;
            Dismiss();
            OnChosen(action);
        };
        return button;
    }

    protected override string EmptyText(string text) => $"没有找到「{text}」";

    protected override void OnChosen(PopAction action)
    {
        Log.Info($"全部功能列表：选中 {action.Id}，搜索「{SearchText}」");
        Chosen?.Invoke(action);
    }
}
