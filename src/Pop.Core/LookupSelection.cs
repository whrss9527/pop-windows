using System.Text;
using System.Text.RegularExpressions;

namespace Pop.Core;

/// 查词、拆词和「单词」直达规则使用同一个解析结果。原选区只用于拼回外围标点。
public sealed record LookupSelection(string Term, bool IsWord, string[] Parts, string[] Candidates, string? Alternative)
{
    private static readonly string[] Names = [
        "IPv4", "IPv6", "OAuth2", "OAuth", "SQLite", "GraphQL", "OpenID", "WiFi", "WebSocket",
        "GitHub", "SwiftUI", "JavaScript", "TypeScript", "OpenAI", "YouTube", "ChatGPT",
        "iPadOS", "watchOS", "visionOS", "macOS", "tvOS", "iOS", "iPhone", "iPad", "iPod", "iMac", "iCloud", "eBay"
    ];

    // 仅对单个完整词头提示英语；不要用短词、产品名或缩写覆盖整句的语境。
    private static readonly HashSet<string> EnglishWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "apple", "cancel", "delete", "update", "reset", "send", "hide", "retry", "close", "save", "open",
        "copy", "paste", "undo", "download", "share", "edit", "continue", "allow", "apply", "search", "print",
    };
    private static readonly HashSet<string> TechnicalTerms = new(StringComparer.Ordinal)
    {
        "API", "HTTP", "HTTPS", "JSON", "XML", "URL", "HTML", "SQL", "UUID", "UTF",
        "CSV", "PDF", "CSS", "SDK", "CPU", "GPU", "DNS", "TCP", "UDP", "SSH",
    };
    private static readonly HashSet<string> CodeWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "get", "set", "parse", "by", "user", "file", "name", "document", "parser", "server", "request",
        "response", "error", "status", "address", "code", "token", "client", "network", "enabled", "is",
        "valid", "load", "save", "data", "to", "from", "read", "write", "key", "database", "string",
    };

    internal bool KnownEnglishWord()
    {
        if (!IsWord || !Term.All(char.IsAscii)) return false;
        if (EnglishWords.Contains(Term) || Names.Contains(Term) || TechnicalTerms.Contains(Term)) return true;
        // 下划线或大小写分词的标识符必须同时含技术缩写、英语组成词，且没有其他语言的部分。
        if (!Term.Contains('_') && Parts.Length <= 1 + Term.Count(c => c == '-')) return false;
        bool technical = false, english = false;
        foreach (var part in Parts)
        {
            var word = part.Trim('0', '1', '2', '3', '4', '5', '6', '7', '8', '9');
            if (TechnicalTerms.Contains(word) || word.Equals("id", StringComparison.OrdinalIgnoreCase)) technical = true;
            else if (CodeWords.Contains(word)) english = true;
            else return false;
        }
        return technical && english;
    }

    public bool HasEnglish => Term.Any(char.IsAsciiLetter);
    public bool CanSelectPart => Parts.Length is >= 2 and <= 6;

    public static LookupSelection? Parse(string raw)
    {
        if (raw.Length is 0 or > 512 || Encoding.UTF8.GetByteCount(raw) > 512) return null;
        const string punctuation = " ,!?;:¿¡，。！？；：、…—–\"'“”‘’«»「」『』《》\u200B\uFEFF";
        int start = 0, end = raw.Length;
        while (start < end)
        {
            var first = raw[start]; var last = raw[end - 1];
            if (char.IsWhiteSpace(first) || punctuation.Contains(first)) start++;
            else if (char.IsWhiteSpace(last) || punctuation.Contains(last)
                || last == '.' && !Abbreviation(raw[start..end])) end--;
            else if (end - start > 1 && $"{first}{last}" is "()" or "[]" or "（）" or "【】" or "\u0060\u0060")
            { start++; end--; }
            else break;
        }
        if (start >= end) return null;
        var body = raw[start..end];
        if (Regex.IsMatch(body, @"\n[ \t\r]*\n")) return null;
        // 只展开西文排印连字，避免兼容分解改写符号和数字。
        var text = Regex.Replace(body, @"[\uFB00-\uFB06]", m => m.Value.Normalize(NormalizationForm.FormKD));
        text = Regex.Replace(text, @"(?<=\p{L})\u00ad[ \t]*\r?\n[ \t]*(?=\p{L})", "").Replace("\u00ad", "");
        const string split = @"(?<=\p{L})[-‐‑][ \t]*\r?\n[ \t]*(?=\p{Ll})";
        string Clean(string replacement) => Regex.Replace(Regex.Replace(text, split, replacement), @"\s+", " ");
        var term = Clean("");
        if (term.Length is 0 or > 60) return null;
        var words = term.Split(' ');
        if (words.Length > 6 || !words.All(ValidWord)) return null;
        var digits = term.Count(char.IsDigit);
        var profile = new ScriptProfile(term);
        if (profile.Han + profile.Kana + profile.Hangul > 16) return null;
        var parts = words.Length > 1 ? words : term.Split(['_', '-', '‐', '‑'], StringSplitOptions.RemoveEmptyEntries)
            .SelectMany(SplitCase).ToArray();
        if (digits > 0 && (words.Length > 1 || Encoding.UTF8.GetByteCount(term) >= 16 || digits > 3
            || !Names.Contains(term) && (parts.Length < 2 || !parts.Any(p => p.All(char.IsLetter))))) return null;
        var word = words.Length == 1 && term.Length <= 40 && (profile.Han > 0
            ? profile.Han == term.Length && term.Length <= 8
            : term.Length >= 2 && profile.Kana + profile.Hangul == 0);
        var plain = term.Replace('’', '\'').Replace('‐', '-').Replace('‑', '-').Trim('_');
        var candidates = new List<string> { term, plain };
        var hyphenated = Clean("-");
        if (hyphenated != term) candidates.Add(hyphenated);
        if (Abbreviation(plain) && plain.All(c => c == '.' || char.IsUpper(c))) candidates.Add(plain.Replace(".", ""));
        if (words.Length == 1 && plain.EndsWith("'s", StringComparison.OrdinalIgnoreCase) && plain.Length >= 4
            && !Regex.IsMatch(plain[..^2].ToLowerInvariant(), "^(it|he|she|that|there|what|where|who|how|let|here|when|why)$"))
        {
            plain = plain[..^2];
            candidates.Add(plain);
        }
        if (Regex.IsMatch(plain, @"^\p{Lu}\p{Ll}[\p{Ll}' -]*$") || word && term.All(char.IsAscii) && EnglishWords.Contains(term))
            candidates.Add(plain.ToLowerInvariant());
        string? expanded = null;
        if (words.Length == 1 && parts.Length > 1)
        {
            expanded = string.Join(" ", parts);
            candidates.Add(expanded);
        }
        else if (word && (hyphenated != term || body.Contains('\u00ad') || body.Any(c => c is >= '\uFB00' and <= '\uFB06')))
            expanded = term;
        var alternative = expanded is null ? null : raw[..start] + expanded + raw[end..];
        return new(term, word, parts.Length > 1 ? parts : [], candidates.Distinct().ToArray(), alternative);
    }

    private static bool Abbreviation(string text) => text.Length <= 12 && text.Contains('.')
        && Regex.IsMatch(text, @"^(?:(?:\p{L}\.){2,6}|\p{Lu}(?:\.\p{Lu}){1,5})$");

    private static bool ValidWord(string word)
    {
        if (word.ToUpperInvariant() is "C++" or "C#" or "F#" or ".NET" || Abbreviation(word)) return true;
        var parts = word.Split('_', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length > 0 && parts.All(p => Regex.IsMatch(p, @"^(?:[0-9]+|\p{L}[\p{L}0-9]*(?:[-‐‑'’]\p{L}[\p{L}0-9]*)*)$"));
    }

    private static IEnumerable<string> SplitCase(string token)
    {
        if (!token.Any(char.IsUpper) || !token.All(char.IsLetterOrDigit)) { yield return token; yield break; }
        int start = 0;
        while (start < token.Length)
        {
            // 产品名可能出现在中间，如 setGitHubURL。缩写的最后一个大写字母也可能是下一词的开头。
            var name = Names.FirstOrDefault(n => token.AsSpan(start).StartsWith(n, StringComparison.Ordinal)
                && (start + n.Length == token.Length || char.IsUpper(token[start + n.Length])));
            if (name is not null) { yield return name; start += name.Length; continue; }
            int end = start + 1;
            while (end < token.Length)
            {
                if (char.IsUpper(token[end]) && (char.IsLower(token[end - 1]) || char.IsDigit(token[end - 1])
                    || end + 1 < token.Length && char.IsLower(token[end + 1]))) break;
                end++;
            }
            yield return token[start..end];
            start = end;
        }
    }
}
