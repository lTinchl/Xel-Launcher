using Xunit;
using XelLauncher.Helpers;

namespace XelLauncher.Tests;

public sealed class AppPathsTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("xel-paths-").FullName;
    string At(string relative) => Path.GetFullPath(Path.Combine(root, relative));

    void Write(string relative, string text = "old")
    {
        Directory.CreateDirectory(Path.GetDirectoryName(At(relative))!);
        File.WriteAllText(At(relative), text);
    }

    AppPaths Layout()
    {
        Write("current/sq.version");
        Write("Update.exe");
        Write("XelLauncher.exe");
        return new AppPaths(At("current"), At("config"));
    }

    [Fact]
    public void StableEntryRequiresCompleteLayout()
    {
        Write("current/sq.version");
        Assert.Equal(At("current"), new AppPaths(At("current"), At("config")).InstallDir);
        var paths = Layout();
        Assert.Equal(root, paths.InstallDir);
        Assert.True(paths.NeedsStartupRefresh($"\"{At("current/XelLauncher.exe")}\" --skyland-auto-sign", " --skyland-auto-sign"));
        Assert.False(paths.NeedsStartupRefresh(At("other/XelLauncher.exe"), ""));
        Assert.Equal(At("XelLauncher.exe"), paths.EntryPoint);
        Assert.Equal(At("current/Lib"), paths.LibraryDir);
        Assert.Equal(At("Data/load"), paths.PayloadDir);
        Assert.Equal(At("Data/img"), paths.ImageDir);
        Assert.Equal(At("Data/logs"), paths.LogDir);
    }

    [Fact]
    public void PreservesExistingDataAndDoesNotResurrectDeletedFiles()
    {
        var paths = Layout();
        Write("img/封面.png");
        Write("logs/app.log");
        Write("Data/logs/app.log", "new");
        Write("load/A/client.bin");
        Write("load/.state/A.json");
        Write("Data/load/B/client.bin");
        Write("Data/load/.state/B.json");
        paths.Initialize();
        Assert.Equal("new", File.ReadAllText(At("Data/logs/app.log")));
        Assert.False(File.Exists(At("Data/load/.state/A.json")));
        Assert.False(File.Exists(At("Data/load/A/client.bin")));
        Assert.True(File.Exists(At("load/A/client.bin")));
        Assert.False(File.Exists(At("logs/app.log")));
        Assert.False(File.Exists(At("Data/load/A/obsolete.bin")));
        Assert.True(File.Exists(At("Data/load/B/client.bin")));
        Assert.True(File.Exists(At("Data/load/.state/B.json")));
        Assert.True(File.Exists(At("Data/img/封面.png")));
        File.Delete(At("Data/img/封面.png"));
        paths.Initialize();
        Assert.False(File.Exists(At("Data/img/封面.png")));
        Assert.True(File.Exists(At("img/封面.png")));
    }

    [Fact]
    public void CleansOnlyVerifiedLegacyFilesAfterPreviousMigration()
    {
        var paths = Layout();
        Write("Data/.migration-v1");
        const string image = "img/Arknights/2026-08-18/png/170103-client-cover-3df807b05da7f1d8-c47022134fd8eaf2.png";
        foreach (string name in new[] { image, "load/ArkOfficial/hgsdk.dll", "logs/app.log" })
        {
            Write(name);
            Write("Data/" + name);
        }
        Write("current/Resources/PayloadDefaults/ArkOfficial/hgsdk.dll");
        Write("Resources/Icon/game.ico");
        Write("current/Resources/Icon/game.ico");
        Write("Lib/7z.dll");
        Write("current/Lib/7z.dll", "new");
        Write("load/ArkOfficial/custom.dll");
        Write("Data/load/ArkOfficial/custom.dll");
        Write("load/EndPlay/manifest.xml");
        Write("config/config.json");
        paths.Initialize();
        foreach (string name in new[] { image, "load/ArkOfficial/hgsdk.dll", "logs/app.log" })
        {
            Assert.False(File.Exists(At(name)));
            Assert.Equal("old", File.ReadAllText(At("Data/" + name)));
        }
        Assert.False(Directory.Exists(At("current/Resources/PayloadDefaults")));
        Assert.False(Directory.Exists(At("Resources")));
        Assert.False(Directory.Exists(At("img")));
        Assert.True(File.Exists(At("current/Resources/Icon/game.ico")));
        Assert.True(File.Exists(At("load/ArkOfficial/custom.dll")));
        Assert.False(File.Exists(At("load/EndPlay/manifest.xml")));
        Assert.Equal("old", File.ReadAllText(At("Lib/7z.dll")));
        Assert.Equal("new", File.ReadAllText(At("current/Lib/7z.dll")));
        Assert.Equal("old", File.ReadAllText(At("config/config.json")));
        Write("logs/app.log");
        paths.Initialize();
        Assert.True(File.Exists(At("logs/app.log")));
    }

    [Fact]
    public void LockedDuplicateRetriesWithoutBlockingStartup()
    {
        var paths = Layout();
        Write("Data/.migration-v1");
        Write("Lib/7z.dll");
        Write("current/Lib/7z.dll");
        using (File.Open(At("Lib/7z.dll"), FileMode.Open, FileAccess.Read, FileShare.None))
            paths.Initialize();
        Assert.False(File.Exists(At("Data/.cleanup-v2")));
        paths.Initialize();
        Assert.False(Directory.Exists(At("Lib")));
        Assert.True(File.Exists(At("current/Lib/7z.dll")));
    }

    [Fact]
    public void RemovesOldBilibiliLocalesAndLogsEvenAfterFirstCleanup()
    {
        var paths = Layout();
        Write("Data/.migration-v1");
        Write("Data/.cleanup-v1");
        Write("logs/app.log");
        Write("Data/logs/app.log", "active");
        foreach (var channel in new[] { "ArkBilibili", "EndBilibili" })
        {
            string file = $"load/{channel}/BLPlatform64/BLWebBrowser/locales/es-419.pak";
            Write(file);
            Write("Data/" + file, "new");
        }
        paths.Initialize();
        Assert.False(Directory.Exists(At("load")));
        Assert.False(Directory.Exists(At("logs")));
        Assert.Equal("active", File.ReadAllText(At("Data/logs/app.log")));
        foreach (var channel in new[] { "ArkBilibili", "EndBilibili" })
            Assert.Equal("new", File.ReadAllText(At($"Data/load/{channel}/BLPlatform64/BLWebBrowser/locales/es-419.pak")));
    }

    [Fact]
    public void RetriesAfterLockedSourceWithoutPublishingIncompleteFile()
    {
        var paths = new AppPaths(root, At("config"));
        Write("load/A/file");
        using (File.Open(At("load/A/file"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Assert.ThrowsAny<IOException>(paths.Initialize);
        Assert.False(File.Exists(At("Data/load/A/file")));
        paths.Initialize();
        Assert.Equal("old", File.ReadAllText(At("Data/load/A/file")));
    }

    [Fact]
    public void InitialInstallUsesDataWithoutCopyingProfilesIntoCurrent()
    {
        var paths = Layout();
        Write("Data/load/EndGlobal/gfsdk.dll", "installed");
        Write("Data/load/EndSteam/steam_api64.dll", "installed");
        paths.Initialize();
        Assert.Equal("installed", File.ReadAllText(At("Data/load/EndGlobal/gfsdk.dll")));
        Assert.Equal("installed", File.ReadAllText(At("Data/load/EndSteam/steam_api64.dll")));
        Assert.False(Directory.Exists(At("current/EndSteam")));
        Assert.False(Directory.Exists(At("current/Data")));
    }

    [Fact]
    public void ProtectsLauncherAndDataButAllowsSiblingGameDirectories()
    {
        var paths = Layout();
        foreach (var name in new[] { ".", "..", "current", "Data/load", "packages", "config/AccountBackups" })
            Assert.True(paths.IsProtected(At(name)));
        Assert.False(paths.IsProtected(At("DataGames")));
        Assert.False(paths.IsProtected(At("Games/Arknights")));
    }

    [Fact]
    public void UpdatingInPlaceLeavesTheExistingProfileUntouched()
    {
        Write("profile/config.json");
        Write("profile/playtime.json");
        Write("profile/AccountBackups/user/data");
        Write("profile/GameCovers/game/icon");
        var paths = new AppPaths(At("install"), At("profile"));
        using (File.Open(At("profile/config.json"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            paths.Initialize();
        Assert.False(Directory.Exists(At("profile/Config")));
        Assert.False(Directory.Exists(At("install/Data/GameCovers")));
        Assert.Equal("old", File.ReadAllText(At("profile/config.json")));
        Assert.Equal("old", File.ReadAllText(At("profile/playtime.json")));
        Assert.Equal("old", File.ReadAllText(At("profile/AccountBackups/user/data")));
    }

    [Fact]
    public void SteamUsesCurrentReleaseEvenAfterInitialMigration()
    {
        var paths = Layout();
        Write("Data/.migration-v1");
        Write("Data/load/EndSteam/steam_appid.txt");
        Write("Data/load/EndSteam/obsolete.dll");
        Write("Data/load/EndGlobal/gfsdk.dll", "online");
        Write("current/EndSteam/steam_appid.txt", "new");
        Write("current/EndSteam/steam_api64.dll");
        paths.Initialize();
        Assert.Equal("new", File.ReadAllText(At("Data/load/EndSteam/steam_appid.txt")));
        Assert.False(File.Exists(At("Data/load/EndSteam/obsolete.dll")));
        Assert.False(Directory.Exists(At("current/EndSteam")));
        paths.Initialize();
        Assert.Equal("online", File.ReadAllText(At("Data/load/EndGlobal/gfsdk.dll")));
        Assert.DoesNotContain(ServerPayloadUpdater.Profiles, p => p.IconName == "SteamEndfield");
    }

    [Fact]
    public void BetaChannelSkipsStableDraftAndUnrelatedReleases()
    {
        using var doc = System.Text.Json.JsonDocument.Parse("""
            [
              {"prerelease":false,"draft":false,"assets":[{"name":"releases.beta.json"}]},
              {"prerelease":true,"draft":true,"assets":[{"name":"releases.beta.json"}]},
              {"prerelease":true,"draft":false,"assets":[{"name":"releases.win.json"}]},
              {"prerelease":true,"draft":false,"tag_name":"v0.3.7-beta.1","assets":[{"name":"releases.beta.json"}]}
            ]
            """);
        Assert.True(UpdateHelper.TryFindBeta(doc.RootElement, out var match));
        Assert.Equal("v0.3.7-beta.1", match.GetProperty("tag_name").GetString());
    }

    [Theory]
    [InlineData("app-full.nupkg", 123, true)]
    [InlineData("app-full.nupkg", 122, false)]
    [InlineData("missing.nupkg", 123, false)]
    [InlineData("Setup.exe", 123, false)]
    [InlineData("empty.nupkg", 0, false)]
    public void ManagedUpdatesRequireTheIndexedPackage(string name, long size, bool expected)
    {
        using var assets = System.Text.Json.JsonDocument.Parse("""
            [{"name":"Setup.exe","size":123},{"name":"app-full.nupkg","size":123},{"name":"empty.nupkg","size":0}]
            """);
        Assert.Equal(expected, UpdateHelper.HasPackage(assets.RootElement, name, size));
    }

    [Fact]
    public void IncompleteSteamReleaseKeepsWorkingFiles()
    {
        var paths = Layout();
        Write("Data/load/EndSteam/steam_appid.txt");
        Write("current/EndSteam/steam_appid.txt", "new");
        Assert.Throws<IOException>(paths.Initialize);
        Assert.Equal("old", File.ReadAllText(At("Data/load/EndSteam/steam_appid.txt")));
        Write("current/EndSteam/steam_api64.dll");
        paths.Initialize();
        Assert.Equal("new", File.ReadAllText(At("Data/load/EndSteam/steam_appid.txt")));
    }

    public void Dispose() => Directory.Delete(root, true);
}
