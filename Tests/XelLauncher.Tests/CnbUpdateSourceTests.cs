using System.Security.Cryptography;
using System.Text.Json;
using XelLauncher.Helpers;

namespace XelLauncher.Tests;

public sealed class CnbUpdateSourceTests
{
    [Fact]
    public void DefaultSourceRespectsChannelAndSavedChoices()
    {
        var expected = LauncherUpdates.IncludePrereleases ? "github" : "cnb";
        Assert.Equal(expected, new XelLauncher.Models.AppConfig().UpdateDownloadSource);
        foreach (var value in new[] { null, "", "invalid", "cnb" })
            Assert.Equal(expected, UpdateHelper.NormalizeDownloadSource(value));
        Assert.Equal("github", UpdateHelper.NormalizeDownloadSource("GitHub"));
        Assert.Equal("netdisk", UpdateHelper.NormalizeDownloadSource("netdisk"));
    }

    private static readonly string Hash = new('A', 64);

    private static (CnbUpdateSource Source, byte[] Index) Fixture(string package = "XelLauncher",
        string file = "XelLauncher-0.3.7-full.nupkg", string version = "0.3.7", long size = 42)
    {
        var index = JsonSerializer.SerializeToUtf8Bytes(new
        {
            Assets = new[] { new { PackageId = package, Version = version, Type = "Full",
                FileName = file, Size = size, SHA256 = Hash } }
        });
        var json = JsonSerializer.Serialize(new
        {
            schema = 1, product = "XelLauncher", version = "0.3.7", releaseNotes = "Test",
            assets = new
            {
                setup = new { fileName = "XelLauncher-0.3.7-Setup.exe", size = 12, sha256 = Hash,
                    cnbUrl = "https://invalid.example/setup" },
                portable = new { fileName = "XelLauncher.v0.3.7-Portable.zip", size = 13, sha256 = Hash },
                full = new { fileName = file, size = 42, sha256 = Hash },
                index = new { fileName = "releases.win.json", size = index.Length,
                    sha256 = Convert.ToHexString(SHA256.HashData(index)) }
            }
        });
        return (new CnbUpdateSource(json), index);
    }

    [Fact]
    public void UsesPinnedRepositoryAndChecksIndex()
    {
        var (source, index) = Fixture();
        Assert.Equal("https://cnb.cool/Tinch.bit/Xel-Launcher/-/releases/download/v0.3.7/XelLauncher-0.3.7-Setup.exe",
            source.Info.SetupDownloadUrl);
        Assert.Equal(Hash, source.InstallerHash(true));
        Assert.Equal("XelLauncher-0.3.7-full.nupkg", Assert.Single(source.ParseFeed(index).Assets).FileName);
        index[0] ^= 1;
        Assert.Throws<InvalidDataException>(() => source.ParseFeed(index));
    }

    [Fact]
    public void RejectsMismatchedPackages()
    {
        foreach (var (source, index) in new[] { Fixture(package: "XelLauncherBeta"),
                     Fixture(file: "../other.nupkg"), Fixture(version: "0.4.0"), Fixture(size: 43) })
            Assert.Throws<InvalidDataException>(() => source.ParseFeed(index));
    }

    [Fact]
    public void SwitchingSourcesIgnoresCachedReleaseFromOtherHost()
    {
        var cfg = new XelLauncher.Models.AppConfig
        {
            UpdateDownloadSource = "cnb",
            UpdateState = new() { LatestVersion = "0.3.7", HasUpdate = true,
                ReleasePageUrl = "https://github.com/lTinchl/Xel-Launcher/releases/tag/v0.3.7" }
        };
        Assert.False(UpdateHelper.ShouldShowCachedUpdate(cfg, "0.3.6"));
        cfg.UpdateState.ReleasePageUrl = Fixture().Source.Info.ReleasePageUrl;
        Assert.True(UpdateHelper.ShouldShowCachedUpdate(cfg, "0.3.6"));
        cfg.UpdateDownloadSource = "github";
        Assert.False(UpdateHelper.ShouldShowCachedUpdate(cfg, "0.3.6"));
    }

    [Fact]
    public void ReadsOnlyTheMatchingMirrorPublicationTime()
    {
        const string page = """
            <script id="__NEXT_DATA__" type="application/json" nonce="test">
            {"props":{"pageProps":{"tagName":"v0.3.6","releasesDetailData":{
              "release":{"createdAt":"2026-12-24T00:00:00Z","publishedAt":"2026-12-25T02:38:54Z"}
            }}}}
            </script>
            """;
        Assert.Equal(DateTimeOffset.Parse("2026-12-25T02:38:54Z"), CnbUpdateSource.ReadMirrorDate(page, "0.3.6"));
        Assert.Null(CnbUpdateSource.ReadMirrorDate(page, "0.3.7"));
        Assert.Null(CnbUpdateSource.ReadMirrorDate("<html></html>", "0.3.6"));
    }

    [Fact]
    public async Task PublicManifestCanBeReadAnonymously()
    {
        if (Environment.GetEnvironmentVariable("XEL_TEST_CNB") != "1") return;
        var source = await CnbUpdateSource.LatestAsync(includeDate: true);
        Assert.NotNull(source.Info.PublishedAt);
        Assert.StartsWith("https://cnb.cool/Tinch.bit/Xel-Launcher/", source.Info.PortableDownloadUrl);
        Assert.Equal(64, source.InstallerHash(false).Length);
        if (Version.Parse(source.Info.LatestVersion) >= new Version(0, 3, 7))
            Assert.NotEmpty((await source.GetReleaseFeed(null, "XelLauncher", "win", null, null)).Assets);
    }
}
