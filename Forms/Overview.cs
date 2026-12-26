using AntdUI;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Windows.Forms;
using XelLauncher.Helpers;
using XelLauncher.Models;

namespace XelLauncher.Forms
{
    public partial class Overview : AntdUI.Window
    {
        internal Helpers.LauncherDownload LauncherDownload { get; } = new();
        private void ApplyHeaderVisibility(AppConfig cfg)
        {
            btn_mode.Visible = !cfg.HideThemeButton;
            btn_global.Visible = !cfg.HideLanguageButton;
            btn_more.Visible = !cfg.HideMoreButton;
        }

        GameEntry _currentGame = null;
        readonly List<SidebarButton> _sidebarBtns = new();
        private NotifyIcon _trayIcon;
        private bool _minimizeToTray => ConfigHelper.Load().MinimizeToTray;
        private bool _forceClose = false;
        private GamePage _currentGamePage = null;
        private bool _isSwitchingGame = false;
        private GameEntry _pendingGame = null;
        private bool _pendingGameForceReload;
        private static readonly bool StartupAnnouncementEnabled = false;
        private int SidebarButtonWidth => ScaleForDpi(88);
        private int SidebarButtonHeight => ScaleForDpi(64);
        private int SidebarButtonGap => ScaleForDpi(4);
        private int SidebarButtonTop => ScaleForDpi(6);

        private SidebarButton _dragBtn = null;
        private System.Drawing.Point _dragStartPos;
        private bool _isDragging = false;
        private bool _suppressSidebarClick = false;
        private Timer _sidebarReorderTimer;
        private Stopwatch _sidebarReorderWatch;
        private Dictionary<Control, System.Drawing.Rectangle> _sidebarAnimFrom = new();
        private Dictionary<Control, System.Drawing.Rectangle> _sidebarAnimTo = new();
        private Timer _sidebarSelectionTimer;
        private System.Drawing.RectangleF _sidebarSelectionBounds;
        private System.Drawing.RectangleF _sidebarSelectionTarget;
        private System.Drawing.Color _sidebarSelectionColor = AntdUI.Style.Db.Primary;
        private bool _sidebarSelectionInitialized;

        // AntdUI scales the control tree present at handle creation, including the first sidebar.
        private int ScaleForDpi(int value) => IsHandleCreated ? LogicalToDeviceUnits(value) : value;

        public Overview(bool top)
        {
            InitializeComponent();
            // Keep the docked header actions from painting over PageHeader's bottom divider.
            windowBar.Padding = new Padding(0, 0, 0, 1);
            this.Icon = Properties.Resources.icon;
            windowBar.Text = "Xel Launcher ";
            AntdUI.Config.DropDownMarginFurther = true;

            TopMost = top;
            EnableDoubleBuffer(panelSidebar);
            EnableDoubleBuffer(panelSidebarItems);
            EnableDoubleBuffer(sidebarBottomPad);
            EnableDoubleBuffer(panelMain);
            panelSidebarItems.AutoScroll = false;
            panelSidebarItems.OverlayScrollEnabled = true;
            panelSidebarItems.SizeChanged += (s, e) => LayoutSidebarButtons(false);
            panelSidebarItems.ScrollPositionChanged += (s, e) => LayoutSidebarButtons(false);
            var globals = new AntdUI.SelectItem[] {
                new AntdUI.SelectItem(Localizer.GetRequiredString("App.Lang.Chinese"),"zh-CN"),
                new AntdUI.SelectItem(Localizer.GetRequiredString("App.Lang.English"),"en-US")
            };
            btn_global.Items.AddRange(globals);
            btn_more.Items.AddRange(new AntdUI.SelectItem[] {
                new AntdUI.SelectItem(Localizer.GetRequiredString("App.Menu.Help"), "help").SetIcon("QuestionCircleOutlined"),
                new AntdUI.SelectItem(Localizer.GetRequiredString("App.Menu.About"),"info").SetIcon("InfoCircleOutlined"),
                new AntdUI.SelectItem("Github","github").SetIcon("GithubOutlined"),
                new AntdUI.SelectItem("BiliBili","bilibili").SetIcon("BilibiliOutlined"),
            });
            var lang = AntdUI.Localization.CurrentLanguage;
            if (lang.StartsWith("en")) btn_global.SelectedValue = globals[1].Tag;
            else btn_global.SelectedValue = globals[0].Tag;

            RebuildSidebar();
            InitTrayIcon();
            RebuildFloatMenu();
            ApplyHeaderVisibility(ConfigHelper.Load());
            btn_mode.Toggle = AntdUI.Config.IsDark;
            btn_mode.SetDarkIcon(AntdUI.Config.IsDark);
            Load += async (s, e) =>
            {
                if (!AntdUI.Config.IsDark)
                    ApplyBackgroundColor(ConfigHelper.Load().BackgroundColor);
                else
                    ApplyThemeSurfaces();

                LayoutSidebarButtons(true);
                PositionUpdateBadge();
                LoadUpdateBadgeFromCache();
                
                var t1 = RefreshUpdateStateOnStartupAsync();
                var t2 = RunSkylandAutoSignOnLaunchAsync();
                var t3 = RunSkportAutoSignOnLaunchAsync();
                var t4 = RunServerPayloadAutoUpdateOnLaunchAsync();
                
                if (StartupAnnouncementEnabled)
                    BeginInvoke(new Action(ShowStartupAnnouncementIfNeeded));

                try
                {
                    await System.Threading.Tasks.Task.WhenAll(t1, t2, t3, t4);
                }
                catch { }

                // Trim memory exactly when all background initialization tasks finish
                Program.TrimMemory();
            };

            windowBar.SizeChanged += (s, e) =>
            {
                PositionUpdateBadge();
                PositionServerPayloadNotification();
            };
            DpiChanged += (s, e) =>
            {
                StopSidebarReorderAnimation(false);
                double scroll = panelSidebarItems.ScrollOffset / (double)e.DeviceDpiOld;
                // BaseForm queues its own scaling pass. Restore dynamic bounds after that pass.
                BeginInvoke(() =>
                {
                    if (IsDisposed || !IsHandleCreated) return;
                    LayoutSidebarButtons(true);
                    panelSidebarItems.SetScrollOffset((int)Math.Round(scroll * DeviceDpi));
                    PositionUpdateBadge();
                    PositionServerPayloadNotification();
                });
            };
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                StopServerPayloadAutoUpdate();
                StopSidebarReorderAnimation(false);
                RemoveCloseCommandFilter();
                _sidebarSelectionTimer?.Stop();
                _sidebarSelectionTimer?.Dispose();
                _sidebarSelectionTimer = null;
            }

            base.Dispose(disposing);
        }
    }
}
