using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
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

            var resourceUrl = TryGetResourceBaseUrl(manager, installPath);
            var repairer = new HgGameRepairer(httpClient, resourceUrl, installPath);
            await repairer.StartRepairAsync(progress, report, ct).ConfigureAwait(false);
        }

        private static string TryGetResourceBaseUrl(HgGameManager manager, string installPath)
        {
            var method = typeof(HgGameManager).GetMethod(
                "GetFullResourceBaseUrl",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (method == null)
                return null;
            return method.Invoke(manager, new object[] { installPath }) as string;
        }

        private static bool DirectoryHasEntries(string path) =>
            Directory.Exists(path) && Directory.EnumerateFileSystemEntries(path).Any();
    }
}
