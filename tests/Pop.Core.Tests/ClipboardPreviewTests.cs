using System.Text;
using Pop.Core;

namespace Pop.Core.Tests;

public sealed class ClipboardPreviewTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "pop-preview-" + Guid.NewGuid().ToString("N"));
    private static readonly DateTimeOffset Now = DateTimeOffset.UnixEpoch;

    public void Dispose()
    {
        if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
    }

    [Fact]
    public void LongTextAndOcrPreserveEverythingAfterNulOnDisk()
    {
        var content = new string('前', 65536) + "\0AFTER😀%_尾";
        using var store = new ClipboardStore(directory);
        var id = store.Add(new ClipboardCapture(ClipboardKind.Text, content), Now)!.Value;
        var image = store.Add(ClipboardCapture.Image([1, 2, 3]), Now.AddMinutes(1))!.Value;
        store.SetRecognizedText(content, image);
        store.SetPinned(true, id);
        store.Dispose();
        using var reopened = new ClipboardStore(directory);
        Assert.Equal(content, reopened.Item(id)!.Text);
        Assert.Equal(content, reopened.Item(image)!.RecognizedText);
        Assert.Equal(id, reopened.Add(new ClipboardCapture(ClipboardKind.Text, content), Now));
        Assert.Equal(2, reopened.Statistics().Count);
        foreach (string query in new[] { "after", "尾", "\0after", "%_", content })
        {
            Assert.Equal([id, image], reopened.Previews(query).Select(i => i.Id));
            Assert.Equal([id], reopened.Previews(query, pinnedOnly: true).Select(i => i.Id));
            Assert.Equal([image], reopened.Previews(query, kind: ClipboardKind.Image).Select(i => i.Id));
        }
        Assert.Empty(reopened.Previews("\0different"));
        Assert.Equal(content, reopened.Item(id)!.Text);
        Assert.Equal(Encoding.UTF8.GetByteCount(content), reopened.Item(id)!.ByteSize);
    }

    [Fact]
    public void PreviewsPreserveTextElementsWhitespaceAndMetadata()
    {
        using var store = new ClipboardStore(directory);
        foreach (var text in new[]
        {
            new string('a', 119) + "👩🏽‍💻x", new string('a', 599) + "e\u0301尾",
            "  \r\nword\t\r\nword \0尾  ", new string('\u2003', 50000) + "消息",
            "末尾" + new string(' ', 50000), "开头" + new string('\t', 50000) + "结尾",
            new string('中', 100000), new string('\t', 50000), ""
        })
        {
            var id = store.Add(new ClipboardCapture(ClipboardKind.Text, text, SourceApp: "test"), Now)!.Value;
            var preview = Assert.Single(store.Previews());
            Assert.Equal(id, preview.Id);
            Assert.Equal(text.Length, preview.TextLength);
            Assert.Equal(TextPreview.SingleLine(text, 120), preview.Title);
            Assert.Equal(text.Length > 60 ? TextPreview.SingleLine(text, 600) : null, preview.ToolTip);
            Assert.Equal("test", preview.SourceApp);
            Assert.Equal(Now, preview.UsedAt);
            Assert.Equal(text, store.Item(id)!.Text);
            store.Delete(id);
            Assert.Null(store.Item(preview.Id));
        }
    }

    [Fact]
    public void FilesAndImagesRetainTheirOriginalsAndFilters()
    {
        using var store = new ClipboardStore(directory);
        var filePaths = Enumerable.Range(1, 1000).Select(i => $@"C:\Folder\{i}.png").ToArray();
        var files = store.Add(ClipboardCapture.Files(filePaths), Now)!.Value;
        var image = store.Add(ClipboardCapture.Image([1, 2, 3]), Now.AddMinutes(1))!.Value;
        var first = Assert.Single(store.Previews(limit: 1));
        Assert.Equal("图片", first.Title);
        Assert.Equal(store.ImagePath(store.Item(image)!), first.ImagePath);
        var recognized = new string('字', 79) + "🇨🇳";
        store.SetRecognizedText(recognized, image);
        Assert.Equal(TextPreview.SingleLine(recognized, 80), Assert.Single(store.Previews("🇨🇳")).Title);
        var preview = Assert.Single(store.Previews("1000.png", 1, ClipboardKind.Files));
        Assert.Equal("1000 个文件：1.png、2.png、3.png", preview.Title);
        Assert.Equal(files, preview.Id);
        Assert.Equal(filePaths, store.Item(preview.Id)!.FilePaths);
        Assert.Empty(store.Previews(limit: 0));
    }

    [Fact]
    public void LongMatchesDoNotAllocateTheWholeHistory()
    {
        using var store = new ClipboardStore(directory);
        for (int i = 0; i < 24; i++)
            store.Add(new ClipboardCapture(ClipboardKind.Text, i + new string('x', 65536) + "tail"), Now);
        _ = store.Previews("TAIL");
        long before = GC.GetAllocatedBytesForCurrentThread();
        var rows = store.Previews("TAIL");
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(24, rows.Count);
        Assert.InRange(allocated, 0, 512 * 1024);
    }
}
