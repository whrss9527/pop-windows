using Pop.Core;

namespace Pop.Core.Tests;

public class SnippetPageTests
{
    private static List<Snippet> Items(int count) => Enumerable.Range(0, count)
        .Select(i => new Snippet($"id{i}", $"第 {i} 条", i % 2 == 1 ? "邮件 {date}" : "签名")).ToList();

    [Fact]
    public void FilteringUsesBodyAndPreservesOriginalOrderAndSlots()
    {
        var items = Items(1000);
        var result = SnippetPage.Select(items, " {DATE} ", 0);
        Assert.Equal(500, result.Total);
        Assert.Equal(Enumerable.Range(0, SnippetPage.Size).Select(i => 2 * i + 1), result.Indices);
        Assert.True(result.HasNext);
        Assert.Equal([999], SnippetPage.Select(items, "第 999 条", 0).Indices);
        Assert.Empty(SnippetPage.Select(items, "不存在", int.MaxValue).Indices);
        Assert.Equal(0, SnippetPage.Select([], "", -1).Offset);
    }

    [Fact]
    public void EditingAndDeletingOnTheBoundaryKeepsAValidPage()
    {
        var items = Items(25);
        var last = SnippetPage.Select(items, "", 0, "id24");
        Assert.Equal([24], last.Indices);
        Assert.False(last.HasNext);
        items.RemoveAt(24);
        Assert.Equal(12, SnippetPage.Select(items, "", last.Offset).Offset);
        Assert.Equal(0, SnippetPage.Select(items, "签名", 12, "id22").Offset);
        Assert.True(SnippetPage.Move(items, "id11", 1));
        Assert.Equal(12, SnippetPage.Select(items, "", 0, "id11").Offset);
        Assert.Equal("id11", items[12].Id);
        Assert.False(SnippetPage.Move(items, "missing", 1));
        Assert.False(SnippetPage.Move(items, "id0", -1));
        Assert.False(SnippetPage.Move(items, "id23", 1));
    }

    [Fact]
    public void PreviewIsBoundedAndUsesExampleValues()
    {
        var now = DateTimeOffset.Now;
        Assert.Equal("【选区】 / 【剪贴板】 / {other}", SnippetExpander.Preview("{selection} / {clipboard} / {other}", now));
        Assert.Equal(SnippetExpander.Expand("{datetime}", now), SnippetExpander.Preview("{datetime}", now));
        var large = string.Concat(Enumerable.Repeat("{clipboard}👩‍💻", 6000));
        var preview = SnippetExpander.Preview(large, now);
        Assert.True(preview.Length <= 161);
        Assert.EndsWith("…", preview);
        Assert.DoesNotContain("�", preview);
    }
}
