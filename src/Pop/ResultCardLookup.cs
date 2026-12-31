using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Pop.Core;
using WpfUi = Wpf.Ui.Controls;

namespace Pop;

internal sealed partial class ResultCard
{
    public event Action<LookupPage, int, int>? LookupRequested;

    // 钩子只读不可变快照。回到界面线程再校验，已关闭或已切换的卡片不响应排队的快捷键。
    public LookupPage? ActiveLookup => readingActionsEnabled && !IsReading ? Volatile.Read(ref shownContent)?.Lookup : null;

    public void ChangeLookup(LookupPage page, LookupCommand command)
    {
        if (!ReferenceEquals(page, ActiveLookup) || page.Move(command) is not { } next) return;
        LookupRequested?.Invoke(next, anchor.X, anchor.Y);
    }

    private volatile LookupPage? scrollableLookup;
    public LookupPage? ScrollableLookup => scrollableLookup is { } value && ReferenceEquals(ActiveLookup, value) ? value : null;

    public void ScrollLookup(LookupPage page, bool forward)
    {
        if (!ReferenceEquals(ScrollableLookup, page) || cardScroller is null) return;
        if (forward) cardScroller.PageDown();
        else cardScroller.PageUp();
    }

    private StackPanel LookupControls(LookupPage page, Theme theme)
    {
        var panel = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        var modes = new WrapPanel();
        var parts = new WrapPanel { Margin = new Thickness(0, 3, 0, 0) };
        void Add(string title, LookupCommand command, string hint, string shortcut, bool selected = false, int? number = null)
        {
            var button = Subtle(ActionButton(title, WpfUi.ControlAppearance.Transparent, theme), theme);
            button.MinWidth = number.HasValue ? 40 : 56;
            button.MaxWidth = number.HasValue ? 112 : 138;
            button.Height = number.HasValue ? 26 : 29;
            button.Padding = new Thickness(number.HasValue ? 6 : 10, 0, number.HasValue ? 8 : 10, 0);
            button.Margin = new Thickness(0, 0, 5, 4);
            button.ToolTip = shortcut.Length > 0 ? $"{hint}（{shortcut}）" : hint;
            button.FontSize = Theme.Caption;
            button.FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal;
            button.Foreground = theme.Brush(selected ? theme.Accent : theme.Text);
            button.BorderThickness = new Thickness(1);
            button.BorderBrush = theme.Brush(selected ? theme.Accent : theme.Divider);
            button.Background = theme.Brush(selected ? theme.AccentSoft : theme.Field);
            if (number is { } key)
            {
                var label = new DockPanel();
                var badge = new TextBlock
                {
                    Text = key.ToString(), FontFamily = Theme.MonoFont, FontSize = 11,
                    Foreground = theme.Brush(theme.Accent), Margin = new Thickness(0, 0, 6, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                };
                label.Children.Add(badge);
                label.Children.Add(new TextBlock { Text = title, TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center, MaxWidth = 76 });
                button.Content = label;
            }
            AutomationProperties.SetAutomationId(button, "lookup-" + command);
            AutomationProperties.SetName(button, hint);
            AutomationProperties.SetAcceleratorKey(button, shortcut);
            AutomationProperties.SetItemStatus(button, selected ? "已选中" : "");
            button.Click += (_, _) => { if (!selected) ChangeLookup(page, command); };
            (number.HasValue ? parts : modes).Children.Add(button);
        }
        if (page.ShowDictionary && page.AllowTranslation)
        {
            Add("翻译", LookupCommand.Translate, "翻译选区", "Ctrl+D", !page.Dictionary);
            Add("词典", LookupCommand.Dictionary, "离线查词", "Ctrl+D", page.Dictionary);
        }
        if (page.Part is not null) Add("整词", LookupCommand.Whole, "查看完整词条", "Ctrl+0");
        if (page.CanExpand)
            Add(page.Expanded ? "原文翻译" : page.Selection!.CanSelectPart ? "拆词翻译" : "合并断词",
                page.Expanded ? LookupCommand.Original : LookupCommand.Alternative, "切换翻译拼写", "Ctrl+I");
        if (page.Failed) Add("重试", LookupCommand.Retry, "重新翻译", "");
        if (page.ShowParts)
            for (var i = 0; i < page.Selection!.Parts.Length; i++)
            {
                var part = page.Selection.Parts[i];
                Add(part, LookupCommand.Part1 + i, $"查 {part}", $"Ctrl+{i + 1}", page.Dictionary && page.Part == i, i + 1);
            }
        if (modes.Children.Count > 0) panel.Children.Add(modes);
        if (parts.Children.Count > 0) panel.Children.Add(parts);
        if (panel.Children.Count > 0)
            panel.Children.Add(new Border { Height = 1, Margin = new Thickness(0, 6, 4, 0), Background = theme.Brush(theme.Divider) });
        return panel;
    }

    private WpfUi.Button DictionaryPreview(LookupPage page, string heading, string detail, Theme theme)
    {
        var preview = Subtle(ActionButton("", WpfUi.ControlAppearance.Transparent, theme), theme);
        preview.Height = 58;
        preview.HorizontalAlignment = HorizontalAlignment.Stretch;
        preview.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        preview.Padding = new Thickness(10, 4, 10, 4);
        preview.Margin = new Thickness(0, 10, 4, 0);
        preview.Background = theme.Brush(theme.Field);
        preview.BorderBrush = theme.Brush(theme.Divider);
        preview.BorderThickness = new Thickness(1);
        var line = new DockPanel();
        var icon = Icons.Make(Actions.Dictionary.Glyph, 18, theme.Brush(theme.Accent));
        icon.Margin = new Thickness(0, 0, 10, 0);
        icon.VerticalAlignment = VerticalAlignment.Center;
        line.Children.Add(icon);
        var chevron = Icons.Make("ChevronRight16", 13, theme.Brush(theme.SecondaryText));
        chevron.Margin = new Thickness(8, 0, 0, 0);
        chevron.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(chevron, Dock.Right);
        line.Children.Add(chevron);
        var rows = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        rows.Children.Add(new TextBlock
        {
            Text = heading, FontSize = Theme.Caption, Foreground = theme.Brush(theme.SecondaryText),
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        rows.Children.Add(new TextBlock
        {
            Text = detail, FontSize = Theme.Body, Foreground = theme.Brush(theme.Text),
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        line.Children.Add(rows);
        preview.Content = line;
        preview.ToolTip = "查看完整释义";
        AutomationProperties.SetAutomationId(preview, "lookup-preview");
        AutomationProperties.SetName(preview, $"查看完整释义，{heading}，{detail}");
        preview.Click += (_, _) => ChangeLookup(page, LookupCommand.Whole);
        return preview;
    }

    private static void AddDefinitions(StackPanel body, DictionaryEntry[] entries, Theme theme)
    {
        for (var i = 0; i < entries.Length; i++)
        {
            var entry = entries[i];
            if (i > 0)
                body.Children.Add(new Border { Height = 1, Margin = new Thickness(0, 12, 6, 0), Background = theme.Brush(theme.Divider) });
            var heading = new WrapPanel { Margin = new Thickness(0, 12, 0, 2) };
            heading.Children.Add(new TextBlock { Text = entry.Word, FontWeight = FontWeights.SemiBold,
                FontSize = Theme.Subtitle, Foreground = theme.Brush(theme.Text), TextWrapping = TextWrapping.Wrap });
            if (entry.Phonetic.Length > 0)
                heading.Children.Add(new TextBlock { Text = "/" + entry.Phonetic + "/", Margin = new Thickness(10, 4, 0, 0),
                    FontSize = Theme.Body, Foreground = theme.Brush(theme.SecondaryText), TextWrapping = TextWrapping.Wrap });
            body.Children.Add(heading);
            foreach (var sense in entry.Senses)
            {
                var line = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = Theme.Body, LineHeight = 21,
                    Foreground = theme.Brush(theme.Text), Margin = new Thickness(0, 4, 4, 0) };
                var end = sense.StartsWith('[') ? sense.IndexOf(']') : sense.IndexOf(". ", StringComparison.Ordinal);
                if (end is >= 1 and < 9)
                {
                    line.Inlines.Add(new System.Windows.Documents.Run(sense[..(end + 1)] + "  ")
                        { Foreground = theme.Brush(theme.Accent), FontWeight = FontWeights.Medium });
                    line.Inlines.Add(sense[(end + 1)..].TrimStart());
                }
                else line.Text = sense;
                body.Children.Add(line);
            }
        }
    }
}
