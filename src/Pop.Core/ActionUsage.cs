using System.Text.Json;

namespace Pop.Core;

/// 本机最近 80 个功能的计数。只接收功能标识与内容类型，独立于设置备份。
public sealed class ActionUsage
{
    private const int Limit = 80;
    private sealed record Stat(int Count, int FromList, DateTimeOffset Last, Dictionary<ContentKind, int> Kinds, bool Dismissed);
    private readonly Dictionary<string, Stat> stats = new(StringComparer.OrdinalIgnoreCase);
    public bool HasRecords => stats.Count > 0;

    public void Record(string id, ContentKind kinds, bool fromList, DateTimeOffset now)
    {
        if (id == "all" || string.IsNullOrWhiteSpace(id)) return;
        if (!stats.TryGetValue(id, out var previous))
        {
            if (stats.Count >= Limit) stats.Remove(stats.MinBy(p => p.Value.Last).Key);
            previous = new(0, 0, now, [], false);
        }
        foreach (var kind in Enum.GetValues<ContentKind>())
            if ((kind & kinds) != 0) previous.Kinds[kind] = previous.Kinds.GetValueOrDefault(kind) + 1;
        stats[id] = previous with { Count = previous.Count + 1, FromList = previous.FromList + (fromList ? 1 : 0), Last = now };
    }

    public string[] Ranked(ContentKind kinds, DateTimeOffset now)
    {
        double Score(Stat stat)
        {
            var matched = stat.Kinds.Where(k => (k.Key & kinds) != 0).Sum(k => (double)k.Value);
            var decay = (now - stat.Last).TotalDays switch { < 4 => 1, < 14 => .7, < 31 => .5, < 90 => .3, _ => .1 };
            return (matched + Math.Max(0, stat.Count - matched) * .25) * decay;
        }
        return stats.OrderByDescending(p => Score(p.Value)).ThenByDescending(p => p.Value.Last)
            .ThenBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Key).ToArray();
    }

    public IEnumerable<string> Suggestions(IEnumerable<string> slots)
    {
        var excluded = slots.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return stats.Where(p => p.Value.FromList >= 5 && !p.Value.Dismissed && !excluded.Contains(p.Key))
            .OrderByDescending(p => p.Value.FromList).ThenBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Key);
    }

    public void Dismiss(string id)
    {
        if (stats.TryGetValue(id, out var stat)) stats[id] = stat with { Dismissed = true };
    }
    public void Clear() => stats.Clear();
    public void Save(string path) => AtomicFile.WriteAllText(path, JsonSerializer.Serialize(stats));
    public static ActionUsage Load(string path)
    {
        var usage = new ActionUsage();
        try
        {
            if (File.Exists(path) && new FileInfo(path).Length <= 1024 * 1024
                && JsonSerializer.Deserialize<Dictionary<string, Stat>>(File.ReadAllText(path)) is { } data)
                foreach (var (id, stat) in data.Take(Limit))
                    if (stat is { Count: > 0 and < int.MaxValue, Kinds: not null }
                        && stat.FromList >= 0 && stat.FromList <= stat.Count && stat.Kinds.Values.All(v => v >= 0 && v <= stat.Count))
                        usage.stats[id] = stat;
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { }
        return usage;
    }
}
