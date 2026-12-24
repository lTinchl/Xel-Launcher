using System.Security.Cryptography;
using System.Text.Json;
using XelLauncher.Helpers;

namespace XelLauncher.Tests;

public sealed class LegacyUpdateCleanupTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("Xel64-").FullName;
    private string Journal => Path.Combine(root, ".hg-update.json");
    private string Manifest => Path.Combine(root, "game_files");

    private string Write(string name, string data)
    {
        string path = Path.Combine(root, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, data);
        return path;
    }

    private void Prepare(string phase = "Prepared", string location = null)
    {
        Write("game_files", "verified manifest");
        File.WriteAllText(Journal, JsonSerializer.Serialize(new
        {
            Schema = 1, Root = location ?? root, Phase = phase, IsDelta = true, Version = "80.0.0",
            ManifestHash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Manifest))),
            Packs = new[] { new { url = "https://example.invalid/old.zip",
                md5 = Convert.ToHexString(MD5.HashData("patch"u8)) } }
        }));
    }

    private Task Cleanup(string version = "80.0.0", CancellationToken token = default) =>
        LegacyUpdateCleanup.AfterRepairAsync(root, () => Task.FromResult(version), token);

    [Theory]
    [InlineData("Diffs", "_Hg_ApplyStage", "_Hg_DeltaTemp")]
    [InlineData("_Hi3_Hg/downloads", "_Hi3_Hg/apply-stage", "_Hi3_Hg/delta-temp")]
    public async Task RemovesOnlyVerifiedFiles(string downloads, string stage, string delta)
    {
        Prepare();
        var old = Write(downloads + "/old.zip", "patch");
        var other = Write(downloads + "/future.zip", "patch");
        var installed = Write("data/game.ab", "current");
        var duplicate = Write(stage + "/data/game.ab", "current");
        var future = Write(delta + "/data/game.ab", "new");
        await Cleanup();
        Assert.False(File.Exists(Journal));
        Assert.False(File.Exists(old));
        Assert.False(File.Exists(duplicate));
        Assert.True(File.Exists(other));
        Assert.True(File.Exists(future));
        Assert.True(File.Exists(installed));
        await LegacyUpdateCleanup.AfterRepairAsync(root, () => throw new Exception(), default);
    }

    [Theory]
    [InlineData("Applying")]
    [InlineData("otherRoot")]
    [InlineData("otherVersion")]
    [InlineData("offline")]
    [InlineData("differentManifest")]
    [InlineData("malformed")]
    [InlineData("locked")]
    public async Task LeavesUnconfirmedTransactionsIntact(string scenario)
    {
        Prepare(scenario == "Applying" ? scenario : "Prepared", scenario == "otherRoot" ? root + "2" : null);
        var old = Write("Diffs/old.zip", "patch");
        if (scenario == "malformed") File.WriteAllText(Journal, "{");
        if (scenario == "differentManifest") File.WriteAllText(Manifest, "different");
        using var lease = scenario == "locked" ? File.Create(Path.Combine(root, ".hg-update.lock")) : null;
        await Cleanup(scenario switch { "offline" => null, "otherVersion" => "81.0.0", _ => "80.0.0" });
        Assert.True(File.Exists(Journal));
        Assert.True(File.Exists(old));
    }

    [Fact]
    public async Task CancellationPreservesJournalAndPackage()
    {
        Prepare();
        var old = Write("Diffs/old.zip", "patch");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Cleanup(token: new CancellationToken(true)));
        Assert.True(File.Exists(Journal));
        Assert.True(File.Exists(old));
    }

    public void Dispose() => Directory.Delete(root, recursive: true);
}
