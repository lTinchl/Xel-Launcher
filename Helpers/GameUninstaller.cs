using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using XelLauncher.Models;

namespace XelLauncher.Helpers
{
    internal sealed class GameUninstaller
    {
        private readonly GameChannelDefinition channel;
        private readonly string icon;
        public string Root { get; }
        public string[] Runtimes { get; }
        public string Channels { get; }

        public GameUninstaller(string iconName, string path)
        {
            icon = iconName;
            channel = GameChannelCatalog.Get(icon) ?? throw InvalidInstall();
            if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\"))
                throw InvalidInstall();
            Root = SharedRootManager.NormalizeRootPath(path);
            var config = ConfigHelper.Load();
            Validate(config);
            Channels = string.Join(" / ", config.Games.Where(g => SharedRootManager.PathsEqual(g.RootPath, Root))
                .Select(g => g.GetLocalizedName()));
            Runtimes = LinkedRuntimeService.GetUninstallPaths(channel.GameId, Root).ToArray();
        }

        private void Validate(AppConfig config)
        {
            if (!config.Games.Any(g => g.IconName == icon && SharedRootManager.PathsEqual(g.RootPath, Root)))
                throw InvalidInstall();
            LinkedClientPolicy.ThrowIfSharedClient(icon, Root);
            ValidateDirectory(Root, channel.Family == GameFamily.Endfield);
            var prefix = Root + Path.DirectorySeparatorChar;
            if (config.Games.Any(g => !string.IsNullOrWhiteSpace(g.RootPath) &&
                (SharedRootManager.NormalizeRootPath(g.RootPath).StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
                 (SharedRootManager.PathsEqual(g.RootPath, Root) &&
                  !GameChannelCatalog.IsFamily(g.IconName, channel.Family)))))
                throw InvalidInstall();
        }

        internal static void ValidateDirectory(string root, bool endfield)
        {
            var name = endfield ? "Endfield" : "Arknights";
            if (Directory.GetParent(root) == null || root.StartsWith(@"\\") ||
                !Path.IsPathFullyQualified(root) ||
                root.Split(Path.DirectorySeparatorChar).Any(part => part.EndsWith('.') || part.EndsWith(' ')) ||
                !File.Exists(Path.Combine(root, name + ".exe")) ||
                !Directory.Exists(Path.Combine(root, name + "_Data")))
                throw InvalidInstall();

            foreach (var item in new[] { name + ".exe", name + "_Data" })
                if (File.GetAttributes(Path.Combine(root, item)).HasFlag(FileAttributes.ReparsePoint))
                    throw InvalidInstall();

            foreach (var folder in Enum.GetValues<Environment.SpecialFolder>())
            {
                var systemPath = Environment.GetFolderPath(folder, Environment.SpecialFolderOption.DoNotVerify);
                if (SharedRootManager.PathsEqual(systemPath, root) ||
                    systemPath.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    throw InvalidInstall();
            }
            if (AppContext.BaseDirectory.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw InvalidInstall();
            for (var dir = new DirectoryInfo(root); dir != null; dir = dir.Parent)
                if (dir.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw InvalidInstall();
        }

        public async Task ExecuteAsync(bool removeLinks)
        {
            Validate(ConfigHelper.Load());
            ThrowIfRunning();
            var update = GameUpdateManager.Find(Root);
            if (update != null)
            {
                if (!update.IsCancellationRequested && !update.Cancel()) throw StopFailed();
                try { await update.Task; }
                catch (OperationCanceledException) when (update.IsCancellationRequested) { }
            }
            await GameRepairManager.CancelAsync(Root);
            if (!LinkedClientOperationCoordinator.TryAcquirePaths(Runtimes.Append(Root), out var lease))
                throw StopFailed();
            using (lease)
            {
                Validate(ConfigHelper.Load());
                await Task.Run(() => DeleteFiles(removeLinks));
                GameUpdateManager.ClearPaused(Root);
                ConfigHelper.Update(config => ClearInstallation(config, Root));
            }
        }

        private void DeleteFiles(bool removeLinks)
        {
            var current = LinkedRuntimeService.GetUninstallPaths(channel.GameId, Root).ToArray();
            if (!current.SequenceEqual(Runtimes, StringComparer.OrdinalIgnoreCase)) throw InvalidInstall();
            ThrowIfRunning();
            if (removeLinks)
                foreach (var runtime in current) Directory.Delete(runtime, recursive: true);
            Directory.Delete(Root, recursive: true);
        }

        private void ThrowIfRunning()
        {
            if (Runtimes.Append(Root).Any(p => GameLauncher.IsGameRunningFromDirectory(p,
                channel.Family == GameFamily.Endfield)))
                throw new InvalidOperationException(Localizer.GetRequiredString("App.GameSetting.CloseGame"));
        }

        internal static void ClearInstallation(AppConfig config, string root)
        {
            foreach (var entry in config.Games.Where(g => SharedRootManager.PathsEqual(g.RootPath, root)))
            {
                config.GameStatusCache.Remove(entry.IconName);
                entry.RootPath = "";
                entry.LocalVersion = "";
                entry.IndependentChannelClient = false;
            }
            config.SharedRoots.RemoveAll(s => SharedRootManager.PathsEqual(s.RootPath, root));
        }

        private static InvalidDataException InvalidInstall() =>
            new(Localizer.GetRequiredString("App.GameSetting.InvalidInstall"));

        private static InvalidOperationException StopFailed() =>
            new(Localizer.GetRequiredString("App.GameSetting.StopFailed"));
    }
}
