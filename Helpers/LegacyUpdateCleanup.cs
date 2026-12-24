using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace XelLauncher.Helpers;

internal static class LegacyUpdateCleanup
{
    // Only called after the repairer's full verification completed successfully.
    internal static async Task AfterRepairAsync(string path, Func<Task<string>> currentVersion,
        CancellationToken ct)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var journal = Path.Combine(root, ".hg-update.json");
        if (!File.Exists(journal)) return;
        try
        {
            ct.ThrowIfCancellationRequested();
            RejectLink(root);
            RejectLink(journal);
            var lockPath = Path.Combine(root, ".hg-update.lock");
            if (File.Exists(lockPath)) RejectLink(lockPath);
            using var lease = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            using var input = File.OpenRead(journal);
            if (input.Length > 64 * 1024 * 1024) return;
            using var json = await JsonDocument.ParseAsync(input, cancellationToken: ct).ConfigureAwait(false);
            var state = json.RootElement;
            if (state.GetProperty("Schema").GetInt32() != 1 ||
                !state.GetProperty("IsDelta").GetBoolean() ||
                state.GetProperty("Phase").GetString() is not ("Prepared" or "Committed") ||
                !root.Equals(state.GetProperty("Root").GetString(), StringComparison.OrdinalIgnoreCase))
                return;

            var target = state.GetProperty("Version").GetString();
            if (!Version.TryParse(target, out var version) || version.Major < 1 ||
                target != await currentVersion().ConfigureAwait(false)) return;

            // A same-version package for another channel can have a different manifest.
            var manifest = Path.Combine(root, "game_files");
            var expected = state.GetProperty("ManifestHash").GetString();
            if (!string.Equals(expected, await HashAsync(manifest, false, ct).ConfigureAwait(false),
                    StringComparison.OrdinalIgnoreCase)) return;

            var packs = state.GetProperty("Packs").EnumerateArray()
                .Select(p => (Name: Path.GetFileName(new Uri(p.GetProperty("url").GetString()).LocalPath),
                              Hash: p.GetProperty("md5").GetString())).ToArray();
            if (packs.Length == 0) return;
            int removed = 0;
            foreach (var parent in new[] { root, Path.Combine(root, "_Hi3_Hg") })
            {
                if (!Directory.Exists(parent)) continue;
                RejectLink(parent);
                bool legacy = parent == root;
                var downloads = Path.Combine(parent, legacy ? "Diffs" : "downloads");
                if (Directory.Exists(downloads))
                {
                    RejectLink(downloads);
                    // Enumerate real children. Never use journal strings as deletion paths.
                    foreach (var file in Directory.EnumerateFiles(downloads))
                    {
                        var pack = packs.FirstOrDefault(p => string.Equals(p.Name, Path.GetFileName(file),
                            StringComparison.OrdinalIgnoreCase));
                        if (pack.Hash == null || !pack.Hash.Equals(await HashAsync(file, true, ct).ConfigureAwait(false),
                                StringComparison.OrdinalIgnoreCase)) continue;
                        ct.ThrowIfCancellationRequested();
                        File.Delete(file);
                        removed++;
                    }
                    RemoveEmpty(downloads);
                }
                foreach (var name in legacy ? new[] { "_Hg_ApplyStage", "_Hg_DeltaTemp" }
                                            : new[] { "apply-stage", "delta-temp" })
                {
                    var cache = Path.Combine(parent, name);
                    if (Directory.Exists(cache))
                        removed += await RemoveVerifiedCopiesAsync(cache, root, ct).ConfigureAwait(false);
                }
            }
            ct.ThrowIfCancellationRequested();
            input.Dispose();
            File.Delete(journal);
            LogHelper.Log($"Retired legacy update transaction: {root} | version={target} | cache files removed={removed}");
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            // Cleanup is optional. Keep the journal for a retry on a later repair.
            LogHelper.LogError(ex, $"Skipped legacy update cleanup: {root}");
        }
    }

    // Migrated folders can also contain unrelated downloads or a newer staged update.
    private static async Task<int> RemoveVerifiedCopiesAsync(string cache, string installed, CancellationToken ct)
    {
        RejectLink(cache);
        RejectLink(installed);
        int removed = 0;
        foreach (var item in Directory.EnumerateFileSystemEntries(cache))
        {
            ct.ThrowIfCancellationRequested();
            var original = Path.Combine(installed, Path.GetFileName(item));
            if (Directory.Exists(item))
            {
                if (Directory.Exists(original))
                    removed += await RemoveVerifiedCopiesAsync(item, original, ct).ConfigureAwait(false);
                continue;
            }
            if (!File.Exists(original)) continue;
            RejectLink(item);
            RejectLink(original);
            if (new FileInfo(item).Length != new FileInfo(original).Length ||
                await HashAsync(item, false, ct).ConfigureAwait(false) !=
                await HashAsync(original, false, ct).ConfigureAwait(false)) continue;
            ct.ThrowIfCancellationRequested();
            File.Delete(item);
            removed++;
        }
        RemoveEmpty(cache);
        return removed;
    }

    private static async Task<string> HashAsync(string path, bool package, CancellationToken ct)
    {
        RejectLink(path);
        using var stream = File.OpenRead(path);
        var bytes = package ? await MD5.HashDataAsync(stream, ct).ConfigureAwait(false)
                            : await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false);
        return Convert.ToHexString(bytes);
    }

    private static void RejectLink(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException($"Refusing linked update path: {path}");
    }

    private static void RemoveEmpty(string path)
    {
        if (!Directory.EnumerateFileSystemEntries(path).Any()) Directory.Delete(path);
    }
}
