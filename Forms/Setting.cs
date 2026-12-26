using System;
using System.Drawing;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;
using System.Windows.Forms;
using XelLauncher.Helpers;
using XelLauncher.Models;

namespace XelLauncher
{
    public partial class Setting : UserControl
    {
        AntdUI.BaseForm form;
        private const int EmScroll = 0x00B5;
        private const int EmGetFirstVisibleLine = 0x00CE;
        private const int WmVScroll = 0x0115;
        private const int SbLineUp = 0;
        private const int SbLineDown = 1;
        private const int SbBottom = 7;
        private const int UpdateCardCompactHeight = 126;
        private const int UpdateCardExpandedHeight = 470;
        private const int TabUnderlineDurationMs = 140;

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        private UpdateInfo _updateInfo;
        private CancellationTokenSource _downloadCts;
        private bool _isDownloadingUpdate;
        private AntdUI.Modal.Config _settingsModal;

        internal void OpenModal()
        {
            _settingsModal = new AntdUI.Modal.Config(form, Localizer.GetRequiredString("Setting"), this)
            {
                BtnHeight = 0,
                CloseIcon = true,
                MaskClosable = true
            };
            try { AntdUI.Modal.open(_settingsModal); }
            finally { _settingsModal = null; }
        }

        private static void PreventDownloadDismissal(object sender, FormClosingEventArgs e)
        {
            // Allow application shutdown and the updater's restart.
            if (e.CloseReason == CloseReason.UserClosing) e.Cancel = true;
        }
        private RoundedPanel _logCard;
        private RoundedPanel _updateHeaderCard;
        private RoundedPanel _updateNotesCard;
        private RoundedPanel _softwareCard;
        private ThinScrollBar _updateChangelogScrollBar;
        private ThinScrollBar _logScrollBar;
        private System.Windows.Forms.Timer _logScrollHideTimer;
        private System.Windows.Forms.Timer _updateScrollHideTimer;
        private System.Windows.Forms.Timer _latestVersionColorTimer;
        private System.Windows.Forms.Timer _updateCardHeightTimer;
        private System.Windows.Forms.Timer _updateDetailsRevealTimer;
        private System.Windows.Forms.Timer _tabUnderlineTimer;
        private double _latestVersionHue;
        private bool _updateCardExpanded;
        private int UpdateCardTargetHeight => _updateCardExpanded ? UpdateCardExpandedPixelHeight : UpdateCardCompactPixelHeight;
        private bool _showUpdateButtonsAfterExpand;
        private int _lastUpdateHeaderLayoutWidth;
        private readonly System.Diagnostics.Stopwatch _tabUnderlineStopwatch = new();
        private Rectangle _tabUnderlineFrom;
        private Rectangle _tabUnderlineTarget;
        private bool _tabUnderlineInitialized;
        private const int PersonalizationTab = 3;
        private const int ToolSidebarRow = 13;
        private const int ArchiveRow = 11;
        private const int GameDataRow = 12;
        private const int LastPersonalizationRow = ToolSidebarRow + 4;
        private readonly AntdUI.Switch _hideGameNotices = new();
        private readonly AntdUI.Switch _hideThemeButton = new();
        private readonly AntdUI.Switch _hideLanguageButton = new();
        private readonly AntdUI.Switch _hideMoreButton = new();

        internal void CopyVisibilityTo(AppConfig cfg)
        {
            cfg.HideGameNotices = _hideGameNotices.Checked;
            cfg.HideThemeButton = _hideThemeButton.Checked;
            cfg.HideLanguageButton = _hideLanguageButton.Checked;
            cfg.HideMoreButton = _hideMoreButton.Checked;
        }
        private readonly AntdUI.Button _btnPersonalization = new();
        private int _selectedTab;
        private Panel _tabBar;
        private Control _tabUnderline;
        private AntdUI.Label _settingTitle;
        private Panel _logHeader;
        private AntdUI.Label _logTitle;
        private AntdUI.Label _updateHeaderTitle;
        private AntdUI.Label _updateHeaderSubtitle;
        private AntdUI.Label _updateHeaderArrow;
        private AntdUI.Label _updateAutoOption;
        private AntdUI.Label _updateNotifyOption;
        private AntdUI.Label _archiveLauncherImagesLabel;
        private AntdUI.Switch _archiveLauncherImagesSwitch;
        private AntdUI.Switch _showGameDataSwitch;
        public bool ShowGameData = true;
        private AntdUI.Select _updateDownloadSourceSelect;
        private ContextMenuStrip _updateDownloadSourceMenu;
        private bool _showFallbackButton;
        private bool _netdiskSourceMode;
        private bool _syncingDownloadSourceUi;
        private bool _hasAvailableUpdate;
        private bool _renderingUpdateChangelog;
        private Color _updateMarkdownLinkColor;
        private Color _updateMarkdownDividerColor;
        private static readonly Regex UpdateMarkdownTokenRegex = new Regex(
            @"\*\*(?<bold>.+?)\*\*|\[(?<linkText>[^\]]+)\]\((?<linkUrl>[^)]+)\)|(?<url>https?://[^\s)]+)|(?<mention>@[A-Za-z0-9_-]+)|(?<issue>#[0-9]+)",
            RegexOptions.Compiled);
        private static readonly Regex GitHubPullOrIssueUrlRegex = new Regex(
            @"^https?://github\.com/[^/\s]+/[^/\s]+/(?:pull|issues)/(?<number>[0-9]+)/?(?:[?#].*)?$",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);
        const string RunKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
        const string AppName = LauncherUpdates.DisplayName;
        private static bool IsEnglishUi =>
            AntdUI.Localization.CurrentLanguage?.StartsWith("en", StringComparison.OrdinalIgnoreCase) == true;
        private static Color LatestVersionStaticColor =>
            AntdUI.Config.IsDark ? Color.FromArgb(210, 216, 226) : Color.FromArgb(46, 54, 66);

        private int UpdateCardCompactPixelHeight => D(UpdateCardCompactHeight);
        private int UpdateCardExpandedPixelHeight => D(UpdateCardExpandedHeight);

        private static string L(string key) =>
            AntdUI.Localization.Get(key, key);

        // AntdUI scales the initial modal tree when it is attached.
        private int D(int value) => Parent == null ? value : LogicalToDeviceUnits(value);

        private Size DSize(int width, int height) => new(D(width), D(height));

        private void RefreshSettingsLayout()
        {
            if (IsDisposed || !IsHandleCreated || Parent == null) return;
            LayoutTopTabs();
            LayoutSoftwareRows();
            LayoutLogHeader();
            _updateHeaderCard.Height = UpdateCardTargetHeight;
            LayoutUpdateHeader();
        }

        public bool Animation, ShadowEnabled, ShowInWindow, ScrollBarHide, TextRenderingHighQuality, MinimizeToTray, StartWithWindows, CloseAfterLaunch, HideToTrayOnLaunch, UseHardLink, CheckGameUpdates, ArchiveLauncherImages, HideToolSidebar;
        public string UpdateDownloadSource = UpdateHelper.DefaultDownloadSource;
        private readonly Panel _dualLaunchText = new() { Dock = DockStyle.Fill };
        private readonly AntdUI.Label _dualLaunchLabel = new()
        {
            Name = "labelAllowDualLaunch", Dock = DockStyle.Top,
            TextAlign = ContentAlignment.MiddleLeft,
            LocalizationText = "App.Setting.AllowDualLaunch"
        };
        private readonly AntdUI.Label _dualLaunchDescription = new()
        {
            Name = "labelDualLaunchDescription", Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft,
            LocalizationText = "App.Setting.DualLaunchDescription"
        };
        private readonly AntdUI.Switch _dualLaunchSwitch = new()
        {
            Name = "switchAllowDualLaunch", Anchor = AnchorStyles.None
        };
        public bool AllowDualLaunch => _dualLaunchSwitch.Checked;

        private readonly LauncherUpdates _updates;
        private bool ManagedUpdate => _updates.Installed;

        public Setting(AntdUI.BaseForm _form) : this(_form, LauncherUpdates.FromGitHub()) { }

        internal Setting(AntdUI.BaseForm _form, LauncherUpdates updates)
        {
            _updates = updates;
            form = _form;
            InitializeComponent();
            _dualLaunchText.Controls.Add(_dualLaunchDescription);
            _dualLaunchText.Controls.Add(_dualLaunchLabel);
            tableSoftware.Controls.Add(_dualLaunchText, 0, 10);
            tableSoftware.Controls.Add(_dualLaunchSwitch, 1, 10);
            _dualLaunchText.Paint += PaintDualLaunchConnector;
            AddArchiveLauncherImagesOption();
            AddGameDataOption();
            AddVisibilityOption(ToolSidebarRow + 1, nameof(AppConfig.HideGameNotices), _hideGameNotices);
            AddVisibilityOption(ToolSidebarRow + 2, nameof(AppConfig.HideThemeButton), _hideThemeButton);
            AddVisibilityOption(ToolSidebarRow + 3, nameof(AppConfig.HideLanguageButton), _hideLanguageButton);
            AddVisibilityOption(ToolSidebarRow + 4, nameof(AppConfig.HideMoreButton), _hideMoreButton);
            Size = DSize(600, 560);
            MinimumSize = Size;
            HideInternalUiOptions();
            ApplyModernLayout();
            ApplyThemeColors();
            Load += (s, e) => BeginInvoke(RefreshSettingsLayout);
            DpiChangedAfterParent += (s, e) =>
            {
                if (IsHandleCreated) BeginInvoke(RefreshSettingsLayout);
            };
            _btnPersonalization.Click += (s, e) => ShowPanel(PersonalizationTab);
            btnSoftware.Click += (s, e) => ShowPanel(0);
            btnLog.Click += (s, e) => ShowPanel(1);
            btnUpdate.Click += (s, e) => ShowPanel(2);
            LogHelper.OnLog += RefreshLogFromLogger;
            Disposed += (s, e) =>
            {
                LogHelper.OnLog -= RefreshLogFromLogger;
                _logScrollHideTimer?.Dispose();
                _updateScrollHideTimer?.Dispose();
                _latestVersionColorTimer?.Dispose();
                _updateCardHeightTimer?.Dispose();
                _updateDetailsRevealTimer?.Dispose();
                _tabUnderlineTimer?.Dispose();
            };

            switch1.Checked = Animation = AntdUI.Config.Animation;
            switch2.Checked = ShadowEnabled = AntdUI.Config.ShadowEnabled;
            switch3.Checked = ShowInWindow = AntdUI.Config.ShowInWindow;
            switch4.Checked = ScrollBarHide = AntdUI.Config.ScrollBarHide;
            switch5.Checked = TextRenderingHighQuality = AntdUI.Config.TextRenderingHighQuality;
            var cfg = ConfigHelper.Load();
            switch6.Checked = MinimizeToTray = cfg.MinimizeToTray;
            switch7.Checked = StartWithWindows = GetStartWithWindows();
            switch8.Checked = CloseAfterLaunch = cfg.CloseAfterLaunch;
            switch9.Checked = HideToTrayOnLaunch = cfg.HideToTrayOnLaunch;
            switch11.Checked = UseHardLink = cfg.UseHardLink;
            _dualLaunchSwitch.Checked = cfg.AllowDualLaunch;
            UpdateDualLaunchVisibility();
            _hideGameNotices.Checked = cfg.HideGameNotices;
            _hideThemeButton.Checked = cfg.HideThemeButton;
            _hideLanguageButton.Checked = cfg.HideLanguageButton;
            _hideMoreButton.Checked = cfg.HideMoreButton;
            switch12.Checked = HideToolSidebar = cfg.HideToolSidebar;
            _showGameDataSwitch.Checked = ShowGameData = cfg.ShowGameData;
            CheckGameUpdates = cfg.CheckGameUpdates;
            UpdateDownloadSource = UpdateHelper.NormalizeDownloadSource(cfg.UpdateDownloadSource);
            _netdiskSourceMode = UpdateHelper.IsNetdiskDownloadSource(UpdateDownloadSource);
            RefreshUpdateDownloadSourceUi();
            _archiveLauncherImagesSwitch.Checked = ArchiveLauncherImages = cfg.ArchiveLauncherImages;

            switch1.CheckedChanged += (s, e) => { Animation = e.Value; };
            switch2.CheckedChanged += (s, e) => { ShadowEnabled = e.Value; };
            switch3.CheckedChanged += (s, e) => { ShowInWindow = e.Value; };
            switch4.CheckedChanged += (s, e) => { ScrollBarHide = e.Value; };
            switch5.CheckedChanged += (s, e) => { TextRenderingHighQuality = e.Value; };
            switch6.CheckedChanged += (s, e) => { MinimizeToTray = e.Value; };
            switch7.CheckedChanged += (s, e) => { StartWithWindows = e.Value; };
            switch8.CheckedChanged += (s, e) => { CloseAfterLaunch = e.Value; };
            switch9.CheckedChanged += (s, e) => { HideToTrayOnLaunch = e.Value; };
            switch11.CheckedChanged += (s, e) =>
            {
                UseHardLink = e.Value;
                UpdateDualLaunchVisibility();
            };
            _showGameDataSwitch.CheckedChanged += (s, e) => { ShowGameData = e.Value; };
            switch12.CheckedChanged += (s, e) => { HideToolSidebar = e.Value; };
            _archiveLauncherImagesSwitch.CheckedChanged += (s, e) => { ArchiveLauncherImages = e.Value; };

            BindUpdatePanel();
            Load += (s, e) => LoadUpdateFromCache();
        }

        private void UpdateDualLaunchVisibility()
        {
            _dualLaunchText.Enabled = _dualLaunchSwitch.Enabled = UseHardLink;
            var dark = AntdUI.Config.IsDark;
            _dualLaunchSwitch.Fill = UseHardLink ? null :
                (dark ? Color.FromArgb(82, 87, 94) : Color.FromArgb(190, 194, 200));
            _dualLaunchSwitch.ForeColor = UseHardLink ? null :
                (dark ? Color.FromArgb(136, 141, 148) : Color.FromArgb(235, 237, 240));
            var muted = dark ? Color.FromArgb(119, 126, 136) : Color.FromArgb(155, 160, 168);
            _dualLaunchLabel.ForeColor = UseHardLink ? label11.ForeColor : muted;
            _dualLaunchDescription.ForeColor = UseHardLink
                ? (dark ? AppTheme.DarkForegroundSecondary : Color.FromArgb(112, 118, 128))
                : muted;
            _dualLaunchSwitch.Invalidate();
        }

        private void AddVisibilityOption(int row, string name, AntdUI.Switch toggle)
        {
            tableSoftware.RowCount = Math.Max(tableSoftware.RowCount, row + 1);
            while (tableSoftware.RowStyles.Count <= row)
                tableSoftware.RowStyles.Add(new RowStyle(SizeType.Absolute, 46F));

            var key = "App.Setting." + name;
            tableSoftware.Controls.Add(new AntdUI.Label
            {
                Dock = DockStyle.Fill, Text = L(key), LocalizationText = key
            }, 0, row);
            toggle.Anchor = AnchorStyles.None;
            toggle.Size = DSize(50, 30);
            tableSoftware.Controls.Add(toggle, 1, row);
        }

        private void AddGameDataOption()
        {
            const int row = GameDataRow;
            tableSoftware.RowCount++;
            tableSoftware.RowStyles.Add(new RowStyle(SizeType.Absolute, 46F));
            foreach (Control control in tableSoftware.Controls)
                if (tableSoftware.GetRow(control) >= row)
                    tableSoftware.SetRow(control, tableSoftware.GetRow(control) + 1);
            var label = new AntdUI.Label
            {
                Dock = DockStyle.Fill,
                Text = L("App.Setting.ShowGameData"),
                LocalizationText = "App.Setting.ShowGameData",
                Name = "labelShowGameData"
            };
            _showGameDataSwitch = new AntdUI.Switch
            {
                Anchor = AnchorStyles.None,
                Size = DSize(50, 30),
                Name = "switchShowGameData"
            };
            tableSoftware.Controls.Add(label, 0, row);
            tableSoftware.Controls.Add(_showGameDataSwitch, 1, row);
        }
        private void OpenArchiveFolder(object sender, EventArgs e)
        {
            try
            {
                var folder = GameCoverCache.LauncherArchiveRoot;
                Directory.CreateDirectory(folder);
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(folder)
                {
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                LogHelper.LogError(ex, "OpenArchiveFolder");
                AntdUI.Message.error(form, L("App.Setting.OpenArchiveFolderFailed"));
            }
        }

        private void AddArchiveLauncherImagesOption()
        {
            _archiveLauncherImagesLabel = new AntdUI.Label
            {
                Dock = DockStyle.Fill,
                Name = "labelArchiveLauncherImages",
                Text = L("App.Setting.ArchiveLauncherImages"),
                LocalizationText = "App.Setting.ArchiveLauncherImages",
                TabIndex = 0,
            };
            _archiveLauncherImagesSwitch = new AntdUI.Switch
            {
                Anchor = AnchorStyles.None,
                Name = "switchArchiveLauncherImages",
                Size = new Size(50, 30),
                TabIndex = 0,
            };

            if (tableSoftware.RowCount < 15)
                tableSoftware.RowCount = 15;
            while (tableSoftware.RowStyles.Count < tableSoftware.RowCount)
                tableSoftware.RowStyles.Add(new RowStyle(SizeType.Absolute, 46F));

            foreach (Control option in tableSoftware.Controls)
            {
                if (tableSoftware.GetRow(option) >= ArchiveRow)
                    tableSoftware.SetRow(option, tableSoftware.GetRow(option) + 1);
            }

            tableSoftware.RowStyles[ArchiveRow].SizeType = SizeType.Absolute;
            tableSoftware.RowStyles[ArchiveRow].Height = 46F;
            tableSoftware.RowStyles[13].SizeType = SizeType.Absolute;
            tableSoftware.RowStyles[13].Height = 46F;
            tableSoftware.RowStyles[14].SizeType = SizeType.Absolute;
            tableSoftware.RowStyles[14].Height = 20F;
            var archivePanel = new Panel { Dock = DockStyle.Fill, Margin = _archiveLauncherImagesLabel.Margin };
            var openArchive = new AntdUI.Button
            {
                Text = L("App.Setting.OpenArchiveFolder"),
                IconSvg = "FolderOpenOutlined",
                IconRatio = .7F,
                IconGap = .18F,
                Ghost = true,
                BorderWidth = 0,
                WaveSize = 0,
                Font = new Font("Microsoft YaHei UI", 8.5F)
            };
            openArchive.Click += OpenArchiveFolder;
            archivePanel.Controls.Add(openArchive);
            archivePanel.Controls.Add(_archiveLauncherImagesLabel);
            _archiveLauncherImagesLabel.Dock = DockStyle.None;
            archivePanel.Layout += (_, _) =>
            {
                var textSize = TextRenderer.MeasureText(openArchive.Text, openArchive.Font);
                var width = textSize.Width + textSize.Height + D(12);
                var height = Math.Min(archivePanel.Height, textSize.Height + D(8));
                var left = Math.Max(0, archivePanel.Width - width);
                openArchive.SetBounds(left, (archivePanel.Height - height) / 2, width, height);
                _archiveLauncherImagesLabel.SetBounds(0, 0, left, archivePanel.Height);
            };
            tableSoftware.Controls.Add(archivePanel, 0, ArchiveRow);
            tableSoftware.Controls.Add(_archiveLauncherImagesSwitch, 1, ArchiveRow);
        }

        private void HideInternalUiOptions()
        {
            var controls = new Control[]
            {
                label1, switch1,
                label2, switch2,
                label3, switch3,
                label4, switch4,
                label5, switch5,
            };

            foreach (var control in controls)
                control.Visible = false;

            for (int i = 0; i < 5 && i < tableSoftware.RowStyles.Count; i++)
            {
                tableSoftware.RowStyles[i].SizeType = SizeType.Absolute;
                tableSoftware.RowStyles[i].Height = 0F;
            }
        }

        private void ApplyThemeColors()
        {
            if (!AntdUI.Config.IsDark) return;

            BackColor = AppTheme.DarkBackground;
            ForeColor = AppTheme.DarkForeground;
            panelLeft.BackColor = AppTheme.DarkBackground;
            panelRight.BackColor = AppTheme.DarkBackground;
            scrollSoftware.BackColor = AppTheme.DarkBackground;
            panelLog.BackColor = AppTheme.DarkBackground;
            panelUpdate.BackColor = AppTheme.DarkBackground;
            tableSoftware.BackColor = _softwareCard != null ? AppTheme.DarkSurface : AppTheme.DarkBackground;
            if (_tabBar != null) _tabBar.BackColor = AppTheme.DarkBackground;
            if (_settingTitle != null) _settingTitle.ForeColor = AppTheme.DarkForeground;
            if (_tabUnderline != null) _tabUnderline.BackColor = Color.Transparent;
            if (_logHeader != null) _logHeader.BackColor = AppTheme.DarkBackground;
            if (_logTitle != null) _logTitle.ForeColor = AppTheme.DarkForeground;

            if (_logCard != null)
            {
                _logCard.FillColor = AppTheme.DarkSurface;
                _logCard.BorderColor = Color.FromArgb(66, 72, 82);
            }
            if (_logScrollBar != null)
                _logScrollBar.BackColor = AppTheme.DarkSurface;
            if (_softwareCard != null)
            {
                _softwareCard.FillColor = AppTheme.DarkSurface;
                _softwareCard.BorderColor = Color.FromArgb(66, 72, 82);
            }
            txtLog.BackColor = AppTheme.DarkSurface;
            txtLog.ForeColor = AppTheme.DarkForegroundSecondary;
            txtChangelog.BackColor = Color.FromArgb(24, 29, 36);
            txtChangelog.ForeColor = Color.FromArgb(218, 232, 255);
        }

        private void ApplyModernLayout()
        {
            var surface = AntdUI.Config.IsDark ? AppTheme.DarkBackground : Color.FromArgb(250, 252, 255);
            var cardBack = AntdUI.Config.IsDark ? AppTheme.DarkSurface : Color.White;
            var border = AntdUI.Config.IsDark ? Color.FromArgb(66, 72, 82) : Color.FromArgb(214, 221, 232);
            var normalText = AntdUI.Config.IsDark ? AppTheme.DarkForeground : Color.FromArgb(24, 28, 34);
            var subtleText = AntdUI.Config.IsDark ? AppTheme.DarkForegroundSecondary : Color.FromArgb(112, 118, 128);

            BackColor = surface;
            panelLeft.Visible = false;
            dividerV.Visible = false;
            panelLeft.BackColor = surface;
            panelRight.BackColor = surface;
            panelRight.Dock = DockStyle.Fill;
            panelRight.Padding = new Padding(D(14), D(66), D(14), D(12));
            panelLog.BackColor = surface;
            panelUpdate.BackColor = surface;
            scrollSoftware.BackColor = surface;
            scrollSoftware.Padding = new Padding(0);

            dividerV.Width = 1;

            BuildTopTabs(surface, normalText, subtleText);
            BuildSoftwareCard(cardBack, border, normalText, subtleText);

            tableSoftware.BackColor = cardBack;
            tableSoftware.Padding = new Padding(0);
            foreach (Control control in tableSoftware.Controls)
            {
                if (control is AntdUI.Label label)
                {
                    label.Font = new Font("Microsoft YaHei UI", 9.5F);
                    label.ForeColor = normalText;
                    label.TextAlign = ContentAlignment.MiddleLeft;
                }
            }

            _archiveLauncherImagesLabel.Font = label6.Font;
            _archiveLauncherImagesLabel.ForeColor = normalText;
            _archiveLauncherImagesLabel.TextAlign = ContentAlignment.MiddleLeft;
            _dualLaunchText.BackColor = cardBack;
            _dualLaunchLabel.Font = label11.Font;
            _dualLaunchLabel.ForeColor = normalText;
            _dualLaunchDescription.Font = new Font(label11.Font.FontFamily,
                label11.Font.SizeInPoints - 2F * 72F / 96F, FontStyle.Regular, GraphicsUnit.Point);
            _dualLaunchDescription.ForeColor = subtleText;

            panelLog.Padding = Padding.Empty;
            _logCard = WrapTextBox(panelLog, txtLog, cardBack, border);
            _logCard.Dock = DockStyle.None;
            _logCard.Padding = new Padding(D(12), D(14), D(12), D(10));
            BuildLogScrollBar(cardBack);
            BuildLogHeader(surface, normalText, subtleText);
            txtLog.Font = new Font("Consolas", 9F);
            txtLog.BackColor = cardBack;
            txtLog.ForeColor = normalText;
            txtLog.BorderStyle = BorderStyle.None;
            txtLog.ScrollBars = RichTextBoxScrollBars.None;
            txtLog.MouseWheel += HandleLogMouseWheel;
            txtLog.VScroll += (s, e) => UpdateLogScrollBar();
            txtLog.TextChanged += (s, e) => UpdateLogScrollBar();

            panelUpdate.Padding = Padding.Empty;
            BuildUpdateHeader(cardBack, border, normalText, subtleText);
            lblCurrentVersionTitle.ForeColor = subtleText;
            lblLatestVersionTitle.ForeColor = subtleText;
            lblCurrentVersion.ForeColor = subtleText;
            lblLatestVersion.ForeColor = LatestVersionStaticColor;
            lblCurrentVersion.Font = new Font("Microsoft YaHei UI", 11.5F, FontStyle.Bold);
            lblLatestVersion.Font = new Font("Microsoft YaHei UI", 14F, FontStyle.Bold);
            btnCheckUpdate.Radius = 6;
            btnCheckUpdate.Type = AntdUI.TTypeMini.Primary;

            if (txtChangelog.Parent != _updateNotesCard)
            {
                txtChangelog.Parent?.Controls.Remove(txtChangelog);
                _updateNotesCard.Controls.Add(txtChangelog);
            }
            txtChangelog.Visible = false;
            txtChangelog.ReadOnly = true;
            txtChangelog.TabStop = false;
            txtChangelog.ShortcutsEnabled = false;
            txtChangelog.DetectUrls = false;
            txtChangelog.BorderStyle = BorderStyle.None;
            txtChangelog.ScrollBars = RichTextBoxScrollBars.None;
            txtChangelog.Dock = DockStyle.None;
            txtChangelog.Font = new Font("Microsoft YaHei UI", 9.75F, FontStyle.Regular);
            txtChangelog.BackColor = _updateNotesCard.FillColor;
            txtChangelog.ForeColor = normalText;
            txtChangelog.WordWrap = true;
            txtChangelog.MouseWheel += HandleUpdateChangelogMouseWheel;
            txtChangelog.VScroll += (s, e) => UpdateChangelogScrollBar();
            txtChangelog.TextChanged += (s, e) =>
            {
                if (!_renderingUpdateChangelog)
                    UpdateChangelogScrollBar();
            };
            if (_updateChangelogScrollBar != null)
            {
                _updateChangelogScrollBar.Visible = false;
                _updateChangelogScrollBar.BringToFront();
            }

            if (panelUpdateButtons.Parent != _updateHeaderCard)
            {
                panelUpdateButtons.Parent?.Controls.Remove(panelUpdateButtons);
                _updateHeaderCard.Controls.Add(panelUpdateButtons);
            }
            panelUpdateButtons.BackColor = _updateHeaderCard.FillColor;
            panelUpdateButtons.Padding = new Padding(0);
            panelUpdateButtons.Visible = false;
            ConfigureUpdateButtons(surface, border, normalText);
            lblDownloadStatus.ForeColor = subtleText;
            LayoutUpdateHeader();
        }

        private void BuildUpdateHeader(Color cardBack, Color border, Color normalText, Color subtleText)
        {
            if (tableUpdate.Parent != panelUpdate)
                return;

            panelUpdate.Controls.Remove(tableUpdate);
            panelUpdate.Controls.Remove(txtChangelog);
            panelUpdate.Controls.Remove(panelUpdateButtons);
            tableUpdate.Controls.Remove(lblCurrentVersionTitle);
            tableUpdate.Controls.Remove(lblLatestVersionTitle);
            tableUpdate.Controls.Remove(lblCurrentVersion);
            tableUpdate.Controls.Remove(lblLatestVersion);
            tableUpdate.Controls.Remove(btnCheckUpdate);

            _updateHeaderCard = new RoundedPanel
            {
                Dock = DockStyle.Top,
                Height = UpdateCardCompactPixelHeight,
                Padding = new Padding(D(18)),
                FillColor = cardBack,
                BorderColor = border,
                AccentColor = Color.FromArgb(22, 119, 255),
                ShowAccent = false,
                Radius = 10,
            };

            _updateHeaderTitle = new AntdUI.Label
            {
                Text = L("App.Update.ModalTitle"),
                Size = DSize(240, 30),
                Font = new Font("Microsoft YaHei UI", 13F, FontStyle.Bold),
                ForeColor = normalText,
            };
            _updateHeaderSubtitle = new AntdUI.Label
            {
                Text = L("App.Update.CurrentVersion") + "：",
                Size = DSize(IsEnglishUi ? 112 : 76, 24),
                Font = new Font("Microsoft YaHei UI", 9F),
                ForeColor = subtleText,
            };

            lblCurrentVersionTitle.Text = "";
            lblCurrentVersionTitle.Size = DSize(1, 1);
            lblCurrentVersionTitle.Dock = DockStyle.None;
            lblCurrentVersionTitle.Font = new Font("Microsoft YaHei UI", 9F);
            lblCurrentVersion.Size = DSize(96, 24);
            lblCurrentVersion.Dock = DockStyle.None;
            lblCurrentVersion.ForeColor = subtleText;

            _updateHeaderArrow = new AntdUI.Label
            {
                Text = "",
                Size = DSize(1, 1),
                TextAlign = ContentAlignment.MiddleCenter,
                Font = new Font("Microsoft YaHei UI", 11F, FontStyle.Bold),
                ForeColor = Color.FromArgb(22, 119, 255),
            };

            lblLatestVersionTitle.LocalizationText = null;
            lblLatestVersionTitle.Text = L("App.Update.LatestVersion") + "：";
            lblLatestVersionTitle.Size = DSize(IsEnglishUi ? 104 : 76, 24);
            lblLatestVersionTitle.Dock = DockStyle.None;
            lblLatestVersionTitle.Font = new Font("Microsoft YaHei UI", 9F);
            lblLatestVersionTitle.ForeColor = subtleText;
            lblLatestVersion.Size = DSize(96, 24);
            lblLatestVersion.Dock = DockStyle.None;
            lblLatestVersion.ForeColor = LatestVersionStaticColor;

            btnCheckUpdate.LocalizationText = null;
            btnCheckUpdate.Text = L("App.Update.CheckUpdate");
            btnCheckUpdate.Dock = DockStyle.None;
            btnCheckUpdate.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            btnCheckUpdate.Ghost = true;
            btnCheckUpdate.BorderWidth = 1F;

            _updateNotesCard = new RoundedPanel
            {
                FillColor = AntdUI.Config.IsDark
                    ? Color.FromArgb(25, 30, 37)
                    : Color.FromArgb(248, 250, 253),
                BorderColor = AntdUI.Config.IsDark
                    ? Color.FromArgb(54, 62, 74)
                    : Color.FromArgb(224, 230, 238),
                Radius = 8,
            };
            _updateMarkdownLinkColor = AntdUI.Config.IsDark
                ? Color.FromArgb(88, 166, 255)
                : Color.FromArgb(9, 105, 218);
            _updateMarkdownDividerColor = AntdUI.Config.IsDark
                ? Color.FromArgb(54, 62, 74)
                : Color.FromArgb(208, 215, 222);
            txtChangelog.Text = L("App.Update.ChangelogHint");
            _updateChangelogScrollBar = new ThinScrollBar(
                AntdUI.Config.IsDark ? Color.FromArgb(48, 52, 60) : Color.FromArgb(236, 240, 246),
                AntdUI.Config.IsDark ? Color.FromArgb(118, 128, 146) : Color.FromArgb(156, 166, 182));
            _updateChangelogScrollBar.Visible = false;
            _updateChangelogScrollBar.BackColor = _updateNotesCard.FillColor;
            _updateChangelogScrollBar.ScrollRequested += ScrollUpdateChangelogToTrackTop;
            _updateChangelogScrollBar.MouseWheel += HandleUpdateChangelogMouseWheel;
            _updateChangelogScrollBar.MouseEnter += (s, e) => RevealUpdateScrollBar(autoHide: false);
            _updateChangelogScrollBar.MouseLeave += (s, e) => ScheduleUpdateScrollBarHide();
            _updateChangelogScrollBar.DragEnded += () =>
            {
                UpdateChangelogScrollBar();
                ScheduleUpdateScrollBarHide();
            };
            _updateHeaderCard.MouseEnter += (s, e) => RevealUpdateScrollBar(autoHide: false);
            _updateHeaderCard.MouseLeave += (s, e) => ScheduleUpdateScrollBarHide();
            _updateNotesCard.MouseEnter += (s, e) => RevealUpdateScrollBar(autoHide: false);
            _updateNotesCard.MouseLeave += (s, e) => ScheduleUpdateScrollBarHide();
            txtChangelog.MouseEnter += (s, e) => RevealUpdateScrollBar(autoHide: false);
            txtChangelog.MouseLeave += (s, e) => ScheduleUpdateScrollBarHide();
            _updateScrollHideTimer = new System.Windows.Forms.Timer { Interval = 900 };
            _updateScrollHideTimer.Tick += (s, e) =>
            {
                if (_updateChangelogScrollBar == null || _updateChangelogScrollBar.IsDisposed) return;
                if (_updateChangelogScrollBar.IsDragging || IsMouseInside(txtChangelog) || IsMouseInside(_updateChangelogScrollBar)) return;
                _updateScrollHideTimer.Stop();
                _updateChangelogScrollBar.Visible = false;
            };
            _updateAutoOption = new AntdUI.Label
            {
                Text = L("App.Update.ReleaseDatePending"),
                Size = DSize(IsEnglishUi ? 260 : 220, 24),
                Font = new Font("Microsoft YaHei UI", 9F),
                ForeColor = subtleText,
            };
            _updateNotifyOption = new AntdUI.Label
            {
                Text = L("App.Update.UpdateSizePending"),
                Size = DSize(IsEnglishUi ? 260 : 220, 24),
                Font = new Font("Microsoft YaHei UI", 9F),
                ForeColor = subtleText,
            };

            _updateHeaderCard.Resize += (s, e) =>
            {
                if (_updateHeaderCard.ClientSize.Width != _lastUpdateHeaderLayoutWidth)
                    LayoutUpdateHeader();
            };
            _updateHeaderCard.Controls.Add(_updateHeaderTitle);
            _updateHeaderCard.Controls.Add(_updateHeaderSubtitle);
            _updateHeaderCard.Controls.Add(lblCurrentVersionTitle);
            _updateHeaderCard.Controls.Add(lblCurrentVersion);
            _updateHeaderCard.Controls.Add(_updateHeaderArrow);
            _updateHeaderCard.Controls.Add(lblLatestVersionTitle);
            _updateHeaderCard.Controls.Add(lblLatestVersion);
            _updateHeaderCard.Controls.Add(btnCheckUpdate);
            _updateNotesCard.Controls.Add(txtChangelog);
            _updateNotesCard.Controls.Add(_updateChangelogScrollBar);
            _updateHeaderCard.Controls.Add(_updateNotesCard);
            _updateHeaderCard.Controls.Add(_updateAutoOption);
            _updateHeaderCard.Controls.Add(_updateNotifyOption);
            panelUpdate.Controls.Add(_updateHeaderCard);
            _updateHeaderCard.BringToFront();
            SetUpdateDetailsVisible(false);
            LayoutUpdateHeader();
        }

        private void SetUpdateDetailsVisible(bool visible)
        {
            if (_updateNotesCard != null) _updateNotesCard.Visible = visible;
            if (txtChangelog != null) txtChangelog.Visible = visible;
            if (_updateAutoOption != null) _updateAutoOption.Visible = visible;
            if (_updateNotifyOption != null) _updateNotifyOption.Visible = visible;
            if (!visible && _updateChangelogScrollBar != null)
                _updateChangelogScrollBar.Visible = false;
        }

        private void CompleteUpdateCardExpansion()
        {
            if (_updateHeaderCard == null || _updateHeaderCard.IsDisposed) return;

            _updateDetailsRevealTimer?.Stop();
            _updateCardHeightTimer?.Stop();
            _updateHeaderCard.Height = UpdateCardTargetHeight;
            SetUpdateDetailsVisible(_updateCardExpanded);
            if (_showUpdateButtonsAfterExpand)
                panelUpdateButtons.Visible = true;
            LayoutUpdateHeader();
            UpdateChangelogScrollBar();
            _updateHeaderCard.Invalidate();
        }

        private void SetUpdateCardExpanded(bool expanded, bool animate, bool showButtonsWhenExpanded = false)
        {
            if (_updateHeaderCard == null) return;

            _updateDetailsRevealTimer?.Stop();
            _updateCardExpanded = expanded;
            _showUpdateButtonsAfterExpand = expanded && showButtonsWhenExpanded;
            var shouldAnimate = animate &&
                AntdUI.Config.Animation &&
                IsHandleCreated &&
                _updateHeaderCard.Height != UpdateCardTargetHeight;
            SetUpdateDetailsVisible(expanded && !shouldAnimate);

            if (!expanded || (expanded && shouldAnimate))
            {
                panelUpdateButtons.Visible = false;
                progressDownload.Visible = false;
                progressDownload.Loading = false;
            }

            if (!shouldAnimate)
            {
                _updateCardHeightTimer?.Stop();
                _updateHeaderCard.Height = UpdateCardTargetHeight;
                SetUpdateDetailsVisible(expanded);
                if (_showUpdateButtonsAfterExpand)
                    panelUpdateButtons.Visible = true;
                LayoutUpdateHeader();
                return;
            }

            if (_updateCardHeightTimer == null)
            {
                _updateCardHeightTimer = new System.Windows.Forms.Timer { Interval = AnimationFrameHelper.GetFrameInterval(this) };
                _updateCardHeightTimer.Tick += (s, e) =>
                {
                    if (_updateHeaderCard == null || _updateHeaderCard.IsDisposed)
                    {
                        _updateCardHeightTimer.Stop();
                        return;
                    }

                    var delta = UpdateCardTargetHeight - _updateHeaderCard.Height;
                    if (Math.Abs(delta) <= 2)
                    {
                        CompleteUpdateCardExpansion();
                        return;
                    }

                    var step = Math.Max(10, Math.Abs(delta) / 4);
                    _updateHeaderCard.Height += Math.Sign(delta) * step;
                };
            }

            AnimationFrameHelper.ApplyFrameInterval(_updateCardHeightTimer, this);
            _updateCardHeightTimer.Start();
            if (expanded)
            {
                if (_updateDetailsRevealTimer == null)
                {
                    _updateDetailsRevealTimer = new System.Windows.Forms.Timer { Interval = 280 };
                    _updateDetailsRevealTimer.Tick += (s, e) => CompleteUpdateCardExpansion();
                }
                _updateDetailsRevealTimer.Start();
            }
        }

        private void LayoutUpdateHeader()
        {
            if (_updateHeaderCard == null) return;

            var width = _updateHeaderCard.ClientSize.Width;
            if (width <= 0) return;
            _lastUpdateHeaderLayoutWidth = width;

            var margin = D(18);
            var contentWidth = Math.Max(D(300), width - margin * 2);
            _updateHeaderTitle.Location = new Point(margin, D(18));
            var checkTextWidth = TextRenderer.MeasureText(
                btnCheckUpdate.Text,
                btnCheckUpdate.Font,
                Size.Empty,
                TextFormatFlags.NoPadding).Width;
            var checkButtonMinWidth = D(IsEnglishUi ? 156 : 104);
            var checkButtonWidth = Math.Min(
                Math.Max(checkButtonMinWidth, checkTextWidth + D(44)),
                Math.Max(checkButtonMinWidth, contentWidth - D(180)));
            var buttonHeight = Math.Max(D(34), TextRenderer.MeasureText(btnCheckUpdate.Text, btnCheckUpdate.Font).Height + D(12));
            btnCheckUpdate.Size = new Size(checkButtonWidth, buttonHeight);
            btnCheckUpdate.Location = new Point(width - btnCheckUpdate.Width - margin, D(20));
            if (btnCheckUpdate.Left < _updateHeaderTitle.Right + D(12))
                btnCheckUpdate.Location = new Point(margin, D(52));

            var stackedButton = btnCheckUpdate.Left == margin;
            var versionTop = stackedButton ? btnCheckUpdate.Bottom + D(12) : D(58);
            _updateHeaderSubtitle.Location = new Point(margin, versionTop);
            lblCurrentVersion.Location = new Point(_updateHeaderSubtitle.Right + D(4), versionTop);
            lblCurrentVersion.Size = DSize(100, 26);
            lblLatestVersionTitle.Location = new Point(margin, versionTop + D(28));
            lblLatestVersion.Location = new Point(lblLatestVersionTitle.Right + D(4), versionTop + D(28));
            lblLatestVersion.Size = DSize(126, 30);
            lblCurrentVersionTitle.Visible = false;
            _updateHeaderArrow.Visible = false;

            if (_updateDownloadSourceSelect != null)
            {
                var selector = _updateDownloadSourceSelect;
                selector.Size = new Size(D(IsEnglishUi ? 142 : 115), buttonHeight);
                selector.Location = new Point(width - margin - selector.Width, versionTop + D(6));
                selector.BringToFront();
            }

            var notesTop = versionTop + D(70);
            _updateNotesCard.Location = new Point(margin, notesTop);
            _updateNotesCard.Size = new Size(Math.Max(D(120), contentWidth), stackedButton ? D(120) : D(150));
            txtChangelog.Location = new Point(D(14), D(10));
            txtChangelog.Size = new Size(
                Math.Max(D(80), _updateNotesCard.ClientSize.Width - D(42)),
                Math.Max(D(40), _updateNotesCard.ClientSize.Height - D(20)));
            if (_updateChangelogScrollBar != null)
            {
                _updateChangelogScrollBar.Location = new Point(
                    Math.Max(0, _updateNotesCard.ClientSize.Width - D(16)),
                    D(10));
                _updateChangelogScrollBar.Size = new Size(
                    D(8),
                    Math.Max(D(40), _updateNotesCard.ClientSize.Height - D(20)));
                _updateChangelogScrollBar.BringToFront();
                UpdateChangelogScrollBar();
            }
            _updateAutoOption.Location = new Point(margin, _updateNotesCard.Bottom + D(18));
            _updateNotifyOption.Location = new Point(margin, _updateAutoOption.Bottom + D(2));

            var downloadPanelHeight = _isDownloadingUpdate || progressDownload.Visible ? D(76) : D(38);
            var downloadTop = UpdateCardExpandedPixelHeight - margin - downloadPanelHeight;
            panelUpdateButtons.Location = new Point(margin, Math.Max(_updateNotifyOption.Bottom + D(14), downloadTop));
            panelUpdateButtons.Size = new Size(contentWidth, downloadPanelHeight);
            if (btnDownloadSetup.Parent is Panel buttonPanel)
            {
                buttonPanel.Dock = DockStyle.None;
                buttonPanel.Location = new Point(0, 0);
                buttonPanel.Size = new Size(contentWidth, D(38));
                var setupWidth = Math.Max(D(IsEnglishUi ? 126 : 108), TextRenderer.MeasureText(btnDownloadSetup.Text, btnDownloadSetup.Font).Width + D(34));
                var portableWidth = Math.Max(D(IsEnglishUi ? 118 : 112), TextRenderer.MeasureText(btnDownloadPortable.Text, btnDownloadPortable.Font).Width + D(34));
                var cancelWidth = Math.Max(
                    D(IsEnglishUi ? 152 : 104),
                    TextRenderer.MeasureText(
                        btnCancelDownload.Text,
                        btnCancelDownload.Font,
                        Size.Empty,
                        TextFormatFlags.NoPadding).Width + D(34));
                var gap = D(12);
                var smallButtonHeight = Math.Max(D(34), TextRenderer.MeasureText(btnDownloadSetup.Text, btnDownloadSetup.Font).Height + D(12));
                btnDownloadSetup.Size = new Size(setupWidth, smallButtonHeight);
                btnDownloadSetup.Location = new Point(0, D(5));
                btnDownloadPortable.Size = new Size(portableWidth, smallButtonHeight);
                btnDownloadPortable.Location = new Point(setupWidth + gap, D(5));
                btnCancelDownload.Size = new Size(cancelWidth, smallButtonHeight);
                btnCancelDownload.Location = new Point(_isDownloadingUpdate ? 0 : setupWidth + portableWidth + gap * 2, D(5));

                var fallbackWidth = btnFallback.Visible
                    ? Math.Max(D(148), TextRenderer.MeasureText(btnFallback.Text, btnFallback.Font).Width + D(34))
                    : 0;
                if (btnFallback.Visible)
                {
                    btnFallback.Size = new Size(fallbackWidth, smallButtonHeight);
                    btnFallback.Location = new Point(0, D(5));
                }
            }
            lblDownloadStatus.Dock = DockStyle.None;
            if (_isDownloadingUpdate)
            {
                var cancelWidth = Math.Max(
                    D(IsEnglishUi ? 152 : 104),
                    TextRenderer.MeasureText(
                        btnCancelDownload.Text,
                        btnCancelDownload.Font,
                        Size.Empty,
                        TextFormatFlags.NoPadding).Width + D(34));
                lblDownloadStatus.Location = new Point(cancelWidth + D(12), D(9));
                lblDownloadStatus.Size = new Size(Math.Max(D(80), contentWidth - cancelWidth - D(12)), D(24));
            }
            else
            {
                lblDownloadStatus.Location = new Point(0, D(40));
                lblDownloadStatus.Size = new Size(contentWidth, D(20));
            }
            progressDownload.Dock = DockStyle.None;
            progressDownload.Location = new Point(0, _isDownloadingUpdate ? D(52) : D(58));
            progressDownload.Size = new Size(Math.Max(D(160), contentWidth), D(20));
            progressDownload.Animation = 220;
            progressDownload.LoadingFull = false;
        }

        private void ConfigureUpdateButtons(Color surface, Color border, Color normalText)
        {
            btnDownloadSetup.Text = L(ManagedUpdate ? "App.Update.ApplyRestart" : "App.Update.SetupDownload");
            btnDownloadSetup.LocalizationText = null;
            btnDownloadSetup.Type = AntdUI.TTypeMini.Success;
            btnDownloadSetup.Radius = 6;

            var buttonBorder = AntdUI.Config.IsDark ? Color.FromArgb(82, 90, 104) : Color.FromArgb(196, 205, 218);
            var buttonHover = AntdUI.Config.IsDark ? Color.FromArgb(218, 226, 238) : Color.FromArgb(76, 86, 102);
            var buttonActive = AntdUI.Config.IsDark ? Color.FromArgb(238, 242, 248) : Color.FromArgb(48, 58, 72);

            btnDownloadPortable.Text = L("App.Update.Portable");
            btnDownloadPortable.LocalizationText = null;
            btnDownloadPortable.Type = AntdUI.TTypeMini.Default;
            btnDownloadPortable.Ghost = true;
            btnDownloadPortable.BorderWidth = 1F;
            btnDownloadPortable.DefaultBorderColor = buttonBorder;
            btnDownloadPortable.BackHover = buttonHover;
            btnDownloadPortable.BackActive = buttonActive;
            btnDownloadPortable.Radius = 6;

            btnCancelDownload.Text = L("App.Update.CancelDownload");
            btnCancelDownload.LocalizationText = null;
            btnCancelDownload.Type = AntdUI.TTypeMini.Error;
            btnCancelDownload.Radius = 6;
            EnsureUpdateDownloadSourceControls();
        }
        private void EnsureUpdateDownloadSourceControls()
        {
            if (_updateDownloadSourceSelect == null)
            {
                _updateDownloadSourceSelect = new AntdUI.Select
                {
                    Anchor = AnchorStyles.Top | AnchorStyles.Right,
                    Name = "selectUpdateDownloadSource",
                    Radius = 8,
                    BorderWidth = 1F,
                    DropDownRadius = 8,
                    Placement = AntdUI.TAlignFrom.TR,
                    Font = new Font("Microsoft YaHei UI", 9.5F),
                    AllowClear = false,
                    List = true,
                    ClickSwitchDropdown = true,
                    EnterDropDown = true,
                    Cursor = Cursors.Hand,
                    PlaceholderText = L("App.Setting.UpdateDownloadSource"),
                };
                _updateDownloadSourceSelect.Items.Add(new AntdUI.SelectItem(L("App.Update.SourceGitHub"), UpdateHelper.DownloadSourceGitHub));
                if (!LauncherUpdates.IncludePrereleases)
                    _updateDownloadSourceSelect.Items.Add(new AntdUI.SelectItem(L("App.Update.SourceCnb"), UpdateHelper.DownloadSourceCnb));
                _updateDownloadSourceSelect.Items.Add(new AntdUI.SelectItem(L("App.Update.SourceNetdisk"), UpdateHelper.DownloadSourceNetdisk));
                _updateDownloadSourceSelect.SelectedValue = UpdateHelper.NormalizeDownloadSource(UpdateDownloadSource);
                _updateDownloadSourceSelect.SelectedValueChanged += (s, e) =>
                {
                    if (_syncingDownloadSourceUi) return;
                    if (e.Value is string source)
                        SetUpdateDownloadSource(source, persist: true);
                };
                _updateDownloadSourceSelect.KeyPress += (s, e) => e.Handled = true;
                _updateDownloadSourceSelect.KeyDown += (s, e) =>
                {
                    if (e.KeyCode == Keys.Back ||
                        e.KeyCode == Keys.Delete ||
                        (e.Control && e.KeyCode == Keys.V) ||
                        (e.Control && e.KeyCode == Keys.X))
                    {
                        e.SuppressKeyPress = true;
                        e.Handled = true;
                    }
                };
            }

            if (_updateDownloadSourceMenu == null)
            {
                _updateDownloadSourceMenu = new ContextMenuStrip();
                _updateDownloadSourceMenu.Items.Add(L("App.Update.SourceGitHub"), null, (s, e) =>
                {
                    SetUpdateDownloadSource(UpdateHelper.DownloadSourceGitHub, persist: true);
                });
                if (!LauncherUpdates.IncludePrereleases)
                    _updateDownloadSourceMenu.Items.Add(L("App.Update.SourceCnb"), null, (s, e) =>
                        SetUpdateDownloadSource(UpdateHelper.DownloadSourceCnb, persist: true));
                _updateDownloadSourceMenu.Items.Add(L("App.Update.SourceNetdisk"), null, (s, e) =>
                {
                    SetUpdateDownloadSource(UpdateHelper.DownloadSourceNetdisk, persist: true);
                });
            }

            if (_updateDownloadSourceSelect.Parent != _updateHeaderCard)
                _updateHeaderCard.Controls.Add(_updateDownloadSourceSelect);

            if (btnFallback.ContextMenuStrip == null)
                btnFallback.ContextMenuStrip = _updateDownloadSourceMenu;

            RefreshUpdateDownloadSourceUi();
        }

        private void SetUpdateDownloadSource(string source, bool persist)
        {
            if (_isDownloadingUpdate || !btnCheckUpdate.Enabled) return;
            var previous = UpdateDownloadSource;
            UpdateDownloadSource = UpdateHelper.NormalizeDownloadSource(source);
            _netdiskSourceMode = UpdateHelper.IsNetdiskDownloadSource(UpdateDownloadSource);
            _showFallbackButton = false;

            if (persist)
                PersistUpdateDownloadSource();

            RefreshUpdateDownloadSourceUi();
            if (persist && previous != UpdateDownloadSource && !_netdiskSourceMode)
                _ = CheckUpdateAsync();
        }

        private void PersistUpdateDownloadSource()
        {
            try
            {
                var normalized = UpdateHelper.NormalizeDownloadSource(UpdateDownloadSource);
                ConfigHelper.Update(cfg => cfg.UpdateDownloadSource = normalized);
            }
            catch (Exception ex)
            {
                LogHelper.LogError(ex, "SaveUpdateDownloadSource");
            }
        }

        private void RefreshUpdateDownloadSourceUi()
        {
            if (_updateInfo != null)
                _updateNotifyOption.Text = ManagedUpdate && !_netdiskSourceMode
                    ? L(_updates.Portable ? "App.Update.ManagedPortable" : "App.Update.ManagedSetup")
                    : string.Format(L("App.Update.UpdateSize"), FormatReleaseSize(_updateInfo));
            if (_updateDownloadSourceSelect != null)
            {
                _syncingDownloadSourceUi = true;
                try
                {
                    _updateDownloadSourceSelect.SelectedValue = UpdateHelper.NormalizeDownloadSource(UpdateDownloadSource);
                }
                finally
                {
                    _syncingDownloadSourceUi = false;
                }
            }

            if (_updateDownloadSourceSelect != null)
                _updateDownloadSourceSelect.Visible = true;

            if (btnFallback != null)
            {
                btnFallback.Text = _netdiskSourceMode
                    ? L("App.Update.OpenNetdiskPage")
                    : L("App.Update.Fallback");
                btnFallback.Type = AntdUI.TTypeMini.Warn;
                btnFallback.Ghost = false;
                btnFallback.BorderWidth = 0F;
                btnFallback.Visible = _netdiskSourceMode || _showFallbackButton;
            }

            if (!_isDownloadingUpdate && _hasAvailableUpdate)
            {
                var usePrimaryDownloads = !_netdiskSourceMode && !_showFallbackButton;
                btnDownloadSetup.Visible = usePrimaryDownloads;
                btnDownloadPortable.Visible = usePrimaryDownloads && !ManagedUpdate;
            }

            LayoutUpdateHeader();
        }

        private void BuildTopTabs(Color surface, Color normalText, Color subtleText)
        {
            if (_tabBar == null)
            {
                _tabBar = new Panel
                {
                    Dock = DockStyle.None,
                    Height = D(46),
                    BackColor = surface,
                    Padding = new Padding(0),
                };
                _settingTitle = new AntdUI.Label
                {
                    Text = L("Setting"),
                    Size = DSize(120, 30),
                    Font = new Font("Microsoft YaHei UI", 14F, FontStyle.Bold),
                    ForeColor = normalText,
                    Visible = false,
                };
                _tabUnderline = new AccentUnderline
                {
                    Size = DSize(34, 2),
                    BackColor = Color.Transparent,
                };
                panelRight.Controls.Add(_tabBar);
                _tabBar.Controls.Add(_settingTitle);
                _tabBar.Controls.Add(btnSoftware);
                _tabBar.Controls.Add(_btnPersonalization);
                _tabBar.Controls.Add(btnUpdate);
                _tabBar.Controls.Add(btnLog);
                _tabBar.Controls.Add(_tabUnderline);
                panelRight.Resize += (s, e) => LayoutTopTabs();
                _tabBar.Resize += (s, e) => LayoutTopTabs();
            }
            else
            {
                if (btnSoftware.Parent != _tabBar)
                {
                    btnSoftware.Parent?.Controls.Remove(btnSoftware);
                    _tabBar.Controls.Add(btnSoftware);
                }
                if (btnUpdate.Parent != _tabBar)
                {
                    btnUpdate.Parent?.Controls.Remove(btnUpdate);
                    _tabBar.Controls.Add(btnUpdate);
                }
                if (btnLog.Parent != _tabBar)
                {
                    btnLog.Parent?.Controls.Remove(btnLog);
                    _tabBar.Controls.Add(btnLog);
                }
            }

            _tabBar.BackColor = surface;
            StyleTabButton(btnSoftware, L("App.Setting.Software"), normalText);
            StyleTabButton(_btnPersonalization, L("App.Setting.Personalization"), normalText);
            StyleTabButton(btnUpdate, L("App.Setting.Update"), normalText);
            StyleTabButton(btnLog, L("App.Setting.Log"), normalText);
            _tabBar.BringToFront();
            LayoutTopTabs();
            UpdateTopTabState(0);
        }

        private void LayoutTopTabs()
        {
            if (_tabBar == null) return;

            _tabBar.Location = new Point(panelRight.Padding.Left, D(14));
            _tabBar.Width = Math.Max(D(180), panelRight.ClientSize.Width - panelRight.Padding.Left - panelRight.Padding.Right);

            var y = D(8);
            var x = 0;
            var softwareWidth = Math.Max(D(64), TextRenderer.MeasureText(btnSoftware.Text ?? string.Empty, btnSoftware.Font, Size.Empty, TextFormatFlags.NoPadding).Width + D(24));
            var updateWidth = Math.Max(D(86), TextRenderer.MeasureText(btnUpdate.Text ?? string.Empty, btnUpdate.Font, Size.Empty, TextFormatFlags.NoPadding).Width + D(24));
            var logWidth = Math.Max(D(64), TextRenderer.MeasureText(btnLog.Text ?? string.Empty, btnLog.Font, Size.Empty, TextFormatFlags.NoPadding).Width + D(24));

            LayoutTabButton(btnSoftware, x, y, softwareWidth);
            x += btnSoftware.Width + D(22);
            var personalizationWidth = TextRenderer.MeasureText(_btnPersonalization.Text, _btnPersonalization.Font, Size.Empty, TextFormatFlags.NoPadding).Width + D(24);
            LayoutTabButton(_btnPersonalization, x, y, personalizationWidth);
            x += _btnPersonalization.Width + D(22);
            LayoutTabButton(btnUpdate, x, y, updateWidth);
            x += btnUpdate.Width + D(22);
            LayoutTabButton(btnLog, x, y, logWidth);
            PositionTabUnderline(animate: false);
        }

        private void StyleTabButton(AntdUI.Button button, string text, Color foreColor)
        {
            button.Text = text;
            button.LocalizationText = null;
            button.Dock = DockStyle.None;
            button.Ghost = true;
            button.BorderWidth = 0;
            button.Radius = 6;
            button.Type = AntdUI.TTypeMini.Default;
            button.BackHover = Color.Transparent;
            button.BackActive = Color.Transparent;
            button.WaveSize = 0;
            button.TabStop = false;
            button.Font = new Font("Microsoft YaHei UI", 10F, FontStyle.Regular);
            button.ForeColor = foreColor;
            button.GotFocus += (s, e) => panelRight.Focus();
            button.MouseUp += (s, e) => panelRight.Focus();
        }

        private void LayoutTabButton(AntdUI.Button button, int x, int y, int width)
        {
            button.Location = new Point(x, y);
            button.Size = new Size(width, Math.Max(D(28), TextRenderer.MeasureText(button.Text ?? string.Empty, button.Font).Height + D(8)));
        }

        private void UpdateTopTabState(int tab)
        {
            var normalText = AntdUI.Config.IsDark ? AppTheme.DarkForeground : Color.FromArgb(24, 28, 34);
            var subtleText = AntdUI.Config.IsDark ? AppTheme.DarkForegroundSecondary : Color.FromArgb(112, 118, 128);
            _btnPersonalization.ForeColor = tab == PersonalizationTab ? normalText : subtleText;
            _btnPersonalization.Font = new Font("Microsoft YaHei UI", 9.5F, tab == PersonalizationTab ? FontStyle.Bold : FontStyle.Regular);
            btnSoftware.ForeColor = tab == 0 ? normalText : subtleText;
            btnUpdate.ForeColor = tab == 2 ? normalText : subtleText;
            btnLog.ForeColor = tab == 1 ? normalText : subtleText;
            btnSoftware.Font = new Font("Microsoft YaHei UI", 9.5F, tab == 0 ? FontStyle.Bold : FontStyle.Regular);
            btnUpdate.Font = new Font("Microsoft YaHei UI", 9.5F, tab == 2 ? FontStyle.Bold : FontStyle.Regular);
            btnLog.Font = new Font("Microsoft YaHei UI", 9.5F, tab == 1 ? FontStyle.Bold : FontStyle.Regular);
            PositionTabUnderline();
        }

        private void PositionTabUnderline(bool animate = true)
        {
            if (_tabUnderline == null) return;

            var active = _selectedTab switch { PersonalizationTab => _btnPersonalization, 1 => btnLog, 2 => btnUpdate, _ => btnSoftware };
            var textWidth = TextRenderer.MeasureText(active.Text, active.Font, Size.Empty, TextFormatFlags.NoPadding).Width;
            var underlineWidth = Math.Max(D(24), Math.Min(active.Width - D(14), (int)(textWidth * 0.72F)));
            _tabUnderlineTarget = new Rectangle(
                active.Left + (active.Width - underlineWidth) / 2,
                active.Bottom - D(4),
                underlineWidth,
                D(3));

            if (!animate || !_tabUnderlineInitialized)
            {
                _tabUnderline.Bounds = _tabUnderlineTarget;
                _tabUnderlineInitialized = true;
                _tabUnderlineTimer?.Stop();
                _tabUnderlineStopwatch.Reset();
            }
            else
            {
                StartTabUnderlineAnimation();
            }

            _tabUnderline.BringToFront();
        }

        private void StartTabUnderlineAnimation()
        {
            if (_tabUnderline == null) return;

            _tabUnderlineFrom = _tabUnderline.Bounds;
            if (_tabUnderlineFrom == _tabUnderlineTarget || !AntdUI.Config.Animation)
            {
                _tabUnderline.Bounds = _tabUnderlineTarget;
                _tabUnderlineTimer?.Stop();
                _tabUnderlineStopwatch.Reset();
                return;
            }

            if (_tabUnderlineTimer == null)
            {
                _tabUnderlineTimer = new System.Windows.Forms.Timer { Interval = AnimationFrameHelper.GetFrameInterval(this) };
                _tabUnderlineTimer.Tick += (s, e) => AnimateTabUnderline();
            }

            AnimationFrameHelper.ApplyFrameInterval(_tabUnderlineTimer, this);
            _tabUnderlineStopwatch.Restart();
            if (!_tabUnderlineTimer.Enabled)
                _tabUnderlineTimer.Start();
        }

        private void AnimateTabUnderline()
        {
            if (_tabUnderline == null)
            {
                _tabUnderlineTimer?.Stop();
                return;
            }

            var progress = Math.Min(1D, _tabUnderlineStopwatch.Elapsed.TotalMilliseconds / TabUnderlineDurationMs);
            var eased = progress * progress * (3D - 2D * progress);
            var next = new Rectangle(
                InterpolateUnderlineValue(_tabUnderlineFrom.X, _tabUnderlineTarget.X, eased),
                _tabUnderlineTarget.Y,
                InterpolateUnderlineValue(_tabUnderlineFrom.Width, _tabUnderlineTarget.Width, eased),
                _tabUnderlineTarget.Height);

            if (progress >= 1D)
            {
                _tabUnderline.Bounds = _tabUnderlineTarget;
                _tabUnderlineTimer?.Stop();
                _tabUnderlineStopwatch.Reset();
            }
            else
            {
                _tabUnderline.Bounds = next;
            }
        }

        private static int InterpolateUnderlineValue(int from, int target, double progress) =>
            (int)Math.Round(from + (target - from) * progress);

        private void BuildSoftwareCard(Color cardBack, Color border, Color normalText, Color subtleText)
        {
            if (_softwareCard == null)
            {
                scrollSoftware.Controls.Remove(tableSoftware);
                _softwareCard = new RoundedPanel
                {
                    Dock = DockStyle.Top,
                    Height = D(1),
                    Padding = new Padding(D(16), D(14), D(16), D(12)),
                    FillColor = cardBack,
                    BorderColor = border,
                    Radius = 8,
                };
                tableSoftware.Dock = DockStyle.Top;
                tableSoftware.AutoSize = false;
                tableSoftware.Height = D(1);
                _softwareCard.Controls.Add(tableSoftware);
                scrollSoftware.Controls.Add(_softwareCard);
            }

            _softwareCard.FillColor = cardBack;
            _softwareCard.BorderColor = border;
            tableSoftware.BackColor = cardBack;
            tableSoftware.ColumnStyles[1].Width = D(72);
            label6.Text = L("App.Setting.MinimizeToTray");
            label7.Text = L("App.Setting.StartWithWindows");
            label8.Text = L("App.Setting.CloseAfterLaunch");
            label9.Text = L("App.Setting.HideToTrayOnLaunch");
            label11.Text = L("App.Setting.UseHardLink");
            _dualLaunchLabel.Text = L("App.Setting.AllowDualLaunch");
            _dualLaunchDescription.Text = L("App.Setting.DualLaunchDescription");

            label12.Text = L("App.Setting.HideToolSidebar");

            if (_archiveLauncherImagesLabel != null)
            {
                _archiveLauncherImagesLabel.Text = L("App.Setting.ArchiveLauncherImages");
            }
            LayoutSoftwareRows();
        }

        private void PaintDualLaunchConnector(object sender, PaintEventArgs e)
        {
            using var brush = new SolidBrush(AntdUI.Config.IsDark ? AppTheme.DarkBorder : AppTheme.LightBorder);
            e.Graphics.FillRectangle(brush, D(2), 0, D(2), _dualLaunchText.ClientSize.Height);
        }

        private static bool IsPersonalizationRow(int row) =>
            row is >= ArchiveRow and <= LastPersonalizationRow;

        private void LayoutSoftwareRows()
        {
            if (_softwareCard == null) return;
            const int firstVisibleRow = 5;
            var personalization = _selectedTab == PersonalizationTab;
            tableSoftware.SuspendLayout();
            foreach (Control control in tableSoftware.Controls)
            {
                var row = tableSoftware.GetRow(control);
                if (row >= firstVisibleRow)
                    control.Visible = IsPersonalizationRow(row) == personalization;
            }

            var fontHeight = label6.Font.Height;
            var switchHeight = fontHeight * 5 / 4;
            tableSoftware.ColumnStyles[1].Width = switchHeight * 9 / 5 + fontHeight;
            var rowHeight = fontHeight * 5 / 2;
            for (int i = firstVisibleRow; i <= LastPersonalizationRow && i < tableSoftware.RowStyles.Count; i++)
            {
                tableSoftware.RowStyles[i].SizeType = SizeType.Absolute;
                tableSoftware.RowStyles[i].Height = rowHeight;
            }
            tableSoftware.RowStyles[9].Height = Math.Max(fontHeight * 2,
                switchHeight + switch11.Margin.Vertical);
            _dualLaunchText.Margin = new Padding(label11.Margin.Left, D(3), label11.Margin.Right, D(3));
            _dualLaunchText.Padding = new Padding(D(2) + D(2) + D(14), 0, 0, 0);
            _dualLaunchLabel.Height = _dualLaunchLabel.Font.Height;
            tableSoftware.RowStyles[10].Height = _dualLaunchLabel.Height +
                _dualLaunchDescription.Font.Height + _dualLaunchText.Margin.Vertical;
            var height = 0;
            for (int i = firstVisibleRow; i <= LastPersonalizationRow; i++)
            {
                var style = tableSoftware.RowStyles[i];
                if (IsPersonalizationRow(i) != personalization)
                    style.Height = 0;
                height += (int)style.Height;
            }
            tableSoftware.Height = height;
            tableSoftware.ResumeLayout();
            _dualLaunchText.Invalidate();
            _softwareCard.Height = tableSoftware.Height + _softwareCard.Padding.Top + _softwareCard.Padding.Bottom;

            foreach (Control control in tableSoftware.Controls)
            {
                if (control is AntdUI.Switch sw)
                    sw.Size = new Size(switchHeight * 9 / 5, switchHeight);
            }
        }

        private void BuildLogHeader(Color surface, Color normalText, Color subtleText)
        {
            if (_logHeader != null) return;

            _logHeader = new Panel
            {
                Dock = DockStyle.None,
                Height = D(48),
                BackColor = surface,
            };
            _logTitle = new AntdUI.Label
            {
                Text = L("App.Setting.Log"),
                Size = DSize(120, 24),
                Font = new Font("Microsoft YaHei UI", 11F, FontStyle.Bold),
                ForeColor = normalText,
            };

            _logHeader.Controls.Add(_logTitle);
            _logHeader.Resize += (s, e) => LayoutLogHeader();
            panelLog.Resize += (s, e) => LayoutLogHeader();
            panelLog.Controls.Add(_logHeader);
            _logHeader.Visible = false;
            _logHeader.BringToFront();
            LayoutLogHeader();
        }

        private void BuildLogScrollBar(Color cardBack)
        {
            if (_logCard == null || _logScrollBar != null) return;

            _logScrollBar = new ThinScrollBar(
                AntdUI.Config.IsDark ? Color.FromArgb(48, 52, 60) : Color.FromArgb(236, 240, 246),
                AntdUI.Config.IsDark ? Color.FromArgb(118, 128, 146) : Color.FromArgb(156, 166, 182))
            {
                Visible = false,
                BackColor = cardBack,
            };
            _logScrollBar.ScrollRequested += ScrollLogToTrackTop;
            _logScrollBar.MouseWheel += HandleLogMouseWheel;
            _logScrollBar.MouseEnter += (s, e) => RevealLogScrollBar(autoHide: false);
            _logScrollBar.MouseLeave += (s, e) => ScheduleLogScrollBarHide();
            _logScrollBar.DragEnded += () =>
            {
                UpdateLogScrollBar();
                ScheduleLogScrollBarHide();
            };

            _logCard.MouseEnter += (s, e) => RevealLogScrollBar(autoHide: false);
            _logCard.MouseLeave += (s, e) => ScheduleLogScrollBarHide();
            txtLog.MouseEnter += (s, e) => RevealLogScrollBar(autoHide: false);
            txtLog.MouseLeave += (s, e) => ScheduleLogScrollBarHide();

            _logScrollHideTimer = new System.Windows.Forms.Timer { Interval = 900 };
            _logScrollHideTimer.Tick += (s, e) =>
            {
                if (_logScrollBar == null || _logScrollBar.IsDisposed) return;
                if (_logScrollBar.IsDragging || IsMouseInside(_logCard)) return;
                _logScrollHideTimer.Stop();
                _logScrollBar.Visible = false;
            };

            _logCard.Controls.Add(_logScrollBar);
            _logScrollBar.BringToFront();
        }

        private void LayoutLogHeader()
        {
            if (_logHeader == null) return;

            var width = Math.Max(0, panelLog.ClientSize.Width);
            _logHeader.Location = new Point(0, 0);
            _logHeader.Size = new Size(width, 0);
            _logTitle.Location = new Point(0, D(10));

            if (_logCard != null)
            {
                int top = 0;
                _logCard.Location = new Point(0, top);
                _logCard.Size = new Size(width, Math.Max(D(80), panelLog.ClientSize.Height - top));
            }

            LayoutLogScrollBar();
        }

        private void LayoutLogScrollBar()
        {
            if (_logCard == null || _logScrollBar == null) return;

            _logScrollBar.Location = new Point(Math.Max(0, _logCard.ClientSize.Width - D(18)), D(14));
            _logScrollBar.Size = new Size(D(8), Math.Max(D(24), _logCard.ClientSize.Height - D(28)));
            _logScrollBar.BringToFront();
            UpdateLogScrollBar();
        }

        private static void LayoutNavButton(AntdUI.Button button, int x, int y)
        {
            button.Dock = DockStyle.None;
            button.Location = new Point(x, y);
            button.Size = new Size(108, 38);
            button.Radius = 6;
            button.BorderWidth = 0;
        }

        private RoundedPanel WrapTextBox(Panel host, RichTextBox textBox, Color fill, Color border)
        {
            host.Controls.Remove(textBox);

            var card = new RoundedPanel
            {
                Dock = DockStyle.Fill,
                Padding = new Padding(D(12), D(10), D(12), D(10)),
                FillColor = fill,
                BorderColor = border,
                Radius = 8,
            };
            textBox.Dock = DockStyle.Fill;
            card.Controls.Add(textBox);
            host.Controls.Add(card);
            return card;
        }

        private static bool GetStartWithWindows()
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, false);
            return key?.GetValue(AppName) != null;
        }

        public static void ApplyStartWithWindows(bool enable, bool refreshOnly = false)
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, true);
            if (key == null) return;
            if (enable)
            {
                if (refreshOnly && !AppPaths.Current.NeedsStartupRefresh(key.GetValue(AppName) as string, "")) return;
                key.SetValue(AppName, $"\"{AppPaths.Current.EntryPoint}\"");
            }
            else
                key.DeleteValue(AppName, false);
        }
        private void ShowPanel(int tab)
        {
            _selectedTab = tab;
            scrollSoftware.Visible = tab is 0 or PersonalizationTab;
            if (tab is 0 or PersonalizationTab)
                LayoutSoftwareRows();
            panelLog.Visible = tab == 1;
            panelUpdate.Visible = tab == 2;
            UpdateTopTabState(tab);
            if (tab == 1) RefreshLog();
        }

        /// <summary>
        /// 从外部调用，直接切换到「软件更新」页。
        /// </summary>
        public void NavigateToUpdate() => ShowPanel(2);

        private void RefreshLog()
        {
            txtLog.Text = LogHelper.GetAll();
            txtLog.SelectionStart = txtLog.Text.Length;
            txtLog.ScrollToCaret();
            UpdateLogScrollBar();
        }

        private void RefreshLogFromLogger()
        {
            if (IsDisposed || !IsHandleCreated) return;
            if (!panelLog.Visible) return;

            try
            {
                if (InvokeRequired)
                    BeginInvoke(new Action(RefreshLog));
                else
                    RefreshLog();
            }
            catch (InvalidOperationException) { }
        }

        private void UpdateLogScrollBar()
        {
            if (txtLog.IsDisposed || _logScrollBar == null ||
                _logScrollBar.IsDisposed || _logScrollBar.IsDragging) return;

            if (!TryGetScrollMetrics(txtLog, _logScrollBar.Height, out var totalLines,
                    out var visibleLines, out var firstVisible))
            {
                _logScrollBar.Visible = false;
                return;
            }

            var trackHeight = _logScrollBar.Height;
            var thumbHeight = Math.Max(28, trackHeight * visibleLines / totalLines);
            var maxThumbTop = Math.Max(1, trackHeight - thumbHeight);
            var maxFirstVisible = Math.Max(1, totalLines - visibleLines);
            var thumbTop = Math.Min(maxThumbTop, Math.Max(0, firstVisible * maxThumbTop / maxFirstVisible));
            _logScrollBar.SetThumb(thumbTop, thumbHeight);
        }

        private void RevealLogScrollBar(bool autoHide)
        {
            if (_logScrollBar == null || _logScrollBar.IsDisposed) return;

            UpdateLogScrollBar();
            if (!LogNeedsScroll()) return;

            _logScrollBar.Visible = true;
            _logScrollBar.BringToFront();
            _logScrollHideTimer?.Stop();
            if (autoHide) _logScrollHideTimer?.Start();
        }

        private void ScheduleLogScrollBarHide()
        {
            if (_logScrollBar == null || _logScrollBar.IsDisposed) return;
            if (_logScrollBar.IsDragging) return;

            _logScrollHideTimer?.Stop();
            _logScrollHideTimer?.Start();
        }

        private bool LogNeedsScroll()
        {
            return _logScrollBar != null &&
                   TryGetScrollMetrics(txtLog, _logScrollBar.Height, out _, out _, out _);
        }

        private void ScrollLogToTrackTop(int requestedTop)
        {
            if (txtLog.IsDisposed || _logScrollBar == null || _logScrollBar.IsDisposed) return;
            if (!TryGetScrollMetrics(txtLog, _logScrollBar.Height, out var totalLines,
                    out var visibleLines, out _))
            {
                UpdateLogScrollBar();
                return;
            }

            var maxThumbTop = Math.Max(1, _logScrollBar.Height - _logScrollBar.ThumbHeight);
            var thumbTop = Math.Min(maxThumbTop, Math.Max(0, requestedTop));
            if (thumbTop >= maxThumbTop - 1)
            {
                ScrollRichTextBoxToEnd(txtLog);
                _logScrollBar.SetThumb(maxThumbTop, _logScrollBar.ThumbHeight);
                return;
            }

            var targetFirstLine = thumbTop * Math.Max(1, totalLines - visibleLines) / maxThumbTop;
            var currentFirstLine = txtLog.GetLineFromCharIndex(txtLog.GetCharIndexFromPosition(new Point(1, 1)));
            ScrollLogLines(targetFirstLine - currentFirstLine);
            _logScrollBar.SetThumb(thumbTop, _logScrollBar.ThumbHeight);
            RevealLogScrollBar(autoHide: false);
        }

        private void HandleLogMouseWheel(object sender, MouseEventArgs e)
        {
            var notches = e.Delta / SystemInformation.MouseWheelScrollDelta;
            if (notches == 0) notches = e.Delta > 0 ? 1 : -1;
            var lines = Math.Max(1, SystemInformation.MouseWheelScrollLines);
            ScrollLogLines(-notches * lines);
            UpdateLogScrollBar();
            RevealLogScrollBar(autoHide: true);
        }

        private void ScrollLogLines(int lineDelta)
        {
            ScrollRichTextBoxLinesClamped(txtLog, lineDelta);
        }

        private static bool TryGetScrollMetrics(RichTextBox textBox, int trackHeight,
            out int totalLines, out int visibleLines, out int firstVisible)
        {
            if (trackHeight <= 0)
            {
                totalLines = 1;
                visibleLines = 1;
                firstVisible = 0;
                return false;
            }

            // GetLineFromCharIndex(TextLength) counts the caret line created by a
            // trailing newline. Use the last actual character so that this empty
            // line does not extend the custom scrollbar range.
            totalLines = textBox.TextLength > 0
                ? Math.Max(1, textBox.GetLineFromCharIndex(textBox.TextLength - 1) + 1)
                : 1;
            firstVisible = textBox.IsHandleCreated
                ? Math.Max(0, SendMessage(textBox.Handle, EmGetFirstVisibleLine, IntPtr.Zero, IntPtr.Zero).ToInt32())
                : textBox.GetLineFromCharIndex(textBox.GetCharIndexFromPosition(new Point(1, 1)));
            var bottomLine = Math.Min(
                totalLines - 1,
                textBox.GetLineFromCharIndex(
                    textBox.GetCharIndexFromPosition(new Point(1, Math.Max(1, textBox.ClientSize.Height - 2)))));
            visibleLines = Math.Max(1, bottomLine - firstVisible + 1);
            firstVisible = Math.Min(Math.Max(0, totalLines - visibleLines), firstVisible);
            return totalLines > visibleLines;
        }

        private static bool IsMouseInside(Control control)
        {
            return control != null &&
                   !control.IsDisposed &&
                   control.RectangleToScreen(control.ClientRectangle).Contains(Cursor.Position);
        }

        private void UpdateChangelogScrollBar()
        {
            if (txtChangelog.IsDisposed || _updateChangelogScrollBar == null ||
                _updateChangelogScrollBar.IsDisposed || _updateChangelogScrollBar.IsDragging) return;

            if (!txtChangelog.Visible)
            {
                _updateChangelogScrollBar.Visible = false;
                return;
            }

            if (!TryGetScrollMetrics(txtChangelog, _updateChangelogScrollBar.Height, out var totalLines,
                    out var visibleLines, out var firstVisible))
            {
                _updateChangelogScrollBar.Visible = false;
                return;
            }

            var trackHeight = _updateChangelogScrollBar.Height;
            var thumbHeight = Math.Max(28, trackHeight * visibleLines / totalLines);
            var maxThumbTop = Math.Max(1, trackHeight - thumbHeight);
            var maxFirstVisible = Math.Max(1, totalLines - visibleLines);
            var thumbTop = Math.Min(maxThumbTop, Math.Max(0, firstVisible * maxThumbTop / maxFirstVisible));
            _updateChangelogScrollBar.SetThumb(thumbTop, thumbHeight);
        }

        private void RevealUpdateScrollBar(bool autoHide)
        {
            if (_updateChangelogScrollBar == null || _updateChangelogScrollBar.IsDisposed) return;
            if (!txtChangelog.Visible)
            {
                _updateChangelogScrollBar.Visible = false;
                return;
            }

            UpdateChangelogScrollBar();
            if (!UpdateChangelogNeedsScroll()) return;

            _updateChangelogScrollBar.Visible = true;
            _updateChangelogScrollBar.BringToFront();
            _updateScrollHideTimer?.Stop();
            if (autoHide) _updateScrollHideTimer?.Start();
        }

        private void ScheduleUpdateScrollBarHide()
        {
            if (_updateChangelogScrollBar == null || _updateChangelogScrollBar.IsDisposed) return;
            if (_updateChangelogScrollBar.IsDragging) return;

            _updateScrollHideTimer?.Stop();
            _updateScrollHideTimer?.Start();
        }

        private bool UpdateChangelogNeedsScroll()
        {
            return _updateChangelogScrollBar != null &&
                   txtChangelog.Visible &&
                   TryGetScrollMetrics(txtChangelog, _updateChangelogScrollBar.Height, out _, out _, out _);
        }

        private void ScrollUpdateChangelogToTrackTop(int requestedTop)
        {
            if (txtChangelog.IsDisposed || _updateChangelogScrollBar == null || _updateChangelogScrollBar.IsDisposed) return;

            if (!TryGetScrollMetrics(txtChangelog, _updateChangelogScrollBar.Height, out var totalLines,
                    out var visibleLines, out _))
            {
                UpdateChangelogScrollBar();
                return;
            }

            var maxThumbTop = Math.Max(1, _updateChangelogScrollBar.Height - _updateChangelogScrollBar.ThumbHeight);
            var thumbTop = Math.Min(maxThumbTop, Math.Max(0, requestedTop));
            if (thumbTop >= maxThumbTop - 1)
            {
                ScrollRichTextBoxToEnd(txtChangelog);
                _updateChangelogScrollBar.SetThumb(maxThumbTop, _updateChangelogScrollBar.ThumbHeight);
                return;
            }

            var targetFirstLine = thumbTop * Math.Max(1, totalLines - visibleLines) / maxThumbTop;
            var currentFirstLine = txtChangelog.GetLineFromCharIndex(txtChangelog.GetCharIndexFromPosition(new Point(1, 1)));
            ScrollUpdateChangelogLines(targetFirstLine - currentFirstLine);
            _updateChangelogScrollBar.SetThumb(thumbTop, _updateChangelogScrollBar.ThumbHeight);
        }

        private void HandleUpdateChangelogMouseWheel(object sender, MouseEventArgs e)
        {
            var notches = e.Delta / SystemInformation.MouseWheelScrollDelta;
            if (notches == 0) notches = e.Delta > 0 ? 1 : -1;
            var lines = Math.Max(1, SystemInformation.MouseWheelScrollLines);
            ScrollUpdateChangelogLines(-notches * lines);
            UpdateChangelogScrollBar();
            RevealUpdateScrollBar(autoHide: true);
        }

        private void ScrollUpdateChangelogLines(int lineDelta)
        {
            ScrollRichTextBoxLinesClamped(txtChangelog, lineDelta);
        }

        private static void ScrollRichTextBoxLinesClamped(RichTextBox textBox, int lineDelta)
        {
            if (lineDelta == 0 || textBox == null || textBox.IsDisposed || !textBox.IsHandleCreated)
                return;

            var command = lineDelta > 0 ? SbLineDown : SbLineUp;
            var remaining = Math.Abs(lineDelta);
            for (var i = 0; i < remaining; i++)
            {
                var before = SendMessage(
                    textBox.Handle,
                    EmGetFirstVisibleLine,
                    IntPtr.Zero,
                    IntPtr.Zero).ToInt32();
                SendMessage(textBox.Handle, EmScroll, new IntPtr(command), IntPtr.Zero);
                var after = SendMessage(
                    textBox.Handle,
                    EmGetFirstVisibleLine,
                    IntPtr.Zero,
                    IntPtr.Zero).ToInt32();

                if (after == before) break;
            }
        }

        private static void ScrollRichTextBoxToEnd(RichTextBox textBox)
        {
            if (textBox.IsDisposed) return;

            SendMessage(textBox.Handle, WmVScroll, new IntPtr(SbBottom), IntPtr.Zero);
        }

        private void BindUpdatePanel()
        {
            btnCheckUpdate.Click += async (s, e) => await CheckUpdateAsync();
            btnDownloadSetup.Click += async (s, e) =>
            {
                try { await DownloadAsync(isSetup: true); }
                catch (Exception ex) { lblDownloadStatus.Text = L("App.Update.DownloadErrorPrefix") + ex.Message; }
            };
            btnDownloadPortable.Click += async (s, e) =>
            {
                try { await DownloadAsync(isSetup: false); }
                catch (Exception ex) { lblDownloadStatus.Text = L("App.Update.DownloadErrorPrefix") + ex.Message; }
            };
            btnCancelDownload.Click += (s, e) =>
            {
                btnCancelDownload.Enabled = false;
                lblDownloadStatus.Text = L("App.Update.Canceling");
                _downloadCts?.Cancel();
            };
            btnFallback.Click += (s, e) =>
            {
                OpenFallbackPage();
            };
        }

        private static void OpenFallbackPage()
        {
            if (string.IsNullOrEmpty(UpdateHelper.FallbackUrl))
                return;

            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = UpdateHelper.FallbackUrl,
                    UseShellExecute = true
                });
            }
            catch
            {
                System.Diagnostics.Process.Start("explorer.exe", UpdateHelper.FallbackUrl);
            }
        }

        private void LoadUpdateFromCache()
        {
            var state = UpdateHelper.GetCachedState();
            if (state == null || string.IsNullOrWhiteSpace(state.LatestVersion))
            {
                SetUpdateHeaderTitle(L("App.Update.ModalTitle"));
                _updateInfo = null;
                _hasAvailableUpdate = false;
                StopLatestVersionColorAnimation();
                lblLatestVersion.Text = "—";
                _updateAutoOption.Text = L("App.Update.ReleaseDatePending");
                _updateNotifyOption.Text = L("App.Update.UpdateSizePending");
                SetUpdateCardExpanded(false, false);
                return;
            }

            ApplyUpdateState(state);
        }

        private async Task CheckUpdateAsync()
        {
            if (_isDownloadingUpdate || !btnCheckUpdate.Enabled) return;
            btnCheckUpdate.Text = L("App.Update.Checking");

            btnCheckUpdate.Enabled = false;
            _updateDownloadSourceSelect.Enabled = false;
            try
            {
                var state = await UpdateHelper.CheckAndPersistAsync(System.Windows.Forms.Application.ProductVersion, UpdateDownloadSource);
                if (IsDisposed || Disposing) return;
                if (state == null)
                {
                    _updateInfo = null;
                    StopLatestVersionColorAnimation();
                    SetUpdateHeaderTitle(L("App.Update.CheckFailedTitle"));
                    ShowChangelog(L("App.Update.CheckFailed"));
                    _hasAvailableUpdate = false;
                    lblLatestVersion.Text = "—";
                    _updateAutoOption.Text = L("App.Update.ReleaseDateFailed");
                    _updateNotifyOption.Text = L("App.Update.UpdateSizeFailed");
                    SetUpdateCardExpanded(false, true);
                    return;
                }

                ApplyUpdateState(state);
            }
            catch (Exception ex)
            {
                if (!IsDisposed && !Disposing) ShowChangelog(L("App.Update.ErrorPrefix") + ex.Message);
            }
            finally
            {
                if (!IsDisposed && !Disposing)
                {
                    btnCheckUpdate.Text = L("App.Update.CheckUpdate");
                    btnCheckUpdate.Enabled = true;
                    _updateDownloadSourceSelect.Enabled = true;
                }
            }
        }

        private void ApplyUpdateState(AppUpdateState state)
        {
            var info = UpdateHelper.ToUpdateInfo(state);
            if (info == null) return;

            _updateInfo = info;
            lblLatestVersion.Text = "v" + info.LatestVersion;
            _updateAutoOption.Text = string.Format(L("App.Update.ReleaseDate"), FormatReleaseDate(info.PublishedAt));

            var currentVer = System.Windows.Forms.Application.ProductVersion;
            var hasUpdate = state.HasUpdate && UpdateHelper.IsNewer(currentVer, info.LatestVersion);
            if (hasUpdate)
            {
                _hasAvailableUpdate = true;
                SetUpdateHeaderTitle(L("App.Update.NewVersionTitle"));
                StartLatestVersionColorAnimation();
                ShowChangelog(info.Changelog);
                btnDownloadSetup.Visible = true;
                btnDownloadPortable.Visible = !ManagedUpdate;
                _showFallbackButton = false;
                btnCancelDownload.Visible = false;
                btnCancelDownload.Enabled = true;
                progressDownload.Visible = false;
                progressDownload.Value = 0F;
                progressDownload.Loading = false;
                lblDownloadStatus.Text = "";
                RefreshUpdateDownloadSourceUi();
                SetUpdateCardExpanded(true, true, showButtonsWhenExpanded: true);
                return;
            }

            StopLatestVersionColorAnimation();
            _hasAvailableUpdate = false;
            SetUpdateHeaderTitle(L("App.Update.NoUpdateTitle"));
            RenderUpdateChangelog(L("App.Update.AlreadyLatest"));
            btnDownloadSetup.Visible = false;
            btnDownloadPortable.Visible = false;
            _showFallbackButton = false;
            btnCancelDownload.Visible = false;
            progressDownload.Visible = false;
            progressDownload.Value = 0F;
            progressDownload.Loading = false;
            lblDownloadStatus.Text = "";
            RefreshUpdateDownloadSourceUi();
            SetUpdateCardExpanded(false, true);
        }

        private void SetUpdateHeaderTitle(string text)
        {
            if (_updateHeaderTitle == null) return;

            _updateHeaderTitle.Text = text;
            var measuredWidth = TextRenderer.MeasureText(
                text,
                _updateHeaderTitle.Font,
                Size.Empty,
                TextFormatFlags.NoPadding).Width;
            _updateHeaderTitle.Size = new Size(Math.Max(160, measuredWidth + 8), 30);
            LayoutUpdateHeader();
        }

        private void StartLatestVersionColorAnimation()
        {
            if (_latestVersionColorTimer == null)
            {
                _latestVersionColorTimer = new System.Windows.Forms.Timer { Interval = AnimationFrameHelper.GetFrameInterval(this) };
                _latestVersionColorTimer.Tick += (s, e) =>
                {
                    double hueStep = 1.2D * Math.Max(1, _latestVersionColorTimer.Interval) / 30D;
                    _latestVersionHue = (_latestVersionHue + hueStep) % 360D;
                    lblLatestVersion.ForeColor = ColorFromHsv(
                        _latestVersionHue,
                        0.95D,
                        AntdUI.Config.IsDark ? 1D : 0.86D);
                };
            }

            if (!_latestVersionColorTimer.Enabled)
            {
                _latestVersionHue = 0D;
                lblLatestVersion.ForeColor = ColorFromHsv(
                    _latestVersionHue,
                    0.95D,
                    AntdUI.Config.IsDark ? 1D : 0.86D);
                AnimationFrameHelper.ApplyFrameInterval(_latestVersionColorTimer, this);
                _latestVersionColorTimer.Start();
            }
        }

        private void StopLatestVersionColorAnimation()
        {
            if (_latestVersionColorTimer != null)
                _latestVersionColorTimer.Stop();
            lblLatestVersion.ForeColor = LatestVersionStaticColor;
        }

        private async Task DownloadAsync(bool isSetup)
        {
            if (_updateInfo == null) return;
            if (_isDownloadingUpdate || !btnCheckUpdate.Enabled) return;

            var downloadSource = UpdateHelper.NormalizeDownloadSource(UpdateDownloadSource);
            if (downloadSource == UpdateHelper.DownloadSourceNetdisk)
            {
                OpenFallbackPage();
                lblDownloadStatus.Text = L("App.Update.OpenedFallback");
                RefreshUpdateDownloadSourceUi();
                return;
            }

            bool managed = isSetup && ManagedUpdate;
            string url = isSetup ? _updateInfo.SetupDownloadUrl : _updateInfo.PortableDownloadUrl;
            if (!managed && string.IsNullOrEmpty(url))
            {
                ShowFallback();
                return;
            }

            string destPath = null;
            if (!isSetup)
            {
                var sfd = new System.Windows.Forms.SaveFileDialog
                {
                    Title            = L("App.Update.SavePortableTitle"),
                    FileName         = $"XelLauncher.v{_updateInfo.LatestVersion}-Portable.zip",
                    Filter           = L("App.Update.SavePortableFilter"),
                    DefaultExt       = "zip",
                    RestoreDirectory = true
                };
                if (sfd.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;
                destPath = sfd.FileName;
            }
            else if (!managed)
            {
                var tmpDir = Path.Combine(Path.GetTempPath(), "XelLauncher_Update");
                destPath = Path.Combine(tmpDir,
                    $"XelLauncher-{_updateInfo.LatestVersion}-Setup.exe");
                Directory.CreateDirectory(tmpDir);
            }

            var host = FindForm();
            if (host != null) host.FormClosing += PreventDownloadDismissal;
            if (_settingsModal != null) _settingsModal.MaskClosable = false;
            btnCheckUpdate.Enabled = false;
            _updateDownloadSourceSelect.Enabled = false;
            btnDownloadSetup.Enabled    = false;
            btnDownloadPortable.Enabled = false;
            btnDownloadSetup.Visible    = false;
            btnDownloadPortable.Visible = false;
            btnFallback.Visible         = false;
            btnCancelDownload.Enabled   = true;
            btnCancelDownload.Visible   = true;
            progressDownload.Visible    = true;
            progressDownload.Value      = 0F;
            progressDownload.Loading    = true;
            lblDownloadStatus.Text      = L("App.Update.Preparing");
            _isDownloadingUpdate        = true;
            LayoutUpdateHeader();

            _downloadCts?.Dispose();
            _downloadCts = new CancellationTokenSource();

            try
            {
                var token = _downloadCts.Token;
                CnbUpdateSource cnb = null;
                if (downloadSource == UpdateHelper.DownloadSourceCnb)
                {
                    cnb = await CnbUpdateSource.LatestAsync(token);
                    if (cnb.Info.LatestVersion != _updateInfo.LatestVersion)
                        throw new InvalidDataException("CNB release changed. Check for updates again.");
                    url = isSetup ? cnb.Info.SetupDownloadUrl : cnb.Info.PortableDownloadUrl;
                }
                if (managed)
                {
                    var updater = cnb == null ? _updates : new LauncherUpdates(cnb);
                    var progress = new Progress<int>(pct =>
                    {
                        if (IsDisposed || !_isDownloadingUpdate || token.IsCancellationRequested) return;
                        progressDownload.Loading = false;
                        progressDownload.Value = pct / 100f;
                        lblDownloadStatus.Text = $"{pct}%";
                    });
                    var update = await updater.PrepareAsync(_updateInfo.LatestVersion,
                        ((IProgress<int>)progress).Report, token);
                    token.ThrowIfCancellationRequested();
                    if (!updater.TryRestart(update))
                        lblDownloadStatus.Text = L("App.Update.WorkerActive");
                    return;
                }
                await UpdateHelper.DownloadAsync(url, destPath,
                    (pct, downloaded, total) =>
                    {
                        if (!IsHandleCreated) return;
                        Invoke(() =>
                        {
                            if (pct >= 0)
                            {
                                progressDownload.Value = pct / 100F;
                                var dlMB    = downloaded / 1048576.0;
                                var totalMB = total / 1048576.0;
                                lblDownloadStatus.Text = $"{dlMB:F1} MB / {totalMB:F1} MB  {pct}%";
                            }
                            else
                            {
                                var dlMB = downloaded / 1048576.0;
                                lblDownloadStatus.Text = string.Format(L("App.Update.DownloadedMB"), dlMB);
                            }
                        });
                    },
                    token, cnb?.InstallerHash(isSetup));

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
                    lblDownloadStatus.Text = L("App.Update.DownloadDone");
                    System.Diagnostics.Process.Start("explorer.exe",
                        $"/select,\"{destPath}\"");
                }
            }
            catch (OperationCanceledException)
            {
                lblDownloadStatus.Text = "";
                progressDownload.Visible = false;
                progressDownload.Value = 0F;
                progressDownload.Loading = false;
            }
            catch (Exception ex)
            {
                LogHelper.LogError(ex, "Launcher update");
                lblDownloadStatus.Text = L("App.Update.DownloadFailed");
                ShowFallback();
            }
            finally
            {
                if (host != null) host.FormClosing -= PreventDownloadDismissal;
                if (_settingsModal != null) _settingsModal.MaskClosable = true;
                btnCheckUpdate.Enabled = true;
                _updateDownloadSourceSelect.Enabled = true;
                _isDownloadingUpdate = false;
                _downloadCts?.Dispose();
                _downloadCts = null;
                btnDownloadSetup.Enabled    = true;
                btnDownloadPortable.Enabled = true;
                if (!btnFallback.Visible)
                {
                    btnDownloadSetup.Visible    = true;
                    btnDownloadPortable.Visible = !ManagedUpdate;
                }
                btnCancelDownload.Visible   = false;
                btnCancelDownload.Enabled   = true;
                progressDownload.Loading    = false;
                LayoutUpdateHeader();
            }
        }

        private void ShowFallback()
        {
            btnDownloadSetup.Visible    = false;
            btnDownloadPortable.Visible = false;
            _showFallbackButton         = true;
            btnCancelDownload.Visible   = false;
            progressDownload.Loading    = false;
            RefreshUpdateDownloadSourceUi();
        }

        private void ShowChangelog(string text)
        {
            RenderUpdateChangelog(text);
            _updateHeaderCard?.BringToFront();
            panelUpdateButtons?.BringToFront();
        }

        private void HideChangelog()
        {
            RenderUpdateChangelog(L("App.Update.AlreadyLatest"));
        }
        private static string FormatReleaseDate(DateTimeOffset? publishedAt)
        {
            return publishedAt.HasValue
                ? publishedAt.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm")
                : L("App.Update.Unknown");
        }

        private static string FormatReleaseSize(UpdateInfo info)
        {
            var setup = FormatBytes(info.SetupSizeBytes);
            var portable = FormatBytes(info.PortableSizeBytes);

            var unknown = L("App.Update.Unknown");
            if (setup != unknown && portable != unknown)
                return string.Format(L("App.Update.SizeBoth"), setup, portable);
            if (setup != unknown)
                return setup;
            if (portable != unknown)
                return portable;
            return unknown;
        }

        private static string FormatBytes(long? bytes)
        {
            if (!bytes.HasValue || bytes.Value <= 0) return L("App.Update.Unknown");

            var value = bytes.Value;
            if (value >= 1024L * 1024L * 1024L)
                return $"{value / 1073741824.0:F2} GB";
            if (value >= 1024L * 1024L)
                return $"{value / 1048576.0:F1} MB";
            if (value >= 1024L)
                return $"{value / 1024.0:F1} KB";
            return $"{value} B";
        }

        private static Color ColorFromHsv(double hue, double saturation, double value)
        {
            var chroma = value * saturation;
            var x = chroma * (1D - Math.Abs(hue / 60D % 2D - 1D));
            var m = value - chroma;

            double r = 0D, g = 0D, b = 0D;
            if (hue < 60D)
            {
                r = chroma;
                g = x;
            }
            else if (hue < 120D)
            {
                r = x;
                g = chroma;
            }
            else if (hue < 180D)
            {
                g = chroma;
                b = x;
            }
            else if (hue < 240D)
            {
                g = x;
                b = chroma;
            }
            else if (hue < 300D)
            {
                r = x;
                b = chroma;
            }
            else
            {
                r = chroma;
                b = x;
            }

            return Color.FromArgb(
                ClampColor((r + m) * 255D),
                ClampColor((g + m) * 255D),
                ClampColor((b + m) * 255D));
        }

        private static int ClampColor(double value) =>
            Math.Max(0, Math.Min(255, (int)Math.Round(value)));

        private void RenderUpdateChangelog(string markdown)
        {
            var content = string.IsNullOrWhiteSpace(markdown)
                ? L("App.Update.NoChangelog")
                : markdown;
            content = ReleaseNotesHelper.SelectLocalizedMarkdown(content, IsEnglishUi);

            using var bodyFont = new Font("Microsoft YaHei UI", 9.75F, FontStyle.Regular);
            using var boldFont = new Font("Microsoft YaHei UI", 9.75F, FontStyle.Bold);
            using var headingFont = new Font("Microsoft YaHei UI", 12F, FontStyle.Bold);
            using var linkFont = new Font("Microsoft YaHei UI", 9.75F, FontStyle.Underline);
            using var dividerFont = new Font("Microsoft YaHei UI", 6F, FontStyle.Regular);

            _renderingUpdateChangelog = true;
            txtChangelog.SuspendLayout();
            try
            {
                txtChangelog.Clear();
                foreach (var raw in content.Replace("\r\n", "\n").Split('\n'))
                {
                    var line = raw.Trim();
                    if (line.Length == 0)
                    {
                        AppendUpdateBlankLine(bodyFont);
                        continue;
                    }

                    if (line.StartsWith("---", StringComparison.Ordinal))
                    {
                        AppendUpdateDivider(dividerFont);
                        continue;
                    }

                    if (line.StartsWith("#", StringComparison.Ordinal))
                    {
                        var heading = line.TrimStart('#').Trim();
                        if (heading.Length == 0) continue;
                        AppendUpdateHeading(heading, headingFont, dividerFont);
                        continue;
                    }

                    var bullet = line[0] == '-' || line[0] == '*' || line[0] == '•';
                    if (bullet)
                    {
                        var item = line.TrimStart('-', '*', '•').Trim();
                        if (item.Length == 0) continue;
                        var paragraphStart = txtChangelog.TextLength;
                        AppendUpdateText("•  ", bodyFont, txtChangelog.ForeColor);
                        AppendUpdateMarkdownInline(item, bodyFont, boldFont, linkFont);
                        AppendUpdateText(Environment.NewLine, bodyFont, txtChangelog.ForeColor);
                        txtChangelog.Select(paragraphStart, txtChangelog.TextLength - paragraphStart);
                        txtChangelog.SelectionIndent = D(6);
                        txtChangelog.SelectionHangingIndent = D(14);
                        txtChangelog.SelectionRightIndent = D(8);
                        continue;
                    }

                    if (line.StartsWith("Full Changelog", StringComparison.OrdinalIgnoreCase))
                    {
                        var separator = line.IndexOf(':');
                        var label = separator >= 0 ? line.Substring(0, separator + 1) : line;
                        var value = separator >= 0 ? line.Substring(separator + 1).Trim() : string.Empty;
                        AppendUpdateText(label, boldFont, txtChangelog.ForeColor);
                        if (value.Length > 0)
                        {
                            AppendUpdateText("  ", bodyFont, txtChangelog.ForeColor);
                            AppendUpdateMarkdownInline(value, bodyFont, boldFont, linkFont);
                        }
                        AppendUpdateText(Environment.NewLine, bodyFont, txtChangelog.ForeColor);
                        continue;
                    }

                    AppendUpdateMarkdownInline(line, bodyFont, boldFont, linkFont);
                    AppendUpdateText(Environment.NewLine, bodyFont, txtChangelog.ForeColor);
                }

                while (txtChangelog.Text.EndsWith(Environment.NewLine + Environment.NewLine, StringComparison.Ordinal))
                {
                    txtChangelog.Select(
                        txtChangelog.TextLength - Environment.NewLine.Length,
                        Environment.NewLine.Length);
                    txtChangelog.SelectedText = string.Empty;
                }

                txtChangelog.Select(0, 0);
                txtChangelog.ScrollToCaret();
            }
            finally
            {
                txtChangelog.ResumeLayout();
                _renderingUpdateChangelog = false;
            }

            UpdateChangelogScrollBar();
        }

        private void AppendUpdateHeading(string text, Font headingFont, Font dividerFont)
        {
            if (txtChangelog.TextLength > 0 &&
                !txtChangelog.Text.EndsWith(Environment.NewLine + Environment.NewLine, StringComparison.Ordinal))
                AppendUpdateText(Environment.NewLine, txtChangelog.Font, txtChangelog.ForeColor);

            AppendUpdateText(text + Environment.NewLine, headingFont, txtChangelog.ForeColor);
            AppendUpdateDivider(dividerFont);
        }

        private void AppendUpdateDivider(Font dividerFont)
        {
            AppendUpdateText(new string('─', 64) + Environment.NewLine, dividerFont, _updateMarkdownDividerColor);
        }

        private void AppendUpdateBlankLine(Font bodyFont)
        {
            if (txtChangelog.TextLength == 0 ||
                txtChangelog.Text.EndsWith(Environment.NewLine + Environment.NewLine, StringComparison.Ordinal))
                return;

            AppendUpdateText(Environment.NewLine, bodyFont, txtChangelog.ForeColor);
        }

        private void AppendUpdateMarkdownInline(string text, Font bodyFont, Font boldFont, Font linkFont)
        {
            var position = 0;
            foreach (Match match in UpdateMarkdownTokenRegex.Matches(text))
            {
                if (match.Index > position)
                    AppendUpdateText(text.Substring(position, match.Index - position), bodyFont, txtChangelog.ForeColor);

                if (match.Groups["bold"].Success)
                {
                    AppendUpdateText(match.Groups["bold"].Value, boldFont, txtChangelog.ForeColor);
                }
                else if (match.Groups["linkText"].Success)
                {
                    AppendUpdateText(match.Groups["linkText"].Value, linkFont, _updateMarkdownLinkColor);
                }
                else if (match.Groups["url"].Success)
                {
                    var url = match.Groups["url"].Value;
                    var reference = GitHubPullOrIssueUrlRegex.Match(url);
                    var displayText = reference.Success
                        ? "#" + reference.Groups["number"].Value
                        : url;
                    AppendUpdateText(displayText, linkFont, _updateMarkdownLinkColor);
                }
                else
                {
                    AppendUpdateText(match.Value, linkFont, _updateMarkdownLinkColor);
                }

                position = match.Index + match.Length;
            }

            if (position < text.Length)
                AppendUpdateText(text.Substring(position), bodyFont, txtChangelog.ForeColor);
        }

        private void AppendUpdateText(string text, Font font, Color color)
        {
            if (string.IsNullOrEmpty(text)) return;

            var start = txtChangelog.TextLength;
            txtChangelog.AppendText(text);
            txtChangelog.Select(start, text.Length);
            txtChangelog.SelectionFont = font;
            txtChangelog.SelectionColor = color;
            txtChangelog.SelectionBackColor = txtChangelog.BackColor;
        }

        private sealed class AccentUnderline : Control
        {
            public AccentUnderline()
            {
                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                         ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw |
                         ControlStyles.SupportsTransparentBackColor, true);
                BackColor = Color.Transparent;
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                base.OnPaint(e);
                if (Width <= 1 || Height <= 1) return;

                e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                e.Graphics.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
                var bounds = new RectangleF(0.5F, 0.5F, Width - 1F, Height - 1F);
                var diameter = bounds.Height;
                using var path = new System.Drawing.Drawing2D.GraphicsPath();
                path.AddArc(bounds.Left, bounds.Top, diameter, diameter, 90F, 180F);
                path.AddArc(bounds.Right - diameter, bounds.Top, diameter, diameter, 270F, 180F);
                path.CloseFigure();
                using var fill = new SolidBrush(Color.FromArgb(255, 76, 84));
                e.Graphics.FillPath(fill, path);
            }
        }

        private sealed class ThinScrollBar : Control
        {
            private readonly Color _trackColor;
            private readonly Color _thumbColor;
            private int _thumbTop;
            private int _thumbHeight;
            private int _dragStartY;
            private int _dragStartTop;

            public event Action<int> ScrollRequested;
            public event Action DragEnded;
            public bool IsDragging { get; private set; }
            public int ThumbHeight => _thumbHeight;

            public ThinScrollBar(Color trackColor, Color thumbColor)
            {
                _trackColor = trackColor;
                _thumbColor = thumbColor;
                _thumbHeight = 42;
                Cursor = Cursors.Hand;
                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                         ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw |
                         ControlStyles.SupportsTransparentBackColor, true);
                BackColor = Color.Transparent;
            }

            public void SetThumb(int top, int height)
            {
                var clampedHeight = Math.Max(12, Math.Min(Height, height));
                var clampedTop = Math.Max(0, Math.Min(Math.Max(0, Height - clampedHeight), top));
                if (_thumbTop == clampedTop && _thumbHeight == clampedHeight) return;

                _thumbTop = clampedTop;
                _thumbHeight = clampedHeight;
                Invalidate();
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                base.OnPaint(e);
                e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;

                using (var trackPath = RoundedPanel.CreateRoundRectPath(new Rectangle(2, 0, 4, Height), 2))
                using (var trackFill = new SolidBrush(_trackColor))
                    e.Graphics.FillPath(trackFill, trackPath);

                using var thumbPath = RoundedPanel.CreateRoundRectPath(new Rectangle(2, _thumbTop, 4, _thumbHeight), 2);
                using var thumbFill = new SolidBrush(_thumbColor);
                e.Graphics.FillPath(thumbFill, thumbPath);
            }

            protected override void OnMouseDown(MouseEventArgs e)
            {
                base.OnMouseDown(e);
                var thumbRect = new Rectangle(0, _thumbTop, Width, _thumbHeight);
                if (!thumbRect.Contains(e.Location))
                    ScrollRequested?.Invoke(e.Y - _thumbHeight / 2);

                IsDragging = true;
                _dragStartY = Cursor.Position.Y;
                _dragStartTop = _thumbTop;
                Capture = true;
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                base.OnMouseMove(e);
                if (!IsDragging) return;
                ScrollRequested?.Invoke(_dragStartTop + Cursor.Position.Y - _dragStartY);
            }

            protected override void OnMouseUp(MouseEventArgs e)
            {
                base.OnMouseUp(e);
                IsDragging = false;
                Capture = false;
                DragEnded?.Invoke();
            }
        }
        private sealed class RoundedPanel : Panel
        {
            [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
            public int Radius { get; set; } = 8;
            [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
            public Color FillColor { get; set; } = Color.White;
            [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
            public Color BorderColor { get; set; } = Color.FromArgb(214, 221, 232);
            [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
            public Color AccentColor { get; set; } = Color.FromArgb(22, 119, 255);
            [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
            public bool ShowAccent { get; set; }

            public RoundedPanel()
            {
                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                         ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw |
                         ControlStyles.SupportsTransparentBackColor, true);
                BackColor = Color.Transparent;
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                base.OnPaint(e);
                e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                using var path = CreateRoundRectPath(new Rectangle(1, 1, Width - 3, Height - 3), Radius);
                using var fill = new SolidBrush(FillColor);
                using var pen = new Pen(BorderColor, 1F);
                e.Graphics.FillPath(fill, path);
                e.Graphics.DrawPath(pen, path);

                if (!ShowAccent) return;

                using var accent = new Pen(Color.FromArgb(190, AccentColor), 1.5F);
                e.Graphics.DrawLine(accent, 14, 1, Math.Min(Width - 15, 140), 1);
                using var glow = new SolidBrush(Color.FromArgb(28, AccentColor));
                e.Graphics.FillEllipse(glow, Width - 42, 16, 18, 18);
            }

            public static System.Drawing.Drawing2D.GraphicsPath CreateRoundRectPath(Rectangle rect, int radius)
            {
                var path = new System.Drawing.Drawing2D.GraphicsPath();
                var diameter = radius * 2;
                var arc = new Rectangle(rect.Location, new Size(diameter, diameter));

                path.AddArc(arc, 180, 90);
                arc.X = rect.Right - diameter;
                path.AddArc(arc, 270, 90);
                arc.Y = rect.Bottom - diameter;
                path.AddArc(arc, 0, 90);
                arc.X = rect.Left;
                path.AddArc(arc, 90, 90);
                path.CloseFigure();
                return path;
            }
        }
    }
}
