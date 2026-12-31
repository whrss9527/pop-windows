using System.IO.Compression;
using Pop.Core;

namespace Pop.Core.Tests;

public sealed class LocalDictionaryTests
{
    [Fact]
    public void EveryWordMatchesTheOriginalPhoneticAndSenses()
    {
        // 独立按行读源词库，覆盖每个分块、首尾词头、大小写、标点和多义词。
        using var source = typeof(LocalDictionary).Assembly.GetManifestResourceStream("Pop.English")!;
        using var archive = new ZipArchive(source);
        int count = 0;
        foreach (var entry in archive.Entries)
        {
            using var reader = new StreamReader(entry.Open());
            while (reader.ReadLine() is { } line)
            {
                var fields = line.Split('\t');
                var word = fields[0];
                var lookup = new LookupSelection(word, true, [], [word], null);
                var results = LocalDictionary.Find(lookup, null);
                var senses = fields[2].Split("\\n", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                Assert.True(results.Length == 1 && results[0].Word == word && results[0].Phonetic == fields[1]
                    && results[0].Senses.SequenceEqual(senses), $"词头、音标或释义不一致：{word}");
                count++;
            }
        }
        Assert.Equal(101094, count);
    }

    [Fact]
    public void ConcurrentLookupsDoNotShareResultsOrCancellation()
    {
        var words = new[] { "computer", "control", "interesting", "organization", "search", "apple", "hello" }
            .Select(word => LookupSelection.Parse(word)!).ToArray();
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Parallel.For(0, 256, i =>
        {
            var lookup = words[i % words.Length];
            if (i % 4 == 0)
                Assert.Throws<OperationCanceledException>(() => LocalDictionary.Find(lookup, null, cancelled.Token));
            var result = Assert.Single(LocalDictionary.Find(lookup, null));
            Assert.Equal(lookup.Term, result.Word);
            Assert.NotEmpty(result.Senses);
            Assert.NotEqual("改变前次返回值", result.Senses[0]);
            result.Senses[0] = "改变前次返回值";
        });
    }

    [Fact]
    public void MissesAndPartsRetainCandidatePriority()
    {
        var lookup = new LookupSelection("unmatched", true, [], ["zzzqzx", "hello", "apple"], null);
        Assert.Equal("hello", Assert.Single(LocalDictionary.Find(lookup, null)).Word);
        Assert.Empty(LocalDictionary.Find(lookup with { Candidates = ["fooquuxzzz", "zzzzzzzzzz"] }, null));
        var pieces = LookupSelection.Parse("getUserName")!;
        Assert.Equal("user", Assert.Single(LocalDictionary.Find(pieces, 1)).Word);
        Assert.Empty(LocalDictionary.Find(pieces, 10));
    }
}
