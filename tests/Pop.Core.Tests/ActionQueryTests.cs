using Pop.Core;

namespace Pop.Core.Tests;

[Collection("Actions registry")]
public class ActionQueryTests
{
    private static PopAction Plugin(int id) => new($"sample-{id}", $"测试 Demo {id}", "",
        $"ID-{id} 文字处理 变换 cj chajian plugin", id % 4 == 0 ? ContentKind.Files : ContentKind.Text,
        _ => null, Category: Actions.PluginCategory);

    [Fact]
    public void CachedMatchesRespectWhitespaceCaseAndTextBoundaries()
    {
        var actions = Actions.BuiltIn.Append(Plugin(1)).Append(Plugin(2) with { Title = "👩‍💻 A Bİıſ\t中 文", Keywords = "Σςσ Word K" });
        string[] queries = ["", " \t　", "测试dEMO", "ID-\t1", "1id-", "cjch", "文 Σ", "Σςσ", "σΣΣ", "İıſ", "中 文", "wOrDk", "👩‍💻a", "F U Z H I", "计算"];
        foreach (var action in actions)
        foreach (var query in queries)
        {
            var q = new string(query.Where(c => !char.IsWhiteSpace(c)).ToArray()).ToLowerInvariant();
            var text = (action.Title + " " + action.Keywords).ToLowerInvariant();
            var expected = text.Contains(q, StringComparison.Ordinal) || text.Replace(" ", "").Contains(q, StringComparison.Ordinal);
            Assert.Equal(expected, action.Matches(query));
            Assert.Equal(expected, new ActionQuery(query).Matches(action));
        }
    }

    [Fact]
    public void SameIdDoesNotReuseTextWhenAPluginIsRenamedOrReplaced()
    {
        var original = Plugin(1);
        var unchanged = original with { };
        var hash = original.GetHashCode();
        Assert.True(original.Matches("demo"));
        Assert.Equal(hash, original.GetHashCode());
        Assert.Equal(unchanged, original);
        var changed = original with { Title = "新工具", Keywords = "changed" };
        Assert.True(changed.Matches("changed"));
        Assert.False(changed.Matches("demo"));
        Assert.True(original.Matches("demo"));
    }

    [Fact]
    public void LargeResultsKeepAvailabilityOrderAndSkipDisabledPlugins()
    {
        var plugins = Enumerable.Range(0, 1000).Select(Plugin).ToArray();
        var content = ContentClassifier.Classify("hello");
        try
        {
            Actions.SetPlugins(plugins);
            bool Enabled(string id) => id != "sample-25";
            var checks = 0;
            var results = Actions.Filter("P L u G I N", content, out var availableCount, Enabled,
                action => { checks++; return action.IsAvailable(content); });
            var matching = plugins.Where(p => Enabled(p.Id)).ToList();
            Assert.Equal(matching.Count, checks);
            Assert.Equal(matching.Where(p => p.IsAvailable(content)), results.Take(availableCount));
            Assert.Equal(matching.Where(p => !p.IsAvailable(content)), results.Skip(availableCount));
            // 无匹配时，只需为一次查询分配内存，与插件数量无关。
            const string query = "no match demo tool";
            Assert.Empty(Actions.Filter(query, content));
            var before = GC.GetAllocatedBytesForCurrentThread();
            var none = Actions.Filter(query, content);
            var bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.Empty(none);
            Assert.InRange(bytes, 0, 4096);
        }
        finally { Actions.SetPlugins([]); }
    }
}
