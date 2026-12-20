using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Windows.Forms;
using XelLauncher.Helpers;
using XelLauncher.Models;

namespace XelLauncher.Forms
{
    public class GameIconPickerForm : UserControl
    {
        private readonly System.Collections.Generic.List<CardPanel> _cards = new();
        private readonly Overview _overview;

        public GameIconPickerForm(Overview overview)
        {
            _overview = overview;
            Font = new Font("Microsoft YaHei UI", 10F);
            Size = new Size(360, 180);
            BackColor = Color.Transparent;

            var flow = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                AutoScroll = true,
                BackColor = Color.Transparent,
                Padding = new Padding(8, 8, 8, 8),
            };

            var lblTitle = new AntdUI.Label
            {
                Text = Localizer.GetRequiredString("App.Picker.Title"),
                Dock = DockStyle.Top,
                Height = 36,
                TextAlign = ContentAlignment.MiddleLeft,
                Padding = new Padding(16, 0, 0, 0),
                Font = new Font("Microsoft YaHei UI", 12F),
            };

            var accent = overview.GetCurrentAccentColor();

            foreach (var channel in GameChannelCatalog.Channels)
            {
                // Only expose channels supported by the installed plugin.
                // Hidden Yostar definitions remain readable for old configs and
                // future compatibility-conflict detection, but cannot be added.
                if (!channel.IsAvailable || !channel.ShowByDefault) continue;

                var key = channel.IconName;
                var store = channel.StoreName;
                bool isEn = AntdUI.Localization.CurrentLanguage.StartsWith("en");
                var lbl = isEn ? channel.LabelEn : channel.StoreName;
                var card = new CardPanel(key, lbl, accent)
                {
                    Width = 120,
                    Height = 110,
                    Margin = new Padding(8),
                    Cursor = Cursors.Hand,
                };
                card.Click += (s, e) =>
                {
                    var cfg = ConfigHelper.Load();
                    if (cfg.Games.Exists(x => channel.Matches(x.IconName)))
                    {
                        AntdUI.Message.error(_overview, string.Format(Localizer.GetRequiredString("App.Picker.AlreadyAdded"), lbl));
                        return;
                    }
                    var entry = new GameEntry
                    {
                        Name = store,
                        IconName = key,
                        AddedManually = true
                    };
                    cfg.Games.Add(entry);
                    ConfigHelper.Save(cfg);
                    _overview.RebuildSidebar();
                    _overview.RebuildGameButtons();
                    _overview.RebuildFloatMenu();
                    var f = FindForm();
                    if (f != null) f.Close();
                };
                _cards.Add(card);
                flow.Controls.Add(card);
            }

            Controls.Add(flow);
            Controls.Add(lblTitle);
        }

        private class CardPanel : Panel
        {
            private readonly string _iconName;
            private readonly string _label;
            private readonly Bitmap _icon;
            private bool _hovered;
            private Color _bgNormal, _bgHover, _border, _fore, _accent;

            public CardPanel(string iconName, string label, Color accent)
            {
                _iconName = iconName;
                _label = label;
                DoubleBuffered = true;
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
                _icon = LoadIcon(iconName);
                _accent = accent;
                UpdateTheme(AntdUI.Config.IsDark);
            }

            public void UpdateTheme(bool dark)
            {
                if (dark)
                {
                    _bgNormal = AppTheme.DarkSurface;
                    _bgHover  = AppTheme.DarkSurfaceHover;
                    _border   = AppTheme.DarkBorder;
                    _fore     = AppTheme.DarkForeground;
                }
                else
                {
                    _bgNormal = Color.FromArgb(248, 248, 248);
                    _bgHover  = Color.FromArgb(235, 235, 235);
                    _border   = Color.FromArgb(220, 220, 220);
                    _fore     = Color.FromArgb(30, 30, 30);
                }
                Invalidate();
            }

            protected override void OnMouseEnter(EventArgs e) { _hovered = true;  Invalidate(); base.OnMouseEnter(e); }
            protected override void OnMouseLeave(EventArgs e) { _hovered = false; Invalidate(); base.OnMouseLeave(e); }

            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

                int inset = LogicalToDeviceUnits(1);
                var rect = new Rectangle(inset, inset, Width - inset * 2 - 1, Height - inset * 2 - 1);
                int r = LogicalToDeviceUnits(10);

                using var bgBrush = new SolidBrush(_hovered ? _bgHover : _bgNormal);
                using var path = RoundRect(rect, r);
                g.FillPath(bgBrush, path);

                var borderColor = _hovered ? _accent : _border;
                using var pen = new Pen(borderColor, LogicalToDeviceUnits(_hovered ? 2 : 1));
                g.DrawPath(pen, path);

                if (_icon != null)
                {
                    int iconSize = LogicalToDeviceUnits(56);
                    int ix = (Width - iconSize) / 2;
                    int iy = LogicalToDeviceUnits(12);
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.DrawImage(_icon, new Rectangle(ix, iy, iconSize, iconSize));
                }

                using var foreBrush = new SolidBrush(_fore);
                int padding = LogicalToDeviceUnits(4);
                int top = LogicalToDeviceUnits(70);
                var textRect = new Rectangle(padding, top, Width - padding * 2, Height - top - padding);
                using var sf = new StringFormat
                {
                    Alignment = StringAlignment.Center,
                    LineAlignment = StringAlignment.Center,
                    Trimming = StringTrimming.EllipsisCharacter,
                };
                g.DrawString(_label, Font, foreBrush, textRect, sf);
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing) _icon?.Dispose();
                base.Dispose(disposing);
            }

            private static GraphicsPath RoundRect(Rectangle r, int radius)
            {
                int d = radius * 2;
                var path = new GraphicsPath();
                path.AddArc(r.X, r.Y, d, d, 180, 90);
                path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
                path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
                path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
                path.CloseFigure();
                return path;
            }

            private static Bitmap LoadIcon(string key)
            {
                try
                {
                    string basePath = Path.Combine(AppContext.BaseDirectory, "Resources", "Icon");
                    var channel = GameChannelCatalog.Get(key);
                    string file = channel?.IconFileName;
                    if (file == null) return null;
                    string full = Path.Combine(basePath, file);
                    if (!File.Exists(full))
                        full = Path.Combine(AppContext.BaseDirectory, "Resources", file);
                    if (!File.Exists(full)) return null;
                    using var ico = new Icon(full, new Size(256, 256));
                    // Keep the source resolution until the drawer's actual DPI is known.
                    if (channel?.RoundIconCorners != true) return ico.ToBitmap();
                    using var src = ico.ToBitmap();
                    return ApplyRoundedCorners(src, (int)Math.Round(src.Width * 12D / 56D));
                }
                catch { return null; }
            }

            private static Bitmap ApplyRoundedCorners(Bitmap src, int radius)
            {
                var dst = new Bitmap(src.Width, src.Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                using var g = Graphics.FromImage(dst);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);
                var rect = new Rectangle(0, 0, src.Width, src.Height);
                int d = radius * 2;
                using var path = new System.Drawing.Drawing2D.GraphicsPath();
                path.AddArc(rect.X, rect.Y, d, d, 180, 90);
                path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
                path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
                path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
                path.CloseFigure();
                g.SetClip(path);
                g.DrawImage(src, rect);
                return dst;
            }
        }
    }
}
