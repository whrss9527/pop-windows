using System.IO.Compression;
using Pop.Core;

namespace Pop.Core.Tests;

public class SemVersionTests
{
    [Theory]
    [InlineData("0.1.0", "0.1.1")]
    [InlineData("0.1.9", "0.2.0")]
    [InlineData("v0.9.0", "1.0.0")]
    [InlineData("0.2.0-beta.1", "0.2.0")]
    [InlineData("0.2.0-beta.1", "0.2.0-beta.2")]
    [InlineData("0.2.0-beta.2", "0.2.0-beta.10")]
    [InlineData("0.2.0-alpha", "0.2.0-beta")]
    [InlineData("0.2.0-beta", "0.2.0-beta.1")]
    public void Ordering(string older, string newer)
    {
        Assert.True(SemVersion.Parse(older) < SemVersion.Parse(newer));
        Assert.True(SemVersion.Parse(newer) > SemVersion.Parse(older));
    }

    [Theory]
    [InlineData("0.1.0.0", "0.1.0")]
    [InlineData("v1.2.3", "1.2.3")]
    [InlineData("1.2.3+abc", "1.2.3")]
    [InlineData("1.2", "1.2.0")]
    public void Normalizes(string text, string expected)
    {
        Assert.Equal(expected, SemVersion.Parse(text).ToString());
    }

    [Theory]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("1.x.0")]
    [InlineData("1.0.0-")]
    [InlineData("-1.0.0")]
    public void RejectsGarbage(string text)
    {
        Assert.False(SemVersion.TryParse(text, out _));
    }
}

public class ReleaseFeedTests
{
    private static string Release(string tag, bool prerelease = false, bool draft = false, bool withAssets = true)
    {
        var v = tag.TrimStart('v');
        var assets = withAssets
            ? $$"""[{"name":"Pop-{{v}}-win-x64.zip","browser_download_url":"https://x/{{v}}.zip"},{"name":"SHA256SUMS.txt","browser_download_url":"https://x/{{v}}.sums"}]"""
            : "[]";
        return $$"""{"tag_name":"{{tag}}","draft":{{(draft ? "true" : "false")}},"prerelease":{{(prerelease ? "true" : "false")}},"body":"说明","assets":{{assets}}}""";
    }

    [Fact]
    public void PicksNewestStable()
    {
        var json = $"[{Release("v0.3.0-beta.1", prerelease: true)},{Release("v0.2.0")},{Release("v0.1.1")},{Release("v0.1.0")}]";
        var releases = ReleaseFeed.Parse(json);
        var pick = ReleaseFeed.PickUpdate(releases, SemVersion.Parse("0.1.0"), includePrerelease: false);
        Assert.NotNull(pick);
        Assert.Equal("0.2.0", pick.Version.ToString());
        Assert.Equal("https://x/0.2.0.zip", pick.PackageUrl);
        Assert.Equal("https://x/0.2.0.sums", pick.ChecksumsUrl);
        Assert.Equal("Pop-0.2.0-win-x64.zip", pick.PackageName);
        Assert.Equal("说明", pick.Notes);
    }

    [Fact]
    public void PrereleaseWhenOptedIn()
    {
        var json = $"[{Release("v0.3.0-beta.1", prerelease: true)},{Release("v0.2.0")}]";
        var pick = ReleaseFeed.PickUpdate(ReleaseFeed.Parse(json), SemVersion.Parse("0.2.0"), includePrerelease: true);
        Assert.Equal("0.3.0-beta.1", pick?.Version.ToString());
        Assert.Null(ReleaseFeed.PickUpdate(ReleaseFeed.Parse(json), SemVersion.Parse("0.2.0"), includePrerelease: false));
    }

    [Fact]
    public void SkipsDraftsAndReleasesWithoutAssets()
    {
        var json = $"[{Release("v0.4.0", draft: true)},{Release("v0.3.0", withAssets: false)},{Release("nightly")},{Release("v0.2.0")}]";
        var releases = ReleaseFeed.Parse(json);
        Assert.Single(releases);
        Assert.Equal("0.2.0", releases[0].Version.ToString());
    }

    [Fact]
    public void NoUpdateWhenCurrentIsNewest()
    {
        var json = $"[{Release("v0.1.0")}]";
        Assert.Null(ReleaseFeed.PickUpdate(ReleaseFeed.Parse(json), SemVersion.Parse("0.1.0"), true));
        Assert.Empty(ReleaseFeed.Parse("{\"message\":\"rate limited\"}"));
    }

    [Theory]
    [InlineData(ReleasePackage.Portable, "Pop-0.2.0-win-x64.zip")]
    [InlineData(ReleasePackage.Lightweight, "Pop-0.2.0-win-x64-lightweight.zip")]
    public void UpdatesKeepTheInstalledPackage(ReleasePackage package, string expected)
    {
        const string json = """
            [{"tag_name":"v0.2.0","assets":[
            {"name":"Pop-0.2.0-win-x64.zip","browser_download_url":"https://x/portable.zip"},
            {"name":"Pop-0.2.0-win-x64-lightweight.zip","browser_download_url":"https://x/lightweight.zip"},
            {"name":"SHA256SUMS.txt","browser_download_url":"https://x/sums"}]}]
            """;
        var release = Assert.Single(ReleaseFeed.Parse(json, package));
        Assert.Equal(expected, release.PackageName);
        Assert.Equal(package == ReleasePackage.Lightweight ? "https://x/lightweight.zip" : "https://x/portable.zip", release.PackageUrl);
    }

    [Fact]
    public void MissingLightweightPackageDoesNotSwitchToPortable()
    {
        Assert.Empty(ReleaseFeed.Parse($"[{Release("v0.2.0")}]", ReleasePackage.Lightweight));
        Assert.Equal("Pop-0.3.0-beta.1-win-x64-lightweight.zip",
            ReleaseFeed.PackageName(SemVersion.Parse("0.3.0-beta.1"), ReleasePackage.Lightweight));
    }
}

public sealed class UpdatePackageTests : IDisposable
{
    private readonly string dir = Path.Combine(Path.GetTempPath(), "pop-tests-" + Guid.NewGuid().ToString("N"));

    public UpdatePackageTests() => Directory.CreateDirectory(dir);
    public void Dispose() => Directory.Delete(dir, recursive: true);

    private string MakeZip(string name, params (string Entry, string Content)[] files)
    {
        var path = Path.Combine(dir, name);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (entry, content) in files)
        {
            using var w = new StreamWriter(zip.CreateEntry(entry).Open());
            w.Write(content);
        }
        return path;
    }

    [Fact]
    public void ChecksumParsing()
    {
        var hash = new string('a', 64);
        var sums = Checksums.Parse($"{hash}  Pop-0.1.0-win-x64.zip\r\n{new string('B', 64)} *other.zip\n# 注释\nbroken line\n");
        Assert.Equal(2, sums.Count);
        Assert.True(Checksums.Matches(sums, "Pop-0.1.0-win-x64.zip", hash.ToUpperInvariant()));
        Assert.Equal(new string('b', 64), sums["other.zip"]);
        Assert.False(Checksums.Matches(sums, "missing.zip", hash));
    }

    [Fact]
    public void PreparesVerifiedPackage()
    {
        var zip = MakeZip("Pop-0.2.0-win-x64.zip", ("Pop.exe", "new"), ("README.txt", "hi"));
        var sums = $"{Checksums.Sha256File(zip)}  Pop-0.2.0-win-x64.zip\n";
        var exe = UpdatePackage.Prepare(zip, "Pop-0.2.0-win-x64.zip", sums, Path.Combine(dir, "staging"));
        Assert.Equal("new", File.ReadAllText(exe));
    }

    [Fact]
    public void RejectsWrongChecksum()
    {
        var zip = MakeZip("Pop-0.2.0-win-x64.zip", ("Pop.exe", "new"));
        var sums = $"{new string('0', 64)}  Pop-0.2.0-win-x64.zip\n";
        var e = Assert.Throws<UpdateException>(() => UpdatePackage.Prepare(zip, "Pop-0.2.0-win-x64.zip", sums, Path.Combine(dir, "staging")));
        Assert.Contains("校验和不对", e.Message);
        Assert.False(Directory.Exists(Path.Combine(dir, "staging")));
    }

    [Fact]
    public void RejectsMissingChecksumAndMissingExe()
    {
        var zip = MakeZip("Pop-0.2.0-win-x64.zip", ("other.exe", "x"));
        Assert.Throws<UpdateException>(() => UpdatePackage.Prepare(zip, "Pop-0.2.0-win-x64.zip", "", Path.Combine(dir, "s1")));
        var sums = $"{Checksums.Sha256File(zip)}  Pop-0.2.0-win-x64.zip\n";
        var e = Assert.Throws<UpdateException>(() => UpdatePackage.Prepare(zip, "Pop-0.2.0-win-x64.zip", sums, Path.Combine(dir, "s2")));
        Assert.Contains("Pop.exe", e.Message);
    }

    [Fact]
    public void RejectsPathTraversal()
    {
        var zip = MakeZip("Pop-0.2.0-win-x64.zip", ("../evil.txt", "x"), ("Pop.exe", "new"));
        var sums = $"{Checksums.Sha256File(zip)}  Pop-0.2.0-win-x64.zip\n";
        Assert.Throws<UpdateException>(() => UpdatePackage.Prepare(zip, "Pop-0.2.0-win-x64.zip", sums, Path.Combine(dir, "staging")));
        Assert.False(File.Exists(Path.Combine(dir, "evil.txt")));
    }

    [Fact]
    public void SwapReplacesAndKeepsOld()
    {
        var current = Path.Combine(dir, "Pop.exe");
        var fresh = Path.Combine(dir, "new.exe");
        File.WriteAllText(current, "old");
        File.WriteAllText(fresh, "new");
        File.WriteAllText(ExecutableSwap.OldPath(current), "older leftover");
        ExecutableSwap.Swap(current, fresh);
        Assert.Equal("new", File.ReadAllText(current));
        Assert.Equal("old", File.ReadAllText(ExecutableSwap.OldPath(current)));
        Assert.True(ExecutableSwap.CleanUp(current));
        Assert.False(File.Exists(ExecutableSwap.OldPath(current)));
    }

    [Fact]
    public void SwapPreservesCurrentWhenNewFileIsMissing()
    {
        var current = Path.Combine(dir, "Pop.exe");
        File.WriteAllText(current, "old");
        Assert.Throws<UpdateException>(() => ExecutableSwap.Swap(current, Path.Combine(dir, "missing.exe")));
        Assert.Equal("old", File.ReadAllText(current));
        Assert.False(File.Exists(ExecutableSwap.OldPath(current)));
    }

    [Fact]
    public async Task InvalidSourcePreservesInstalledAndPreviousVersion()
    {
        var current = Path.Combine(dir, "Pop.exe");
        var old = ExecutableSwap.OldPath(current);
        File.WriteAllText(current, "installed");
        File.WriteAllText(old, "previous");
        await Assert.ThrowsAsync<UpdateException>(() => ExecutableSwap.SwapAsync(current, Path.Combine(dir, "missing.exe")));
        Assert.Equal("installed", File.ReadAllText(current));
        Assert.Equal("previous", File.ReadAllText(old));
        Assert.Empty(Directory.EnumerateFiles(dir, ".pop-update-*.new"));
    }

    [WindowsFact]
    public async Task SwapWaitsForTemporaryInstalledFileLockWithoutBlockingCaller()
    {
        var current = Path.Combine(dir, "Pop.exe");
        var fresh = Path.Combine(dir, "new.exe");
        File.WriteAllText(current, "old"); File.WriteAllText(fresh, "new");
        using var locked = new FileStream(current, FileMode.Open, FileAccess.Read, FileShare.Read);
        var swap = ExecutableSwap.SwapAsync(current, fresh);
        Assert.False(swap.IsCompleted);
        Assert.Equal("old", File.ReadAllText(current));
        locked.Dispose();
        await swap.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("new", File.ReadAllText(current));
        Assert.Equal("old", File.ReadAllText(ExecutableSwap.OldPath(current)));
        Assert.Empty(Directory.EnumerateFiles(dir, ".pop-update-*.new"));
    }

    [WindowsFact]
    public async Task SwapWaitsForSourceLock()
    {
        var current = Path.Combine(dir, "Pop.exe");
        var fresh = Path.Combine(dir, "new.exe");
        var old = ExecutableSwap.OldPath(current);
        File.WriteAllText(current, "installed"); File.WriteAllText(fresh, "new"); File.WriteAllText(old, "previous");
        using var sourceLock = new FileStream(fresh, FileMode.Open, FileAccess.Read, FileShare.None);
        var swap = ExecutableSwap.SwapAsync(current, fresh);
        Assert.False(swap.IsCompleted);
        sourceLock.Dispose();
        Assert.Equal("installed", File.ReadAllText(current));
        await swap.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("new", File.ReadAllText(current));
        Assert.Equal("installed", File.ReadAllText(old));
        Assert.Empty(Directory.EnumerateFiles(dir, ".pop-update-*.new"));
    }

    [WindowsFact]
    public async Task SwapWaitsForPreviousVersionLock()
    {
        var current = Path.Combine(dir, "Pop.exe");
        var fresh = Path.Combine(dir, "new.exe");
        var old = ExecutableSwap.OldPath(current);
        File.WriteAllText(current, "installed"); File.WriteAllText(fresh, "new"); File.WriteAllText(old, "previous");
        using var oldLock = new FileStream(old, FileMode.Open, FileAccess.Read, FileShare.Read);
        var swap = ExecutableSwap.SwapAsync(current, fresh);
        Assert.False(swap.IsCompleted);
        Assert.Equal("installed", File.ReadAllText(current));
        oldLock.Dispose();
        await swap.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("new", File.ReadAllText(current));
        Assert.Equal("installed", File.ReadAllText(old));
        Assert.Empty(Directory.EnumerateFiles(dir, ".pop-update-*.new"));
    }

    [WindowsFact]
    public async Task PersistentLockStopsWithOriginalStillRunnable()
    {
        var current = Path.Combine(dir, "Pop.exe");
        var fresh = Path.Combine(dir, "new.exe");
        File.WriteAllText(current, "old"); File.WriteAllText(fresh, "new");
        using var locked = new FileStream(current, FileMode.Open, FileAccess.Read, FileShare.Read);
        var error = await Assert.ThrowsAsync<UpdateException>(() =>
            ExecutableSwap.SwapAsync(current, fresh).WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Contains("稍后重试", error.Message);
        Assert.Equal("old", File.ReadAllText(current));
        Assert.Equal("new", File.ReadAllText(fresh));
        Assert.False(File.Exists(ExecutableSwap.OldPath(current)));
        Assert.Empty(Directory.EnumerateFiles(dir, ".pop-update-*.new"));
    }

    [Theory]
    [InlineData(ReleasePackage.Portable)]
    [InlineData(ReleasePackage.Lightweight)]
    public async Task ClientReadsLocalFeed(ReleasePackage package)
    {
        var packageName = ReleaseFeed.PackageName(SemVersion.Parse("0.2.0"), package);
        var zip = MakeZip(packageName, ("Pop.exe", "new"));
        var sumsPath = Path.Combine(dir, "SHA256SUMS.txt");
        File.WriteAllText(sumsPath, $"{Checksums.Sha256File(zip)}  {packageName}\n");
        var feed = Path.Combine(dir, "feed.json");
        var zipUrl = new Uri(zip).AbsoluteUri;
        var sumsUrl = new Uri(sumsPath).AbsoluteUri;
        File.WriteAllText(feed, $$"""[{"tag_name":"v0.2.0","assets":[{"name":"{{packageName}}","browser_download_url":"{{zipUrl}}"},{"name":"SHA256SUMS.txt","browser_download_url":"{{sumsUrl}}"}]}]""");

        using var http = new HttpClient();
        var client = new UpdateClient(http, package);
        var release = await client.CheckAsync(feed, SemVersion.Parse("0.1.0"), false, CancellationToken.None);
        Assert.NotNull(release);
        var exe = await client.DownloadAndPrepareAsync(release, Path.Combine(dir, "work"), null, CancellationToken.None);
        Assert.Equal("new", File.ReadAllText(exe));
    }
}

public class UpdateNotesTests
{
    [Fact]
    public void UpdatesMatchChannelAndPreserveAllIntermediateNotesOnce()
    {
        ReleaseInfo Release(string tag) => new(SemVersion.Parse(tag), tag, "- 新功能\r\n\r\n## 安装\r\n下载", tag.Contains("beta"), "", "", "");
        var feed = new[] { Release("0.23.2"), Release("0.24.1-beta.1"), Release("0.23.1"), Release("0.24.0"), Release("0.24.0") };
        var current = SemVersion.Parse("0.23.1");
        var stable = ReleaseFeed.Updates(feed, current, false);
        Assert.Equal(["0.24.0", "0.23.2"], stable.Select(r => r.Tag));
        Assert.Equal("•  新功能", stable[0].Changes);
        Assert.Equal(ReleaseFeed.PickUpdate(feed, current, false), stable[0]);
        Assert.Equal("0.24.1-beta.1", ReleaseFeed.Updates(feed, current, true)[0].Tag);
    }
}
