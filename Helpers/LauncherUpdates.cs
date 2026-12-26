using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Velopack;
using Velopack.Sources;

namespace XelLauncher.Helpers;

internal sealed class LauncherUpdates
{
#if XEL_BETA
    internal const string AppId = "XelLauncherBeta";
    internal const string DisplayName = "Xel Launcher Beta";
    internal const bool IncludePrereleases = true;
#else
    internal const string AppId = "XelLauncher";
    internal const string DisplayName = "Xel Launcher";
    internal const bool IncludePrereleases = false;
#endif
    private readonly UpdateManager manager;

    internal LauncherUpdates(IUpdateSource source) => manager = new UpdateManager(source);

    internal static LauncherUpdates FromGitHub() =>
        new(new GithubSource("https://github.com/lTinchl/Xel-Launcher", null, IncludePrereleases));

    internal bool Installed => manager.IsInstalled;
    internal bool Portable => manager.IsPortable;
    internal string Version => manager.CurrentVersion?.ToString();

    internal async Task<Velopack.UpdateInfo> CheckTargetAsync(string expectedVersion,
        CancellationToken cancellationToken = default)
    {
        if (!Installed) throw new InvalidOperationException("Velopack installation required");
        cancellationToken.ThrowIfCancellationRequested();
        var update = await manager.CheckForUpdatesAsync();
        cancellationToken.ThrowIfCancellationRequested();
        if (update == null || update.TargetFullRelease.Version.ToString() != expectedVersion ||
            update.TargetFullRelease.PackageId != manager.AppId || manager.AppId != AppId)
            throw new InvalidDataException("Release does not match the requested launcher version or package ID.");
        return update;
    }

    internal async Task<Velopack.UpdateInfo> PrepareAsync(string expectedVersion, Action<int> progress,
        CancellationToken cancellationToken)
    {
        // Recheck on click: a reminder can come from a previous session.
        var update = await CheckTargetAsync(expectedVersion, cancellationToken);
        await manager.DownloadUpdatesAsync(update, progress, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        return update;
    }

    internal bool TryRestart(Velopack.UpdateInfo update)
    {
        if (EndfieldLaunchWorker.IsActive()) return false;
        manager.ApplyUpdatesAndRestart(update);
        return true;
    }

    internal void InstallOnExit(Velopack.UpdateInfo update)
    {
        if (EndfieldLaunchWorker.IsActive()) return;
        manager.WaitExitThenApplyUpdates(update.TargetFullRelease, silent: true, restart: false);
    }
}
