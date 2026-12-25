using System;
using System.Drawing;
using System.Windows.Forms;
using XelLauncher.Helpers;

namespace XelLauncher.Forms;

public partial class GamePage
{
    private sealed class DownloadConfirmation : UserControl
    {
        public string SelectedPath { get; private set; }

        public DownloadConfirmation(string title, string path, long? download, long? reserve, long? free,
            bool canBrowse, int availableWidth, int linkCount = 0)
        {
            // AntdUI scales the modal content from logical units when it opens.
            int dialogWidth = Math.Clamp(availableWidth, 340, 620);
            bool compact = dialogWidth < 540;
            int margin = compact ? 16 : 28;
            int width = dialogWidth - 2 * margin;
            SelectedPath = path;
            bool dark = AntdUI.Config.IsDark;
            bool low = free < reserve;
            Color ink = dark ? AppTheme.DarkForeground : Color.FromArgb(32, 34, 39);
            Color muted = dark ? AppTheme.DarkForegroundSecondary : Color.FromArgb(92, 96, 107);
            Color warning = dark ? Color.FromArgb(255, 183, 112) : Color.FromArgb(170, 71, 12);
            int statsBottom = compact ? 244 : 209;
            int warningHeight = low ? (compact ? 54 : 34) : 0;
            int footer = statsBottom + 22 + warningHeight;
            Size = new Size(dialogWidth, footer + DialogSection.ActionAreaHeight);
            BackColor = dark ? AppTheme.DarkBackground : Color.FromArgb(250, 252, 255);
            Font = new Font("Microsoft YaHei UI", 10F);
            DialogSection.AddHeader(this, title, margin, width, showMark: false);

            void AddText(string text, Rectangle bounds, float size, Color color, bool left = false)
            {
                bounds.Offset(margin, 0);
                Controls.Add(DialogSection.CreateLabel(text, bounds, color, size,
                    left ? ContentAlignment.MiddleLeft : ContentAlignment.MiddleCenter));
            }

            AddText(linkCount > 0
                    ? string.Format(Localizer.GetRequiredString("App.Game.Space.LinkPath"), linkCount)
                    : Localizer.GetRequiredString("App.Game.Space.Path"),
                new Rectangle(0, 67, width, 24), 9.5F, ink, true);
            Controls.Add(new AntdUI.Input
            {
                Bounds = new Rectangle(margin, 98, canBrowse ? width - 48 : width, 40),
                ReadOnly = true, Text = path, AccessibleName = path,
                Radius = 6, WaveSize = 0
            });
            if (canBrowse)
            {
                var browse = new AntdUI.Button
                {
                    Bounds = new Rectangle(margin + width - 40, 98, 40, 40),
                    IconSvg = "FolderOpenOutlined", Ghost = true, Radius = 6,
                    AccessibleName = Localizer.GetRequiredString("App.Game.SelectInstallDir")
                };
                browse.Click += (_, _) =>
                {
                    var dialog = FindForm();
                    if (dialog == null) return;
                    var selected = DialogHelper.BrowseFolder(dialog.Handle, browse.AccessibleName);
                    if (string.IsNullOrEmpty(selected) || string.Equals(selected, path, StringComparison.OrdinalIgnoreCase)) return;
                    SelectedPath = selected;
                    dialog.DialogResult = DialogResult.Retry;
                    dialog.Close();
                };
                Controls.Add(browse);
            }
            void AddStat(int index, string key, long? bytes, Color color)
            {
                int column = width / 3;
                int row = 152 + index * 30;
                AddText(Localizer.GetRequiredString("App.Game.Space." + key),
                    compact ? new Rectangle(0, row, width * 3 / 5, 30)
                            : new Rectangle(index * column, 156, column, 23), 9F, muted, compact);
                AddText(FormatDownloadSpace(bytes),
                    compact ? new Rectangle(width * 3 / 5, row, width - width * 3 / 5, 30)
                            : new Rectangle(index * column, 179, column, 30),
                    bytes.HasValue ? 10F : 9F, bytes.HasValue ? color : muted);
            }
            AddStat(0, linkCount > 0 ? "Shared" : "Download", download, ink);
            AddStat(1, linkCount > 0 ? "Additional" : "Reserve", reserve, ink);
            AddStat(2, "Free", free, low ? warning : ink);
            if (low) AddText(Localizer.GetRequiredString("App.Game.Space.Low"),
                new Rectangle(0, statsBottom + 4, width, warningHeight), 9.5F, warning);

            DialogSection.AddActions(this, margin, Localizer.GetRequiredString("OK"), Font);
        }
    }
}
