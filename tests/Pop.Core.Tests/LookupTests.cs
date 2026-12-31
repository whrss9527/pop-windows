using Pop.Core;

namespace Pop.Core.Tests;

public class LookupTests
{
    [Theory]
    [InlineData("“Apple,”", "Apple", "apple")]
    [InlineData("Teacher’s", "Teacher’s", "teacher")]
    [InlineData("well‐\r\n  known", "wellknown", "well-known")]
    [InlineData("oﬃce", "office", "office")]
    [InlineData("seren\u00ad\ndipity", "serendipity", "serendipity")]
    [InlineData("U.S.", "U.S.", "US")]
    public void Normalize(string input, string term, string candidate)
    {
        var selection = LookupSelection.Parse(input)!;
        Assert.Equal(term, selection.Term);
        Assert.Contains(candidate, selection.Candidates);
        Assert.True(ContentClassifier.Classify(input).Has(ContentKind.Word));
    }

    [Theory]
    [InlineData("“getUserName”", "“get User Name”")]
    [InlineData("(setGitHubURL)", "(set GitHub URL)")]
    [InlineData("HTTP2Server", "HTTP2 Server")]
    [InlineData("  [ﬁle_name]  ", "  [file name]  ")]
    [InlineData("parseOpenAIResponse", "parse OpenAI Response")]
    [InlineData("user-\nname", "username")]
    public void AlternativePreservesBoundary(string input, string expanded)
    {
        var page = LookupPage.Start(input, new());
        Assert.Equal(expanded, page.Move(page.ForKey(0x49)!.Value)!.Input);
        Assert.Equal(input, page.Input);
    }

    [Theory]
    [InlineData("IPv6")]
    [InlineData("OAuth2")]
    [InlineData("iPhone")]
    [InlineData("U.S.")]
    [InlineData("e.g.")]
    [InlineData("macOS")]
    [InlineData(".NET")]
    public void KeepNames(string name)
    {
        var parsed = LookupSelection.Parse(name)!;
        Assert.Null(parsed.Alternative);
        Assert.Empty(parsed.Parts);
        Assert.DoesNotContain("us", parsed.Candidates);
    }

    [Theory]
    [InlineData("https://example.com")]
    [InlineData("abc123def456ghi789")]
    [InlineData("name@example.com")]
    [InlineData("user--name")]
    [InlineData("foo\n\nbar")]
    [InlineData("user.name")]
    [InlineData("1+2")]
    [InlineData("foo()")]
    public void RejectStructuredInput(string raw) => Assert.Null(LookupSelection.Parse(raw));

    [Fact]
    public void DictionaryActionWorksWithoutTranslation()
    {
        var settings = new AppSettings { DisabledActions = ["translate"], Rules = [new("word", "dictionary", true)] };
        var selected = ContentClassifier.Classify("“Hello!”");
        var action = settings.DirectActionFor(selected);
        Assert.Same(Actions.Dictionary, action);
        Assert.Equal(ActionEffect.Dictionary, action!.Run(selected)!.Effect);
        var lookup = LookupPage.Start(selected.Text, settings, true);
        var result = lookup.Definitions();
        Assert.Contains("喂", result.PrimaryText);
        Assert.Contains("hello", result.PrimaryText);
        Assert.Null(result.Replacement);
        Assert.Null(lookup.ForKey(0x44));
        Assert.Null(lookup.Move(LookupCommand.Translate));
        Assert.Null(result.Links);
        Assert.Null(settings.DirectActionFor(ContentClassifier.Classify("你好")));
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.Throws<OperationCanceledException>(() => lookup.Definitions(cancelled.Token));
    }

    [Fact]
    public void SwitchingTabsReusesOnlyCompletedSpelling()
    {
        var initial = LookupPage.Start("getUserName", new());
        var translation = new TranslationResult("获取用户名", "en", "zh-Hans", "必应翻译");
        var original = initial.Translated(translation).Lookup!;
        var dictionary = original.Move(original.ForKey(0x44)!.Value)!;
        Assert.Contains("user", dictionary.Definitions().PrimaryText);
        var part = dictionary.Move(dictionary.ForKey(0x32)!.Value)!;
        Assert.Equal("user", Assert.Single(part.Definitions().Lookup!.Entries!).Word);
        Assert.Null(dictionary.ForKey(0x34));
        Assert.Same(translation, part.Move(LookupCommand.Translate)!.Cached);
        var expanded = part.Move(LookupCommand.Alternative)!;
        Assert.Null(expanded.Cached);
        Assert.Equal("get User Name", expanded.Input);
        Assert.False(expanded.Dictionary);
        var back = expanded.Translated(translation with { Text = "另一种译文" }).Lookup!.Move(LookupCommand.Original)!;
        Assert.Same(translation, back.Cached);
        Assert.Null(initial.Cached);
        Assert.Null(LookupPage.Start("hello", new() { DisabledActions = ["dictionary"] }).ForKey(0x44));
    }

    [Fact]
    public void LongSourceRemainsReadable()
    {
        string original = new string('a', 500) + "\n末尾";
        var page = LookupPage.Start(original, new());
        Assert.Equal(original, page.Translated(new("译文", "en", "zh-Hans", "必应翻译")).Source);
        Assert.Equal(original, TranslationCards.Failed(original, "zh-Hans", "失败").Source);
        Assert.Null(page.ForKey(0x44));
    }
}
