using AntdUI;
using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using XelLauncher.Helpers;
using XelLauncher.Models;

namespace XelLauncher.Forms
{
    public class GameSettingForm : UserControl
    {
        private readonly GameEntry _game;
        private readonly Overview _overview;
        private readonly GamePage _gamePage;
        private AntdUI.Input _inputPath;
        private AntdUI.Button _btnBrowse;
        private AntdUI.Button _btnCreateLinked;
        private AntdUI.Button _btnDetachLinked;
        private AntdUI.Button _btnReplaceLegacy;
        private readonly Action _onPathChanged;
        private Action _applyResponsiveLayout;
        private bool _suppressPathAutoSave;

        public GameSettingForm(GameEntry game, Overview overview, Action onAccountSwitchChanged = null, Action onPathChanged = null, GamePage gamePage = null)
        {
            _game = game;
            _overview = overview;
            _gamePage = gamePage;
            _onPathChanged = onPathChanged;
            var cfg = ConfigHelper.Load();
            var latest = cfg.Games.Find(g => g.Name == game.Name && g.IconName == game.IconName);
            string currentPath = latest?.RootPath ?? game.RootPath;
            bool linkedGroupActive = LinkedClientPolicy.IsSharedClient(
                game.IconName, currentPath);

            Font = new Font("Microsoft YaHei UI", 10.5F);
            var surfaceBack = AntdUI.Config.IsDark ? AppTheme.DarkBackground : Color.White;
            BackColor = surfaceBack;
            AutoScroll = false;

            // ── 游戏安装路径 标题 ──
            var lblPathSection = new AntdUI.Label
            {
                Text = Localizer.GetRequiredString("App.GameSetting.InstallPath"),
                Location = new Point(20, 94),
                Size = new Size(320, 24),
            };

            // ── 安装路径输入框 ──
            _inputPath = new AntdUI.Input
            {
                Text = currentPath,
                Location = new Point(20, 124),
                Size = new Size(320, 36),
                PlaceholderText = Localizer.GetRequiredString("App.GameSetting.PathPlaceholder"),
                ReadOnly = linkedGroupActive,
            };
            _inputPath.TextChanged += (s, e) =>
            {
                if (!_suppressPathAutoSave)
                    AutoSave(_inputPath.Text.Trim());
            };
            _inputPath.Leave += (s, e) =>
            {
                _onPathChanged?.Invoke();
                ResetPathDisplay();
            };

            // ── 更改路径 ──
            var btnBrowse = _btnBrowse = new GameLaunchButton
            {
                Text = Localizer.GetRequiredString("App.GameSetting.ChangePath"),
                IconSvg = "FolderOpenOutlined",
                IconRatio = .58F,
                IconGap = .18F,
                Location = new Point(20, 172),
                Size = new Size(320, 36),
                Ghost = true,
                Enabled = !linkedGroupActive,
            };
            btnBrowse.Click += (s, e) => BrowsePath();

            // ── 打开文件目录 ──
            var btnOpenDir = new GameLaunchButton
            {
                Text = Localizer.GetRequiredString("App.GameSetting.OpenDir"),
                IconSvg = "FolderOutlined",
                IconRatio = .58F,
                IconGap = .18F,
                Location = new Point(20, 220),
                Size = new Size(320, 36),
                Ghost = true,
            };
            btnOpenDir.Click += (s, e) =>
            {
                string path = _inputPath.Text.Trim();
                if (Directory.Exists(path))
                    Process.Start(new ProcessStartInfo("explorer.exe", path) { UseShellExecute = true });
            };

            AntdUI.Divider dividerToken = null;
            AntdUI.Label lblToken = null;
            AntdUI.Input inputToken = null;
            AntdUI.Button btnAutoToken = null;

            if (game.IconName == "BiliArknights")
            {
                var btnCreateLinked = _btnCreateLinked = new GameLaunchButton
                {
                    Text = Localizer.GetRequiredString("App.LinkedClient.CreateBili"),
                    IconSvg = "LinkOutlined",
                    IconRatio = .58F,
                    IconGap = .18F,
                    Location = new Point(20, 268),
                    Size = new Size(320, 36),
                    Type = AntdUI.TTypeMini.Primary,
                    // Linked Runtime is created transparently from the normal
                    // Start Game flow. Keep this legacy control unavailable for
                    // old builds/config compatibility; existing linked pairs can
                    // still be detached with the adjacent recovery action.
                    Enabled = false,
                    Visible = false,
                };
                btnCreateLinked.Click += (s, e) =>
                    CreateLinkedBilibiliClient();
                Controls.Add(btnCreateLinked);

                var btnDetachLinked = _btnDetachLinked = new GameLaunchButton
                {
                    Text = Localizer.GetRequiredString("App.LinkedClient.Detach"),
                    IconSvg = "DisconnectOutlined",
                    IconRatio = .58F,
                    IconGap = .18F,
                    Location = new Point(20, 268),
                    Size = new Size(320, 36),
                    Ghost = true,
                    Enabled = linkedGroupActive,
                    Visible = linkedGroupActive,
                };
                btnDetachLinked.Click += (s, e) =>
                    DetachLinkedBilibiliClient();
                Controls.Add(btnDetachLinked);

                var btnReplaceOfficial = _btnReplaceLegacy = new GameLaunchButton
                {
                    Text = Localizer.GetRequiredString("App.GameSetting.ReplaceBili"),
                    IconSvg = "CopyOutlined",
                    IconRatio = .58F,
                    IconGap = .18F,
                    Location = new Point(20, 268),
                    Size = new Size(320, 36),
                    Ghost = true,
                    Enabled = !linkedGroupActive,
                };
                btnReplaceOfficial.Click += async (s, e) =>
                {
                    string path = _inputPath.Text.Trim();
                    if (string.IsNullOrEmpty(path) || !Directory.Exists(path))
                    {
                        AntdUI.Message.warn(_overview, Localizer.GetRequiredString("App.GameSetting.WarnSetBiliPath"));
                        return;
                    }
                    var result = AntdUI.Modal.open(new AntdUI.Modal.Config(
                        FindForm() as AntdUI.BaseForm ?? null,
                        Localizer.GetRequiredString("App.GameSetting.ConfirmReplace"),
                        Localizer.GetRequiredString("App.GameSetting.ConfirmReplaceArkBili"),
                        AntdUI.TType.Warn)
                    {
                        OkText = Localizer.GetRequiredString("OK"),
                        CancelText = Localizer.GetRequiredString("Cancel"),
                        Width = 580,
                    });
                    if (result != DialogResult.OK) return;

                    AntdUI.Message.loading(_overview, Localizer.GetRequiredString("App.GameSetting.Replacing"), async (cfg) =>
                    {
                        try
                        {
                            LinkedClientPolicy.ClearLegacyPairState(
                                ConfigHelper.Load());
                            GameLauncher.EnsureGameClientClosed(
                                path, isEndfield: false);
                            await GameLauncher.SwitchServerWithResult(path, "BiliArknights", msg =>
                            {
                                cfg.Text = msg;
                                cfg.Refresh();
                            }, false, _ => { });
                            var cfg2 = ConfigHelper.Load();
                            var BiliBili = cfg2.Games.Find(g => g.IconName == "Arknights");
                            LinkedClientPolicy.ClearLegacyPairState(cfg2);
                            if (BiliBili != null) BiliBili.RootPath = path;
                            ConfigHelper.Save(cfg2);
                            cfg.OK(Localizer.GetRequiredString("App.GameSetting.ReplaceSuccess"));
                            (FindForm() as AntdUI.BaseForm)?.Close();
                        }
                        catch (Exception ex)
                        {
                            cfg.Error(Localizer.GetRequiredString("App.GameSetting.ReplaceFailed") + ex.Message);
                        }
                    });
                };
                Controls.Add(btnReplaceOfficial);

                var btnBili = new AntdUI.Button
                {
                    Text = Localizer.GetRequiredString("App.GameSetting.BiliWebsite"),
                    Location = new Point(20, 268),
                    Size = new Size(320, 36),
                    Ghost = true,
                };
                // Website button hidden.
            }
            else if (game.IconName == "Endfield")
            {
                var btn = new AntdUI.Button
                {
                    Text = Localizer.GetRequiredString("App.GameSetting.EndfieldWebsite"),
                    Location = new Point(20, 268),
                    Size = new Size(320, 36),
                    Ghost = true,
                };
                // Website button hidden.

                var btnSync = new GameLaunchButton
                {
                    Text = Localizer.GetRequiredString("App.GameSetting.SyncToAll"),
                    IconSvg = "CopyOutlined",
                    IconRatio = .58F,
                    IconGap = .18F,
                    Location = new Point(20, 312),
                    Size = new Size(320, 36),
                    Ghost = true,
                };
                btnSync.Click += (s, e) =>
                {
                    string currentPath = _inputPath.Text.Trim();
                    if (string.IsNullOrEmpty(currentPath))
                    {
                        AntdUI.Message.warn(_overview, Localizer.GetRequiredString("App.GameSetting.WarnSetOfficialPath"));
                        return;
                    }
                    var cfg = ConfigHelper.Load();
                    foreach (var icon in new[] { "BiliEndfield", "GlobalEndfield", "PlayEndfield" })
                    {
                        var other = cfg.Games.Find(g => g.IconName == icon);
                        if (other != null) other.RootPath = currentPath;
                    }
                    ConfigHelper.Save(cfg);
                    AntdUI.Message.success(_overview, Localizer.GetRequiredString("App.GameSetting.SyncSuccessAll"));
                };
                Controls.Add(btnSync);
            }
            else if (game.IconName == "BiliEndfield")
            {
                var btnReplace = new GameLaunchButton
                {
                    Text = Localizer.GetRequiredString("App.GameSetting.ReplaceBili"),
                    IconSvg = "CopyOutlined",
                    IconRatio = .58F,
                    IconGap = .18F,
                    Location = new Point(20, 268),
                    Size = new Size(320, 36),
                    Ghost = true,
                };
                btnReplace.Click += async (s, e) =>
                {
                    string path = _inputPath.Text.Trim();
                    if (string.IsNullOrEmpty(path) || !Directory.Exists(path))
                    {
                        AntdUI.Message.warn(_overview, Localizer.GetRequiredString("App.GameSetting.WarnSetBiliPath"));
                        return;
                    }
                    var result = AntdUI.Modal.open(new AntdUI.Modal.Config(
                        FindForm() as AntdUI.BaseForm ?? null,
                        Localizer.GetRequiredString("App.GameSetting.ConfirmReplace"),
                        Localizer.GetRequiredString("App.GameSetting.ConfirmReplaceEndBili"),
                        AntdUI.TType.Warn)
                    {
                        OkText = Localizer.GetRequiredString("OK"),
                        CancelText = Localizer.GetRequiredString("Cancel"),
                        Width = 580,
                    });
                    if (result != DialogResult.OK) return;

                    AntdUI.Message.loading(_overview, Localizer.GetRequiredString("App.GameSetting.Replacing"), async (cfg) =>
                    {
                        try
                        {
                            GameLauncher.EnsureGameClientClosed(
                                path, isEndfield: true);
                            await GameLauncher.SwitchServerWithResult(path, "BiliEndfield", msg =>
                            {
                                cfg.Text = msg;
                                cfg.Refresh();
                            }, true, _ => { });
                            cfg.OK(Localizer.GetRequiredString("App.GameSetting.ReplaceSuccess"));
                            (FindForm() as AntdUI.BaseForm)?.Close();
                        }
                        catch (Exception ex)
                        {
                            cfg.Error(Localizer.GetRequiredString("App.GameSetting.ReplaceFailed") + ex.Message);
                        }
                    });
                };
                Controls.Add(btnReplace);
            }
            else if (game.IconName == "GlobalEndfield")
            {
                var btnReplace = new GameLaunchButton
                {
                    Text = Localizer.GetRequiredString("App.GameSetting.ReplaceGlobal"),
                    IconSvg = "CopyOutlined",
                    IconRatio = .58F,
                    IconGap = .18F,
                    Location = new Point(20, 268),
                    Size = new Size(320, 36),
                    Ghost = true,
                };
                btnReplace.Click += async (s, e) =>
                {
                    string path = _inputPath.Text.Trim();
                    if (string.IsNullOrEmpty(path) || !Directory.Exists(path))
                    {
                        AntdUI.Message.warn(_overview, Localizer.GetRequiredString("App.GameSetting.WarnSetGlobalPath"));
                        return;
                    }
                    var result = AntdUI.Modal.open(new AntdUI.Modal.Config(
                        FindForm() as AntdUI.BaseForm ?? null,
                        Localizer.GetRequiredString("App.GameSetting.ConfirmReplace"),
                        Localizer.GetRequiredString("App.GameSetting.ConfirmReplaceGlobal"),
                        AntdUI.TType.Warn)
                    {
                        OkText = Localizer.GetRequiredString("OK"),
                        CancelText = Localizer.GetRequiredString("Cancel"),
                        Width = 580,
                    });
                    if (result != DialogResult.OK) return;

                    AntdUI.Message.loading(_overview, Localizer.GetRequiredString("App.GameSetting.Replacing"), async (cfg) =>
                    {
                        try
                        {
                            GameLauncher.EnsureGameClientClosed(
                                path, isEndfield: true);
                            await GameLauncher.SwitchServerWithResult(path, "GlobalEndfield", msg =>
                            {
                                cfg.Text = msg;
                                cfg.Refresh();
                            }, true, _ => { });
                            cfg.OK(Localizer.GetRequiredString("App.GameSetting.ReplaceSuccess"));
                            (FindForm() as AntdUI.BaseForm)?.Close();
                        }
                        catch (Exception ex)
                        {
                            cfg.Error(Localizer.GetRequiredString("App.GameSetting.ReplaceFailed") + ex.Message);
                        }
                    });
                };
                Controls.Add(btnReplace);
            }
            else if (game.IconName is "PlayEndfield" or "SteamEndfield")
            {
                bool isSteam = game.IconName == "SteamEndfield";
                var btnReplace = new GameLaunchButton
                {
                    Text = Localizer.GetRequiredString(isSteam
                        ? "App.GameSetting.ReplaceSteam"
                        : "App.GameSetting.ReplacePlay"),
                    IconSvg = "CopyOutlined",
                    IconRatio = .58F,
                    IconGap = .18F,
                    Location = new Point(20, 268),
                    Size = new Size(320, 36),
                    Ghost = true,
                };
                btnReplace.Click += async (s, e) =>
                {
                    string path = _inputPath.Text.Trim();
                    if (string.IsNullOrEmpty(path) || !Directory.Exists(path))
                    {
                        AntdUI.Message.warn(_overview, Localizer.GetRequiredString(isSteam
                            ? "App.GameSetting.WarnSetSteamPath"
                            : "App.GameSetting.WarnSetPlayPath"));
                        return;
                    }
                    var result = AntdUI.Modal.open(new AntdUI.Modal.Config(
                        FindForm() as AntdUI.BaseForm ?? null,
                        Localizer.GetRequiredString("App.GameSetting.ConfirmReplace"),
                        Localizer.GetRequiredString(isSteam
                            ? "App.GameSetting.ConfirmReplaceSteam"
                            : "App.GameSetting.ConfirmReplacePlay"),
                        AntdUI.TType.Warn)
                    {
                        OkText = Localizer.GetRequiredString("OK"),
                        CancelText = Localizer.GetRequiredString("Cancel"),
                        Width = 580,
                    });
                    if (result != DialogResult.OK) return;

                    AntdUI.Message.loading(_overview, Localizer.GetRequiredString("App.GameSetting.Replacing"), async (cfg) =>
                    {
                        try
                        {
                            GameLauncher.EnsureGameClientClosed(
                                path, isEndfield: true);
                            await GameLauncher.SwitchServerWithResult(path, game.IconName, msg =>
                            {
                                cfg.Text = msg;
                                cfg.Refresh();
                            }, true, _ => { });
                            cfg.OK(Localizer.GetRequiredString("App.GameSetting.ReplaceSuccess"));
                            (FindForm() as AntdUI.BaseForm)?.Close();
                        }
                        catch (Exception ex)
                        {
                            cfg.Error(Localizer.GetRequiredString("App.GameSetting.ReplaceFailed") + ex.Message);
                        }
                    });
                };
                Controls.Add(btnReplace);

                if (!isSteam)
                {
                // ── Token 分割线 ──
                dividerToken = new AntdUI.Divider
                {
                    Location = new Point(20, 316),
                    Size = new Size(320, 1),
                    Thickness = 1F,
                };

                // ── Token 标题 ──
                lblToken = new AntdUI.Label
                {
                    Text = Localizer.GetRequiredString("App.GameSetting.SessionToken"),
                    Location = new Point(20, 330),
                    Size = new Size(320, 24),
                };

                // ── Token 输入框 ──
                var cfgToken = ConfigHelper.Load();
                var tokenEntry = cfgToken.Games.Find(g => g.IconName == game.IconName);
                string savedToken = tokenEntry?.SessionToken ?? "";
                inputToken = new AntdUI.Input
                {
                    Text = savedToken,
                    Location = new Point(20, 358),
                    Size = new Size(320, 36),
                    PlaceholderText = Localizer.GetRequiredString("App.GameSetting.TokenPlaceholder"),
                };
                inputToken.TextChanged += (s, e) =>
                {
                    var cfgT = ConfigHelper.Load();
                    var entryT = cfgT.Games.Find(g => g.IconName == game.IconName);
                    if (entryT != null)
                    {
                        entryT.SessionToken = inputToken.Text.Trim();
                        ConfigHelper.Save(cfgT);
                    }
                };

                // ── 自动获取 Token ──
                btnAutoToken = new AntdUI.Button
                {
                    Text = Localizer.GetRequiredString("App.GameSetting.AutoGetToken"),
                    Location = new Point(20, 406),
                    Size = new Size(320, 36),
                    Ghost = true,
                };
                btnAutoToken.Click += (s, e) =>
                {
                    try
                    {
                        string rawCommand = "(Get-CimInstance Win32_Process -Filter \"Name = 'Games.exe'\").CommandLine";
                        byte[] commandBytes = System.Text.Encoding.Unicode.GetBytes(rawCommand);
                        string encodedCommand = Convert.ToBase64String(commandBytes);

                        var psi = new ProcessStartInfo("powershell")
                        {
                            Arguments = $"-NoProfile -ExecutionPolicy Bypass -EncodedCommand {encodedCommand}",
                            RedirectStandardOutput = true,
                            RedirectStandardError = true,
                            UseShellExecute = false,
                            CreateNoWindow = true,
                            StandardOutputEncoding = System.Text.Encoding.UTF8
                        };

                        var proc = Process.Start(psi);
                        string output = proc.StandardOutput.ReadToEnd();
                        string error = proc.StandardError.ReadToEnd();
                        proc.WaitForExit();

                        var match = System.Text.RegularExpressions.Regex.Match(
                            output, @"--g_session_token=(\S+)");
                        if (match.Success)
                        {
                            string token = match.Groups[1].Value;
                            inputToken.Text = token;
                            AntdUI.Message.success(_overview,
                                Localizer.GetRequiredString("App.GameSetting.TokenSuccess"));
                        }
                        else
                        {
                            string detail = "";
                            if (!string.IsNullOrWhiteSpace(error))
                                detail = error.Trim();
                            else if (!string.IsNullOrWhiteSpace(output))
                                detail = output.Trim();
                            AntdUI.Modal.open(new AntdUI.Modal.Config(
                                FindForm() as AntdUI.BaseForm ?? null,
                                Localizer.GetRequiredString("App.GameSetting.TokenNotFound"),
                                string.IsNullOrEmpty(detail) ? "No output from PowerShell" : detail,
                                AntdUI.TType.Warn)
                            {
                                CancelText = null,
                                Width = 560,
                            });
                        }
                    }
                    catch (Exception ex)
                    {
                        AntdUI.Modal.open(new AntdUI.Modal.Config(
                            FindForm() as AntdUI.BaseForm ?? null,
                            Localizer.GetRequiredString("App.GameSetting.TokenNotFound"),
                            ex.ToString(),
                            AntdUI.TType.Error)
                        {
                            CancelText = null,
                            Width = 560,
                        });
                    }
                };

                Controls.Add(dividerToken);
                Controls.Add(lblToken);
                Controls.Add(inputToken);
                Controls.Add(btnAutoToken);
                }
            }
            else
            {
                var btnSync = new GameLaunchButton
                {
                    Text = Localizer.GetRequiredString("App.GameSetting.SyncToBili"),
                    IconSvg = "CopyOutlined",
                    IconRatio = .58F,
                    IconGap = .18F,
                    Location = new Point(20, 268),
                    Size = new Size(320, 36),
                    Ghost = true,
                    Enabled = !linkedGroupActive,
                };
                btnSync.Click += (s, e) =>
                {
                    string currentPath = _inputPath.Text.Trim();
                    if (string.IsNullOrEmpty(currentPath))
                    {
                        AntdUI.Message.warn(_overview, Localizer.GetRequiredString("App.GameSetting.WarnSetOfficialPath"));
                        return;
                    }
                    try
                    {
                        var cfg = ConfigHelper.Load();
                        LinkedClientPolicy.ClearLegacyPairState(cfg);
                        var bili = cfg.Games.Find(g => g.IconName == "BiliArknights");
                        if (bili != null) bili.RootPath = currentPath;
                        ConfigHelper.Save(cfg);
                        AntdUI.Message.success(_overview, Localizer.GetRequiredString("App.GameSetting.SyncSuccess"));
                    }
                    catch (InvalidOperationException ex)
                    {
                        AntdUI.Message.warn(_overview, ex.Message);
                    }
                };
                Controls.Add(btnSync);
            }

            var channelActions = Controls.OfType<AntdUI.Button>()
                .Where(button => button != btnAutoToken).ToArray();

            // ── 读取持久化的 Switch 状态 ──
            var cfgNow = ConfigHelper.Load();
            var entryNow = cfgNow.Games.Find(g => g.IconName == game.IconName);
            bool syncEnabled = entryNow?.SyncLaunchEnabled ?? false;
            bool accountSwitchEnabled = entryNow?.AccountSwitchEnabled ?? false;
            bool launchArgsEnabled = entryNow?.CustomLaunchArgsEnabled ?? false;

            // AntdUI's divider measures its text too tightly for some CJK glyphs.
            // Keep the title and rule separate so the label can include font overhang.
            static (AntdUI.Label, AntdUI.Divider) CreateSwitchHeading(string key)
            {
                var title = new AntdUI.Label { Text = Localizer.GetRequiredString(key), TextMultiLine = false };
                return (title, new AntdUI.Divider { Thickness = 1F });
            }

            var (lblSync, divider2) = CreateSwitchHeading("App.GameSetting.CustomSync");

            var swExtra = new AntdUI.Switch
            {
                Location = new Point(304, 630),
                Size = new Size(36, 20),
                Checked = syncEnabled,
            };

            // ── 管理按钮（Switch 开启时才显示）──
            var btnManage = new AntdUI.Button
            {
                Text = Localizer.GetRequiredString("App.GameSetting.ManageSync"),
                Location = new Point(20, 660),
                Size = new Size(320, 36),
                Ghost = true,
                Visible = syncEnabled,
            };
            btnManage.Click += (s, e) =>
            {
                var syncForm = new SyncAppManagerForm(entryNow ?? game, _overview);

                AntdUI.Drawer.open(_overview, syncForm, AntdUI.TAlignMini.Right);
            };
            swExtra.CheckedChanged += (s, e) =>
            {
                bool on = swExtra.Checked;
                btnManage.Visible = on;

                // 持久化 Switch 状态
                var cfg = ConfigHelper.Load();
                var entry = cfg.Games.Find(g => g.IconName == game.IconName);
                if (entry != null)
                {
                    entry.SyncLaunchEnabled = on;
                    ConfigHelper.Save(cfg);
                }
            };

            // ── 启用账号切换 ──
            bool showAccountSwitch =
                GameChannelCatalog.Get(game.IconName)?.SupportsAccountSwitch == true;
            AntdUI.Label lblAccount = null;
            AntdUI.Divider divider3 = null;
            AntdUI.Switch swacmg = null;
            if (showAccountSwitch)
            {
                (lblAccount, divider3) = CreateSwitchHeading("App.GameSetting.AccountSwitch");

                swacmg = new AntdUI.Switch
                {
                    Location = new Point(304, 530),
                    Size = new Size(36, 20),
                    Checked = accountSwitchEnabled,
                };
                swacmg.CheckedChanged += (s, e) =>
                {
                    var cfg = ConfigHelper.Load();
                    var entry = cfg.Games.Find(g => g.IconName == game.IconName);
                    if (entry != null)
                    {
                        entry.AccountSwitchEnabled = swacmg.Checked;
                        ConfigHelper.Save(cfg);
                    }
                    onAccountSwitchChanged?.Invoke();
                };
            }

            // ── 自定义启动参数 ──
            var (lblArgs, dividerArgs) = CreateSwitchHeading("App.GameSetting.CustomLaunchArgs");

            var swArgs = new AntdUI.Switch
            {
                Location = new Point(304, 560),
                Size = new Size(36, 20),
                Checked = launchArgsEnabled,
            };

            var inputArgs = new AntdUI.Input
            {
                Location = new Point(18, 584),
                Size = new Size(320, 36),
                Text = entryNow?.CustomLaunchArgs ?? "",
                ReadOnly = !launchArgsEnabled,
                PlaceholderText = Localizer.GetRequiredString("App.GameSetting.CustomLaunchArgsPlaceholder"),
            };
            inputArgs.TextChanged += (s, e) =>
            {
                var cfg = ConfigHelper.Load();
                var entry = cfg.Games.Find(g => g.IconName == game.IconName);
                if (entry != null)
                {
                    entry.CustomLaunchArgs = inputArgs.Text;
                    ConfigHelper.Save(cfg);
                }
            };
            swArgs.CheckedChanged += (s, e) =>
            {
                bool on = swArgs.Checked;
                inputArgs.ReadOnly = !on;
                var cfg = ConfigHelper.Load();
                var entry = cfg.Games.Find(g => g.IconName == game.IconName);
                if (entry != null)
                {
                    entry.CustomLaunchArgsEnabled = on;
                    ConfigHelper.Save(cfg);
                }
            };

            if (showAccountSwitch)
            {
                Controls.Add(lblAccount);
                Controls.Add(divider3);
                Controls.Add(swacmg);
            }
            Controls.Add(lblArgs);
            Controls.Add(dividerArgs);
            Controls.Add(swArgs);
            Controls.Add(inputArgs);
            Controls.Add(lblSync);
            Controls.Add(divider2);
            Controls.Add(swExtra);
            Controls.Add(btnManage);
            Controls.Add(lblPathSection);
            Controls.Add(_inputPath);
            Controls.Add(btnBrowse);
            Controls.Add(btnOpenDir);

            // AntdUI scales the logical width and docks the content to the drawer host.
            int drawerWidth = 380;
            if (overview?.ClientSize.Width > 0)
            {
                int ownerWidth = (int)(overview.ClientSize.Width * 96D / overview.DeviceDpi);
                drawerWidth = Math.Clamp(ownerWidth - 48, 300, drawerWidth);
            }
            Size = new Size(drawerWidth, syncEnabled ? 560 : 520);

            var contentPanel = new System.Windows.Forms.Panel
            {
                Dock = DockStyle.Fill,
                AutoScroll = true,
                BackColor = surfaceBack,
                TabStop = false,
            };
            var contentControls = Controls
                .Cast<Control>()
                .ToArray();
            foreach (var control in contentControls)
            {
                Controls.Remove(control);
                contentPanel.Controls.Add(control);
            }
            Controls.Add(contentPanel);

            ApplyGameAccentTheme();

            swExtra.CheckedChanged += (s, e) => ApplyResponsiveLayout();
            ClientSizeChanged += (s, e) => ApplyResponsiveLayout();
            DpiChangedAfterParent += (s, e) => ApplyResponsiveLayout();
            VisibleChanged += (s, e) => ApplyResponsiveLayout();
            Load += (s, e) =>
            {
                ApplyResponsiveLayout();
                ResetPathDisplay();
            };
            _applyResponsiveLayout = ApplyResponsiveLayout;

            void ApplyResponsiveLayout()
            {
                if (!IsHandleCreated || Parent == null || !Visible || Disposing || IsDisposed) return;

                // Adding or removing the vertical scrollbar changes the viewport width.
                int width = contentPanel.ClientSize.Width;
                LayoutRows(width);
                if (width != contentPanel.ClientSize.Width) LayoutRows(contentPanel.ClientSize.Width);
            }

            void LayoutRows(int viewportWidth)
            {
                int Px(int value) => LogicalToDeviceUnits(value);
                int gapSmall = Math.Max(Px(10), Font.Height / 2);
                int gapMedium = Math.Max(Px(14), Font.Height * 2 / 3);
                int inputHeight = Math.Max(Px(36), _inputPath.Font.Height + gapSmall * 2);
                int buttonHeight = Math.Max(Px(36), btnBrowse.Font.Height + gapSmall * 2);
                int labelHeight = Math.Max(Px(24), lblPathSection.Font.Height + Px(4));

                // ClientSize excludes the scrollbar. Only child coordinates, not the
                // virtual height, include the current scroll offset.
                int sidePadding = viewportWidth >= Px(420) ? Px(32)
                    : Math.Clamp((viewportWidth - Px(260)) / 2, Px(16), Px(24));
                int contentWidth = Math.Clamp(viewportWidth - sidePadding * 2, 1, Px(560));
                int margin = (viewportWidth - contentWidth) / 2;
                int scrollY = contentPanel.AutoScrollPosition.Y;
                int y = scrollY + gapMedium;

                void PlaceRow(Control control, int height)
                {
                    if (control is AntdUI.Button button) button.TextAlign = ContentAlignment.MiddleCenter;
                    control.SetBounds(margin, y, contentWidth, height);
                    y = control.Bottom + gapSmall;
                }

                void PlaceSwitch(AntdUI.Label title, AntdUI.Divider divider, AntdUI.Switch toggle)
                {
                    int switchWidth = Px(36), switchHeight = Px(20);
                    int rowHeight = Math.Max(switchHeight, title.Font.Height + Px(4));
                    int switchX = margin + contentWidth - switchWidth;
                    int available = Math.Max(1, contentWidth - switchWidth - Px(20));
                    int titleWidth = Math.Min(available, TextRenderer.MeasureText(title.Text, title.Font).Width + Px(4));
                    title.SetBounds(margin, y, titleWidth, rowHeight);
                    divider.SetBounds(title.Right, y, available - titleWidth, rowHeight);
                    toggle.SetBounds(switchX, y + (rowHeight - switchHeight) / 2, switchWidth, switchHeight);
                }

                contentPanel.SuspendLayout();
                try
                {
                    PlaceRow(lblPathSection, labelHeight);
                    PlaceRow(_inputPath, inputHeight);
                    PlaceRow(btnBrowse, buttonHeight);
                    PlaceRow(btnOpenDir, buttonHeight);
                    foreach (var button in channelActions)
                        if (button.Visible) PlaceRow(button, buttonHeight);

                    if (dividerToken != null)
                    {
                        y += Math.Max(Px(6), Font.Height / 3);
                        PlaceRow(dividerToken, Px(1));
                        PlaceRow(lblToken, labelHeight);
                        PlaceRow(inputToken, inputHeight);
                        PlaceRow(btnAutoToken, buttonHeight);
                    }

                    y += gapMedium;
                    if (showAccountSwitch)
                    {
                        PlaceSwitch(lblAccount, divider3, swacmg);
                        y += Math.Max(Px(34), divider3.Height + gapSmall);
                    }
                    PlaceSwitch(lblArgs, dividerArgs, swArgs);
                    y += Math.Max(Px(30), dividerArgs.Height + gapSmall);
                    PlaceRow(inputArgs, inputHeight);
                    y = inputArgs.Bottom + gapMedium;
                    PlaceSwitch(lblSync, divider2, swExtra);
                    y += Math.Max(Px(42), divider2.Height + gapMedium);
                    PlaceRow(btnManage, buttonHeight);

                    int bottom = btnManage.Visible ? btnManage.Bottom : divider2.Bottom;
                    contentPanel.AutoScrollMinSize = new Size(0, bottom - scrollY + Px(40));
                }
                finally
                {
                    contentPanel.ResumeLayout();
                }
            }
        }

        private void CreateLinkedBilibiliClient()
        {
            var currentConfig = ConfigHelper.Load();
            var official = currentConfig.Games.Find(g => g.IconName == "Arknights");
            var bilibili = currentConfig.Games.Find(g => g.IconName == "BiliArknights");
            var officialPath = official?.RootPath?.Trim();
            if (string.IsNullOrWhiteSpace(officialPath) || !Directory.Exists(officialPath))
            {
                AntdUI.Message.warn(_overview, Localizer.GetRequiredString("App.LinkedClient.Error.SourceMissing"));
                return;
            }

            if (LinkedClientPolicy.IsSharedClient(
                    "Arknights", official?.RootPath) ||
                LinkedClientPolicy.IsSharedClient(
                    "BiliArknights", bilibili?.RootPath))
            {
                AntdUI.Message.warn(_overview, Localizer.GetRequiredString("App.LinkedClient.Error.MutationBlocked"));
                return;
            }

            if (GameUpdateManager.Find(officialPath) != null ||
                GameRepairManager.IsRepairing(officialPath))
            {
                AntdUI.Message.warn(_overview, Localizer.GetRequiredString("App.LinkedClient.Error.GroupBusy"));
                return;
            }

            var owner = FindForm();
            var targetPath = DialogHelper.BrowseFolder(
                owner?.IsHandleCreated == true ? owner.Handle : IntPtr.Zero,
                Localizer.GetRequiredString("App.LinkedClient.SelectTarget"),
                _inputPath.Text);
            if (targetPath == null) return;

            var confirm = AntdUI.Modal.open(new AntdUI.Modal.Config(
                owner as AntdUI.BaseForm ?? null,
                Localizer.GetRequiredString("App.LinkedClient.ConfirmTitle"),
                Localizer.GetRequiredString("App.LinkedClient.ConfirmMessage") +
                Environment.NewLine + Environment.NewLine +
                Localizer.GetRequiredString("App.LinkedRuntime.FirstCreationTip") +
                Environment.NewLine + Environment.NewLine + targetPath,
                AntdUI.TType.Warn)
            {
                OkText = Localizer.GetRequiredString("OK"),
                CancelText = Localizer.GetRequiredString("Cancel"),
                Width = 580,
            });
            if (confirm != DialogResult.OK) return;

            SetLinkedClientControlsBusy(true);
            AntdUI.Message.loading(
                _overview,
                Localizer.GetRequiredString("App.LinkedClient.Creating"),
                async loading =>
                {
                    ArknightsLinkedClientResult result;
                    try
                    {
                        var progress = new Progress<ArknightsLinkedClientProgress>(value =>
                        {
                            loading.Text = FormatLinkedClientProgress(value, detaching: false);
                            loading.Refresh();
                        });
                        result = await ArknightsLinkedClientService
                            .CreateBilibiliClientAsync(
                                officialPath, targetPath, progress);
                    }
                    catch (Exception ex)
                    {
                        LogHelper.LogError(ex, "Create linked Arknights Bilibili client");
                        loading.Error(string.Format(
                            Localizer.GetRequiredString("App.LinkedClient.Failed"),
                            ex.Message));
                        RefreshLinkedClientControls();
                        return;
                    }

                    try
                    {
                        loading.OK(string.Format(
                            Localizer.GetRequiredString("App.LinkedClient.Success"),
                            result.LinkedFileCount,
                            result.TargetVersion));
                    }
                    catch (Exception ex)
                    {
                        LogHelper.LogError(ex, "Report linked Arknights Bilibili client success");
                    }

                    _game.RootPath = result.TargetPath;
                    _game.LocalVersion = result.TargetVersion;
                    _game.IndependentChannelClient = true;
                    _game.LinkedClientGroupId = result.LinkedClientGroupId;

                    try
                    {
                        if (!IsDisposed && !Disposing)
                        {
                            _suppressPathAutoSave = true;
                            try
                            {
                                _inputPath.Text = result.TargetPath;
                                _inputPath.ReadOnly = true;
                                _btnBrowse.Enabled = false;
                                _btnCreateLinked.Enabled = false;
                                _btnCreateLinked.Visible = false;
                                _btnDetachLinked.Enabled = true;
                                _btnDetachLinked.Visible = true;
                                _btnReplaceLegacy.Enabled = false;
                            }
                            finally
                            {
                                _suppressPathAutoSave = false;
                            }

                            ReapplyResponsiveLayout();
                            ResetPathDisplay();
                        }
                    }
                    catch (Exception ex)
                    {
                        _suppressPathAutoSave = false;
                        LogHelper.LogError(ex, "Refresh linked Arknights Bilibili client controls");
                    }

                    try
                    {
                        _onPathChanged?.Invoke();
                    }
                    catch (Exception ex)
                    {
                        LogHelper.LogError(ex, "Refresh game page after linked client creation");
                    }
                });
        }

        private void DetachLinkedBilibiliClient()
        {
            var currentConfig = ConfigHelper.Load();
            var bilibili = currentConfig.Games.Find(g =>
                g.IconName == "BiliArknights");
            var pendingDetach = currentConfig.PendingLinkedClientDetach;
            var clientPath = !string.IsNullOrWhiteSpace(
                    pendingDetach?.TargetPath)
                ? pendingDetach.TargetPath
                : bilibili?.RootPath;
            var groupId = !string.IsNullOrWhiteSpace(
                    pendingDetach?.GroupId)
                ? pendingDetach.GroupId
                : bilibili?.LinkedClientGroupId;
            if (string.IsNullOrWhiteSpace(groupId) ||
                string.IsNullOrWhiteSpace(clientPath) ||
                !Directory.Exists(clientPath))
            {
                AntdUI.Message.info(_overview, Localizer.GetRequiredString("App.LinkedClient.DetachSuccess"));
                return;
            }

            if (GameUpdateManager.Find(clientPath) != null ||
                GameRepairManager.IsRepairing(clientPath))
            {
                AntdUI.Message.warn(_overview, Localizer.GetRequiredString("App.LinkedClient.Error.GroupBusy"));
                return;
            }

            var owner = FindForm();
            var confirm = AntdUI.Modal.open(new AntdUI.Modal.Config(
                owner as AntdUI.BaseForm ?? null,
                Localizer.GetRequiredString("App.LinkedClient.DetachConfirmTitle"),
                Localizer.GetRequiredString("App.LinkedClient.DetachConfirmMessage"),
                AntdUI.TType.Warn)
            {
                OkText = Localizer.GetRequiredString("OK"),
                CancelText = Localizer.GetRequiredString("Cancel"),
                Width = 580,
            });
            if (confirm != DialogResult.OK) return;

            SetLinkedClientControlsBusy(true);
            AntdUI.Message.loading(
                _overview,
                Localizer.GetRequiredString("App.LinkedClient.Detaching"),
                async loading =>
                {
                    try
                    {
                        var progress = new Progress<ArknightsLinkedClientProgress>(value =>
                        {
                            loading.Text = FormatLinkedClientProgress(value, detaching: true);
                            loading.Refresh();
                        });
                        await ArknightsLinkedClientService.DetachSharedFilesAsync(
                            clientPath, progress);

                        ConfigHelper.Update(
                            latestConfig => LinkedClientPolicy.CompleteDetach(
                                latestConfig, groupId),
                            allowLinkedClientStateChange: true);
                    }
                    catch (Exception ex)
                    {
                        LogHelper.LogError(ex, "Detach linked Arknights client");
                        loading.Error(string.Format(
                            Localizer.GetRequiredString("App.LinkedClient.DetachFailed"),
                            ex.Message));
                        RefreshLinkedClientControls();
                        return;
                    }

                    try
                    {
                        loading.OK(Localizer.GetRequiredString("App.LinkedClient.DetachSuccess"));
                    }
                    catch (Exception ex)
                    {
                        LogHelper.LogError(ex, "Report linked Arknights client detach success");
                    }

                    _game.LinkedClientGroupId = "";

                    try
                    {
                        if (!IsDisposed && !Disposing)
                        {
                            _inputPath.ReadOnly = false;
                            _btnBrowse.Enabled = true;
                            _btnCreateLinked.Enabled = false;
                            _btnCreateLinked.Visible = false;
                            _btnDetachLinked.Enabled = false;
                            _btnDetachLinked.Visible = false;
                            _btnReplaceLegacy.Enabled = true;
                            ReapplyResponsiveLayout();
                        }
                    }
                    catch (Exception ex)
                    {
                        LogHelper.LogError(ex, "Refresh detached Arknights client controls");
                    }

                    try
                    {
                        _onPathChanged?.Invoke();
                    }
                    catch (Exception ex)
                    {
                        LogHelper.LogError(ex, "Refresh game page after linked client detach");
                    }
                });
        }

        private void SetLinkedClientControlsBusy(bool busy)
        {
            if (IsDisposed || Disposing) return;
            if (!busy)
            {
                RefreshLinkedClientControls();
                return;
            }

            _inputPath.ReadOnly = true;
            if (_btnBrowse != null) _btnBrowse.Enabled = false;
            if (_btnCreateLinked != null) _btnCreateLinked.Enabled = false;
            if (_btnDetachLinked != null) _btnDetachLinked.Enabled = false;
            if (_btnReplaceLegacy != null) _btnReplaceLegacy.Enabled = false;
        }

        private void RefreshLinkedClientControls()
        {
            if (IsDisposed || Disposing) return;
            var config = ConfigHelper.Load();
            var bilibili = config.Games.Find(g =>
                string.Equals(g.IconName, "BiliArknights",
                    StringComparison.OrdinalIgnoreCase));
            var path = bilibili?.RootPath;
            var linked = LinkedClientPolicy.IsSharedClient(
                             "BiliArknights", path) ||
                         ArknightsLinkedClientService.HasLinkedClientMarker(
                             _inputPath.Text);
            var detachableGroupId = !string.IsNullOrWhiteSpace(
                    bilibili?.LinkedClientGroupId)
                ? bilibili.LinkedClientGroupId
                : config.PendingLinkedClientDetach?.GroupId;

            _inputPath.ReadOnly = linked;
            if (_btnBrowse != null) _btnBrowse.Enabled = !linked;
            if (_btnCreateLinked != null)
            {
                _btnCreateLinked.Enabled = false;
                _btnCreateLinked.Visible = false;
            }
            if (_btnDetachLinked != null)
            {
                _btnDetachLinked.Enabled = linked &&
                    !string.IsNullOrWhiteSpace(detachableGroupId);
                _btnDetachLinked.Visible = linked;
            }
            if (_btnReplaceLegacy != null)
                _btnReplaceLegacy.Enabled = !linked;

            ReapplyResponsiveLayout();
        }

        private void ReapplyResponsiveLayout()
        {
            if (IsDisposed || Disposing) return;
            _applyResponsiveLayout?.Invoke();
        }

        private static string FormatLinkedClientProgress(
            ArknightsLinkedClientProgress progress,
            bool detaching)
        {
            var text = detaching
                ? Localizer.GetRequiredString("App.LinkedClient.Detaching")
                : progress.Stage switch
                {
                    ArknightsLinkedClientStage.Validating => Localizer.GetRequiredString("App.LinkedClient.Stage.Validating"),
                    ArknightsLinkedClientStage.FetchingManifests => Localizer.GetRequiredString("App.LinkedClient.Stage.FetchingManifests"),
                    ArknightsLinkedClientStage.VerifyingSource => Localizer.GetRequiredString("App.LinkedClient.Stage.VerifyingSource"),
                    ArknightsLinkedClientStage.LinkingFiles => Localizer.GetRequiredString("App.LinkedClient.Stage.LinkingFiles"),
                    ArknightsLinkedClientStage.RepairingTarget => Localizer.GetRequiredString("App.LinkedClient.Stage.RepairingTarget"),
                    ArknightsLinkedClientStage.VerifyingTarget => Localizer.GetRequiredString("App.LinkedClient.Stage.VerifyingTarget"),
                    ArknightsLinkedClientStage.Finalizing => Localizer.GetRequiredString("App.LinkedClient.Stage.Finalizing"),
                    _ => Localizer.GetRequiredString("App.LinkedClient.Stage.Completed"),
                };

            if (progress.FileCount > 0)
                text += $" ({progress.FileIndex}/{progress.FileCount})";
            if (!string.IsNullOrWhiteSpace(progress.CurrentFile))
                text += Environment.NewLine + progress.CurrentFile;
            return text;
        }

        private void AutoSave(string path)
        {
            var cfg = ConfigHelper.Load();
            var entry = cfg.Games.Find(g => g.Name == _game.Name && g.IconName == _game.IconName);
            if (entry != null)
            {
                LinkedClientPolicy.UpdatePath(cfg, entry, path);
                ConfigHelper.Save(cfg);
            }
        }

        private void ResetPathDisplay()
        {
            if (_inputPath == null || _inputPath.IsDisposed || IsDisposed) return;

            _inputPath.SelectionLength = 0;
            _inputPath.SelectionStart = 0;
            _inputPath.Invalidate();
        }

        private void ApplyGameAccentTheme()
        {
            var palette = _gamePage?.GetCoverAccentPalette();
            var primary = palette?.Primary ?? GameTheme.GetAccent(_game.IconName);
            var hover = palette?.PrimaryHover ?? GameTheme.GetAccentHover(_game.IconName);
            var active = palette?.PrimaryActive ?? GameTheme.GetAccentActive(_game.IconName);

            AntdUI.Style.SetPrimary(primary);
            AntdUI.Style.Set(AntdUI.Colour.Primary.ToString(), primary, nameof(AntdUI.Button));
            AntdUI.Style.Set(AntdUI.Colour.PrimaryHover.ToString(), hover, nameof(AntdUI.Button));
            AntdUI.Style.Set(AntdUI.Colour.PrimaryActive.ToString(), active, nameof(AntdUI.Button));

            foreach (Control control in Controls)
                ApplyGameAccentTheme(control, primary, hover, active);
        }

        private static void ApplyGameAccentTheme(Control control, Color primary, Color hover, Color active)
        {
            switch (control)
            {
                case AntdUI.Button button:
                    button.BackColor = Color.Transparent;
                    button.DefaultBorderColor = Color.FromArgb(185, primary);
                    button.BackHover = hover;
                    button.BackActive = active;
                    button.ForeHover = hover;
                    button.ForeActive = active;
                    break;
                case AntdUI.Input input:
                    input.BorderHover = Color.FromArgb(165, hover);
                    input.BorderActive = hover;
                    input.SelectionColor = Color.FromArgb(70, hover);
                    break;
                case AntdUI.Switch sw:
                    sw.Fill = primary;
                    sw.FillHover = hover;
                    break;
            }

            foreach (Control child in control.Controls)
                ApplyGameAccentTheme(child, primary, hover, active);
        }

        private void BrowsePath()
        {
            var form = FindForm();
            IntPtr ownerHandle = form?.IsHandleCreated == true ? form.Handle : IntPtr.Zero;
            string path = Helpers.DialogHelper.BrowseFolder(
                ownerHandle,
                Localizer.GetRequiredString("App.Game.SelectDirTitle").Replace("{0}", _game.GetLocalizedName()),
                _inputPath.Text);
            if (path == null) return;

            _inputPath.Text = path;
            AutoSave(path);
            _onPathChanged?.Invoke();
            ResetPathDisplay();
        }

    }
}
