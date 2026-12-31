using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using Pop.Core;
using WpfUi = Wpf.Ui.Controls;
using Symbol = Wpf.Ui.Controls.SymbolRegular;
using static Pop.SettingsUi;

namespace Pop;

internal sealed partial class SettingsWindow
{
    private WpfUi.TextBox? snippetsQueryBox;

    private void SnippetsPage(StackPanel page)
    {
        page.Children.Add(Note("在圆盘或全部功能中打开「常用短语」，按 Ctrl+1 至 Ctrl+9 可直接粘贴前九条。短语会随设置一起备份。"));
        var query = new WpfUi.TextBox { PlaceholderText = "搜索标题或内容（Ctrl+L）", MaxLength = 200 };
        snippetsQueryBox = query;
        AutomationProperties.SetName(query, "搜索常用短语");
        AutomationProperties.SetAutomationId(query, "snippets-query");
        var rows = new StackPanel();
        var edits = new List<WpfUi.Button>();
        var offset = 0;
        var summary = new DockPanel { Margin = new Thickness(2, 14, 0, 8) };
        var count = Label("", Theme.Caption, "TextFillColorSecondaryBrush");
        count.VerticalAlignment = VerticalAlignment.Center;
        var previous = new WpfUi.Button { Content = "上一页", ToolTip = "PageUp" };
        var next = new WpfUi.Button { Content = "下一页", ToolTip = "PageDown", Margin = new Thickness(6, 0, 0, 0) };
        var pager = Horizontal(previous, next);
        DockPanel.SetDock(pager, Dock.Right);
        previous.Click += (_, _) => Turn(-1);
        next.Click += (_, _) => Turn(1);
        var add = SearchTarget("snippets", ActionButton("添加短语", Symbol.Add24, () => Edit(null), WpfUi.ControlAppearance.Primary));
        add.Margin = new Thickness(12, 0, 0, 0);
        var toolbar = new DockPanel();
        DockPanel.SetDock(add, Dock.Right);
        toolbar.Children.Add(add); toolbar.Children.Add(query); page.Children.Add(toolbar);

        summary.Children.Add(pager); summary.Children.Add(count);
        page.Children.Add(summary); page.Children.Add(rows);

        void Turn(int direction)
        {
            offset += direction * SnippetPage.Size;
            Render();
            query.Focus();
            scroller.ScrollToTop();
        }

        void Edit(Snippet? original)
        {
            var editor = BuildSnippetEditor(original, saved =>
            {
                if (!saved.Matches(query.Text)) query.Clear();
                Render(saved.Id);
            });
            editor.ShowDialog();
        }

        void Move(string id, int direction)
        {
            Update(s => SnippetPage.Move(s.Snippets, id, direction));
            Render(id);
        }

        void Render(string? reveal = null)
        {
            var items = Settings.Snippets;
            var result = SnippetPage.Select(items, query.Text, offset, reveal);
            offset = result.Offset;
            var filtered = !string.IsNullOrWhiteSpace(query.Text);
            count.Text = result.Total > SnippetPage.Size ? $"第 {offset + 1}–{offset + result.Indices.Count} 条，共 {result.Total} 条" : $"共 {result.Total} 条";
            if (filtered) count.Text += "匹配 · 清空搜索后可调整顺序";
            previous.IsEnabled = offset > 0;
            next.IsEnabled = result.HasNext;
            pager.Visibility = result.Total > SnippetPage.Size ? Visibility.Visible : Visibility.Collapsed;
            edits.Clear(); rows.Children.Clear();
            if (result.Total == 0)
                rows.Children.Add(Note(items.Count == 0 ? "还没有短语。可添加常用回复、邮件结尾或带日期的模板。" : "没有匹配的短语。按 Esc 清空搜索。"));
            foreach (var index in result.Indices)
            {
                var item = items[index];
                var edit = CompactButton("编辑", () => Edit(item));
                edits.Add(edit);
                AutomationProperties.SetAutomationId(edit, "snippet-edit-" + index);
                AutomationProperties.SetName(edit, "编辑 " + item.DisplayTitle);
                var actions = Horizontal();
                if (!filtered)
                {
                    if (index < 9) actions.Children.Add(Keys($"Ctrl+{index + 1}"));
                    var up = CompactButton("↑", () => Move(item.Id, -1));
                    var down = CompactButton("↓", () => Move(item.Id, 1));
                    up.IsEnabled = index > 0; down.IsEnabled = index < items.Count - 1;
                    up.ToolTip = "上移"; down.ToolTip = "下移";
                    AutomationProperties.SetName(up, "上移 " + item.DisplayTitle);
                    AutomationProperties.SetName(down, "下移 " + item.DisplayTitle);
                    actions.Children.Add(up); actions.Children.Add(down);
                }
                actions.Children.Add(edit);
                var delete = CompactButton("删除", async () =>
                {
                    var confirm = new WpfUi.MessageBox { Owner = this, Title = "删除短语？", Content = item.DisplayTitle,
                        PrimaryButtonText = "删除", CloseButtonText = "取消", FontFamily = Theme.TextFont };
                    if (await confirm.ShowDialogAsync() != WpfUi.MessageBoxResult.Primary) return;
                    Update(s => s.Snippets.RemoveAll(v => v.Id == item.Id));
                    Render(); query.Focus();
                });
                delete.Appearance = WpfUi.ControlAppearance.Transparent;
                AutomationProperties.SetName(delete, "删除 " + item.DisplayTitle);
                actions.Children.Add(delete);
                var main = Row(null, item.DisplayTitle, ShortPreview(item.Text), actions, singleLine: true);
                rows.Children.Add(CardBorder(main));
                if (item.Id == reveal) edit.Focus();
            }
        }

        query.TextChanged += (_, _) => { offset = 0; Render(); };
        query.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Down && edits.Count > 0) { edits[0].Focus(); e.Handled = true; }
            if (e.Key == Key.Enter && edits.Count > 0)
            {
                e.Handled = true;
                edits[0].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
        };
        page.PreviewKeyDown += (_, e) =>
        {
            if (Keyboard.Modifiers != ModifierKeys.None) return;
            if (e.OriginalSource is WpfUi.Button edit && edits.IndexOf(edit) is var i and >= 0)
            {
                if (e.Key == Key.Up) { if (i == 0) query.Focus(); else edits[i-1].Focus(); e.Handled = true; }
                if (e.Key == Key.Down && i + 1 < edits.Count) { edits[i+1].Focus(); e.Handled = true; }
            }
            if (e.Key == Key.PageDown && next.IsEnabled) { Turn(1); e.Handled = true; }
            if (e.Key == Key.PageUp && previous.IsEnabled) { Turn(-1); e.Handled = true; }
        };
        Render();
    }

    private static WpfUi.Button CompactButton(string text, Action click)
    {
        var button = ActionButton(text, null, click);
        button.MinWidth = 32; button.Padding = new Thickness(9, 5, 9, 6);
        button.Margin = new Thickness(5, 0, 0, 0);
        return button;
    }

    internal static string ShortPreview(string text) => TextPreview.WithLineBreaks(text, 70);
    public Window PreviewSnippetEditor()
    {
        var editor = BuildSnippetEditor(Snippet.Examples[1]); editor.Show(); return editor;
    }

    private ToolWindow BuildSnippetEditor(Snippet? original, Action<Snippet>? saved = null)
    {
        var editor = new ToolWindow(original is null ? "添加常用短语" : "编辑常用短语", 720, 580, closeOnEscape: false)
            { Owner = this, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var panel = new DockPanel();
        var fields = new StackPanel();
        fields.Children.Add(Label("标题（可选，留空时使用首行）", Theme.Body, "TextFillColorPrimaryBrush"));
        var title = new TextBox { Text = original?.Title ?? "", MaxLength = 200, Padding = new Thickness(10), Margin = new Thickness(0, 6, 0, 12) };
        AutomationProperties.SetName(title, "短语标题");
        fields.Children.Add(title);
        var text = new TextBox { Text = original?.Text ?? "", MaxLength = 100_000, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Height = 138, Padding = new Thickness(10), Margin = new Thickness(0, 6, 0, 8) };
        AutomationProperties.SetName(text, "短语内容");
        AutomationProperties.SetAutomationId(text, "snippet-body");
        fields.Children.Add(Label("内容", Theme.Body, "TextFillColorPrimaryBrush"));
        fields.Children.Add(text);
        var insert = new WrapPanel { Margin = new Thickness(-5, 0, 0, 10) };
        var problem = Label("", Theme.Caption, "TextFillColorSecondaryBrush");
        foreach (var (name, token) in new[] { ("日期", "{date}"), ("时间", "{time}"), ("日期和时间", "{datetime}"),
                     ("星期", "{weekday}"), ("剪贴板", "{clipboard}"), ("原始选区", "{selection}") })
        {
            var button = CompactButton(name, () =>
            {
                text.Focus();
                if (text.Text.Length - text.SelectionLength + token.Length > text.MaxLength)
                { problem.Text = "插入后超过 10 万个字符"; return; }
                var start = text.SelectionStart;
                text.SelectedText = token;
                text.Select(start + token.Length, 0);
            });
            AutomationProperties.SetAutomationId(button, "insert-" + token[1..^1]);
            button.ToolTip = "在光标处插入 " + token;
            insert.Children.Add(button);
        }
        fields.Children.Add(insert);
        fields.Children.Add(Label("粘贴预览 · 剪贴板和选区使用示例文字", Theme.Caption, "TextFillColorSecondaryBrush"));
        var preview = Label("", Theme.Body, "TextFillColorPrimaryBrush");
        preview.Margin = new Thickness(12, 8, 12, 8);
        AutomationProperties.SetAutomationId(preview, "snippet-preview");
        var sample = CardBorder(new ScrollViewer { Content = preview, Height = 72, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        sample.Margin = new Thickness(0, 6, 0, 0);
        fields.Children.Add(sample);
        var buttons = new DockPanel { Margin = new Thickness(0, 14, 0, 0) };
        var save = ActionButton("保存", null, () =>
        {
            if (string.IsNullOrWhiteSpace(text.Text)) { problem.Text = "请填写短语内容"; return; }
            if (original is null && Settings.Snippets.Count >= 1000) { problem.Text = "最多保存 1000 条短语"; return; }
            if (Settings.Snippets.Where(s => s.Id != original?.Id).Sum(s => s.Text.Length) + text.Text.Length > 2_000_000)
            { problem.Text = "短语内容合计最多支持 200 万个字符"; return; }
            var snippet = new Snippet(original?.Id ?? Guid.NewGuid().ToString("N"), title.Text.Trim(), text.Text);
            Update(s => { var index = s.Snippets.FindIndex(v => v.Id == snippet.Id); if (index < 0) s.Snippets.Add(snippet); else s.Snippets[index] = snippet; });
            editor.Close(); saved?.Invoke(snippet);
        }, WpfUi.ControlAppearance.Primary);
        save.Margin = new Thickness(8, 0, 0, 0);
        save.ToolTip = "Ctrl+Enter 保存";
        void Refresh()
        {
            problem.Text = $"{text.Text.Length:N0} / 100,000";
            save.IsEnabled = !string.IsNullOrWhiteSpace(text.Text);
            preview.Text = save.IsEnabled ? SnippetExpander.Preview(text.Text, DateTimeOffset.Now) : "输入短语后查看预览";
        }
        text.TextChanged += (_, _) => Refresh();
        Refresh();
        editor.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter || Keyboard.Modifiers != ModifierKeys.Control) return;
            e.Handled = true;
            if (save.IsEnabled) save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        };
        var cancel = ActionButton("取消", null, editor.Close);
        var actions = Horizontal(cancel, save);
        DockPanel.SetDock(actions, Dock.Right); buttons.Children.Add(actions);
        problem.VerticalAlignment = VerticalAlignment.Center;
        buttons.Children.Add(problem);
        DockPanel.SetDock(buttons, Dock.Bottom); panel.Children.Add(buttons);
        panel.Children.Add(new ScrollViewer { Content = fields, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        editor.BodyContent(panel); return editor;
    }
}
