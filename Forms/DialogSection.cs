using System;
using System.Drawing;
using System.Windows.Forms;
using XelLauncher.Helpers;

namespace XelLauncher.Forms
{
    internal static class DialogSection
    {
        private const int ActionHeight = 26;
        private const int BottomPadding = 24;
        internal const int ActionAreaHeight = ActionHeight + BottomPadding;

        internal static void AddActions(Control panel, int margin, string ok, Font font)
        {
            var cancel = Localizer.GetRequiredString("Cancel");
            int designHeight = panel.Height;
            AntdUI.Button AddButton(string text, DialogResult result, AntdUI.TTypeMini type)
            {
                var button = new AntdUI.Button
                {
                    Radius = 6, WaveSize = 0,
                    Text = text, Type = type, Font = font
                };
                button.Click += (_, _) =>
                {
                    if (panel.FindForm() is not Form dialog) return;
                    dialog.DialogResult = result;
                    dialog.Close();
                };
                panel.Controls.Add(button);
                return button;
            }
            var cancelButton = AddButton(cancel, DialogResult.Cancel, AntdUI.TTypeMini.Default);
            var okButton = AddButton(ok, DialogResult.OK, AntdUI.TTypeMini.Primary);

            void LayoutButtons()
            {
                // Follow the actual modal scale, including when it is moved between monitors.
                int ScaleUnit(int value) => (int)Math.Round(value * (double)panel.ClientSize.Height / designHeight);
                Size Measure(string text) => TextRenderer.MeasureText(text, font, Size.Empty,
                    TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
                var a = Measure(cancel);
                var b = Measure(ok);
                int gap = ScaleUnit(8);
                int right = panel.ClientSize.Width - ScaleUnit(margin);
                int w = Math.Max(ScaleUnit(88), Math.Max(a.Width, b.Width) + ScaleUnit(24));
                int h = Math.Max(ScaleUnit(ActionHeight), Math.Max(a.Height, b.Height) + ScaleUnit(6));
                int y = panel.ClientSize.Height - ScaleUnit(BottomPadding) - h;
                cancelButton.SetBounds(right - 2 * w - gap, y, w, h);
                okButton.SetBounds(right - w, y, w, h);
            }
            // Resize fires before WinForms scales the children. Position them after that pass.
            panel.Layout += (_, _) => LayoutButtons();
            LayoutButtons();
        }

        internal static AntdUI.Label CreateLabel(string text, Rectangle bounds, Color color,
            float size = 9.5F, ContentAlignment alignment = ContentAlignment.MiddleLeft) => new()
        {
            Text = text,
            Bounds = bounds,
            Font = new Font("Microsoft YaHei UI", size),
            ForeColor = color,
            TextAlign = alignment
        };

        internal static void AddHeader(Control content, string text, int margin, int contentWidth,
            bool showMark = true, float titleSize = 12F)
        {
            if (showMark)
            {
                content.Controls.Add(new Panel
                {
                    Location = new Point(margin, 18),
                    Size = new Size(4, 22),
                    BackColor = Color.FromArgb(22, 119, 255),
                });
            }
            var title = new AntdUI.Label
            {
                Text = text,
                Location = new Point(margin + (showMark ? 12 : 0), 14),
                Size = new Size(contentWidth - 110, 32),
                Font = new Font("Microsoft YaHei UI", titleSize, FontStyle.Bold),
                ForeColor = AntdUI.Config.IsDark ? AppTheme.DarkForeground : Color.FromArgb(24, 28, 34),
            };
            var divider = new AntdUI.Divider
            {
                Location = new Point(margin, 54),
                Size = new Size(contentWidth, 1),
                Thickness = 1F,
            };

            content.Controls.AddRange([title, divider]);
        }
    }
}
