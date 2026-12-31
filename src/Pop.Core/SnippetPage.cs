namespace Pop.Core;

/// 管理页的序号和 Ctrl+数字提示都以完整列表为准，筛选只决定显示哪几条。
public sealed record SnippetPage(int Offset, int Total, IReadOnlyList<int> Indices)
{
    public const int Size = 12;
    public bool HasNext => Offset + Indices.Count < Total;

    public static SnippetPage Select(IReadOnlyList<Snippet> items, string query, int offset, string? revealId = null)
    {
        var matches = new List<int>(items.Count);
        for (var i = 0; i < items.Count; i++)
        {
            if (!items[i].Matches(query)) continue;
            if (items[i].Id == revealId) offset = matches.Count;
            matches.Add(i);
        }
        var start = Math.Clamp(offset, 0, Math.Max(0, matches.Count - 1)) / Size * Size;
        return new(start, matches.Count, matches.GetRange(start, Math.Min(Size, matches.Count - start)));
    }

    public static bool Move(List<Snippet> items, string id, int step)
    {
        if (step is not (-1 or 1)) return false;
        var index = items.FindIndex(item => item.Id == id);
        var target = index + step;
        if (index < 0 || target < 0 || target >= items.Count) return false;
        (items[index], items[target]) = (items[target], items[index]);
        return true;
    }
}
