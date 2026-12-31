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

    private WrapPanel LookupControls(LookupPage page, Theme theme)
    {
        var controls = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        void Add(string title, LookupCommand command, string hint, bool selected = false)
        {
            var button = Subtle(ActionButton(title, WpfUi.ControlAppearance.Transparent, theme), theme);
            button.MinWidth = 32; button.MaxWidth = 180; button.Height = 27;
            button.Padding = new Thickness(9, 0, 9, 0);
            button.Margin = new Thickness(0, 0, 4, 4);
            button.ToolTip = hint;
            button.FontSize = Theme.Caption;
            button.Foreground = theme.Brush(selected ? theme.Accent : theme.SecondaryText);
            button.BorderThickness = new Thickness(1);
            button.BorderBrush = theme.Brush(selected ? theme.AccentSoft : theme.Divider);
            if (selected)
            {
                button.Background = theme.Brush(theme.AccentSoft);
                button.FontWeight = FontWeights.SemiBold;
            }
            AutomationProperties.SetAutomationId(button, "lookup-" + command);
            AutomationProperties.SetName(button, (selected ? "当前选择 " : "") + hint);
            button.Click += (_, _) => { if (!selected) ChangeLookup(page, command); };
            controls.Children.Add(button);
        }
        if (page.ShowDictionary && page.AllowTranslation)
        {
            Add("翻译", LookupCommand.Translate, "翻译选区（Ctrl+D 切换）", !page.Dictionary);
            Add("词典", LookupCommand.Dictionary, "离线查词（Ctrl+D 切换）", page.Dictionary && page.Part is null);
        }
        else if (page.Part is not null) Add("整词", LookupCommand.Dictionary, "查看完整词条");
        if (page.CanExpand)
            Add(page.Expanded ? "原文翻译" : page.Selection!.CanSelectPart ? "拆词翻译" : "合并断词",
                page.Expanded ? LookupCommand.Original : LookupCommand.Alternative, "切换翻译拼写（Ctrl+I）");
        if (page.Failed) Add("重试", LookupCommand.Retry, "重新翻译");
        if (page.ShowParts)
            for (var i = 0; i < page.Selection!.Parts.Length; i++)
            {
                var part = page.Selection.Parts[i];
                Add($"{i + 1}  {ResultPreview.Text(part, 16)}", LookupCommand.Part1 + i, $"查 {part}（Ctrl+{i + 1}）",
                    page.Dictionary && page.Part == i);
            }
        return controls;
    }

    private static void AddDefinitions(StackPanel body, DictionaryEntry[] entries, Theme theme)
    {
        foreach (var entry in entries)
        {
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
