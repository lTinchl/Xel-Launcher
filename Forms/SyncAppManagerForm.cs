using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
using XelLauncher.Helpers;
using XelLauncher.Models;

namespace XelLauncher.Forms
{
    public class SyncAppManagerForm : UserControl, AntdUI.ControlEvent
    {
        private readonly GameEntry _game;
        private readonly Overview _overview;
        private readonly Panel _listPanel;
        private readonly List<(Panel Card, PictureBox Icon, AntdUI.Label Name, AntdUI.Label Path, AntdUI.Button Delete)> _cards = new();
        private AntdUI.Label _emptyTitle, _emptyHint;

        public void LoadCompleted() => LayoutList();

        private int Px(int value) => LogicalToDeviceUnits(value);

        public SyncAppManagerForm(GameEntry game, Overview overview)
        {
            _game = game;
            _overview = overview;

            Font = new Font("Microsoft YaHei UI", 10F);
            Size = new Size(360, 428);
            BackColor = AntdUI.Config.IsDark ? AppTheme.DarkBackground : Color.White;

            var pnlHeader = new Panel
            {
                Location = new Point(0, 0),
                Size = new Size(360, 56),
                BackColor = AntdUI.Config.IsDark ? AppTheme.DarkBackground : Color.White,
            };

            var lblTitle = new AntdUI.Label
            {
                Text = Localizer.GetRequiredString("App.Sync.Title"),
                Location = new Point(20, 14),
                Size = new Size(200, 28),
                Font = new Font("Microsoft YaHei UI", 12F, FontStyle.Bold),
            };

            var btnAdd = new AntdUI.Button
            {
                Text = Localizer.GetRequiredString("App.Sync.BtnAdd"),
                Location = new Point(258, 13),
                Size = new Size(82, 30),
                Ghost = true,
            };
            btnAdd.Click += (s, e) => AddApp();

            pnlHeader.Controls.Add(lblTitle);
            pnlHeader.Controls.Add(btnAdd);

            var dividerTop = new AntdUI.Divider
            {
                Location = new Point(0, 56),
                Size = new Size(360, 1),
                Thickness = 1F,
            };

            _listPanel = new Panel
            {
                Location = new Point(0, 64),
                Size = new Size(360, 300),
                AutoScroll = true,
                BackColor = AntdUI.Config.IsDark ? AppTheme.DarkBackground : Color.White,
            };

            var dividerBottom = new AntdUI.Divider
            {
                Location = new Point(0, 372),
                Size = new Size(360, 1),
                Thickness = 1F,
            };

            var btnBack = new AntdUI.Button
            {
                Text = Localizer.GetRequiredString("App.Sync.BtnBack"),
                Location = new Point(16, 382),
                Size = new Size(328, 32),
                Ghost = true,
            };
            btnBack.Click += (s, e) => FindForm()?.Close();

            Controls.Add(pnlHeader);
            Controls.Add(dividerTop);
            Controls.Add(_listPanel);
            Controls.Add(dividerBottom);
            Controls.Add(btnBack);

            Load += (s, e) => LayoutManager();
            ClientSizeChanged += (s, e) => LayoutManager();
            DpiChangedAfterParent += (s, e) => LayoutManager();
            VisibleChanged += (s, e) => LayoutManager();
            RefreshList();

            void LayoutManager()
            {
                if (!IsHandleCreated || Parent == null || !Visible || Disposing || IsDisposed) return;

                int width = ClientSize.Width;
                int inset = Px(20), gap = Px(8);
                int titleHeight = Math.Max(Px(28), lblTitle.Font.Height + Px(4));
                int addHeight = Math.Max(Px(30), btnAdd.Font.Height + Px(10));
                int headerHeight = Math.Max(Px(56), Math.Max(titleHeight, addHeight) + gap * 2);
                int backHeight = Math.Max(Px(32), btnBack.Font.Height + Px(10));
                int footerTop = ClientSize.Height - Math.Max(Px(56), backHeight + gap * 2);

                pnlHeader.SetBounds(0, 0, width, headerHeight);
                btnAdd.SetBounds(width - inset - Px(82), (headerHeight - addHeight) / 2, Px(82), addHeight);
                lblTitle.SetBounds(inset, (headerHeight - titleHeight) / 2,
                    Math.Max(1, btnAdd.Left - inset - gap), titleHeight);
                dividerTop.SetBounds(0, headerHeight, width, Px(1));
                dividerBottom.SetBounds(0, footerTop, width, Px(1));
                btnBack.SetBounds(Px(16), footerTop + Px(10), Math.Max(1, width - Px(16) * 2), backHeight);
                _listPanel.SetBounds(0, headerHeight + gap, width, Math.Max(0, footerTop - headerHeight - gap * 2));
                LayoutList();
            }
        }

        private void RefreshList()
        {
            var cfg = ConfigHelper.Load();
            var entry = cfg.Games.Find(g => g.IconName == _game.IconName);
            var apps = entry?.SyncApps ?? new List<SyncApp>();

            _listPanel.SuspendLayout();
            try
            {
                _cards.Clear();
                _emptyTitle = _emptyHint = null;
                while (_listPanel.Controls.Count > 0)
                    _listPanel.Controls[^1].Dispose();
                PopulateList(apps);
            }
            finally
            {
                _listPanel.ResumeLayout(false);
            }
            LayoutList();
        }

        private void PopulateList(List<SyncApp> apps)
        {
            if (apps.Count == 0)
            {
                _emptyTitle = new AntdUI.Label
                {
                    Text = Localizer.GetRequiredString("App.Sync.Empty"),
                    Font = new Font("Microsoft YaHei UI", 10F),
                    ForeColor = AntdUI.Config.IsDark ? AppTheme.DarkForegroundSecondary : Color.FromArgb(180, 180, 180),
                    TextAlign = ContentAlignment.MiddleCenter,
                };

                _emptyHint = new AntdUI.Label
                {
                    Text = Localizer.GetRequiredString("App.Sync.EmptySub"),
                    ForeColor = AntdUI.Config.IsDark ? AppTheme.DarkForegroundSecondary : Color.FromArgb(200, 200, 200),
                    TextAlign = ContentAlignment.MiddleCenter,
                };

                _listPanel.Controls.Add(_emptyTitle);
                _listPanel.Controls.Add(_emptyHint);
                return;
            }

            foreach (var app in apps)
            {
                var appCopy = app;

                var card = new Panel
                {
                    BackColor = AntdUI.Config.IsDark ? AppTheme.DarkSurface : Color.FromArgb(250, 250, 250),
                };

                card.Paint += (s, e) =>
                {
                    var g = e.Graphics;
                    g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                    int thickness = card.LogicalToDeviceUnits(1);
                    using var pen = new Pen(AntdUI.Config.IsDark ? AppTheme.DarkBorder : Color.FromArgb(235, 235, 235), thickness);
                    var rect = new Rectangle(thickness / 2, thickness / 2, card.Width - thickness, card.Height - thickness);
                    int r = card.LogicalToDeviceUnits(8);
                    using var path = new System.Drawing.Drawing2D.GraphicsPath();
                    path.AddArc(rect.X, rect.Y, r * 2, r * 2, 180, 90);
                    path.AddArc(rect.Right - r * 2, rect.Y, r * 2, r * 2, 270, 90);
                    path.AddArc(rect.Right - r * 2, rect.Bottom - r * 2, r * 2, r * 2, 0, 90);
                    path.AddArc(rect.X, rect.Bottom - r * 2, r * 2, r * 2, 90, 90);
                    path.CloseFigure();
                    g.DrawPath(pen, path);
                };

                var picIcon = new PictureBox
                {
                    SizeMode = PictureBoxSizeMode.Zoom,
                    BackColor = Color.Transparent,
                };
                try
                {
                    using var ico = System.Drawing.Icon.ExtractAssociatedIcon(appCopy.Path);
                    if (ico != null) picIcon.Image = ico.ToBitmap();
                    picIcon.Disposed += (s, e) => picIcon.Image?.Dispose();
                }
                catch { }

                var lblName = new AntdUI.Label
                {
                    Text = appCopy.Name,
                    TextMultiLine = false,
                    Font = new Font("Microsoft YaHei UI", 9.5F),
                    ForeColor = AntdUI.Config.IsDark ? AppTheme.DarkForeground : Color.FromArgb(30, 30, 30),
                    BackColor = Color.Transparent,
                    AutoEllipsis = true,
                };

                var lblPath = new AntdUI.Label
                {
                    Text = appCopy.Path,
                    TextMultiLine = false,
                    Font = new Font("Microsoft YaHei UI", 7.5F),
                    ForeColor = AntdUI.Config.IsDark ? AppTheme.DarkForegroundSecondary : Color.FromArgb(160, 160, 160),
                    BackColor = Color.Transparent,
                    AutoEllipsis = true,
                };

                var btnDel = new AntdUI.Button
                {
                    Text = Localizer.GetRequiredString("App.Sync.BtnDelete"),
                    Ghost = true,
                    ForeColor = Color.FromArgb(255, 77, 79),
                };
                btnDel.Click += (s, e) =>
                {
                    var c = ConfigHelper.Load();
                    var en = c.Games.Find(g => g.IconName == _game.IconName);
                    en?.SyncApps.RemoveAll(a => a.Path == appCopy.Path);
                    ConfigHelper.Save(c);
                    RefreshList();
                };

                card.Controls.Add(picIcon);
                card.Controls.Add(lblName);
                card.Controls.Add(lblPath);
                card.Controls.Add(btnDel);
                _listPanel.Controls.Add(card);
                _cards.Add((card, picIcon, lblName, lblPath, btnDel));
            }
        }

        private void LayoutList()
        {
            if (!IsHandleCreated || Parent == null || !Visible || Disposing || IsDisposed) return;

            int width = _listPanel.ClientSize.Width;
            LayoutRows(width);
            if (width != _listPanel.ClientSize.Width) LayoutRows(_listPanel.ClientSize.Width);
        }

        private void LayoutRows(int viewportWidth)
        {
            // A refresh can create controls after AntdUI's initial scaling pass.
            // Use the same logical metrics for both initial and replacement cards.
            int margin = Px(16), gap = Px(8);
            int width = Math.Max(1, viewportWidth - margin * 2);
            int scrollY = _listPanel.AutoScrollPosition.Y;
            _listPanel.SuspendLayout();
            try
            {
                if (_emptyTitle != null)
                {
                    int titleHeight = Math.Max(Px(28), _emptyTitle.Font.Height + Px(4));
                    int hintHeight = Math.Max(Px(24), TextRenderer.MeasureText(_emptyHint.Text,
                        _emptyHint.Font, new Size(width, int.MaxValue), TextFormatFlags.WordBreak).Height + Px(4));
                    int top = Math.Clamp((_listPanel.ClientSize.Height - titleHeight - hintHeight) / 2, gap, Px(80));
                    _emptyTitle.SetBounds(margin, scrollY + top, width, titleHeight);
                    _emptyHint.SetBounds(margin, _emptyTitle.Bottom, width, hintHeight);
                    _listPanel.AutoScrollMinSize = Size.Empty;
                    return;
                }

                int y = scrollY + gap;
                int iconSize = Px(32), deleteWidth = Px(64);
                foreach (var (card, icon, name, path, delete) in _cards)
                {
                    int nameHeight = Math.Max(Px(20), name.Font.Height + Px(2));
                    int pathHeight = Math.Max(Px(18), path.Font.Height + Px(2));
                    int deleteHeight = Math.Max(Px(30), delete.Font.Height + Px(10));
                    int height = Math.Max(Px(56), Math.Max(nameHeight + pathHeight, deleteHeight) + gap * 2);
                    card.SetBounds(margin, y, width, height);
                    icon.SetBounds(Px(12), (height - iconSize) / 2, iconSize, iconSize);
                    delete.SetBounds(width - gap - deleteWidth, (height - deleteHeight) / 2, deleteWidth, deleteHeight);
                    int textX = icon.Right + gap;
                    int textWidth = Math.Max(1, delete.Left - gap - textX);
                    name.SetBounds(textX, (height - nameHeight - pathHeight) / 2, textWidth, nameHeight);
                    path.SetBounds(textX, name.Bottom, textWidth, pathHeight);
                    y = card.Bottom + gap;
                }
                _listPanel.AutoScrollMinSize = new Size(0, y - scrollY + gap);
            }
            finally
            {
                _listPanel.ResumeLayout();
            }
        }

        private void AddApp()
        {
            using var dlg = new OpenFileDialog
            {
                Title = Localizer.GetRequiredString("App.Sync.DialogTitle"),
                Filter = Localizer.GetRequiredString("App.Sync.DialogFilter"),
            };
            if (dlg.ShowDialog() != DialogResult.OK) return;

            string path = dlg.FileName;
            string name = Path.GetFileNameWithoutExtension(path);

            var cfg = ConfigHelper.Load();
            var entry = cfg.Games.Find(g => g.IconName == _game.IconName);
            if (entry == null) return;

            if (entry.SyncApps.Exists(a => a.Path == path))
            {
                AntdUI.Message.warn(_overview, Localizer.GetRequiredString("App.Sync.AlreadyAdded"));
                return;
            }

            entry.SyncApps.Add(new SyncApp { Name = name, Path = path });
            ConfigHelper.Save(cfg);
            RefreshList();
            AntdUI.Message.success(_overview, string.Format(Localizer.GetRequiredString("App.Sync.AddSuccess"), name));
        }
    }
}
