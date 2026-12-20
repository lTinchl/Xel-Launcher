using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using XelLauncher.Helpers;
using XelLauncher.Models;

namespace XelLauncher.Forms
{
    public class AccountManagerForm : UserControl
    {
        private readonly Overview _overview;
        private readonly GamePage _gamePage;
        private readonly string _iconName;
        private readonly HashSet<string> _pendingDelete = new();
        private readonly (Color Primary, Color PrimaryHover, Color PrimaryActive, Color Muted, Color MutedHover, Color MutedActive, Color Danger, Color DangerHover, Color Text) _theme;
        private readonly Color _solidButtonText;
        private readonly Color _mutedButtonText;
        private AntdUI.Table table;

        public AccountManagerForm(Overview overview, GamePage gamePage, string iconName = "Arknights")
        {
            _overview = overview;
            _gamePage = gamePage;
            _iconName = iconName;
            _theme = gamePage.GetCoverAccentPalette();
            _solidButtonText = Color.White;
            _mutedButtonText = AntdUI.Config.IsDark ? Color.WhiteSmoke : Color.FromArgb(35, 35, 35);

            Font = new Font("Microsoft YaHei UI", 10F);
            Size = DialogHelper.FitModalToWorkArea(overview, new Size(720, 560));
            BackColor = Color.Transparent;

            var lblTitle = new AntdUI.Label
            {
                Dock = DockStyle.Top,
                Height = 40,
                TextAlign = ContentAlignment.MiddleLeft,
                Padding = new Padding(16, 0, 0, 0),
                Font = new Font("Microsoft YaHei UI", 13F, FontStyle.Bold),
            };

            table = new AntdUI.Table
            {
                Dock = DockStyle.Fill,
                Radius = 6,
                BorderWidth = 1F,
                Font = new Font("Microsoft YaHei UI", 10F),
            };
            table.Columns = new AntdUI.ColumnCollection
            {
                new AntdUI.ColumnSort { Fixed = true },
                new AntdUI.Column("name", Localizer.GetRequiredString("App.Account.ColName"), AntdUI.ColumnAlign.Center),
                // AntdUI scales these minima and measures the current tags, switches and action labels.
                new AntdUI.Column("isDefault", Localizer.GetRequiredString("App.Account.ColDefault"), AntdUI.ColumnAlign.Center).SetMinWidth("80"),
                new AntdUI.Column("isEnabled", Localizer.GetRequiredString("App.Account.ColStatus"), AntdUI.ColumnAlign.Center).SetMinWidth("80"),
                new AntdUI.Column("enabledSwitch", Localizer.GetRequiredString("App.Account.ColEnabled"), AntdUI.ColumnAlign.Center).SetMinWidth("80"),
                new AntdUI.Column("action", Localizer.GetRequiredString("App.Account.ColAction"), AntdUI.ColumnAlign.Center).SetMinWidth("320"),
            };
            table.CellButtonClick += Table_CellButtonClick;
            table.SortRows += Table_SortRows;
            table.CheckedChanged += Table_CheckedChanged;

            var btnDone = new AntdUI.Button
            {
                Text = Localizer.GetRequiredString("App.Account.BtnDone"),
                Dock = DockStyle.Bottom,
                Height = 40,
                Type = AntdUI.TTypeMini.Primary,
                Radius = 6,
                Margin = new Padding(12, 4, 12, 12),
                BackExtend = $"135, {ToHex(_theme.Primary)}, {ToHex(_theme.PrimaryHover)}",
                BackHover = _theme.PrimaryHover,
                BackActive = _theme.PrimaryActive,
                ForeColor = _solidButtonText,
            };
            btnDone.Click += (s, e) =>
            {
                var form = FindForm();
                if (form != null) form.DialogResult = DialogResult.OK;
            };

            var btnAdd = new AntdUI.Button
            {
                Text = Localizer.GetRequiredString("App.Account.BtnAdd"),
                Dock = DockStyle.Bottom,
                Height = 40,
                Ghost = true,
                Radius = 6,
                Margin = new Padding(12, 4, 12, 12),
                ForeColor = _mutedButtonText,
                BackHover = Color.FromArgb(82, _theme.PrimaryHover),
                BackActive = Color.FromArgb(120, _theme.PrimaryActive),
            };
            btnAdd.Click += (s, e) => ShowAddDialog();

            Controls.Add(table);
            Controls.Add(btnAdd);
            Controls.Add(btnDone);
            Controls.Add(lblTitle);

            RefreshTable();
        }

        private (Dictionary<string, string> accounts, List<string> order, string defaultId, HashSet<string> disabled) GetAccountData(AppConfig cfg)
        {
            return _iconName switch
            {
                "Endfield" => (cfg.EndfieldAccounts, cfg.EndfieldAccountOrder, cfg.EndfieldDefaultAccount, cfg.EndfieldDisabledAccounts),
                "GlobalEndfield" => (cfg.GlobalEndfieldAccounts, cfg.GlobalEndfieldAccountOrder, cfg.GlobalEndfieldDefaultAccount, cfg.GlobalEndfieldDisabledAccounts),
                _ => (cfg.Accounts, cfg.AccountOrder, cfg.DefaultAccount, cfg.DisabledAccounts),
            };
        }

        private List<string> GetOrderedIds()
        {
            var cfg = ConfigHelper.Load();
            var (accounts, order, _, _) = GetAccountData(cfg);
            var ordered = order.Where(id => accounts.ContainsKey(id)).ToList();
            foreach (var id in accounts.Keys)
                if (!ordered.Contains(id)) ordered.Add(id);
            return ordered;
        }

        private void RefreshTable()
        {
            var cfg = ConfigHelper.Load();
            var (accounts, _, defaultId, disabled) = GetAccountData(cfg);
            var rows = new List<AccountRow>();
            var ordered = GetOrderedIds();

            for (int i = 0; i < ordered.Count; i++)
            {
                var id = ordered[i];
                if (!accounts.TryGetValue(id, out var name)) continue;

                bool isDef = id == defaultId;
                bool isDisabled = disabled.Contains(id);
                rows.Add(new AccountRow
                {
                    id = id,
                    name = name,
                    isDefault = isDef ? StyleDefaultTag(new AntdUI.CellTag(Localizer.GetRequiredString("App.Account.TagDefault"), AntdUI.TTypeMini.Primary)) : null,
                    isEnabled = isDisabled
                        ? new AntdUI.CellBadge(AntdUI.TState.Default, Localizer.GetRequiredString("App.Account.BadgeDisabled"))
                        : new AntdUI.CellBadge(AntdUI.TState.Processing, Localizer.GetRequiredString("App.Account.BadgeEnabled")),
                    enabledSwitch = CreateEnabledSwitch(id, !isDisabled),
                    action = new AntdUI.CellLink[]
                    {
                        StyleActionButton(new AntdUI.CellButton("record", Localizer.GetRequiredString("App.Account.BtnRecord"), AntdUI.TTypeMini.Primary), "primary"),
                        new AntdUI.CellButton("setDefault", Localizer.GetRequiredString("App.Account.BtnSetDefault"), AntdUI.TTypeMini.Success)
                            .SetBack(Color.FromArgb(83, 116, 92), Color.FromArgb(94, 128, 103), Color.FromArgb(69, 99, 78))
                            .SetFore(_solidButtonText).SetRadius(5),
                        new AntdUI.CellButton("rename", Localizer.GetRequiredString("App.Account.BtnRename"), AntdUI.TTypeMini.Primary)
                            .SetBack(Color.FromArgb(83, 111, 145), Color.FromArgb(96, 125, 159), Color.FromArgb(68, 94, 125))
                            .SetFore(_solidButtonText).SetRadius(5),
                        _pendingDelete.Contains(id)
                            ? new AntdUI.CellButton("delete", Localizer.GetRequiredString("App.Account.BtnConfirmDelete"), AntdUI.TTypeMini.Error).SetFore(_solidButtonText).SetRadius(5)
                            : new AntdUI.CellButton("delete", Localizer.GetRequiredString("App.Account.BtnDelete"), AntdUI.TTypeMini.Primary)
                                .SetBack(Color.FromArgb(151, 105, 63), Color.FromArgb(165, 117, 74), Color.FromArgb(130, 89, 52))
                                .SetFore(_solidButtonText).SetRadius(5),
                    }
                });
            }

            table.DataSource = rows;
        }

        private AntdUI.CellTag StyleDefaultTag(AntdUI.CellTag tag)
        {
            return tag.SetBack(_theme.MutedHover).SetFore(_solidButtonText).SetBorderWidth(0);
        }

        private AntdUI.CellButton StyleActionButton(AntdUI.CellButton button, string kind)
        {
            return kind switch
            {
                "danger" => button.SetBack(_theme.Danger, _theme.DangerHover, _theme.PrimaryActive).SetFore(_solidButtonText).SetRadius(5),
                "muted" => button.SetBack(_theme.Muted, _theme.MutedHover, _theme.MutedActive).SetFore(_mutedButtonText).SetRadius(5),
                _ => button.SetBack(_theme.Primary, _theme.PrimaryHover, _theme.PrimaryActive).SetFore(_solidButtonText).SetRadius(5),
            };
        }

        private AntdUI.CellSwitch CreateEnabledSwitch(string id, bool enabled)
        {
            var cell = new AntdUI.CellSwitch(enabled)
                .SetFill(_theme.Primary)
                .SetFillHover(_theme.PrimaryHover)
                .SetFore(_solidButtonText);
            cell.CheckedChanged += (s, e) => UpdateAccountEnabled(id, e.Value);
            return cell;
        }

        private void UpdateAccountEnabled(string id, bool enabled)
        {
            var cfg = ConfigHelper.Load();
            var disabledSet = _iconName switch
            {
                "Endfield" => cfg.EndfieldDisabledAccounts,
                "GlobalEndfield" => cfg.GlobalEndfieldDisabledAccounts,
                _ => cfg.DisabledAccounts,
            };
            if (enabled) disabledSet.Remove(id);
            else disabledSet.Add(id);
            ConfigHelper.Save(cfg);
            _gamePage.LoadAccountSelect();
            RefreshTable();
        }

        private void Table_SortRows(object sender, AntdUI.IntEventArgs e)
        {
            var sorted = table.SortList();
            var cfg = ConfigHelper.Load();
            var newOrder = sorted.OfType<AccountRow>().Select(r => r.id).ToList();
            if (_iconName == "Endfield") cfg.EndfieldAccountOrder = newOrder;
            else if (_iconName == "GlobalEndfield") cfg.GlobalEndfieldAccountOrder = newOrder;
            else cfg.AccountOrder = newOrder;
            ConfigHelper.Save(cfg);
            _gamePage.LoadAccountSelect();
        }

        private void Table_CheckedChanged(object sender, AntdUI.TableCheckEventArgs e)
        {
            if (e.Record is not AccountRow row) return;
            var cfg = ConfigHelper.Load();
            var disabledSet = _iconName switch
            {
                "Endfield" => cfg.EndfieldDisabledAccounts,
                "GlobalEndfield" => cfg.GlobalEndfieldDisabledAccounts,
                _ => cfg.DisabledAccounts,
            };
            if (e.Value) disabledSet.Remove(row.id);
            else disabledSet.Add(row.id);
            ConfigHelper.Save(cfg);
            _gamePage.LoadAccountSelect();
            RefreshTable();
        }

        private void Table_CellButtonClick(object sender, AntdUI.TableButtonEventArgs e)
        {
            if (e.Btn == null || e.Record is not AccountRow row) return;

            switch (e.Btn.Id)
            {
                case "record":
                    var form = FindForm() as AntdUI.BaseForm;
                    AntdUI.Message.loading(form, Localizer.GetRequiredString("App.Account.SaveLoading"), async config =>
                    {
                        try
                        {
                            await Account.BackupAsync(_iconName, row.id);
                            config.OK(string.Format(Localizer.GetRequiredString("App.Account.SaveOK"), row.name));
                        }
                        catch (Exception ex)
                        {
                            LogHelper.LogError(ex, "SaveAccount");
                            config.Error(ex.Message);
                        }
                    });
                    break;

                case "setDefault":
                    var cfg = ConfigHelper.Load();
                    if (_iconName == "Endfield") cfg.EndfieldDefaultAccount = row.id;
                    else if (_iconName == "GlobalEndfield") cfg.GlobalEndfieldDefaultAccount = row.id;
                    else cfg.DefaultAccount = row.id;
                    ConfigHelper.Save(cfg);
                    _gamePage.LoadAccountSelect();
                    RefreshTable();
                    break;

                case "rename":
                    ShowRenameDialog(row.id, row.name);
                    break;

                case "delete":
                    if (!_pendingDelete.Contains(row.id))
                    {
                        _pendingDelete.Add(row.id);
                        RefreshTable();
                        break;
                    }

                    _pendingDelete.Remove(row.id);
                    var cfg2 = ConfigHelper.Load();
                    if (_iconName == "Endfield")
                    {
                        cfg2.EndfieldAccounts.Remove(row.id);
                        cfg2.EndfieldAccountOrder.Remove(row.id);
                        if (cfg2.EndfieldDefaultAccount == row.id) cfg2.EndfieldDefaultAccount = "";
                    }
                    else if (_iconName == "GlobalEndfield")
                    {
                        cfg2.GlobalEndfieldAccounts.Remove(row.id);
                        cfg2.GlobalEndfieldAccountOrder.Remove(row.id);
                        if (cfg2.GlobalEndfieldDefaultAccount == row.id) cfg2.GlobalEndfieldDefaultAccount = "";
                    }
                    else
                    {
                        cfg2.Accounts.Remove(row.id);
                        cfg2.AccountOrder.Remove(row.id);
                        if (cfg2.DefaultAccount == row.id) cfg2.DefaultAccount = "";
                    }
                    ConfigHelper.Save(cfg2);

                    string backupDir = System.IO.Path.Combine(
                        _iconName == "Endfield" ? ConfigHelper.EndAccountBackupDir :
                        _iconName == "GlobalEndfield" ? ConfigHelper.GlobalEndAccountBackupDir :
                        ConfigHelper.AccountBackupDir,
                        row.id);
                    if (System.IO.Directory.Exists(backupDir))
                        System.IO.Directory.Delete(backupDir, true);

                    _gamePage.LoadAccountSelect();
                    RefreshTable();
                    break;
            }
        }

        private void ShowAddDialog()
        {
            var form = FindForm() as AntdUI.BaseForm;
            var input = new AntdUI.Input
            {
                PlaceholderText = Localizer.GetRequiredString("App.Account.AddPlaceholder"),
                Dock = DockStyle.Fill,
            };
            var panel = new Panel { Height = 40, Dock = DockStyle.Top };
            panel.Controls.Add(input);
            var wrap = new Panel { Size = new Size(260, 40) };
            wrap.Controls.Add(panel);

            var result = AntdUI.Modal.open(new AntdUI.Modal.Config(form, Localizer.GetRequiredString("App.Account.AddTitle"), wrap)
            {
                OkText = Localizer.GetRequiredString("OK"),
                CancelText = Localizer.GetRequiredString("Cancel"),
            });
            if (result != DialogResult.OK) return;

            string name = input.Text.Trim();
            if (string.IsNullOrEmpty(name)) return;

            var cfg = ConfigHelper.Load();
            string id = "A" + DateTime.Now.Ticks.ToString()[^6..];
            if (_iconName == "Endfield")
            {
                cfg.EndfieldAccounts[id] = name;
                cfg.EndfieldAccountOrder.Add(id);
                if (string.IsNullOrEmpty(cfg.EndfieldDefaultAccount)) cfg.EndfieldDefaultAccount = id;
            }
            else if (_iconName == "GlobalEndfield")
            {
                cfg.GlobalEndfieldAccounts[id] = name;
                cfg.GlobalEndfieldAccountOrder.Add(id);
                if (string.IsNullOrEmpty(cfg.GlobalEndfieldDefaultAccount)) cfg.GlobalEndfieldDefaultAccount = id;
            }
            else
            {
                cfg.Accounts[id] = name;
                cfg.AccountOrder.Add(id);
                if (string.IsNullOrEmpty(cfg.DefaultAccount)) cfg.DefaultAccount = id;
            }
            ConfigHelper.Save(cfg);
            _gamePage.LoadAccountSelect();
            RefreshTable();
        }

        private void ShowRenameDialog(string id, string currentName)
        {
            var form = FindForm() as AntdUI.BaseForm;
            var input = new AntdUI.Input
            {
                Text = currentName,
                PlaceholderText = Localizer.GetRequiredString("App.Account.RenamePlaceholder"),
                Dock = DockStyle.Fill,
            };
            var panel = new Panel { Height = 40, Dock = DockStyle.Top };
            panel.Controls.Add(input);
            var wrap = new Panel { Size = new Size(260, 40) };
            wrap.Controls.Add(panel);

            var result = AntdUI.Modal.open(new AntdUI.Modal.Config(form, Localizer.GetRequiredString("App.Account.RenameTitle"), wrap)
            {
                OkText = Localizer.GetRequiredString("OK"),
                CancelText = Localizer.GetRequiredString("Cancel"),
            });
            if (result != DialogResult.OK) return;

            string name = input.Text.Trim();
            if (string.IsNullOrEmpty(name)) return;

            var cfg = ConfigHelper.Load();
            if (_iconName == "Endfield") cfg.EndfieldAccounts[id] = name;
            else if (_iconName == "GlobalEndfield") cfg.GlobalEndfieldAccounts[id] = name;
            else cfg.Accounts[id] = name;
            ConfigHelper.Save(cfg);
            _gamePage.LoadAccountSelect();
            RefreshTable();
        }

        private static string ToHex(Color color)
        {
            return $"#{color.R:X2}{color.G:X2}{color.B:X2}";
        }

        private class AccountRow
        {
            public string id { get; set; } = "";
            public string name { get; set; } = "";
            public AntdUI.CellTag isDefault { get; set; }
            public AntdUI.CellBadge isEnabled { get; set; }
            public AntdUI.CellSwitch enabledSwitch { get; set; }
            public AntdUI.CellLink[] action { get; set; }
        }
    }
}
