using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using XelLauncher.Models;

namespace XelLauncher.Helpers;

// Owned by the main window. Settings dialogs only subscribe while open.
internal sealed class LauncherDownload
{
    private CancellationTokenSource cancellation;
    internal event Action Changed;
    internal bool Active => cancellation != null;
    internal bool Canceling => cancellation?.IsCancellationRequested == true;
    internal AppUpdateState State { get; private set; }
    internal string Source { get; private set; }
    internal int Percent { get; private set; }
    internal string Status { get; private set; }
    internal bool Completed { get; private set; }
    internal bool Fallback { get; private set; }
    private LauncherUpdates pendingUpdater;
    private Velopack.UpdateInfo pending;
    private bool automatic;
    internal string SetupPath { get; private set; }
    internal bool Ready => pending != null || File.Exists(SetupPath);

    internal static bool ShouldPrepare(AppUpdateState state, string source, AppConfig config, bool managed) =>
        (managed ? config.InstallLauncherUpdatesOnExit : config.DownloadLauncherSetupInBackground) &&
        state?.HasUpdate == true && (managed || !string.IsNullOrWhiteSpace(state.SetupDownloadUrl)) &&
        !string.IsNullOrWhiteSpace(state.LatestVersion) && state.SkippedVersion != state.LatestVersion &&
        !UpdateHelper.IsNetdiskDownloadSource(source) &&
        UpdateHelper.NormalizeDownloadSource(config.UpdateDownloadSource) == source;

    internal async Task<bool> TryPrepareAsync(AppUpdateState state, string source, LauncherUpdates updates)
    {
        if (!ShouldPrepare(state, source, ConfigHelper.Load(), updates.Installed)) return false;
        if (Active || (Ready && State.LatestVersion == state.LatestVersion && Source == source)) return true;
        await StartAsync(state, source, true, null, updates, background: true);
        return Ready || Status == "";
    }

    internal void DisableAutomatic()
    {
        pending = null;
        pendingUpdater = null;
        if (automatic && Active) Cancel();
    }

    internal void OnExit()
    {
        if (Active) Cancel();
        if (pending == null) return;
        try
        {
            var config = ConfigHelper.Load();
            if (ShouldPrepare(State, Source, config, true) && config.UpdateState?.LatestVersion == State.LatestVersion)
                pendingUpdater.InstallOnExit(pending);
        }
        catch (Exception ex) { LogHelper.LogError(ex, "Install launcher update on exit"); }
    }

    private static string L(string key) => AntdUI.Localization.Get(key, key);

    internal void Cancel()
    {
        if (!Active) return;
        Status = L("App.Update.Canceling");
        cancellation.Cancel();
        Changed?.Invoke();
    }

    private void Report(CancellationToken token, int percent, string status)
    {
        if (!Active || token != cancellation.Token || token.IsCancellationRequested) return;
        Percent = percent;
        Status = status;
        Changed?.Invoke();
    }

    internal async Task StartAsync(AppUpdateState state, string downloadSource, bool isSetup,
        string destPath, LauncherUpdates updates, bool background = false)
    {
        if (Active) return;
        if (background && !isSetup) return;
        automatic = background;
        SetupPath = null;
        pending = null;
        pendingUpdater = null;
        var info = UpdateHelper.ToUpdateInfo(state);
        var url = isSetup ? info.SetupDownloadUrl : info.PortableDownloadUrl;
        State = state;
        Source = downloadSource;
        Percent = -1;
        Status = L("App.Update.Preparing");
        Completed = Fallback = false;
        using var cts = new CancellationTokenSource();
        cancellation = cts;
        try
        {
            Changed?.Invoke();
            var token = cts.Token;
            CnbUpdateSource cnb = null;
            if (downloadSource == UpdateHelper.DownloadSourceCnb)
            {
                cnb = await CnbUpdateSource.LatestAsync(token);
                if (cnb.Info.LatestVersion != state.LatestVersion)
                    throw new InvalidDataException("CNB release changed. Check for updates again.");
                url = isSetup ? cnb.Info.SetupDownloadUrl : cnb.Info.PortableDownloadUrl;
            }
            if (isSetup && updates.Installed)
            {
                var updater = cnb == null ? updates : new LauncherUpdates(cnb);
                var progress = new Progress<int>(pct => Report(token, pct, $"{pct}%"));
                var update = await updater.PrepareAsync(state.LatestVersion,
                    ((IProgress<int>)progress).Report, token);
                token.ThrowIfCancellationRequested();
                if (background)
                {
                    pendingUpdater = updater;
                    pending = update;
                    Status = L("App.Update.WaitingForExit");
                    Percent = 100;
                    return;
                }
                if (!updater.TryRestart(update))
                    Status = L("App.Update.WorkerActive");
                return;
            }
            if (background)
            {
                if (!Version.TryParse(state.LatestVersion, out var version))
                    throw new InvalidDataException("Invalid setup version.");
                destPath = Path.Combine(Path.GetTempPath(), "XelLauncher_Update", $"XelLauncher-{version}-Setup.exe");
            }
            await UpdateHelper.DownloadAsync(url, destPath,
                (pct, downloaded, total) =>
                {
                    var mb = downloaded / 1048576.0;
                    Report(token, pct, pct >= 0
                        ? $"{mb:F1} MB / {total / 1048576.0:F1} MB  {pct}%"
                        : string.Format(L("App.Update.DownloadedMB"), mb));
                },
                token, cnb?.InstallerHash(isSetup));

            token.ThrowIfCancellationRequested();
            if (background)
            {
                SetupPath = destPath;
                Percent = 100;
                Status = L("App.Update.DownloadDone");
                return;
            }
            Completed = true;
            // Keep the installer available for manual use while the game owns a launcher worker.
            if (isSetup && !EndfieldLaunchWorker.IsActive())
            {
                var batDir  = Path.Combine(Path.GetTempPath(), "XelLauncher_Update");
                var batPath = Path.Combine(batDir, "update.bat");
                Directory.CreateDirectory(batDir);
                File.WriteAllText(batPath,
                    "@echo off\r\n" +
                    "TIMEOUT /T 2 /NOBREAK >nul\r\n" +
                    $"start \"\" \"{destPath}\"\r\n" +
                    "exit\r\n");
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName        = "cmd.exe",
                    Arguments       = $"/c \"{batPath}\"",
                    WindowStyle     = System.Diagnostics.ProcessWindowStyle.Hidden,
                    UseShellExecute = true
                });
                System.Windows.Forms.Application.Exit();
            }
            else
            {
                Status = L("App.Update.DownloadDone");
                System.Diagnostics.Process.Start("explorer.exe",
                    $"/select,\"{destPath}\"");
            }
        }
        catch (OperationCanceledException)
        {
            Status = "";
        }
        catch (Exception ex)
        {
            LogHelper.LogError(ex, "Launcher update");
            Status = L("App.Update.DownloadFailed");
            Fallback = ex is System.Net.Http.HttpRequestException;
        }
        finally
        {
            cancellation = null;
            Changed?.Invoke();
        }
    }
}
