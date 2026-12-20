using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Hi3Helper.Plugin.Core.Management;
using XelLauncher.Helpers;
using XelLauncher.Models;
namespace XelLauncher.Forms
{
    public partial class GamePage : UserControl
    {
        private void btnArkntools_Click(object sender, EventArgs e)
        {
            BrowserLauncher.Open("https://arkntools.app");
        }

        private void btnPrtsWiki_Click(object sender, EventArgs e)
        {
            BrowserLauncher.Open("https://prts.wiki");
        }

        private void btnYituliu_Click(object sender, EventArgs e)
        {
            BrowserLauncher.Open("https://ark.yituliu.cn");
        }

        private void btnEndYituliu_Click(object sender, EventArgs e)
        {
            BrowserLauncher.Open("https://ef.yituliu.cn/");
        }

        private void btnWarfarin_Click(object sender, EventArgs e)
        {
            BrowserLauncher.Open("https://warfarin.wiki");
        }

        private void btnEndfieldtools_Click(object sender, EventArgs e)
        {
            BrowserLauncher.Open("https://endfieldtools.dev/");
        }

        private void btnSignHub_Click(object sender, EventArgs e)
        {
            BeginInvoke(new Action(() =>
            {
                AntdUI.Modal.open(new AntdUI.Modal.Config(_overview, new SignHubForm(_overview, 0))
                {
                    OkText = null,
                    CancelText = null,
                    BtnHeight = 0,
                    MaskClosable = true,
                });
            }));
        }

        private const int ToolButtonSize = 42;

        private static Bitmap TryLoadToolIcon(string path, int size)
        {
            try
            {
                using var icon = Icon.ExtractIcon(path, 0, size);
                return icon?.ToBitmap();
            }
            catch { return null; }
        }

        private AntdUI.Avatar CreateSubButton(string iconName, EventHandler clickHandler, string tip)
        {
            // Extract the large PNG frame rather than enlarging the default 32/48px resource icon.
            var file = Path.Combine(AppContext.BaseDirectory, "Resources", "Icon", iconName + ".ico");
            var source = TryLoadToolIcon(file, 256) ?? ((Icon)Properties.Resources.ResourceManager.GetObject(iconName)).ToBitmap();
            var btn = CreateSubButton(size => CreatePaddedToolImage(source, size), clickHandler, tip);
            btn.Disposed += (s, e) => source.Dispose();
            return btn;
        }

        private AntdUI.Avatar CreateSubButton(Func<int, Bitmap> createImage, EventHandler clickHandler, string tip)
        {
            var btn = new AntdUI.Avatar
            {
                ImageFit = AntdUI.TFit.Cover,
                BackColor = Color.Transparent,
                BorderWidth = 0,
                Radius = ToolButtonSize / 2,
                Round = true,
                Cursor = Cursors.Hand,
                Visible = true,
            };
            // Render at the final pixel size from the original asset, never from a previous thumbnail.
            btn.SizeChanged += (s, e) =>
            {
                if (btn.Width != LogicalToDeviceUnits(ToolButtonSize) || btn.Image?.Width == btn.Width) return;
                var previous = btn.Image;
                btn.Image = createImage(btn.Width);
                previous?.Dispose();
            };
            btn.Size = LogicalToDeviceUnits(new Size(ToolButtonSize, ToolButtonSize));
            btn.Disposed += (s, e) => btn.Image?.Dispose();
            btn.MouseUp += (s, e) =>
            {
                if (e.Button == MouseButtons.Left)
                    clickHandler(s, e);
            };
            LeftTooltip().SetTip(btn, tip);
            return btn;
        }

        private AntdUI.Avatar CreateCustomToolButton(CustomToolLink link)
        {
            var btn = CreateSubButton(size => LoadCustomToolImage(link.IconPath, size) ?? CreateCustomToolImage(link.Name, size),
                (s, e) => BrowserLauncher.Open(link.Url), link.Name);
            btn.Tag = link;
            btn.MouseUp += (s, e) =>
            {
                if (e.Button == MouseButtons.Right)
                    ShowCustomToolContextMenu(btn, link);
            };
            return btn;
        }

        private void AddBuiltInToolButtons()
        {
            _subBtns.Add(CreateSubButton(
                size => LoadPaddedToolImage("Skland.png", size),
                btnSignHub_Click,
                Localizer.GetRequiredString("App.Game.Sign")));

            var channel = GameChannelCatalog.Get(_game.IconName);
            if (channel?.Family == GameFamily.Arknights)
            {
                _subBtns.Add(CreateSubButton(nameof(Properties.Resources.Arknights_Toolbox), btnArkntools_Click, "Arkntools"));
                _subBtns.Add(CreateSubButton(nameof(Properties.Resources.PRTS_WIKI), btnPrtsWiki_Click, "PRTS Wiki"));
                _subBtns.Add(CreateSubButton(nameof(Properties.Resources.Arknights_Yituliu), btnYituliu_Click, "一图流"));
            }
            else if (_game.IconName is "GlobalEndfield" or "PlayEndfield" or "SteamEndfield")
            {
                _subBtns.Add(CreateSubButton(nameof(Properties.Resources.endfieldtools), btnEndfieldtools_Click, "Endfield Tools"));
            }
            else if (channel?.Family == GameFamily.Endfield)
            {
                _subBtns.Add(CreateSubButton(nameof(Properties.Resources.End_Yituliu), btnEndYituliu_Click, "终末地一图流"));
                _subBtns.Add(CreateSubButton(nameof(Properties.Resources.warfarin), btnWarfarin_Click, "Warfarin Wiki"));
            }
        }

        private AntdUI.Avatar CreateAddCustomToolButton()
        {
            return CreateSubButton(CreatePlusToolImage, (s, e) => ShowAddCustomToolDialog(), Localizer.GetRequiredString("App.Game.CustomToolAdd"));
        }

        private static Bitmap CreatePlusToolImage(int size)
        {
            var bmp = new Bitmap(size, size);
            using var g = Graphics.FromImage(bmp);
            float scale = size / (float)ToolButtonSize;
            g.ScaleTransform(scale, scale);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);
            using var bg = new SolidBrush(Color.FromArgb(214, 82, 96, 118));
            using var pen = new Pen(Color.White, 3.2F) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.FillEllipse(bg, 1, 1, 40, 40);
            g.DrawLine(pen, 21, 12, 21, 30);
            g.DrawLine(pen, 12, 21, 30, 21);
            return bmp;
        }

        private static Bitmap CreateCustomToolImage(string name, int size)
        {
            var bmp = new Bitmap(size, size);
            bmp.SetResolution(96F, 96F);
            using var g = Graphics.FromImage(bmp);
            float scale = size / (float)ToolButtonSize;
            g.ScaleTransform(scale, scale);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            g.Clear(Color.Transparent);

            using var bg = new LinearGradientBrush(new Rectangle(1, 1, 40, 40), Color.FromArgb(255, 74, 104, 166), Color.FromArgb(255, 42, 182, 163), 135F);
            g.FillEllipse(bg, 1, 1, 40, 40);

            var text = string.IsNullOrWhiteSpace(name) ? "?" : name.Trim()[0].ToString().ToUpperInvariant();
            using var font = new Font("Microsoft YaHei UI", 15F, FontStyle.Bold);
            using var brush = new SolidBrush(Color.White);
            using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            g.DrawString(text, font, brush, new RectangleF(0, 0, 42, 41), sf);
            return bmp;
        }

        private static Bitmap LoadCustomToolImage(string iconPath, int size)
        {
            if (string.IsNullOrWhiteSpace(iconPath) || !File.Exists(iconPath)) return null;

            try
            {
                var icon = string.Equals(Path.GetExtension(iconPath), ".ico", StringComparison.OrdinalIgnoreCase)
                    ? TryLoadToolIcon(iconPath, size) : null;
                using var src = icon ?? Image.FromFile(iconPath);
                return CreateCircularImage(src, size);
            }
            catch
            {
                return null;
            }
        }

        private static Bitmap CreateCircularImage(Image src, int size)
        {
            var bmp = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using var g = Graphics.FromImage(bmp);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.Clear(Color.Transparent);

            using var path = new GraphicsPath();
            float inset = size / (float)ToolButtonSize;
            path.AddEllipse(inset, inset, size - 2 * inset, size - 2 * inset);
            g.SetClip(path);

            var scale = Math.Max(size / (float)src.Width, size / (float)src.Height);
            var drawWidth = src.Width * scale;
            var drawHeight = src.Height * scale;
            var x = (size - drawWidth) / 2F;
            var y = (size - drawHeight) / 2F;
            g.DrawImage(src, x, y, drawWidth, drawHeight);
            g.ResetClip();
            return bmp;
        }

        private AntdUI.TooltipComponent LeftTooltip()
        {
            return _leftTooltip ??= new AntdUI.TooltipComponent
            {
                ArrowAlign = AntdUI.TAlign.Left,
                Delay = 300,
                Radius = 8,
            };
        }

        private AntdUI.TooltipComponent TopTooltip()
        {
            return _topTooltip ??= new AntdUI.TooltipComponent
            {
                ArrowAlign = AntdUI.TAlign.Top,
                Delay = 300,
                Radius = 8,
            };
        }


        private AntdUI.TooltipComponent BottonTooltip()
        {
            return _bottomTooltip ??= new AntdUI.TooltipComponent
            {
                ArrowAlign = AntdUI.TAlign.Bottom,
                Delay = 300,
                Radius = 8,
            };
        }

        private void BuildToolSidebar()
        {
            if (_subBtns.Count == 0 || _coverPictureBox == null) return;

            _toolSidebar = new AntdUI.Panel
            {
                Radius = 24,
                Shadow = 0,
                ShadowOpacity = 0F,
                BackColor = Color.Transparent,
                Back = Color.FromArgb(188, 34, 37, 43),
                BorderWidth = 1F,
                BorderColor = Color.FromArgb(34, 255, 255, 255),
            };

            _coverPictureBox.Controls.Add(_toolSidebar);
            RebuildToolSidebar();
            _coverPictureBox.SizeChanged += (s, e) => PositionToolSidebar();
            DpiChangedAfterParent += (s, e) => BeginInvoke(() =>
            {
                if (IsDisposed || !IsHandleCreated) return;
                PositionToolSidebar();
                PositionNoticePanel();
                if (_switchAnimationActive)
                {
                    CaptureSwitchAnimationHome();
                    ApplySwitchAnimationOffset(_switchAnimationProgress);
                }
            });
            ApplyToolSidebarVisibility(ConfigHelper.Load().HideToolSidebar);
            _toolSidebar.BringToFront();
        }

        private void RebuildToolSidebar()
        {
            if (_toolSidebar == null) return;

            _toolSidebar.Controls.Clear();
            _toolSidebar.Controls.AddRange(_subBtns.ToArray());
            PositionToolSidebar();
        }

        private void LoadCustomToolButtons()
        {
            var cfg = ConfigHelper.Load();
            if (!cfg.CustomToolLinks.TryGetValue(_game.IconName, out var links) || links == null) return;

            foreach (var link in links.Where(x => !string.IsNullOrWhiteSpace(x.Name) && !string.IsNullOrWhiteSpace(x.Url)))
                _subBtns.Add(CreateCustomToolButton(link));
        }

        private void ShowAddCustomToolDialog()
        {
            var form = FindForm() as AntdUI.BaseForm;
            string selectedIconPath = "";
            var fieldLabelFont = new Font("Microsoft YaHei UI", 9F, FontStyle.Bold);
            var hintColor = AntdUI.Config.IsDark
                ? Color.FromArgb(158, 158, 158)
                : Color.FromArgb(110, 110, 110);
            var nameLabel = new AntdUI.Label
            {
                Text = Localizer.GetRequiredString("App.Game.CustomToolName"),
                Location = new Point(0, 0),
                Size = new Size(336, 20),
                Font = fieldLabelFont,
            };
            var nameInput = new AntdUI.Input
            {
                PlaceholderText = Localizer.GetRequiredString("App.Game.CustomToolNamePlaceholder"),
                Location = new Point(0, 24),
                Size = new Size(336, 40),
                Height = 40,
                Radius = 8,
                TabIndex = 0,
            };
            var urlLabel = new AntdUI.Label
            {
                Text = Localizer.GetRequiredString("App.Game.CustomToolUrlLabel"),
                Location = new Point(0, 76),
                Size = new Size(336, 20),
                Font = fieldLabelFont,
            };
            var urlInput = new AntdUI.Input
            {
                PlaceholderText = Localizer.GetRequiredString("App.Game.CustomToolUrl"),
                Location = new Point(0, 100),
                Size = new Size(336, 40),
                Height = 40,
                Radius = 8,
                TabIndex = 1,
            };
            var iconLabel = new AntdUI.Label
            {
                Text = Localizer.GetRequiredString("App.Game.CustomToolIconLabel"),
                Location = new Point(0, 152),
                Size = new Size(336, 20),
                Font = fieldLabelFont,
            };
            using var iconPreview = new AntdUI.Avatar
            {
                Location = new Point(0, 176),
                Size = new Size(56, 56),
                Image = CreatePlusToolImage(LogicalToDeviceUnits(56)),
                ImageFit = AntdUI.TFit.Cover,
                Radius = 10,
                BorderWidth = 0,
                Cursor = Cursors.Hand,
            };
            iconPreview.Disposed += (s, e) => iconPreview.Image?.Dispose();
            iconPreview.SizeChanged += (s, e) =>
            {
                int size = iconPreview.Width;
                if (size <= 0 || iconPreview.Image?.Width == size) return;
                var previous = iconPreview.Image;
                iconPreview.Image = LoadCustomToolImage(selectedIconPath, size) ?? CreatePlusToolImage(size);
                previous?.Dispose();
            };
            var chooseIcon = new AntdUI.Button
            {
                Text = Localizer.GetRequiredString("App.Game.CustomToolChooseIcon"),
                IconSvg = "PictureOutlined",
                IconRatio = .62F,
                IconGap = .18F,
                Location = new Point(72, 176),
                Size = new Size(132, 38),
                Radius = 8,
                Ghost = true,
                TabIndex = 2,
            };
            var iconHint = new AntdUI.Label
            {
                Text = Localizer.GetRequiredString("App.Game.CustomToolIconHint"),
                Location = new Point(72, 214),
                Size = new Size(264, 18),
                Font = new Font("Microsoft YaHei UI", 8F),
                ForeColor = hintColor,
            };

            void ChooseIcon()
            {
                using var dlg = new OpenFileDialog
                {
                    Title = Localizer.GetRequiredString("App.Game.CustomToolChooseIcon"),
                    Filter = Localizer.GetRequiredString("App.Game.CustomToolIconFilter"),
                    CheckFileExists = true,
                };
                if (dlg.ShowDialog(FindForm()) != DialogResult.OK) return;

                var preview = LoadCustomToolImage(dlg.FileName, iconPreview.Width);
                if (preview == null)
                {
                    AntdUI.Message.error(_overview, Localizer.GetRequiredString("App.Game.CustomToolIconInvalid"));
                    return;
                }

                iconPreview.Image?.Dispose();
                iconPreview.Image = preview;
                selectedIconPath = dlg.FileName;
            }

            chooseIcon.Click += (s, e) => ChooseIcon();
            iconPreview.MouseUp += (s, e) =>
            {
                if (e.Button == MouseButtons.Left)
                    ChooseIcon();
            };

            var wrap = new Panel { Size = new Size(336, 232) };
            wrap.Controls.Add(iconHint);
            wrap.Controls.Add(chooseIcon);
            wrap.Controls.Add(iconPreview);
            wrap.Controls.Add(iconLabel);
            wrap.Controls.Add(urlInput);
            wrap.Controls.Add(urlLabel);
            wrap.Controls.Add(nameInput);
            wrap.Controls.Add(nameLabel);
            wrap.HandleCreated += (s, e) => wrap.BeginInvoke((Action)(() => nameInput.Focus()));

            var result = AntdUI.Modal.open(new AntdUI.Modal.Config(form, Localizer.GetRequiredString("App.Game.CustomToolAdd"), wrap)
            {
                OkText = Localizer.GetRequiredString("OK"),
                CancelText = Localizer.GetRequiredString("Cancel"),
            });
            if (result != DialogResult.OK) return;

            var name = nameInput.Text.Trim();
            var url = NormalizeCustomToolUrl(urlInput.Text.Trim());
            if (string.IsNullOrWhiteSpace(name) || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            {
                AntdUI.Message.error(_overview, Localizer.GetRequiredString("App.Game.CustomToolInvalid"));
                return;
            }

            var link = new CustomToolLink
            {
                Id = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString(),
                Name = name,
                Url = url,
            };

            if (!string.IsNullOrWhiteSpace(selectedIconPath))
            {
                var savedIconPath = SaveCustomToolIcon(selectedIconPath, link.Id);
                if (string.IsNullOrWhiteSpace(savedIconPath))
                {
                    AntdUI.Message.error(_overview, Localizer.GetRequiredString("App.Game.CustomToolIconInvalid"));
                    return;
                }
                link.IconPath = savedIconPath;
            }

            var cfg = ConfigHelper.Load();
            if (!cfg.CustomToolLinks.TryGetValue(_game.IconName, out var links) || links == null)
                cfg.CustomToolLinks[_game.IconName] = links = new List<CustomToolLink>();
            links.Add(link);
            ConfigHelper.Save(cfg);

            int insertIndex = Math.Max(0, _subBtns.Count - 1);
            _subBtns.Insert(insertIndex, CreateCustomToolButton(link));
            RebuildToolSidebar();
        }

        private void ShowCustomToolContextMenu(Control target, CustomToolLink link)
        {
            AntdUI.ContextMenuStrip.open(target, it =>
            {
                var cfg = ConfigHelper.Load();
                if (cfg.CustomToolLinks.TryGetValue(_game.IconName, out var links) && links != null)
                {
                    links.RemoveAll(x => x.Id == link.Id || (x.Name == link.Name && x.Url == link.Url));
                    ConfigHelper.Save(cfg);
                }

                RebuildCustomToolButtons();
            }, new AntdUI.IContextMenuStripItem[]
            {
                new AntdUI.ContextMenuStripItem(Localizer.GetRequiredString("App.Sidebar.Delete")).SetIcon("DeleteOutlined"),
            });
        }

        private void RebuildCustomToolButtons()
        {
            foreach (var btn in _subBtns)
            {
                _leftTooltip?.SetTip(btn, null);
                btn.Dispose();
            }
            _subBtns.Clear();
            AddBuiltInToolButtons();
            LoadCustomToolButtons();
            _subBtns.Add(CreateAddCustomToolButton());
            RebuildToolSidebar();
        }

        private static string NormalizeCustomToolUrl(string url)
        {
            if (string.IsNullOrWhiteSpace(url)) return "";
            return url.Contains("://", StringComparison.Ordinal) ? url : "https://" + url;
        }

        private static string SaveCustomToolIcon(string sourcePath, string id)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath)) return "";
                using var _ = Image.FromFile(sourcePath);

                Directory.CreateDirectory(ConfigHelper.CustomToolIconDir);
                var ext = Path.GetExtension(sourcePath);
                if (string.IsNullOrWhiteSpace(ext)) ext = ".png";
                var target = Path.Combine(ConfigHelper.CustomToolIconDir, SanitizeToolFileName(id) + ext.ToLowerInvariant());
                File.Copy(sourcePath, target, true);
                return target;
            }
            catch
            {
                return "";
            }
        }

        private static string SanitizeToolFileName(string value)
        {
            var name = string.IsNullOrWhiteSpace(value) ? Guid.NewGuid().ToString("N") : value;
            foreach (var c in Path.GetInvalidFileNameChars())
                name = name.Replace(c, '_');
            return name;
        }

        private void PositionToolSidebar()
        {
            if (_toolSidebar == null || _coverPictureBox == null) return;

            int item = LogicalToDeviceUnits(ToolButtonSize);
            int pad = LogicalToDeviceUnits(8);
            int width = LogicalToDeviceUnits(56);
            _toolSidebar.Size = new Size(width, pad * 2 + _subBtns.Count * item);
            for (int i = 0; i < _subBtns.Count; i++)
                _subBtns[i].SetBounds((width - item) / 2, pad + i * item, item, item);

            _toolSidebarHome = GetToolSidebarHome();
            if (_switchAnimationActive) return;

            _toolSidebar.Location = _toolSidebarHome;
            if (_toolSidebar.Visible)
                _toolSidebar.BringToFront();
        }

        private Point GetToolSidebarHome()
        {
            if (_toolSidebar == null || _coverPictureBox == null) return Point.Empty;

            int availableHeight = Math.Max(1, _coverPictureBox.Height);
            int x = _coverPictureBox.Width - _toolSidebar.Width - LogicalToDeviceUnits(22);
            int y = Math.Max(LogicalToDeviceUnits(76), (availableHeight - _toolSidebar.Height) / 2);
            return new Point(Math.Max(0, x), Math.Max(0, y));
        }

        internal void ApplyToolSidebarVisibility(bool hidden)
        {
            if (_toolSidebar == null || _toolSidebar.IsDisposed) return;

            _toolSidebar.Visible = !hidden;
            if (!hidden)
            {
                PositionToolSidebar();
                _toolSidebar.BringToFront();
            }

            if (_noticePanel != null && !_noticePanel.IsDisposed)
                PositionNoticePanel();
        }

        public void PrepareSwitchInStart()
        {
            if (IsDisposed) return;
            _switchAnimationVersion++;

            CaptureSwitchAnimationHome();
            _switchAnimationActive = true;
            _switchAnimationProgress = 1F;
            _coverPictureBox?.SetFadeProgress(0F);
            ApplySwitchAnimationOffset(_switchAnimationProgress);
        }

        public async Task PlaySwitchOutAsync()
        {
            if (IsDisposed || !IsHandleCreated) return;

            int version = ++_switchAnimationVersion;

            CaptureSwitchAnimationHome();
            _switchAnimationActive = true;

            await AnimateSwitchAsync(1F, version);

            if (version != _switchAnimationVersion)
                return;
        }

        public async Task PlaySwitchInAsync()
        {
            if (IsDisposed || !IsHandleCreated)
            {
                _switchAnimationActive = false;
                _switchAnimationProgress = 0F;
                PositionGameDataPanel();
                if (_gameInfoBadge != null && !_gameInfoBadge.IsDisposed)
                    _gameInfoBadge.SetTransitionProgress(0F);
                return;
            }
            int version = ++_switchAnimationVersion;

            CaptureSwitchAnimationHome();
            _switchAnimationActive = true;
            _switchAnimationProgress = 1F;
            ApplySwitchAnimationOffset(_switchAnimationProgress);
            await AnimateSwitchAsync(0F, version);
            if (version != _switchAnimationVersion)
                return;
            _switchAnimationActive = false;
            _switchAnimationProgress = 0F;
            if (!_coverFadeActive)
                _coverPictureBox?.FinishFade();
            ApplySwitchAnimationOffset(_switchAnimationProgress);
        }

        public Image CloneCoverImageForTransition()
        {
            if (_coverImage == null) return null;

            try
            {
                return new Bitmap(_coverImage);
            }
            catch
            {
                return null;
            }
        }

        public bool HasSameCoverAs(GamePage other)
        {
            if (other == null) return false;
            if (string.IsNullOrEmpty(_coverTransitionKey) || string.IsNullOrEmpty(other._coverTransitionKey))
                return false;

            if (string.Equals(_coverTransitionKey, other._coverTransitionKey, StringComparison.OrdinalIgnoreCase))
                return true;

            return !string.IsNullOrEmpty(_coverTransitionSignature)
                && string.Equals(_coverTransitionSignature, other._coverTransitionSignature, StringComparison.Ordinal);
        }

        public void PrepareCoverFadeFrom(Image image)
        {
            _coverPictureBox?.PrepareFadeFrom(image);
        }

        private static string NormalizeCoverTransitionKey(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return "";

            try
            {
                return Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            }
            catch
            {
                return path.Trim();
            }
        }

        private static Bitmap LoadPaddedToolImage(string fileName, int size)
        {
            try
            {
                string path = FindResourceFile(fileName);
                if (!File.Exists(path)) return null;

                using var source = Image.FromFile(path);
                return CreatePaddedToolImage(source, size);
            }
            catch
            {
                return null;
            }
        }

        private static Bitmap CreatePaddedToolImage(Image source, int size)
        {
            var bitmap = new Bitmap(size, size);
            using var graphics = Graphics.FromImage(bitmap);
            graphics.CompositingQuality = CompositingQuality.HighQuality;
            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
            float scale = size * 32F / ToolButtonSize / Math.Max(source.Width, source.Height);
            float width = source.Width * scale;
            float height = source.Height * scale;
            graphics.DrawImage(source, (size - width) / 2F, (size - height) / 2F, width, height);
            return bitmap;
        }

        private static string FindResourceFile(string fileName)
        {
            var candidates = new List<string>
            {
                Path.Combine(AppContext.BaseDirectory, "Resources", "Icon", fileName),
                Path.Combine(Application.StartupPath, "Resources", "Icon", fileName),
                Path.Combine(Environment.CurrentDirectory, "Resources", "Icon", fileName),
                Path.Combine(AppContext.BaseDirectory, "Resources", fileName),
                Path.Combine(Application.StartupPath, "Resources", fileName),
                Path.Combine(Environment.CurrentDirectory, "Resources", fileName),
            };

            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            for (int i = 0; i < 8 && dir != null; i++, dir = dir.Parent)
            {
                candidates.Add(Path.Combine(dir.FullName, "Resources", "Icon", fileName));
                candidates.Add(Path.Combine(dir.FullName, "Resources", fileName));
            }

            return candidates.FirstOrDefault(File.Exists) ?? candidates[0];
        }

        private static string CreateCoverTransitionSignature(Image image)
        {
            if (image == null) return "";

            try
            {
                var bitmap = image as Bitmap;
                bool ownsBitmap = bitmap == null;
                bitmap ??= new Bitmap(image);
                try
                {
                unchecked
                {
                    uint hash = 2166136261;
                    void Add(int value)
                    {
                        hash ^= (uint)value;
                        hash *= 16777619;
                    }

                    Add(bitmap.Width);
                    Add(bitmap.Height);
                    for (int y = 0; y < 4; y++)
                    {
                        int py = bitmap.Height <= 1 ? 0 : (int)Math.Round(y * (bitmap.Height - 1) / 3F);
                        for (int x = 0; x < 4; x++)
                        {
                            int px = bitmap.Width <= 1 ? 0 : (int)Math.Round(x * (bitmap.Width - 1) / 3F);
                            Add(bitmap.GetPixel(px, py).ToArgb());
                        }
                    }

                    return $"{bitmap.Width}x{bitmap.Height}:{hash:X8}";
                }
                }
                finally
                {
                    if (ownsBitmap) bitmap.Dispose();
                }
            }
            catch
            {
                return "";
            }
        }

        private void CaptureSwitchAnimationHome()
        {
            if (_coverPictureBox == null) return;

            _launchPanelHome = GetLaunchPanelHome();
            _noticePanelHome = GetNoticePanelHome(_launchPanelHome);
            _toolSidebarHome = GetToolSidebarHome();
        }

        private Task AnimateSwitchAsync(float target, int version)
        {
            var tcs = new TaskCompletionSource<object>();

            if (IsDisposed || !IsHandleCreated)
            {
                tcs.TrySetResult(null);
                return tcs.Task;
            }

            // 记录动画开始瞬间的进度
            float start = _switchAnimationProgress;

            var stopwatch = Stopwatch.StartNew();

            var timer = new System.Windows.Forms.Timer
            {
                Interval = Math.Max(
                    SwitchAnimationMinFrameIntervalMs,
                    AnimationFrameHelper.GetFrameInterval(this))
            };

            timer.Tick += (s, e) =>
            {
                // 当前动画已经不是最新动画
                if (version != _switchAnimationVersion)
                {
                    stopwatch.Stop();

                    timer.Stop();
                    timer.Dispose();

                    tcs.TrySetResult(null);
                    return;
                }

                // 不允许继续操作 UI
                if (IsDisposed || !IsHandleCreated)
                {
                    stopwatch.Stop();

                    timer.Stop();
                    timer.Dispose();

                    tcs.TrySetResult(null);
                    return;
                }

                // 计算 0 ~ 1 的时间进度
                float elapsedProgress = Math.Min(
                    1F,
                    (float)stopwatch.Elapsed.TotalMilliseconds /
                    SwitchAnimationDurationMs);

                // SmoothStep 缓动
                float easedProgress =
                    elapsedProgress *
                    elapsedProgress *
                    (3F - 2F * elapsedProgress);

                // 从当前起点平滑移动到 target
                _switchAnimationProgress =
                    start +
                    (target - start) * easedProgress;

                // 处理封面淡入
                if (target < _switchAnimationProgress &&
                    !_coverFadeActive)
                {
                    _coverPictureBox?.SetFadeProgress(
                        1F - _switchAnimationProgress);
                }

                // 最后一帧强制对准目标值
                // 防止浮点计算最后停在 0.001 / 0.999
                if (elapsedProgress >= 1F)
                {
                    _switchAnimationProgress = target;

                    if (target <= 0F && !_coverFadeActive)
                        _coverPictureBox?.SetFadeProgress(1F);
                }

                // 真正修改控件位置
                ApplySwitchAnimationOffset(
                    _switchAnimationProgress);

                // 动画结束
                if (elapsedProgress >= 1F)
                {
                    stopwatch.Stop();

                    timer.Stop();
                    timer.Dispose();

                    tcs.TrySetResult(null);
                }
            };

            timer.Start();

            return tcs.Task;
        }

        private void ApplySwitchAnimationOffset(float progress)
        {
            int verticalOffset = (int)Math.Round(Math.Max(LogicalToDeviceUnits(180), Height / 4F) * progress);
            int horizontalOffset = (int)Math.Round(Math.Max(LogicalToDeviceUnits(120), Width / 5F) * progress);

            if (panelLaunch != null)
            {
                panelLaunch.Location = new Point(_launchPanelHome.X, _launchPanelHome.Y + verticalOffset);
            }

            if (_noticePanel != null)
            {
                _noticePanel.Bounds = new Rectangle(
                    _noticePanelHome.X,
                    _noticePanelHome.Y + verticalOffset,
                    _noticePanelHome.Width,
                    _noticePanelHome.Height);
            }

            if (_toolSidebar != null)
            {
                _toolSidebar.Location = new Point(_toolSidebarHome.X + horizontalOffset, _toolSidebarHome.Y);
            }

            if (_gameInfoBadge != null && !_gameInfoBadge.IsDisposed)
                _gameInfoBadge.SetTransitionProgress(progress);
            PositionGameDataPanel();
        }

        private void PositionSubButtons()
        {
            if (_subBtns.Count == 0) return;
            int gap = LogicalToDeviceUnits(4);
            int x = btnArknightsWiki.Right + gap;
            int btnH = _subBtns[0].Height;
            int cy = btnArknightsWiki.Top + (btnArknightsWiki.Height - btnH) / 2;
            for (int i = 0; i < _subBtns.Count; i++)
                _subBtns[i].Location = new Point(x + i * (btnH + gap), cy);
        }
        // Toggle the child buttons from the plus button.
        private void btnArknightsWiki_Click(object sender, EventArgs e)
        {
            _accountExpanded = !_accountExpanded;

            if (_accountExpanded)
            {
                btnArknightsWiki.Type = AntdUI.TTypeMini.Primary;
                btnArknightsWiki.BackColor = null;
                PositionSubButtons();
                foreach (var btn in _subBtns) btn.Visible = true;
            }
            else
            {
                btnArknightsWiki.Type = AntdUI.TTypeMini.Default;
                btnArknightsWiki.BackColor = AntdUI.Config.IsDark ? AppTheme.DarkSurfaceActive : Color.White;
                foreach (var btn in _subBtns) btn.Visible = false;
            }
        }

        // Position the floating wiki button.
        private void PositionAddBtnInBar(System.Windows.Forms.Panel bar)
        {
            int size = LogicalToDeviceUnits(52);
            btnArknightsWiki.SetBounds(LogicalToDeviceUnits(16), (bar.Height - size) / 2, size, size);
        }
    }
}
