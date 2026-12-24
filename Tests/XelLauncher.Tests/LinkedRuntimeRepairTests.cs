using System.Security.Cryptography;
using System.Text.Json;
using XelLauncher.Helpers;
using static XelLauncher.Helpers.LinkedRuntimeService;

namespace XelLauncher.Tests;

public sealed class LinkedRuntimeRepairTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("xel-links-").FullName;
    private readonly RuntimeMarker marker = new();
    private const string ListName = "persistent_res_list.json";
    private const string HotName = "hot_update_list.json";
    private string Bundles(string channel) =>
        Path.Combine(root, channel, "Arknights_Data", "PersistentData", "Bundles");
    private string Bundle(string channel) => Path.Combine(Bundles(channel), "a.ab");
    private static string Hash(byte value) => Convert.ToHexString(MD5.HashData(new[] { value }));

    private void Seed(string channel, int version, byte value)
    {
        Directory.CreateDirectory(Bundles(channel));
        File.WriteAllBytes(Bundle(channel), new[] { value });
        var json = JsonSerializer.Serialize(new
        {
            manifestVersion = $"V{version:D3}",
            abInfos = new[] { new { name = "a.ab", abSize = 1, md5 = Hash(value) } }
        });
        foreach (var name in new[] { HotName, ListName })
            File.WriteAllText(Path.Combine(Bundles(channel), name), json);
    }

    private Task<ReconcileCounters> Repair(bool dryRun = false, bool full = false,
        CancellationToken token = default) =>
        RepairPersistentResourcesAsync(Path.Combine(root, "base"), Path.Combine(root, "channel"),
            marker, dryRun, full, token);

    [Theory]
    [InlineData(80, 79, 80)]
    [InlineData(79, 80, 80)]
    [InlineData(100, 99, 100)]
    public async Task KeepNewestCompleteVersion(byte source, byte channel, byte expected)
    {
        Seed("base", source, source);
        Seed("channel", channel, channel);
        var extra = Path.Combine(Bundles("channel"), "exclusive.ab");
        File.WriteAllText(extra, "local");
        await Repair();
        Assert.Equal(expected, File.ReadAllBytes(Bundle("channel")).Single());
        foreach (var name in new[] { HotName, ListName })
            Assert.Contains($"V{expected:D3}", File.ReadAllText(Path.Combine(Bundles("channel"), name)));
        Assert.Equal("local", File.ReadAllText(extra));
        Assert.Equal(0, (await Repair()).Changed);
    }

    [Fact]
    public async Task LegacyLinksBecomeIndependentEvenWithoutMarker()
    {
        Seed("base", 80, 1);
        Seed("channel", 80, 1);
        File.Delete(Bundle("channel"));
        Assert.True(WindowsHardLink.TryCreate(Bundle("channel"), Bundle("base"), out _));
        var other = Path.Combine(root, "other.ab");
        Assert.True(WindowsHardLink.TryCreate(other, Bundle("base"), out _));
        Assert.True((await Repair(dryRun: true)).Changed > 0);
        Assert.True(WindowsHardLink.AreSameFile(Bundle("base"), Bundle("channel")));
        await Repair();
        File.WriteAllBytes(Bundle("channel"), new byte[] { 2 });
        Assert.Equal(1, File.ReadAllBytes(Bundle("base")).Single());
        Assert.Equal(1, File.ReadAllBytes(other).Single());
    }

    [Fact]
    public async Task DetectSameSizeChangesAndForceVerificationWithPreservedTimestamp()
    {
        Seed("base", 80, 1);
        await Repair();
        var path = Bundle("channel");
        File.WriteAllBytes(path, new byte[] { 2 });
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddHours(-1));
        Assert.True((await Repair()).Changed > 0);
        var time = File.GetLastWriteTimeUtc(path);
        File.WriteAllBytes(path, new byte[] { 3 });
        File.SetLastWriteTimeUtc(path, time);
        Assert.Equal(0, (await Repair()).Changed);
        Assert.True((await Repair(full: true)).Changed > 0);
        Assert.Equal(1, File.ReadAllBytes(path).Single());
        Assert.Equal(0, (await Repair()).Changed);
    }

    [Fact]
    public async Task MissingFilesDryRunCancellationAndRetry()
    {
        Seed("base", 80, 1);
        Seed("channel", 79, 2);
        File.Delete(Bundle("channel"));
        Assert.True((await Repair(dryRun: true)).Changed > 0);
        Assert.False(File.Exists(Bundle("channel")));
        Assert.Empty(marker.Files);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Repair(token: new CancellationToken(true)));
        // Simulate interruption immediately before committing the persistent list.
        File.Copy(Path.Combine(Bundles("base"), HotName), Path.Combine(Bundles("channel"), HotName), true);
        await Repair();
        Assert.Equal(1, File.ReadAllBytes(Bundle("channel")).Single());
        Assert.Equal(0, (await Repair()).Changed);
    }

    [Fact]
    public async Task BadSourceCannotPublishNewManifest()
    {
        Seed("base", 80, 1);
        Seed("channel", 79, 2);
        File.WriteAllBytes(Bundle("base"), new byte[] { 3 });
        await Assert.ThrowsAsync<InvalidDataException>(() => Repair());
        Assert.Equal(2, File.ReadAllBytes(Bundle("channel")).Single());
        Assert.Contains("V079", File.ReadAllText(Path.Combine(Bundles("channel"), ListName)));
    }

    [Fact]
    public async Task ResumeFirstSeedOrRestoreMissingHotList()
    {
        Seed("base", 80, 1);
        Directory.CreateDirectory(Bundles("channel"));
        var hot = Path.Combine(Bundles("channel"), HotName);
        File.Copy(Path.Combine(Bundles("base"), HotName), hot);
        await Repair();
        Assert.True(File.Exists(Path.Combine(Bundles("channel"), ListName)));
        File.Delete(hot);
        await Repair();
        Assert.True(File.Exists(hot));
        Assert.Equal(0, (await Repair()).Changed);
    }

    [Fact]
    public async Task UnknownSamePathIsNeverOverwritten()
    {
        Seed("base", 80, 1);
        Directory.CreateDirectory(Bundles("channel"));
        File.WriteAllText(Bundle("channel"), "exclusive");
        await Assert.ThrowsAsync<InvalidDataException>(() => Repair());
        Assert.Equal("exclusive", File.ReadAllText(Bundle("channel")));
        Assert.False(File.Exists(Path.Combine(Bundles("channel"), ListName)));
    }

    [Fact]
    public async Task NewerMissingResourceCannotBeReplacedWithOlderBytes()
    {
        Seed("base", 79, 1);
        Seed("channel", 80, 2);
        File.Delete(Bundle("channel"));
        var exception = await Assert.ThrowsAsync<InvalidDataException>(() => Repair());
        Assert.Contains("a.ab", exception.Message);
        Assert.False(File.Exists(Bundle("channel")));
        Assert.Contains("V080", File.ReadAllText(Path.Combine(Bundles("channel"), ListName)));
    }

    [Fact]
    public async Task OldMarkerDoesNotProveContentWasVerified()
    {
        Seed("base", 80, 1);
        Seed("channel", 80, 1);
        File.WriteAllBytes(Bundle("channel"), new byte[] { 2 });
        var cached = new RuntimeFileRecord
        {
            Size = 1, Md5 = Hash(1),
            LastWriteTimeUtcTicks = File.GetLastWriteTimeUtc(Bundle("channel")).Ticks
        };
        Assert.False(await MatchesContentAsync(Bundle("channel"), 1, Hash(1), cached, false, default));
    }

    [Fact]
    public async Task FailedLinkReplacementPreservesFileAndSuccessfulRetryBacksItUp()
    {
        Seed("channel", 80, 2);
        var path = Bundle("channel");
        Assert.Throws<IOException>(() => ReplaceHardLinkAtomic(path, Bundle("base"), true));
        Assert.Equal(2, File.ReadAllBytes(path).Single());
        Seed("base", 80, 1);
        ReplaceHardLinkAtomic(path, Bundle("base"), true);
        Assert.True(WindowsHardLink.AreSameFile(path, Bundle("base")));
        var backup = Assert.Single(Directory.GetFiles(Bundles("channel"), "*.xel-backup-*"));
        Assert.Equal(2, File.ReadAllBytes(backup).Single());
        Assert.True(await MatchesContentAsync(path, 1, Hash(1), null, false, default));
        File.WriteAllBytes(Bundle("base"), new byte[] { 3 });
        Assert.False(await MatchesContentAsync(path, 1, Hash(1), null, false, default));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task HealthCheckRejectsModifiedFileEvenWhenItIsStillLinked(
        bool removeLink, bool corruptSource)
    {
        var channel = GameChannelCatalog.Get("BiliArknights");
        var runtime = Path.Combine(root, "channel");
        var source = Path.Combine(root, "base");
        const string relative = "Arknights_Data/resources/test.bundle";
        marker.GameId = channel.GameId;
        marker.TargetChannel = channel.Channel;
        foreach (var path in channel.PayloadProfile.RequiredFiles
                     .Concat(new[] { "Arknights.exe", "config.ini", relative }).Distinct())
        {
            var destination = Path.Combine(runtime, path);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            if (path == relative)
            {
                var original = Path.Combine(source, path);
                Directory.CreateDirectory(Path.GetDirectoryName(original)!);
                File.WriteAllBytes(original, new byte[] { 1 });
                Assert.True(WindowsHardLink.TryCreate(destination, original, out _));
            }
            else File.WriteAllBytes(destination, new byte[] { 1 });
            marker.Files.Add(new RuntimeFileRecord
            {
                RelativePath = path, Size = 1, Md5 = Hash(1),
                SourceSize = 1, SourceMd5 = Hash(1),
                StorageKind = path == relative
                    ? LinkedRuntimeStorageKind.HardLink : LinkedRuntimeStorageKind.Independent
            });
        }
        File.WriteAllBytes(Path.Combine(runtime, "game_files"), new byte[] { 1 });
        marker.TargetManifestSha256 = Convert.ToHexString(SHA256.HashData(new byte[] { 1 }));
        Assert.Equal(LinkedRuntimeHealth.Healthy,
            await InspectHealthAsync(runtime, source, marker, null, default));
        Assert.All(marker.Files, record => Assert.True(record.ContentVerified));
        if (removeLink)
        {
            var link = Path.Combine(runtime, relative);
            File.Delete(link);
            if (corruptSource)
                File.WriteAllBytes(Path.Combine(source, relative), new byte[] { 3 });
            Assert.Equal(LinkedRuntimeHealth.Invalid,
                await InspectHealthAsync(runtime, source, marker, null, default));
            Assert.False(File.Exists(link));
            var repair = new ReconcileCounters();
            var result = await InspectHealthAsync(runtime, source, marker, null, default, repair);
            if (corruptSource)
            {
                Assert.Equal(LinkedRuntimeHealth.Invalid, result);
                Assert.Contains(relative, repair.FailureReason);
                Assert.False(File.Exists(link));
                return;
            }
            Assert.Equal(LinkedRuntimeHealth.Healthy, result);
            Assert.Equal(1, repair.RestoredLinks);
            Assert.True(WindowsHardLink.AreSameFile(Path.Combine(source, relative), link));
            var repeat = new ReconcileCounters();
            Assert.Equal(LinkedRuntimeHealth.Healthy,
                await InspectHealthAsync(runtime, source, marker, null, default, repeat));
            Assert.Equal(0, repeat.RestoredLinks);
        }
        File.WriteAllBytes(Path.Combine(source, relative), new byte[] { 2 });
        File.SetLastWriteTimeUtc(Path.Combine(source, relative), DateTime.UtcNow.AddDays(-1));
        Assert.Equal(LinkedRuntimeHealth.Invalid,
            await InspectHealthAsync(runtime, source, marker, null, default));
    }

    private const string AnonymousName = "anon/0d30aa10011c62f09dd210f6e2a9fb6a.bin";

    private void WriteAnonymousList(string list, string name = AnonymousName, string token = "1cc3")
    {
        Directory.CreateDirectory(Path.Combine(Bundles("base"), "anon"));
        File.WriteAllText(Path.Combine(Bundles("base"), list), JsonSerializer.Serialize(new
        {
            manifestVersion = "V080",
            abInfos = new[] { new { name, meta = 1, hash = token, md5 = token, abSize = 1 } }
        }));
    }

    [Fact]
    public async Task AnonymousResourceUsesMeasuredDigestAndRepairsChangedContent()
    {
        WriteAnonymousList(ListName);
        WriteAnonymousList(HotName);
        var source = Path.Combine(Bundles("base"), AnonymousName);
        var target = Path.Combine(Bundles("channel"), AnonymousName);
        File.WriteAllBytes(source, new byte[] { 7 });
        await Repair(dryRun: true);
        Assert.False(File.Exists(target));
        await Repair();
        Assert.Equal(Hash(7), Assert.Single(marker.Files).Md5);
        Assert.False(WindowsHardLink.AreSameFile(source, target));
        Assert.Equal(0, (await Repair()).Changed);
        File.WriteAllBytes(target, new byte[] { 8 });
        await Repair(full: true);
        Assert.Equal(7, File.ReadAllBytes(target).Single());
        Assert.Equal(0, (await Repair()).Changed);
    }

    [Theory]
    [InlineData("a.ab", "1cc3")]
    [InlineData(AnonymousName, "abcd")]
    [InlineData(AnonymousName, "")]
    public async Task ShortIdentifierRequiresKnownFormatAndAgreement(string name, string token)
    {
        WriteAnonymousList(ListName, name);
        WriteAnonymousList(HotName, name, token);
        File.WriteAllBytes(Path.Combine(Bundles("base"), name), new byte[] { 7 });
        await Assert.ThrowsAsync<InvalidDataException>(() => Repair());
        Assert.False(Directory.Exists(Bundles("channel")));
    }

    public void Dispose() => Directory.Delete(root, recursive: true);
}
