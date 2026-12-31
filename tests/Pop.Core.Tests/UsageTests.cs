using Pop.Core;

namespace Pop.Core.Tests;

public class UsageTests
{
    [Fact]
    public void MatchByKindAndRecencyWithStableTies()
    {
        var usage = new ActionUsage();
        var today = DateTimeOffset.UtcNow;
        for (int i = 0; i < 4; i++) usage.Record("old", ContentKind.Word, false, today.AddDays(-91));
        usage.Record("other", ContentKind.Math, true, today);
        usage.Record("first", ContentKind.Word, true, today);
        usage.Record("last", ContentKind.Word, false, today);
        Assert.Equal(["first", "last", "old", "other"], usage.Ranked(ContentKind.Word, today));
        Assert.Equal("other", usage.Ranked(ContentKind.Math, today).First());
        for (int i = 0; i < 100; i++) usage.Record($"test{i}", ContentKind.None, false, today.AddHours(i));
        Assert.Equal(80, usage.Ranked(ContentKind.None, today).Length);
        Assert.DoesNotContain("old", usage.Ranked(ContentKind.None, today));
    }

    [Fact]
    public void LocalStorageAndSuggestions()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        try
        {
            var usage = new ActionUsage();
            for (int i = 0; i < 5; i++)
            {
                usage.Record("dictionary", ContentKind.Word, true, DateTimeOffset.UtcNow);
                usage.Record("copy", ContentKind.Word, false, DateTimeOffset.UtcNow);
            }
            usage.Save(path);
            var loaded = ActionUsage.Load(path);
            Assert.Equal("dictionary", Assert.Single(loaded.Suggestions([])));
            Assert.Empty(loaded.Suggestions(["dictionary"]));
            loaded.Dismiss("dictionary");
            loaded.Save(path);
            Assert.Empty(ActionUsage.Load(path).Suggestions([]));
            loaded.Clear();
            loaded.Save(path);
            Assert.False(ActionUsage.Load(path).HasRecords);
            File.WriteAllText(path, "broken");
            Assert.False(ActionUsage.Load(path).HasRecords);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void DefaultsAndBackup()
    {
        Assert.True(AppSettings.FromJson("{}").LearnUsage);
        Assert.Equal(AppearanceMode.System, AppSettings.FromJson("{\"appearance\":\"unknown\"}").Appearance);
        var settings = new AppSettings { LearnUsage = false, Appearance = AppearanceMode.Dark };
        var backup = SettingsBackup.FromJson(new SettingsBackup(settings, []).ToJson());
        Assert.Equal(AppearanceMode.Dark, backup.Settings.Appearance);
        Assert.False(backup.Settings.LearnUsage);
        Assert.Equal("外观与常用功能", Assert.Single(BackupPreview.Compare(backup, new(), []).Settings).Title);
    }
}
