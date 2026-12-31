using System.IO.Compression;

namespace Pop.Core;

public sealed record DictionaryEntry(string Word, string Phonetic, string[] Senses)
{
    public string Text => Word + (Phonetic.Length > 0 ? $"  /{Phonetic}/" : "") + "\n" + string.Join("\n", Senses);
}

/// 按词头前两个字母分块读取内置词库。每次查词使用自己的流，关闭卡片后不保存选区或查询记录。
public static class LocalDictionary
{
    public static DictionaryEntry[] Find(LookupSelection selection, int? part, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        using var stream = typeof(LocalDictionary).Assembly.GetManifestResourceStream("Pop.English")!;
        using var archive = new ZipArchive(stream);
        var attempted = new HashSet<string>();
        DictionaryEntry? FindWord(IEnumerable<string> candidates)
        {
            foreach (var candidate in candidates)
            {
                token.ThrowIfCancellationRequested();
                if (candidate.Length == 0 || !attempted.Add(candidate)) continue;
                var key = candidate[..(candidate.Length > 1 && char.IsAsciiLetter(candidate[1]) ? 2 : 1)].ToLowerInvariant();
                if (archive.GetEntry(key) is not { } block) continue;
                using var reader = new StreamReader(block.Open());
                var prefix = candidate + "\t";
                while (reader.ReadLine() is { } row)
                {
                    token.ThrowIfCancellationRequested();
                    if (!row.StartsWith(prefix, StringComparison.Ordinal)) continue;
                    var fields = row.Split('\t');
                    return new(candidate, fields[1], fields[2].Split("\\n", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
                }
            }
            return null;
        }
        if (part is null && FindWord(selection.Candidates) is { } whole) return [whole];
        if (!selection.CanSelectPart || part is < 0 || part >= selection.Parts.Length) return [];
        var entries = new List<DictionaryEntry>();
        foreach (var piece in part is int index ? new[] { selection.Parts[index] } : selection.Parts)
        {
            var stem = piece.Trim('0', '1', '2', '3', '4', '5', '6', '7', '8', '9');
            if (LookupSelection.Parse(stem) is not { } word) continue;
            if (FindWord(word.Candidates.Prepend(piece)) is { } match) entries.Add(match);
        }
        return entries.ToArray();
    }
}

public enum LookupCommand { Translate, Dictionary, Alternative, Original, Retry, Part1, Part2, Part3, Part4, Part5, Part6 }

/// 同一次选区各页共享已经完成的短译文。切换时生成新快照，取消后的结果无法写回旧页。
public sealed record LookupPage(string Source, LookupSelection? Selection, bool Dictionary = false, bool Expanded = false,
    int? Part = null, bool AllowTranslation = true, bool AllowDictionary = true,
    TranslationResult? OriginalResult = null, TranslationResult? ExpandedResult = null, DictionaryEntry[]? Entries = null,
    bool Failed = false)
{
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
        0x49 when CanExpand => Expanded ? LookupCommand.Original : LookupCommand.Alternative,
        >= 0x31 and <= 0x36 when ShowParts && vk - 0x31 < Selection!.Parts.Length => LookupCommand.Part1 + (vk - 0x31),
        _ => null,
    };

    public LookupPage? Move(LookupCommand command)
    {
        var next = this with { Part = null, Entries = null, Failed = false };
        return command switch
        {
            LookupCommand.Translate when AllowTranslation => next with { Dictionary = false },
            LookupCommand.Dictionary when ShowDictionary => next with { Dictionary = true },
            LookupCommand.Original or LookupCommand.Alternative when CanExpand =>
                next with { Dictionary = false, Expanded = command == LookupCommand.Alternative },
            LookupCommand.Retry when Failed => next,
            >= LookupCommand.Part1 and <= LookupCommand.Part6 when ShowParts && command - LookupCommand.Part1 < Selection!.Parts.Length =>
                next with { Dictionary = true, Part = command - LookupCommand.Part1 },
            _ => null,
        };
    }

    public CardContent Translated(TranslationResult result)
    {
        var page = this;
        if (Input.Length <= 512 && result.Text.Length <= 2000)
            page = Expanded ? this with { ExpandedResult = result } : this with { OriginalResult = result };
        return TranslationCards.Result(Input, result) with { Lookup = page };
    }

    public CardContent Definitions(CancellationToken cancellation = default)
    {
        var entries = LocalDictionary.Find(Selection!, Part, cancellation);
        var query = Part is int i ? Selection!.Parts[i] : Selection!.Term;
        var body = entries.Length == 0 ? $"离线英汉词库中没有找到「{query}」。"
            : string.Join("\n\n", entries.Select(e => e.Text));
        var partial = Part is null && entries.Length > 0 && !Selection!.Candidates.Contains(entries[0].Word);
        return new("词典", [], Body: body, Caption: partial ? "分词释义 · ECDICT" : "离线英汉 · ECDICT",
            Icon: "BookOpen24", Source: Source, Lookup: this with { Entries = entries });
    }
}
