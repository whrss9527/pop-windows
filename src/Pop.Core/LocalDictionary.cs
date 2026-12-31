using System.IO.Compression;
using System.Text;

namespace Pop.Core;

public sealed record DictionaryEntry(string Word, string Phonetic, string[] Senses)
{
    public string Text => Word + (Phonetic.Length > 0 ? $"  /{Phonetic}/" : "") + "\n" + string.Join("\n", Senses);
}

/// 只缓存内置词库里的原始数据和行位置，不保留选区、候选词或查询结果。
public static class LocalDictionary
{
    // 压缩包的目录只读一次，缓存大小由词库本身限定。各分块共用一条流，只在首次解压时串行。
    private static class Index
    {
        private static readonly ZipArchive Archive = new(typeof(LocalDictionary).Assembly.GetManifestResourceStream("Pop.English")!);
        // 首字母 a..z，次字母为空或 a..z。命中时不必截取字符串，也不用再次读取压缩包目录。
        private static readonly Block?[] Blocks = new Block?[26 * 27];
        private static readonly SemaphoreSlim Reader = new(1, 1);

        internal static Block? Get(string candidate, CancellationToken token)
        {
            if (!char.IsAsciiLetter(candidate[0])) return null;
            int first = char.ToLowerInvariant(candidate[0]) - 'a';
            int second = candidate.Length > 1 && char.IsAsciiLetter(candidate[1]) ? char.ToLowerInvariant(candidate[1]) - 'a' + 1 : 0;
            ref var block = ref Blocks[first * 27 + second];
            if (Volatile.Read(ref block) is { } ready) return ready;
            Reader.Wait(token);
            try
            {
                token.ThrowIfCancellationRequested();
                if (block is not null) return block;
                var key = candidate[..(second == 0 ? 1 : 2)].ToLowerInvariant();
                if (Archive.GetEntry(key) is not { } entry) return null;
                var data = Block.Load(entry, token);
                token.ThrowIfCancellationRequested();
                Volatile.Write(ref block, data);
                return data;
            }
            finally
            {
                Reader.Release();
            }
        }
    }

    // make-dictionary.py 按词头排序。直接在 UTF-8 数据上二分查找，只把命中行解码成字符串。
    private sealed class Block(byte[] data, int[] starts)
    {
        public static Block Load(ZipArchiveEntry entry, CancellationToken token)
        {
            using var stream = entry.Open();
            var bytes = new byte[checked((int)entry.Length)];
            for (int offset = 0; offset < bytes.Length; offset += 8192)
            {
                token.ThrowIfCancellationRequested();
                stream.ReadExactly(bytes.AsSpan(offset, Math.Min(8192, bytes.Length - offset)));
            }
            var lines = new int[bytes.AsSpan().Count((byte)'\n') + 1];
            for (int i = 1; i < lines.Length; i++)
            {
                int start = lines[i - 1];
                lines[i] = start + bytes.AsSpan(start).IndexOf((byte)'\n') + 1;
            }
            return new Block(bytes, lines);
        }

        public DictionaryEntry? Find(string candidate)
        {
            // 源词库限制为 60 个 Unicode 字符，每个最多占 4 个字节。
            Span<byte> query = stackalloc byte[60 * 4];
            if (!Encoding.UTF8.TryGetBytes(candidate, query, out int length)) return null;
            int lo = 0, hi = starts.Length - 1;
            while (lo <= hi)
            {
                int mid = lo + (hi - lo) / 2;
                int end = mid + 1 == starts.Length ? data.Length : starts[mid + 1] - 1;
                var row = data.AsSpan(starts[mid], end - starts[mid]);
                int tab = row.IndexOf((byte)'\t');
                int comparison = row[..tab].SequenceCompareTo(query[..length]);
                if (comparison < 0) lo = mid + 1;
                else if (comparison > 0) hi = mid - 1;
                else
                {
                    var fields = row[(tab + 1)..];
                    int split = fields.IndexOf((byte)'\t');
                    return new(candidate, Encoding.UTF8.GetString(fields[..split]),
                        Encoding.UTF8.GetString(fields[(split + 1)..]).Split("\\n", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
                }
            }
            return null;
        }
    }

    public static DictionaryEntry[] Find(LookupSelection selection, int? part, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var attempted = new HashSet<string>();
        DictionaryEntry? FindWord(IEnumerable<string> candidates)
        {
            foreach (var candidate in candidates)
            {
                token.ThrowIfCancellationRequested();
                if (candidate.Length == 0 || !attempted.Add(candidate)) continue;
                var match = Index.Get(candidate, token)?.Find(candidate);
                token.ThrowIfCancellationRequested();
                if (match is not null) return match;
            }
            return null;
        }
        if (part is null && FindWord(selection.Candidates) is { } whole) return [whole];
        if (!selection.CanSelectPart || part is < 0 || part >= selection.Parts.Length) return [];
        var entries = new List<DictionaryEntry>();
        foreach (var piece in part is int index ? new[] { selection.Parts[index] } : selection.Parts)
        {
            token.ThrowIfCancellationRequested();
            var stem = piece.Trim('0', '1', '2', '3', '4', '5', '6', '7', '8', '9');
            if (LookupSelection.Parse(stem) is not { } word) continue;
            if (FindWord(word.Candidates.Prepend(piece)) is { } match) entries.Add(match);
        }
        return entries.ToArray();
    }
}

public enum LookupCommand { Translate, Dictionary, Alternative, Original, Retry, Part1, Part2, Part3, Part4, Part5, Part6, Whole }

/// 同一次选区各页共享已经完成的短译文。切换时生成新快照，取消后的结果无法写回旧页。
public sealed record LookupPage(string Source, LookupSelection? Selection, bool Dictionary = false, bool Expanded = false,
    int? Part = null, bool AllowTranslation = true, bool AllowDictionary = true,
    TranslationResult? OriginalResult = null, TranslationResult? ExpandedResult = null, DictionaryEntry[]? Entries = null,
    bool Failed = false)
{
    // 只在当前选区的不可变快照之间复用，最多一份整词和六份分词，不写入全局词库。
    private sealed record Definition(DictionaryEntry[] Entries, string Body, bool Partial);
    private Definition?[]? Saved { get; init; }
    private int? LastPart { get; init; }
    public string Input => Expanded ? Selection!.Alternative! : Source;
    public TranslationResult? Cached => Expanded ? ExpandedResult : OriginalResult;
    public bool ShowDictionary => AllowDictionary && Selection?.HasEnglish == true;
    public bool ShowParts => ShowDictionary && Selection!.CanSelectPart;
    public bool CanExpand => AllowTranslation && Selection?.Alternative is not null;

    public static LookupPage Start(string source, AppSettings settings, bool dictionary = false) =>
        new(source, LookupSelection.Parse(source), dictionary, AllowTranslation: settings.IsEnabled("translate"),
            AllowDictionary: settings.IsEnabled("dictionary"));

    public LookupCommand? ForKey(int vk) => vk switch
    {
        0x44 when Dictionary && AllowTranslation => LookupCommand.Translate,
        0x44 when !Dictionary && ShowDictionary => LookupCommand.Dictionary,
        0x30 when Dictionary && Part.HasValue => LookupCommand.Whole,
        0x49 when CanExpand => Expanded ? LookupCommand.Original : LookupCommand.Alternative,
        >= 0x31 and <= 0x36 when ShowParts && vk - 0x31 < Selection!.Parts.Length => LookupCommand.Part1 + (vk - 0x31),
        _ => null,
    };

    public LookupPage? Move(LookupCommand command)
    {
        var next = this with { Part = null, Entries = null, Failed = false, LastPart = Dictionary ? Part : LastPart };
        return command switch
        {
            LookupCommand.Translate when AllowTranslation => next with { Dictionary = false },
            LookupCommand.Dictionary when ShowDictionary => next with { Dictionary = true, Part = Dictionary ? null : LastPart },
            LookupCommand.Whole when ShowDictionary => next with { Dictionary = true, LastPart = null },
            LookupCommand.Original or LookupCommand.Alternative when CanExpand =>
                next with { Dictionary = false, Expanded = command == LookupCommand.Alternative },
            LookupCommand.Retry when Failed => next,
            >= LookupCommand.Part1 and <= LookupCommand.Part6 when ShowParts && command - LookupCommand.Part1 < Selection!.Parts.Length
                && (!Dictionary || Part != command - LookupCommand.Part1) =>
                next with { Dictionary = true, Part = command - LookupCommand.Part1 },
            _ => null,
        };
    }

    public CardContent Translated(TranslationResult result)
    {
        var page = this;
        if (Input.Length <= 512 && result.Text.Length <= 2000)
            page = Expanded ? this with { ExpandedResult = result } : this with { OriginalResult = result };
        // 原拼写已解析。只有实际切换成另一种拼写时才需要重新判断浏览器链接的源语。
        return TranslationCards.Result(Input, result, Expanded ? null : Selection) with { Lookup = page };
    }

    public bool NeedsPreview => !Dictionary && ShowDictionary && Saved?[0] is null;

    public LookupPage WithDictionaryPreview(CancellationToken cancellation = default) =>
        NeedsPreview ? Load(null, cancellation) : this;

    public (string Heading, string Detail)? Preview
    {
        get
        {
            if (Dictionary || !ShowDictionary || Saved?[0] is not { Entries.Length: > 0 } full) return null;
            if (full.Partial) return ("分词释义", string.Join("  ·  ", full.Entries.Select(e => e.Word)));
            var word = full.Entries[0];
            return (word.Phonetic.Length > 0 ? $"{word.Word}  /{word.Phonetic}/" : word.Word,
                word.Senses.FirstOrDefault() ?? "");
        }
    }

    private LookupPage Load(int? part, CancellationToken cancellation)
    {
        var entries = LocalDictionary.Find(Selection!, part, cancellation);
        var query = part is int i ? Selection!.Parts[i] : Selection!.Term;
        var body = entries.Length == 0 ? $"离线英汉词库中没有找到「{query}」。"
            : string.Join("\n\n", entries.Select(e => e.Text));
        var partial = part is null && entries.Length > 0 && !Selection!.Candidates.Contains(entries[0].Word);
        cancellation.ThrowIfCancellationRequested();
        var pages = Saved is null ? new Definition?[7] : (Definition?[])Saved.Clone();
        pages[(part ?? -1) + 1] = new(entries, body, partial);
        return this with { Saved = pages };
    }

    public CardContent? CachedDefinitions()
    {
        if (!Dictionary || Part is < 0 or > 5 || Saved?[(Part ?? -1) + 1] is not { } value) return null;
        return new("词典", [], Body: value.Body, Caption: value.Partial ? "分词释义 · ECDICT" : "离线英汉 · ECDICT",
            Icon: "BookOpen24", Source: Source, Lookup: this with { Entries = value.Entries });
    }

    public CardContent Definitions(CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        if (Selection is null || Part is int index && (!ShowParts || index < 0 || index >= Selection.Parts.Length))
            throw new InvalidOperationException("当前选区没有可查询的词条");
        var page = Dictionary ? this : this with { Dictionary = true };
        return page.CachedDefinitions() ?? page.Load(Part, cancellation).CachedDefinitions()!;
    }
}
