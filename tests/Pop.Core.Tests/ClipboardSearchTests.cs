using Pop.Core;

namespace Pop.Core.Tests;

public sealed class ClipboardSearchTests : IDisposable
{
    private static readonly DateTimeOffset Start = DateTimeOffset.UnixEpoch;
    private readonly string directory = Path.Combine(Path.GetTempPath(), "pop-search-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(4094)]
    [InlineData(8191)]
    public void MatchesAcrossByteBoundariesWithAsciiCaseAndLiteralUnicode(int offset)
    {
        using var store = new ClipboardStore(directory);
        const string needle = "A😀中\0É%_Z";
        var upper = new string('A', 1024);
        var value = new string('!', offset) + needle + new string('!', 4094) + upper + "尾";
        var id = store.Add(new ClipboardCapture(ClipboardKind.Text, value), Start)!.Value;
        var image = store.Add(ClipboardCapture.Image([1, 3, 5]), Start.AddSeconds(1))!.Value;
        store.SetRecognizedText(value, image);
        foreach (var term in new[] { " a😀中\0É%_z ", "😀中", "中\0É", "\0É%_z", "%_", "尾", upper.ToLowerInvariant(), upper + "尾" })
        {
            Assert.Equal([image, id], store.Previews(term).Select(row => row.Id));
            var items = store.Items(term);
            Assert.Equal([image, id], items.Select(row => row.Id));
            Assert.Equal(value, items[0].RecognizedText);
            Assert.Equal(value, items[1].Text);
        }
        Assert.Empty(store.Previews("a😀中\0é%_z"));
        Assert.Empty(store.Previews("a😀中\0É%Xz"));
        Assert.Empty(store.Previews(upper + "A"));
    }

    [Fact]
    public void FiltersAndLimitsApplyToMatchesInPinAndRecencyOrder()
    {
        using var store = new ClipboardStore(directory);
        var file = store.Add(ClipboardCapture.Files([@"C:\folder\Match.txt"]), Start)!.Value;
        var text = store.Add(new ClipboardCapture(ClipboardKind.Text, "MATCH"), Start.AddSeconds(1))!.Value;
        var image = store.Add(ClipboardCapture.Image([1, 2, 3]), Start.AddSeconds(2))!.Value;
        store.SetRecognizedText("Matched", image);
        for (int i = 0; i < 220; i++)
            store.Add(new ClipboardCapture(ClipboardKind.Text, "skip " + i), Start.AddSeconds(i + 3));
        store.SetPinned(true, file);
        Assert.Equal([file, image], store.Previews("match", 2).Select(row => row.Id));
        Assert.Equal(text, Assert.Single(store.Previews("match", 1, ClipboardKind.Text)).Id);
        Assert.Equal(image, Assert.Single(store.Items("match", 1, ClipboardKind.Image)).Id);
        Assert.Empty(store.Previews("match", 1, ClipboardKind.Text, pinnedOnly: true));
        Assert.Empty(store.Previews("match", 0));
        Assert.Empty(store.Items("match", -1));
        store.SetPinned(true, text);
        Assert.Equal([text, file], store.Previews("match", pinnedOnly: true).Select(row => row.Id));
    }

    [Fact]
    public void APreviousMissCannotHideChangesOnThisOrAnotherConnection()
    {
        using var store = new ClipboardStore(directory);
        using var other = new ClipboardStore(directory);
        Assert.Empty(store.Previews("test"));
        var id = other.Add(new ClipboardCapture(ClipboardKind.Text, "TestValue"), Start)!.Value;
        Assert.Equal(id, Assert.Single(store.Previews("testv")).Id);
        store.Delete(id);
        Assert.Empty(store.Items("testv"));
        var image = store.Add(ClipboardCapture.Image([4, 5, 6]), Start)!.Value;
        other.SetRecognizedText("TESTVALUE", image);
        Assert.Equal(image, Assert.Single(store.Previews("testval")).Id);
        store.SetRecognizedText("replaced", image);
        Assert.Empty(store.Previews("testval"));
        other.Clear(false);
        Assert.Empty(store.Previews("replaced"));
    }

    [Fact]
    public async Task ConcurrentQueriesDoNotShareTermsOrAllocateEntireRecords()
    {
        using var store = new ClipboardStore(directory);
        store.Add(new ClipboardCapture(ClipboardKind.Text, new string('·', 600_000)), Start);
        var id = store.Add(new ClipboardCapture(ClipboardKind.Text, "abC中\0HELLO"), Start)!.Value;
        _ = store.Previews("missing");
        var before = GC.GetAllocatedBytesForCurrentThread();
        var rows = store.Previews("missing");
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Empty(rows);
        Assert.InRange(allocated, 0, 32 * 1024);
        await Task.WhenAll(Enumerable.Range(0, 10).Select(i => Task.Run(() =>
        {
            if (i % 2 == 0) Assert.Equal(id, Assert.Single(store.Previews("abc中\0hello")).Id);
            else Assert.Empty(store.Previews("abc中\0hello!"));
        })));
    }
}
