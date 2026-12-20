using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using XelLauncher.Helpers;

namespace XelLauncher.Forms
{
    public class SignHubForm : UserControl
    {
        private const int FormWidth = 920;
        private const int HeaderHeight = 58;
        private const int ContentHeight = 582;
        private const int MarginSize = 28;

        private readonly Panel _contentHost;
        private readonly AntdUI.Button _btnSkyland;
        private readonly AntdUI.Button _btnSkport;
        private readonly Panel _tabUnderline;
        private readonly SkylandSignForm _skylandSignForm;
        private readonly SkportSignForm _skportSignForm;
        private int _activeTab;

        public SignHubForm(Overview overview, int initialTab = 0)
        {
            var surface = AntdUI.Config.IsDark ? AppTheme.DarkBackground : Color.FromArgb(250, 252, 255);
            var normalText = AntdUI.Config.IsDark ? AppTheme.DarkForeground : Color.FromArgb(24, 28, 34);

            Font = new Font("Microsoft YaHei UI", 10F);
            var preferredSize = new Size(FormWidth, HeaderHeight + ContentHeight);
            Size = DialogHelper.FitModalToWorkArea(overview, preferredSize, titled: false);
            bool compact = Size != preferredSize;
            MinimumSize = Size;
            BackColor = surface;

            var header = new Panel
            {
                Location = new Point(0, 0),
                Size = new Size(Width, HeaderHeight),
                BackColor = surface,
            };

            var title = new AntdUI.Label
            {
                Text = Localizer.GetRequiredString("App.SignHub.Title"),
                Location = new Point(MarginSize, 8),
                Size = new Size(160, 38),
                Font = new Font("Microsoft YaHei UI", 13F, FontStyle.Bold),
                ForeColor = normalText,
            };

            _btnSkyland = CreateTabButton(Localizer.GetRequiredString("App.Skyland.Title"));
            _btnSkport = CreateTabButton(Localizer.GetRequiredString("App.Skport.Title"));
            _btnSkyland.Location = new Point(190, 13);
            _btnSkyland.Size = new Size(118, 32);
            _btnSkport.Location = new Point(330, 13);
            _btnSkport.Size = new Size(112, 32);
            _btnSkyland.Click += (s, e) => ShowTab(0);
            _btnSkport.Click += (s, e) => ShowTab(1);

            _tabUnderline = new Panel
            {
                BackColor = Color.FromArgb(22, 119, 255),
                Size = new Size(42, 3),
            };

            var btnClose = new AntdUI.Button
            {
                IconSvg = "CloseOutlined",
                Location = new Point(Width - MarginSize - 36, 10),
                Size = new Size(36, 36),
                Ghost = true,
                Radius = 6,
                BorderWidth = 0,
                WaveSize = 0,
            };
            btnClose.Click += (s, e) => FindForm()?.Close();

            header.Controls.Add(title);
            header.Controls.Add(_btnSkyland);
            header.Controls.Add(_btnSkport);
            header.Controls.Add(_tabUnderline);
            header.Controls.Add(btnClose);
            Controls.Add(header);

            _contentHost = new Panel
            {
                Location = new Point(0, HeaderHeight),
                Size = new Size(Width, Height - HeaderHeight),
                AutoScroll = compact,
                Anchor = AnchorStyles.Left | AnchorStyles.Top | AnchorStyles.Right | AnchorStyles.Bottom,
                BackColor = surface,
            };
            Controls.Add(_contentHost);

            // Keep the header accessible and scroll the full-size page on a small desktop.
            var pageDock = compact ? DockStyle.None : DockStyle.Fill;
            _skylandSignForm = new SkylandSignForm(overview, embedded: true)
            {
                Dock = pageDock,
            };
            _skportSignForm = new SkportSignForm(overview, embedded: true)
            {
                Dock = pageDock,
                Visible = false,
            };

            _contentHost.Controls.Add(_skylandSignForm);
            _contentHost.Controls.Add(_skportSignForm);
            ShowTab(initialTab == 1 ? 1 : 0);
            Load += (s, e) => UpdateTabUnderline();
            DpiChangedAfterParent += (s, e) => UpdateTabUnderline();
        }

        private static AntdUI.Button CreateTabButton(string text)
        {
            return new AntdUI.Button
            {
                Text = text,
                Ghost = true,
                BorderWidth = 0,
                Radius = 6,
                BackHover = Color.Transparent,
                BackActive = Color.Transparent,
                WaveSize = 0,
                TabStop = false,
                Font = new Font("Microsoft YaHei UI", 10F),
            };
        }

        private void ShowTab(int tab)
        {
            _activeTab = tab;
            _skylandSignForm.Visible = tab == 0;
            _skportSignForm.Visible = tab == 1;

            if (tab == 0)
                _skylandSignForm.BringToFront();
            else
                _skportSignForm.BringToFront();

            UpdateTabState();
        }

        private void UpdateTabState()
        {
            var normalText = AntdUI.Config.IsDark ? AppTheme.DarkForeground : Color.FromArgb(24, 28, 34);
            var subtleText = AntdUI.Config.IsDark ? AppTheme.DarkForegroundSecondary : Color.FromArgb(112, 118, 128);

            _btnSkyland.ForeColor = _activeTab == 0 ? normalText : subtleText;
            _btnSkport.ForeColor = _activeTab == 1 ? normalText : subtleText;
            _btnSkyland.Font = new Font("Microsoft YaHei UI", 10F, _activeTab == 0 ? FontStyle.Bold : FontStyle.Regular);
            _btnSkport.Font = new Font("Microsoft YaHei UI", 10F, _activeTab == 1 ? FontStyle.Bold : FontStyle.Regular);
            if (Parent != null && IsHandleCreated) UpdateTabUnderline();
        }

        private void UpdateTabUnderline()
        {
            // AntdUI scales the buttons when hosting the modal. Measure in the same device pixels.
            var activeButton = _activeTab == 0 ? _btnSkyland : _btnSkport;
            using var graphics = activeButton.CreateGraphics();
            var textWidth = TextRenderer.MeasureText(graphics, activeButton.Text ?? string.Empty, activeButton.Font, Size.Empty, TextFormatFlags.NoPadding).Width;
            var underlineWidth = Math.Max(LogicalToDeviceUnits(28), Math.Min(activeButton.Width - LogicalToDeviceUnits(20), (int)(textWidth * 0.72F)));
            _tabUnderline.Bounds = new Rectangle(
                activeButton.Left + (activeButton.Width - underlineWidth) / 2,
                activeButton.Bottom + LogicalToDeviceUnits(6),
                underlineWidth,
                LogicalToDeviceUnits(3));
            _tabUnderline.BringToFront();
        }
    }

    internal static class SignLogDrawing
    {
        public static void DrawPanel(Graphics g, Panel panel, Color background, Color border)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using var pen = new Pen(border, panel.DeviceDpi / 96F);
            // Inset the stroke around pixel centers, keeping the original 1 px outline at 96 DPI.
            float inset = (pen.Width - 1F) / 2F;
            var bounds = new RectangleF(inset, inset, panel.ClientSize.Width - pen.Width, panel.ClientSize.Height - pen.Width);
            int radius = panel.LogicalToDeviceUnits(8);
            using var path = new GraphicsPath();
            path.AddRoundedRectangle(bounds, new SizeF(radius, radius));
            using var fill = new SolidBrush(background);
            g.FillPath(fill, path);
            g.DrawPath(pen, path);
        }

        public static void DrawScrollBar(Graphics g, Size size, int thumbTop, int thumbHeight, Color trackColor, Color thumbColor)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float width = size.Width / 2F;
            float left = (size.Width - width) / 2F;
            var radius = new SizeF(width / 2F, width / 2F);
            using var track = new SolidBrush(trackColor);
            using var thumb = new SolidBrush(thumbColor);
            g.FillRoundedRectangle(track, new RectangleF(left, 0, width, size.Height), radius);
            g.FillRoundedRectangle(thumb, new RectangleF(left, thumbTop, width, thumbHeight), radius);
        }
    }
}
