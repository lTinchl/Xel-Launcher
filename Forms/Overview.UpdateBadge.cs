using System;
using System.Windows.Forms;
using XelLauncher.Helpers;
using XelLauncher.Models;

namespace XelLauncher.Forms
{
    public partial class Overview
    {
        private void PositionUpdateBadge()
        {
            if (!IsHandleCreated) return;

            // PageHeader raises SizeChanged when its measured title + version width changes.
            int badgeX = windowBar.DisplayRectangle.Left + ScaleForDpi(8);
            int size = ScaleForDpi(18);
            updateBadge.SetBounds(badgeX, ScaleForDpi(4), size, size);
            updateBadge.BringToFront();
        }

        private void LoadUpdateBadgeFromCache()
        {
            try
            {
                var cfg = ConfigHelper.Load();
                updateBadge.Visible = UpdateHelper.ShouldShowCachedUpdate(cfg, Application.ProductVersion);
                updateBadge.RefreshAnimationState();
            }
            catch { }
        }

        private void ShowStartupUpdateReminderFromCache()
        {
            try
            {
                var cfg = ConfigHelper.Load();
                updateBadge.Visible = UpdateHelper.ShouldShowCachedUpdate(cfg, Application.ProductVersion);

                if (cfg.UpdateState == null ||
                    !UpdateHelper.ShouldShowUpdateReminder(cfg, Application.ProductVersion))
                    return;

                ShowUpdateReminder(cfg.UpdateState);
            }
            catch { }
        }

        private async System.Threading.Tasks.Task RefreshUpdateStateOnStartupAsync()
        {
            try
            {
                await System.Threading.Tasks.Task.Delay(1500);
                var source = UpdateHelper.NormalizeDownloadSource(ConfigHelper.Load().UpdateDownloadSource);
                var state = await UpdateHelper.CheckAndPersistAsync(Application.ProductVersion, source);
                if (IsDisposed || !IsHandleCreated) return;
                LoadUpdateBadgeFromCache();
                if (state?.HasUpdate == true &&
                    await LauncherDownload.TryPrepareAsync(state, source, LauncherUpdates.FromGitHub())) return;
                if (IsDisposed || !IsHandleCreated || LauncherDownload.Active) return;

                BeginInvoke(new Action(() =>
                {
                    ShowStartupUpdateReminderFromCache();
                }));
            }
            catch (Exception ex)
            {
                LogHelper.LogError(ex, "RefreshUpdateStateOnStartup");
                if (IsDisposed || !IsHandleCreated) return;
                BeginInvoke(new Action(LoadUpdateBadgeFromCache));
            }
        }

        private void updateBadge_Click(object sender, EventArgs e)
        {
            OpenSettingOnUpdatePage();
        }

        private void ShowUpdateReminder(AppUpdateState state)
        {
            var info = UpdateHelper.ToUpdateInfo(state);
            if (info == null) return;

            var dialog = new UpdateReminderDialog(info, Application.ProductVersion);
            AntdUI.Modal.open(new AntdUI.Modal.Config(this, Localizer.GetRequiredString("App.Update.ModalTitle"), dialog)
            {
                BtnHeight = 0,
                CloseIcon = true,
                MaskClosable = true,
            });

            ApplyUpdateReminderAction(state.LatestVersion, dialog.SelectedAction);
        }

        private void ApplyUpdateReminderAction(string latestVersion, UpdateReminderAction action)
        {
            if (string.IsNullOrWhiteSpace(latestVersion)) return;

            var cfg = ConfigHelper.Load();
            cfg.UpdateState ??= new AppUpdateState();
            cfg.LastNotifiedVersion = latestVersion;
            cfg.UpdateState.DisableReminder = false;

            switch (action)
            {
                case UpdateReminderAction.SuppressVersion:
                    cfg.UpdateState.SkippedVersion = latestVersion;
                    ConfigHelper.Save(cfg);
                    updateBadge.Visible = UpdateHelper.ShouldShowCachedUpdate(cfg, Application.ProductVersion);
                    break;
                case UpdateReminderAction.UpdateNow:
                    ConfigHelper.Save(cfg);
                    OpenSettingOnUpdatePage();
                    break;
                default:
                    ConfigHelper.Save(cfg);
                    updateBadge.Visible = UpdateHelper.ShouldShowCachedUpdate(cfg, Application.ProductVersion);
                    break;
            }
        }

        private void OpenSettingOnUpdatePage()
        {
            var setting = new Setting(this);
            setting.NavigateToUpdate();
            setting.OpenModal();
            AntdUI.Config.Animation = setting.Animation;
            AntdUI.Config.ShadowEnabled = setting.ShadowEnabled;
            AntdUI.Config.ShowInWindow = setting.ShowInWindow;
            AntdUI.Config.ScrollBarHide = setting.ScrollBarHide;
            if (AntdUI.Config.TextRenderingHighQuality != setting.TextRenderingHighQuality)
            {
                AntdUI.Config.TextRenderingHighQuality = setting.TextRenderingHighQuality;
                Refresh();
            }
            var cfg = ConfigHelper.Load();
            cfg.MinimizeToTray = setting.MinimizeToTray;
            cfg.CloseAfterLaunch = setting.CloseAfterLaunch;
            cfg.HideToTrayOnLaunch = setting.HideToTrayOnLaunch;
            cfg.UseHardLink = setting.UseHardLink;
            cfg.AllowDualLaunch = setting.AllowDualLaunch;
            cfg.CheckGameUpdates = setting.CheckGameUpdates;
            cfg.UpdateDownloadSource = setting.UpdateDownloadSource;
            cfg.ArchiveLauncherImages = setting.ArchiveLauncherImages;
            cfg.HideToolSidebar = setting.HideToolSidebar;
            cfg.ShowGameData = setting.ShowGameData;
            setting.CopyVisibilityTo(cfg);
            ConfigHelper.Save(cfg);
            ApplyHeaderVisibility(cfg);
            _currentGamePage?.ApplyNoticeVisibility(cfg.HideGameNotices);
            _currentGamePage?.ApplyToolSidebarVisibility(setting.HideToolSidebar);
            _currentGamePage?.ApplyGameDataVisibility(setting.ShowGameData);
            _currentGamePage?.ApplyDynamicBackground(cfg.DynamicBackground);
            Setting.ApplyStartWithWindows(setting.StartWithWindows);
            LoadUpdateBadgeFromCache();
            RebuildGameButtons();
            RebuildSidebar();
        }
    }
}
