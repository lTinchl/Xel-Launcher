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
        Write("current/Resources/PayloadDefaults/A/obsolete.bin");
        Write("current/Resources/PayloadDefaults/B/client.bin");
        Write("current/Resources/PayloadDefaults/.state/B.json");
        paths.Initialize();
        Assert.Equal("new", File.ReadAllText(At("Data/logs/app.log")));
        Assert.Equal("old", File.ReadAllText(At("Data/load/.state/A.json")));
        Assert.True(File.Exists(At("Data/load/A/client.bin")));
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
    public void PublishedDefaultsIncludeEveryPayloadAndState()
    {
        // The large load/ directory is supplied by the release environment, not tracked by Git.
        if (Environment.GetEnvironmentVariable("XEL_TEST_FULL_MIGRATION") != "1") return;
        var seed = Path.Combine(AppContext.BaseDirectory, "Resources", "PayloadDefaults");
        foreach (var profile in GameChannelCatalog.ServerPayloadProfiles)
            Assert.True(Directory.Exists(Path.Combine(seed, profile.PayloadDirectoryName)), profile.IconName);

        var paths = Layout();
        var files = Directory.GetFiles(seed, "*", SearchOption.AllDirectories);
        Assert.NotEmpty(files);
        foreach (var file in files)
        {
            var copy = Path.Combine(paths.ResourcesDir, "PayloadDefaults", Path.GetRelativePath(seed, file));
            Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
            File.Copy(file, copy);
        }
        paths.Initialize();
        foreach (var file in files)
        {
            var dest = Path.Combine(paths.PayloadDir, Path.GetRelativePath(seed, file));
            Assert.Equal(new FileInfo(file).Length, new FileInfo(dest).Length);
        }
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

    public void Dispose() => Directory.Delete(root, true);
}
