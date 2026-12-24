using System;
using System.Collections.Generic;
using Hi3Helper.Hypergryph.Core.Management.Api;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Hi3Helper.Hypergryph.Shared;
using Hi3Helper.Plugin.Core.Management;

namespace Hi3Helper.Hypergryph.Core.Management
{
    public readonly record struct HgPendingIdentity(string AppCode, string Channel, string SubChannel);

    /// <summary>
    /// Host-side helpers for unfinished Hypergryph installer work. Public plugin
    /// releases do not expose this type, but Xel needs it to resume or skip
    /// Init when apply-stage/download directories still exist.
    /// </summary>
    public static class HgGameMaintenance
    {
        private static readonly string[] PluginWorkingDirectories =
        {
            "apply-stage",
            "delta-temp",
            "downloads"
        };

        private static readonly string[] LegacyWorkingDirectories =
        {
            "_Hg_ApplyStage",
            "_Collapse_ApplyStage",
            "_Hg_DeltaTemp",
            "_Collapse_DeltaTemp",
            "Diffs",
            "_Collapse_Diffs"
        };

        public static bool HasPendingUpdate(string installPath)
        {
            if (string.IsNullOrWhiteSpace(installPath) || !Directory.Exists(installPath))
                return false;

            try
            {
                PluginPaths.Migrate(installPath);
            }
            catch (Exception)
            {
            }

            foreach (var name in PluginWorkingDirectories)
            {
                if (DirectoryHasEntries(Path.Combine(installPath, "_Hi3_Hg", name)))
                    return true;
            }

            foreach (var name in LegacyWorkingDirectories)
            {
                if (DirectoryHasEntries(Path.Combine(installPath, name)))
                    return true;
            }

            return false;
        }

        public static HgPendingIdentity? GetPendingIdentity(string rootPath)
        {
            if (!HasPendingUpdate(rootPath))
                return null;

            var iniPath = Path.Combine(rootPath, "config.ini");
            if (!File.Exists(iniPath))
                return null;

            string channel = null;
            string subChannel = null;
            foreach (var rawLine in File.ReadLines(iniPath))
            {
                var line = rawLine.Trim();
                if (line.Length == 0 || line[0] is ';' or '#')
                    continue;
                var separator = line.IndexOf('=');
                if (separator <= 0)
                    continue;
                var key = line.Substring(0, separator).Trim();
                var value = line.Substring(separator + 1).Trim();
                if (key.Equals("channel", StringComparison.OrdinalIgnoreCase))
                    channel = value;
                else if (key.Equals("sub_channel", StringComparison.OrdinalIgnoreCase))
                    subChannel = value;
            }

            if (string.IsNullOrWhiteSpace(channel) || string.IsNullOrWhiteSpace(subChannel))
                return null;

            return new HgPendingIdentity(null, channel, subChannel);
        }

        public static async Task RepairAsync(
            HttpClient httpClient,
            HgGameManager manager,
            string installPath,
            InstallProgressDelegate progress,
            InstallProgressStateDelegate report,
            CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(httpClient);
            ArgumentNullException.ThrowIfNull(manager);

            var resourceUrl = await GetVerificationUrlAsync(manager, installPath, ct).ConfigureAwait(false);
            var repairer = new HgGameRepairer(httpClient, resourceUrl, installPath);
            await repairer.StartRepairAsync(progress, report, ct).ConfigureAwait(false);
        }

        // Match the manual verification flow in Hypergryph v1.3.3. A normal
        // version check can return a delta and never fills the full URL cache.
        internal static async Task<string> GetVerificationUrlAsync(
            HgGameManager manager, string installPath, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            int result = await InitAsyncInner(manager, true, ct, requestFullPackage: true,
                expectedGamePath: installPath).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if (result != 0)
                throw new InvalidOperationException($"获取游戏完整包信息失败（返回码 {result}）");

            var url = GetFullResourceBaseUrl(manager, installPath);
            if (string.IsNullOrWhiteSpace(url))
                throw new InvalidOperationException("完整包信息中缺少游戏校验资源地址");
            return url;
        }

        [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "CaptureInstallPackage")]
        private static extern (List<HgPack> Packs, bool IsDelta, string PatchUrl, string Key, string ResourceUrl)
            CaptureInstallPackage(HgGameManager manager, string gamePath);

        internal static (long? Download, long? Reserve) EstimatePackage(HgGameManager manager)
        {
            manager.GetGamePath(out var path);
            var directory = PluginPaths.In(path, "downloads");
            long total = 0, remaining = 0;
            foreach (var pack in CaptureInstallPackage(manager, path).Packs)
            {
                if (!long.TryParse(pack.PackageSize, out long size) || size <= 0) return default;
                var name = Path.GetFileName(new Uri(pack.Url!).LocalPath);
                var file = new FileInfo(Path.Combine(directory, name));
                if (!file.Exists) file = new FileInfo(file.FullName + ".tmp");
                total = checked(total + size);
                remaining += file.Exists ? Math.Max(0, size - file.Length) : size;
            }
            return (remaining, checked(remaining + total));
        }

        [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "InitAsyncInner")]
        private static extern Task<int> InitAsyncInner(HgGameManager manager, bool forceInit,
            CancellationToken token, bool requestFullPackage, string expectedGamePath);

        [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "GetFullResourceBaseUrl")]
        private static extern string GetFullResourceBaseUrl(HgGameManager manager, string gamePath);

        private static bool DirectoryHasEntries(string path) =>
            Directory.Exists(path) && Directory.EnumerateFileSystemEntries(path).Any();
    }
}
