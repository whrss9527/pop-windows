using System.Runtime.CompilerServices;

namespace Pop.Core;

/// 同一次筛选只处理一次搜索词。功能记录不可变，按对象缓存名称和关键字，
/// 这样插件重载、同一 ID 改名、with 复制都不会误用旧文本，也不影响记录相等性。
public readonly struct ActionQuery
{
    private static readonly ConditionalWeakTable<PopAction, string> SearchText = new();
    private readonly string query;

    public ActionQuery(string text)
    {
        foreach (var c in text)
        {
            if (!char.IsWhiteSpace(c)) continue;
            text = new string(text.Where(ch => !char.IsWhiteSpace(ch)).ToArray());
            break;
        }
        query = text.ToLowerInvariant();
    }

    public bool Matches(PopAction action)
    {
        if (string.IsNullOrEmpty(query)) return true;
        // 查询词已不含空白。原来的两次包含判断中，去掉半角空格的文本覆盖所有可能的匹配。
        var text = SearchText.GetValue(action, static a => (a.Title + " " + a.Keywords).ToLowerInvariant().Replace(" ", ""));
        return text.Contains(query, StringComparison.Ordinal);
    }
}
