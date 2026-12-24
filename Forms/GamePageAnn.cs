using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;
using XelLauncher.Helpers;

namespace XelLauncher.Forms
{
public class NoticeItem
    {
        public NoticeItem(string tag, string title, string date, string url)
        {
            Tag = tag;
            Title = title;
            Date = date;
            Url = url;
        }

        public string Tag { get; }
        public string Title { get; }
        public string Date { get; }
        public string Url { get; }
    }

    class NoticeBannerItem
    {
        public NoticeBannerItem(Image image, string url, bool ownsImage)
        {
            Image = image;
            Url = url;
            OwnsImage = ownsImage;
        }

        public Image Image { get; set; }
        public string Url { get; }
        public bool OwnsImage { get; }
    }

    public delegate void NoticeClickHandler(object sender, NoticeItem item);

    class NoticeCarouselPanel : Control
    {
        private const int CategoryAnimationIntervalMs = 7;
        private const int CategoryUnderlineDurationMs = 120;
        private readonly List<NoticeBannerItem> _banners;
        private readonly List<NoticeItem> _notices;
        private readonly System.Windows.Forms.Timer _timer;
        private readonly System.Windows.Forms.Timer _slideTimer;
        private int _selectedBannerIndex;
        private int _noticeScroll;
        private bool _scrollDragging;
        private bool _touchScrolling;
        private int _scrollDragOffset;
        private int _touchStartY;
        private int _touchStartScroll;
        private bool _bannerTouching;
        private bool _bannerTouchMoved;
        private int _bannerTouchStartX;
        private int _bannerTouchStartY;
        private int _bannerDragOffset;
        private bool _bannerAnimating;
        private int _bannerSlideStartOffset;
        private int _bannerSlideTargetOffset;
        private int _bannerSlideStep;
        private readonly Stopwatch _bannerSlideStopwatch = new();
        private bool _releasingPointerCapture;
        private Rectangle _bannerRect;
        private bool _bannerHovered;
        private Rectangle _listRect;
        private Rectangle _scrollTrackRect;
        private Rectangle _scrollThumbRect;
        private string _selectedCategory = "";
        private int _hoverNoticeSourceIndex = -1;
        private List<string> _categories = new();
        private readonly List<NoticeHit> _noticeHits = new();
        private readonly List<CategoryHit> _categoryHits = new();
        private readonly System.Windows.Forms.Timer _categoryUnderlineTimer;
        private readonly System.Windows.Forms.Timer _categoryTextTimer;
        private readonly Dictionary<string, float> _categoryTextProgress = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, float> _categoryTextFrom = new(StringComparer.OrdinalIgnoreCase);
        private long _categoryTextStartTick;
        private RectangleF _categoryUnderlineFrom;
        private long _categoryUnderlineStartTick;
        private RectangleF _categoryUnderlineBounds;
        private RectangleF _categoryUnderlineTarget;
        private bool _categoryUnderlineInitialized;
        private Rectangle _collapseToggleRect;

        public event NoticeClickHandler NoticeClick;
        public event EventHandler CollapsedChanged;

        public bool IsCollapsed { get; private set; }
        public bool HasNoticeContent => _notices.Any(x => !string.IsNullOrWhiteSpace(x?.Title));
        [Browsable(false)]
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public Color ToggleBackColor { get; set; } = Color.FromArgb(92, 255, 255, 255);

        public void SetCollapsed(bool collapsed)
        {
            if (IsCollapsed == collapsed) return;
            IsCollapsed = collapsed;
            ResetPointerInteraction(releaseCapture: true);
            Invalidate();
        }

        public NoticeCarouselPanel(List<NoticeBannerItem> banners, List<NoticeItem> notices)
        {
            _banners = banners ?? new List<NoticeBannerItem>();
            _notices = notices ?? new List<NoticeItem>();
            DoubleBuffered = true;
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw |
                     ControlStyles.SupportsTransparentBackColor |
                     ControlStyles.UserPaint, true);
            try { BackColor = Color.Transparent; }
            catch { BackColor = Color.FromArgb(34, 37, 43); }

            _timer = new System.Windows.Forms.Timer { Interval = 4200 };
            _timer.Tick += (s, e) => Next();
            _slideTimer = new System.Windows.Forms.Timer { Interval = AnimationFrameHelper.GetFrameInterval(this) };
            _slideTimer.Tick += (s, e) => UpdateBannerSlide();
            _categoryUnderlineTimer = new System.Windows.Forms.Timer { Interval = CategoryAnimationIntervalMs };
            _categoryUnderlineTimer.Tick += (s, e) => UpdateCategoryUnderline();
            _categoryTextTimer = new System.Windows.Forms.Timer { Interval = CategoryAnimationIntervalMs };
            _categoryTextTimer.Tick += (s, e) => UpdateCategoryTextAnimation();
            if (_banners.Count > 1) _timer.Start();
        }

        public void SetContent(List<NoticeBannerItem> banners, List<NoticeItem> notices)
        {
            if (banners != null && banners.Count > 0)
            {
                DisposeReplacedBannerImages(banners);
                _banners.Clear();
                _banners.AddRange(banners);
                _selectedBannerIndex = 0;
                _bannerDragOffset = 0;
                _bannerAnimating = false;
                _bannerSlideStep = 0;
                _bannerSlideStopwatch.Reset();
                _slideTimer.Stop();
                ResetPointerInteraction(releaseCapture: true);
            }

            if (notices != null)
            {
                _notices.Clear();
                _notices.AddRange(notices);
                RebuildCategories();
            }

            _timer.Stop();
            if (_banners.Count > 1) _timer.Start();
            Invalidate();
        }

        public void UpdateFallbackImage(Image image)
        {
            if (image == null) return;
            if (_banners.Count == 0)
            {
                _banners.Add(new NoticeBannerItem(image, "", false));
                _selectedBannerIndex = 0;
                Invalidate();
                return;
            }

            if (_banners[0].Image == image) return;
            if (string.IsNullOrEmpty(_banners[0].Url))
                _banners[0].Image = image;
            Invalidate();
        }

        private void Next()
        {
            if (_banners.Count == 0) return;
            if (_bannerTouching || _bannerAnimating) return;
            if (_banners.Count > 1 && _bannerRect.Width > 0)
                StartBannerSlide(0, -_bannerRect.Width, 1);
            else
                SelectNextBanner();
        }

        private void SelectNextBanner()
        {
            if (_banners.Count == 0) return;
            _selectedBannerIndex = (_selectedBannerIndex + 1) % _banners.Count;
        }

        private void SelectPreviousBanner()
        {
            if (_banners.Count == 0) return;
            _selectedBannerIndex--;
            if (_selectedBannerIndex < 0) _selectedBannerIndex = _banners.Count - 1;
        }

        protected override void OnClick(EventArgs e)
        {
            base.OnClick(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            if (!IsInsidePanel(e.Location)) return;

            if (_collapseToggleRect.Contains(e.Location))
            {
                ToggleCollapsed();
                return;
            }

            if (IsCollapsed) return;

            foreach (var hit in _categoryHits)
            {
                if (!hit.Rect.Contains(e.Location)) continue;
                if (string.Equals(_selectedCategory, hit.Category, StringComparison.OrdinalIgnoreCase)) return;
                _selectedCategory = hit.Category;
                _noticeScroll = 0;
                _hoverNoticeSourceIndex = -1;
                StartCategoryTextAnimation();
                Invalidate();
                return;
            }

            if (_scrollThumbRect.Contains(e.Location))
            {
                _scrollDragging = true;
                _scrollDragOffset = e.Y - _scrollThumbRect.Top;
                Capture = true;
                return;
            }

            if (_scrollTrackRect.Contains(e.Location) && _notices.Count > VisibleNoticeRows)
            {
                SetScrollFromThumbTop(e.Y - _scrollThumbRect.Height / 2);
                Invalidate();
                return;
            }

            if (_bannerRect.Contains(e.Location) && _banners.Count > 0)
            {
                if (_bannerAnimating)
                    CompleteBannerSlide();

                if (_bannerHovered && _banners.Count > 1)
                {
                    int step = GetBannerArrowRect(false).Contains(e.Location) ? -1
                        : GetBannerArrowRect(true).Contains(e.Location) ? 1 : 0;
                    if (step != 0)
                    {
                        StartBannerSlide(0, -step * _bannerRect.Width, step);
                        return;
                    }
                }

                _bannerTouching = true;
                _bannerTouchMoved = false;
                _bannerTouchStartX = e.X;
                _bannerTouchStartY = e.Y;
                _bannerDragOffset = 0;
                _timer.Stop();
                Capture = true;
                return;
            }

            foreach (var hit in _noticeHits)
            {
                if (hit.Rect.Contains(e.Location))
                {
                    NoticeClick?.Invoke(this, hit.Item);
                    return;
                }
            }

            if (_listRect.Contains(e.Location) && FilteredNotices.Count > VisibleNoticeRows)
            {
                _touchScrolling = true;
                _touchStartY = e.Y;
                _touchStartScroll = _noticeScroll;
                Capture = true;
                return;
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            bool bannerHovered = !IsCollapsed && _bannerRect.Contains(e.Location);
            if (_bannerHovered != bannerHovered)
            {
                _bannerHovered = bannerHovered;
                Invalidate(_bannerRect);
            }
            if (IsCollapsed) return;
            if ((_scrollDragging || _touchScrolling || _bannerTouching) &&
                (e.Button & MouseButtons.Left) == 0)
            {
                CancelPointerInteraction();
                return;
            }

            if (_scrollDragging)
            {
                SetScrollFromThumbTop(e.Y - _scrollDragOffset);
                Invalidate();
                return;
            }

            if (_touchScrolling)
            {
                int deltaRows = (int)Math.Round((_touchStartY - e.Y) / 24D);
                _noticeScroll = _touchStartScroll + deltaRows;
                ClampNoticeScroll();
                Invalidate();
                return;
            }

            if (_bannerTouching && _banners.Count > 1)
            {
                int dx = e.X - _bannerTouchStartX;
                int dy = e.Y - _bannerTouchStartY;
                if (Math.Abs(dx) < 4 && Math.Abs(dy) < 4) return;
                if (Math.Abs(dx) < Math.Abs(dy)) return;

                _bannerDragOffset = Math.Max(-_bannerRect.Width, Math.Min(_bannerRect.Width, dx));
                if (Math.Abs(_bannerDragOffset) > 8)
                    _bannerTouchMoved = true;
                Invalidate();
                return;
            }

            UpdateHoveredNotice(e.Location);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left) return;
            if (IsCollapsed)
            {
                ResetPointerInteraction(releaseCapture: true);
                return;
            }
            if (_bannerTouching && !_bannerTouchMoved && _bannerRect.Contains(e.Location) && _banners.Count > 0)
            {
                var url = _banners[_selectedBannerIndex].Url;
                if (!string.IsNullOrWhiteSpace(url))
                    BrowserLauncher.Open(url);
            }
            else if (_bannerTouching && _bannerTouchMoved && _banners.Count > 1)
            {
                int threshold = Math.Max(42, _bannerRect.Width / 4);
                if (_bannerDragOffset <= -threshold)
                    StartBannerSlide(_bannerDragOffset, -_bannerRect.Width, 1);
                else if (_bannerDragOffset >= threshold)
                    StartBannerSlide(_bannerDragOffset, _bannerRect.Width, -1);
                else
                    StartBannerSlide(_bannerDragOffset, 0, 0);
            }

            ResetPointerInteraction(releaseCapture: true);
            if (!_bannerAnimating)
            {
                _bannerDragOffset = 0;
                if (_banners.Count > 1) _timer.Start();
            }
            Invalidate();
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (Capture || _releasingPointerCapture) return;
            if (!_scrollDragging && !_touchScrolling && !_bannerTouching) return;

            CancelPointerInteraction(releaseCapture: false);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (IsCollapsed) return;
            if (FilteredNotices.Count <= VisibleNoticeRows) return;

            _noticeScroll += e.Delta < 0 ? 1 : -1;
            _hoverNoticeSourceIndex = -1;
            ClampNoticeScroll();
            Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (_bannerHovered)
            {
                _bannerHovered = false;
                Invalidate(_bannerRect);
            }
            if (_scrollDragging || _touchScrolling || _bannerTouching || _bannerAnimating) return;
            if (_hoverNoticeSourceIndex == -1) return;

            _hoverNoticeSourceIndex = -1;
            Invalidate();
        }

        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            Invalidate();
        }

        protected override void OnPaintBackground(PaintEventArgs pevent)
        {
            base.OnPaintBackground(pevent);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            _noticeHits.Clear();
            _categoryHits.Clear();
            _collapseToggleRect = Rectangle.Empty;

            if (IsCollapsed)
            {
                PaintCollapsed(g);
                return;
            }

            var rect = new Rectangle(1, 1, Width - 3, Height - 3);
            using (var path = RoundedRect(rect, 16))
            using (var bg = new SolidBrush(Color.FromArgb(188, 34, 37, 43)))
            using (var border = new Pen(Color.FromArgb(34, 255, 255, 255), 1))
            {
                g.FillPath(bg, path);
                g.DrawPath(border, path);
            }

            int pad = 8;
            int thumbW = GetBannerThumbnailWidth();
            int thumbH = Height - pad * 2;
            _bannerRect = thumbW > 0 ? new Rectangle(pad, pad, thumbW, thumbH) : Rectangle.Empty;

            if (thumbW > 0)
            {
                using (var imgPath = RoundedRect(_bannerRect, 10))
                {
                    g.SetClip(imgPath);
                    PaintBannerImages(g, _bannerRect);
                    g.ResetClip();
                }

                using var overlay = new LinearGradientBrush(
                    _bannerRect,
                    Color.FromArgb(10, 0, 0, 0),
                    Color.FromArgb(110, 0, 0, 0),
                    LinearGradientMode.Vertical);
                using var overlayPath = RoundedRect(_bannerRect, 10);
                g.FillPath(overlay, overlayPath);
                PaintDots(g, _bannerRect);
                PaintBannerArrows(g);
            }

            int textX = pad + thumbW + (thumbW > 0 ? 20 : 0);
            int textW = Width - textX - pad;

            using var titleFont = new Font("Microsoft YaHei UI", 13F, FontStyle.Bold);
            using var tabFont = new Font("Microsoft YaHei UI", 9.5F, FontStyle.Bold);
            using var rowFont = new Font("Microsoft YaHei UI", 9.5F, FontStyle.Bold);
            using var rowFontMuted = new Font("Microsoft YaHei UI", 9.5F, FontStyle.Regular);

            int rowTop = 13 + titleFont.Height + 12;
            _collapseToggleRect = PaintCollapseToggle(g, false, rowTop);
            if (textW <= 80) return;
            int tabWidth = _collapseToggleRect.Left - LogicalToDeviceUnits(6) - textX;
            PaintCategoryTabs(g, textX, 13, tabWidth, titleFont, tabFont);

            int rowH = Math.Max(rowFont.Height + Math.Max(4, rowFont.Height / 3),
                (Height - rowTop - pad) / VisibleNoticeRows);
            System.Diagnostics.Debug.WriteLine($"[DPI] Notice Config={AntdUI.Config.Dpi} Device={DeviceDpi} Size={Size} GraphicsDpi={g.DpiY} TitlePt={titleFont.Size} TitleHeight={titleFont.Height} RowPt={rowFontMuted.Size} RowHeight={rowFontMuted.Height} RowBoundsHeight={rowH} DateWidth=52");
            var notices = FilteredNotices;
            int dateWidth = notices.Count == 0 ? 0 : notices.Max(item =>
                TextRenderer.MeasureText(g, item.Date, rowFontMuted, Size.Empty,
                    TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix).Width);
            ClampNoticeScroll();
            int rowCount = Math.Min(VisibleNoticeRows, notices.Count);
            int scrollBarWidth = notices.Count > rowCount ? 12 : 0;
            _listRect = new Rectangle(textX - 6, rowTop, textW + 2, rowCount * rowH);
            for (int i = 0; i < rowCount; i++)
            {
                int sourceIndex = _noticeScroll + i;
                if (sourceIndex >= notices.Count) break;

                var item = notices[sourceIndex];
                bool hovered = sourceIndex == _hoverNoticeSourceIndex;
                var fore = hovered ? Color.White : Color.FromArgb(145, 255, 255, 255);
                var font = hovered ? rowFont : rowFontMuted;
                var titleRect = new Rectangle(textX, rowTop + i * rowH, Math.Max(0, textW - dateWidth - 8 - scrollBarWidth), rowH);
                var dateRect = new Rectangle(textX + textW - dateWidth - scrollBarWidth, rowTop + i * rowH, dateWidth, rowH);
                _noticeHits.Add(new NoticeHit(new Rectangle(textX - 6, rowTop + i * rowH + 2, textW - scrollBarWidth + 2, rowH - 4), item, sourceIndex));

                if (hovered)
                {
                    using var activeBg = new SolidBrush(Color.FromArgb(30, 255, 255, 255));
                    using var activePath = RoundedRect(new Rectangle(textX - 6, rowTop + i * rowH + 2, textW - scrollBarWidth + 2, rowH - 4), 5);
                    g.FillPath(activeBg, activePath);
                }

                TextRenderer.DrawText(g, item.Title, font, titleRect, fore,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
                TextRenderer.DrawText(g, item.Date, rowFontMuted, dateRect, Color.FromArgb(130, 255, 255, 255),
                    TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            }

            PaintScrollBar(g, textX + textW - 8, rowTop + 3, rowCount * rowH - 6);
        }

        private void ToggleCollapsed()
        {
            IsCollapsed = !IsCollapsed;
            ResetPointerInteraction(releaseCapture: true);
            Invalidate();
            CollapsedChanged?.Invoke(this, EventArgs.Empty);
        }

        private void PaintCollapsed(Graphics g)
        {
            var rect = new Rectangle(1, 1, Width - 3, Height - 3);
            _collapseToggleRect = rect;
            int inset = LogicalToDeviceUnits(18);
            using (var shadow = new SolidBrush(Color.FromArgb(42, 0, 0, 0)))
            using (var shadowPath = RoundedRect(new Rectangle(rect.X + 1, rect.Y + 2, rect.Width, rect.Height), inset))
            {
                g.FillPath(shadow, shadowPath);
            }

            using (var path = RoundedRect(rect, inset))
            using (var bg = new LinearGradientBrush(rect,
                BlendWithAlpha(ToggleBackColor, Color.FromArgb(18, 21, 28), 0.72F, 222),
                BlendWithAlpha(ToggleBackColor, Color.FromArgb(18, 21, 28), 0.86F, 226),
                LinearGradientMode.Vertical))
            using (var border = new Pen(Color.FromArgb(54, 185, 206, 230), 1F))
            {
                g.FillPath(bg, path);
                g.DrawPath(border, path);
            }

            var toggle = PaintCollapseToggle(g, true, Height);
            using var titleFont = new Font("Microsoft YaHei UI", 11F, FontStyle.Bold);
            TextRenderer.DrawText(g,
                NoticeTitle,
                titleFont,
                new Rectangle(inset, 1, Math.Max(0, toggle.Left - inset - LogicalToDeviceUnits(11)), Height - 2),
                Color.White,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix |
                TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
        }

        private Rectangle PaintCollapseToggle(Graphics g, bool collapsed, int headerHeight)
        {
            int right = LogicalToDeviceUnits(collapsed ? 17 : 10);
            int band = Math.Min(Height, headerHeight);
            int size = Math.Min(LogicalToDeviceUnits(collapsed ? 20 : 24),
                Math.Min(Width - right, band - LogicalToDeviceUnits(8)));
            if (size <= 0) return Rectangle.Empty;
            var bounds = new Rectangle(Width - right - size, (band - size) / 2, size, size);
            using var bg = new SolidBrush(Color.FromArgb(collapsed ? 22 : 54, Color.White));
            g.FillEllipse(bg, bounds);

            float cx = bounds.Left + size / 2F;
            float cy = bounds.Top + size / 2F;
            float dx = size * (collapsed ? 0.18F : 0.22F);
            float dy = dx * (collapsed ? -0.5F : 0.5F);
            using var pen = new Pen(Color.FromArgb(225, Color.White), size * (collapsed ? 1.8F / 22 : 2F / 28))
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round,
                LineJoin = LineJoin.Round,
            };
            g.DrawLines(pen, new[] {
                new PointF(cx - dx, cy - dy),
                new PointF(cx, cy + dy),
                new PointF(cx + dx, cy - dy)
            });
            return bounds;
        }

        private static Color BlendWithAlpha(Color baseColor, Color mixColor, float amount, int alpha)
        {
            amount = Math.Max(0F, Math.Min(1F, amount));
            int r = (int)Math.Round(baseColor.R + (mixColor.R - baseColor.R) * amount);
            int g = (int)Math.Round(baseColor.G + (mixColor.G - baseColor.G) * amount);
            int b = (int)Math.Round(baseColor.B + (mixColor.B - baseColor.B) * amount);
            return Color.FromArgb(Math.Max(0, Math.Min(255, alpha)), r, g, b);
        }

        private Rectangle GetBannerArrowRect(bool next)
        {
            int size = Math.Min(28, Math.Min(_bannerRect.Width / 4, _bannerRect.Height - 16));
            if (size <= 0) return Rectangle.Empty;
            return new Rectangle(
                next ? _bannerRect.Right - size - 6 : _bannerRect.Left + 6,
                _bannerRect.Top + (_bannerRect.Height - size) / 2,
                size, size);
        }

        private void PaintBannerArrows(Graphics g)
        {
            if (!_bannerHovered || _banners.Count <= 1) return;
            foreach (bool next in new[] { false, true })
            {
                Rectangle rect = GetBannerArrowRect(next);
                if (rect.IsEmpty) continue;
                using var background = new SolidBrush(Color.FromArgb(125, 20, 23, 29));
                g.FillEllipse(background, rect);
                float cx = rect.Left + rect.Width / 2F;
                float cy = rect.Top + rect.Height / 2F;
                float direction = next ? 1F : -1F;
                float unit = rect.Width / 7F;
                using var pen = new Pen(Color.White, 1.8F)
                {
                    StartCap = LineCap.Round,
                    EndCap = LineCap.Round,
                    LineJoin = LineJoin.Round
                };
                g.DrawLines(pen, new[]
                {
                    new PointF(cx - direction * unit / 2F, cy - unit),
                    new PointF(cx + direction * unit / 2F, cy),
                    new PointF(cx - direction * unit / 2F, cy + unit)
                });
            }
        }

        private Image CurrentBannerImage =>
            _banners.Count == 0 ? null : _banners[Math.Min(_selectedBannerIndex, _banners.Count - 1)].Image;

        private void PaintBannerImages(Graphics g, Rectangle rect)
        {
            int offset = (_bannerTouching || _bannerAnimating) ? _bannerDragOffset : 0;
            DrawCoverImage(g, CurrentBannerImage, OffsetRect(rect, offset));

            if (_banners.Count <= 1 || offset == 0) return;

            if (offset < 0)
                DrawCoverImage(g, GetBannerImage(_selectedBannerIndex + 1), OffsetRect(rect, rect.Width + offset));
            else
                DrawCoverImage(g, GetBannerImage(_selectedBannerIndex - 1), OffsetRect(rect, -rect.Width + offset));
        }

        private Image GetBannerImage(int index)
        {
            if (_banners.Count == 0) return null;

            index %= _banners.Count;
            if (index < 0) index += _banners.Count;
            return _banners[index].Image;
        }

        private static Rectangle OffsetRect(Rectangle rect, int offsetX)
        {
            return new Rectangle(rect.X + offsetX, rect.Y, rect.Width, rect.Height);
        }

        private void StartBannerSlide(int startOffset, int targetOffset, int step)
        {
            if (_banners.Count <= 1 && step != 0)
                return;

            _timer.Stop();
            _bannerAnimating = true;
            _bannerSlideStartOffset = startOffset;
            _bannerSlideTargetOffset = targetOffset;
            _bannerSlideStep = step;
            _bannerSlideStopwatch.Restart();
            _bannerDragOffset = startOffset;
            AnimationFrameHelper.ApplyFrameInterval(_slideTimer, this);
            _slideTimer.Start();
            Invalidate();
        }

        private void UpdateBannerSlide()
        {
            const int duration = 280;
            double progress = Math.Min(1D, _bannerSlideStopwatch.Elapsed.TotalMilliseconds / duration);
            double eased = progress * progress * (3D - 2D * progress);
            _bannerDragOffset = _bannerSlideStartOffset +
                (int)Math.Round((_bannerSlideTargetOffset - _bannerSlideStartOffset) * eased);

            if (progress >= 1D)
                CompleteBannerSlide();

            Invalidate();
        }

        private void CompleteBannerSlide()
        {
            if (!_bannerAnimating) return;

            _slideTimer.Stop();
            _bannerSlideStopwatch.Reset();
            if (_bannerSlideStep > 0)
                SelectNextBanner();
            else if (_bannerSlideStep < 0)
                SelectPreviousBanner();

            _bannerDragOffset = 0;
            _bannerAnimating = false;
            _bannerSlideStep = 0;
            if (_banners.Count > 1) _timer.Start();
        }

        private void CancelPointerInteraction(bool releaseCapture = true)
        {
            bool returnBannerToRest = _bannerTouching && !_bannerAnimating && _bannerDragOffset != 0;
            int dragOffset = _bannerDragOffset;
            ResetPointerInteraction(releaseCapture);

            if (returnBannerToRest)
                StartBannerSlide(dragOffset, 0, 0);
            else if (!_bannerAnimating)
            {
                _bannerDragOffset = 0;
                if (_banners.Count > 1) _timer.Start();
            }

            Invalidate();
        }

        private void ResetPointerInteraction(bool releaseCapture)
        {
            _bannerTouching = false;
            _bannerTouchMoved = false;
            _scrollDragging = false;
            _touchScrolling = false;

            if (!releaseCapture || !Capture) return;

            _releasingPointerCapture = true;
            try
            {
                Capture = false;
            }
            finally
            {
                _releasingPointerCapture = false;
            }
        }

        private void UpdateHoveredNotice(Point location)
        {
            int hoveredIndex = -1;
            foreach (var hit in _noticeHits)
            {
                if (!hit.Rect.Contains(location)) continue;
                hoveredIndex = hit.SourceIndex;
                break;
            }

            if (hoveredIndex == _hoverNoticeSourceIndex) return;

            _hoverNoticeSourceIndex = hoveredIndex;
            Invalidate();
        }

        private List<NoticeItem> FilteredNotices =>
            string.IsNullOrEmpty(_selectedCategory)
                ? _notices
                : _notices.Where(x => string.Equals(x.Tag, _selectedCategory, StringComparison.OrdinalIgnoreCase)).ToList();

        private void PaintCategoryTabs(Graphics g, int x, int y, int width, Font activeFont, Font tabFont)
        {
            if (_categories.Count == 0) RebuildCategories();
            EnsureCategoryTextProgress();

            int currentX = x;
            RectangleF? activeUnderline = null;
            for (int i = 0; i < _categories.Count; i++)
            {
                string category = _categories[i];
                bool active = string.Equals(category, _selectedCategory, StringComparison.OrdinalIgnoreCase);
                float progress = _categoryTextProgress.TryGetValue(category, out var value)
                    ? value
                    : active ? 1F : 0F;
                var maxSize = TextRenderer.MeasureText(category, activeFont, Size.Empty, TextFormatFlags.NoPadding);
                int tabW = maxSize.Width + 16;
                if (currentX + tabW > x + width) break;

                using var font = new Font(
                    tabFont.FontFamily,
                    tabFont.Size + (activeFont.Size - tabFont.Size) * progress,
                    FontStyle.Bold);
                var size = TextRenderer.MeasureText(category, font, Size.Empty, TextFormatFlags.NoPadding);
                int textAlpha = ClampAlpha((int)Math.Round(120 + 135 * progress));
                var tabRect = new Rectangle(currentX, y, tabW, activeFont.Height + 4);
                _categoryHits.Add(new CategoryHit(tabRect, category));
                TextRenderer.DrawText(g, category, font, tabRect,
                    Color.FromArgb(textAlpha, 255, 255, 255),
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
                if (active)
                {
                    int underlineWidth = Math.Max(18, Math.Min(tabW - 8, (int)(maxSize.Width * 0.72F)));
                    activeUnderline = new RectangleF(
                        currentX + Math.Max(0, (maxSize.Width - underlineWidth) / 2F),
                        y + activeFont.Height + 2,
                        underlineWidth,
                        3);
                }

                currentX += tabW + 8;
            }

            if (activeUnderline.HasValue)
            {
                SetCategoryUnderlineTarget(activeUnderline.Value);
                using var accent = new SolidBrush(Color.FromArgb(255, 225, 0));
                using var path = RoundedRect(Rectangle.Round(_categoryUnderlineBounds), 1);
                var state = g.Save();
                g.SetClip(new Rectangle(x, y, width, 32), CombineMode.Intersect);
                g.FillPath(accent, path);
                g.Restore(state);
            }
        }

        private void EnsureCategoryTextProgress()
        {
            foreach (var category in _categories)
            {
                if (!_categoryTextProgress.ContainsKey(category))
                    _categoryTextProgress[category] = string.Equals(category, _selectedCategory, StringComparison.OrdinalIgnoreCase) ? 1F : 0F;
            }
        }

        private void StartCategoryTextAnimation()
        {
            EnsureCategoryTextProgress();
            foreach (var cat in _categories)
                _categoryTextFrom[cat] = _categoryTextProgress.TryGetValue(cat, out var v) ? v : 0F;
            _categoryTextStartTick = Environment.TickCount64;
            AnimationFrameHelper.ApplyFrameInterval(_categoryTextTimer, this);
            if (!_categoryTextTimer.Enabled)
                _categoryTextTimer.Start();
        }

        private void UpdateCategoryTextAnimation()
        {
            const int duration = 120;
            double progress = Math.Min(1D, (Environment.TickCount64 - _categoryTextStartTick) / (double)duration);
            double t = EaseOutCubic(progress);

            foreach (var category in _categories)
            {
                float from = _categoryTextFrom.TryGetValue(category, out var fv) ? fv : 0F;
                float target = string.Equals(category, _selectedCategory, StringComparison.OrdinalIgnoreCase) ? 1F : 0F;
                _categoryTextProgress[category] = from + (float)((target - from) * t);
            }

            if (progress >= 1D)
            {
                foreach (var category in _categories)
                    _categoryTextProgress[category] = string.Equals(category, _selectedCategory, StringComparison.OrdinalIgnoreCase) ? 1F : 0F;
                _categoryTextTimer.Stop();
            }

            InvalidateCategoryHeader();
        }

        private void SetCategoryUnderlineTarget(RectangleF target)
        {
            if (!_categoryUnderlineInitialized)
            {
                _categoryUnderlineBounds = target;
                _categoryUnderlineTarget = target;
                _categoryUnderlineInitialized = true;
                return;
            }

            if (NearlySame(_categoryUnderlineTarget, target)) return;

            _categoryUnderlineFrom = _categoryUnderlineBounds;
            _categoryUnderlineTarget = target;
            _categoryUnderlineStartTick = Environment.TickCount64;
            AnimationFrameHelper.ApplyFrameInterval(_categoryUnderlineTimer, this);
            if (!_categoryUnderlineTimer.Enabled)
                _categoryUnderlineTimer.Start();
        }

        private void UpdateCategoryUnderline()
        {
            double progress = Math.Min(1D, (Environment.TickCount64 - _categoryUnderlineStartTick) / (double)CategoryUnderlineDurationMs);
            double t = EaseOutCubic(progress);

            _categoryUnderlineBounds = new RectangleF(
                (float)(_categoryUnderlineFrom.X + (_categoryUnderlineTarget.X - _categoryUnderlineFrom.X) * t),
                _categoryUnderlineTarget.Y,
                (float)(_categoryUnderlineFrom.Width + (_categoryUnderlineTarget.Width - _categoryUnderlineFrom.Width) * t),
                _categoryUnderlineTarget.Height);

            if (progress >= 1D)
            {
                _categoryUnderlineBounds = _categoryUnderlineTarget;
                _categoryUnderlineTimer.Stop();
            }

            InvalidateCategoryHeader();
        }

        private static double EaseOutCubic(double t) => 1D - Math.Pow(1D - t, 3D);

        private static float Ease(float current, float target, System.Windows.Forms.Timer timer, float baseEase) =>
            current + (target - current) * AnimationFrameHelper.ScaleEase(baseEase, timer);

        private void InvalidateCategoryHeader()
        {
            if (IsCollapsed || Width <= 0 || Height <= 0)
            {
                Invalidate();
                return;
            }

            const int pad = 8;
            int thumbW = GetBannerThumbnailWidth();
            int textX = pad + thumbW + (thumbW > 0 ? 20 : 0);
            int textW = Width - textX - pad;
            if (textW <= 0)
            {
                Invalidate();
                return;
            }

            Invalidate(new Rectangle(Math.Max(0, textX - 6), 8, Math.Min(Width - textX + 6, textW + 12), 38));
        }

        private int GetBannerThumbnailWidth()
        {
            var image = CurrentBannerImage;
            if (image == null || Height <= 16) return 0;
            int imageWidth = (int)Math.Round((Height - 16) * (double)image.Width / image.Height);
            // Keep the image aspect ratio and reserve readable space for the list.
            int textWidth = LogicalToDeviceUnits(280);
            return Width >= imageWidth + textWidth + 36 ? imageWidth : 0;
        }

        public int GetExpandedHeight(int baseHeight, int availableWidth, int availableHeight)
        {
            var image = CurrentBannerImage;
            if (image == null) return baseHeight;

            // Enlarge the banner only when the three rows retain enough space.
            int maxWidth = availableWidth - LogicalToDeviceUnits(320) - 36;
            int maxHeight = 16 + (int)Math.Floor(maxWidth * (double)image.Height / image.Width);
            int preferred = baseHeight + LogicalToDeviceUnits(14);
            return Math.Max(baseHeight, Math.Min(preferred, Math.Min(availableHeight, maxHeight)));
        }

        public int GetPreferredExpandedWidth(int height)
        {
            var image = CurrentBannerImage;
            int imageWidth = image == null ? 0 : (int)Math.Round(
                Math.Max(0, height - 16) * (double)image.Width / image.Height);
            return imageWidth + LogicalToDeviceUnits(360) + 36;
        }

        private static bool NearlySame(RectangleF a, RectangleF b, float tolerance = 0.1F) =>
            Math.Abs(a.X - b.X) <= tolerance &&
            Math.Abs(a.Y - b.Y) <= tolerance &&
            Math.Abs(a.Width - b.Width) <= tolerance &&
            Math.Abs(a.Height - b.Height) <= tolerance;

        private static int ClampAlpha(int value) =>
            Math.Max(0, Math.Min(255, value));

        private static string NoticeTitle =>
            Localizer.GetRequiredString("App.Game.Notice");

        private void PaintScrollBar(Graphics g, int x, int y, int height)
        {
            int count = FilteredNotices.Count;
            if (count <= VisibleNoticeRows)
            {
                _scrollTrackRect = Rectangle.Empty;
                _scrollThumbRect = Rectangle.Empty;
                return;
            }

            _scrollTrackRect = new Rectangle(x, y, 4, height);
            int thumbHeight = Math.Max(22, height * VisibleNoticeRows / count);
            int maxScroll = MaxNoticeScroll;
            int travel = Math.Max(1, height - thumbHeight);
            int thumbTop = y + (maxScroll == 0 ? 0 : _noticeScroll * travel / maxScroll);
            _scrollThumbRect = new Rectangle(x - 2, thumbTop, 8, thumbHeight);

            using var track = new SolidBrush(Color.FromArgb(32, 255, 255, 255));
            using var thumb = new SolidBrush(_scrollDragging
                ? Color.FromArgb(188, 255, 255, 255)
                : Color.FromArgb(112, 255, 255, 255));
            using var trackPath = RoundedRect(_scrollTrackRect, 2);
            using var thumbPath = RoundedRect(_scrollThumbRect, 4);
            g.FillPath(track, trackPath);
            g.FillPath(thumb, thumbPath);
        }

        private const int VisibleNoticeRows = 3;

        private int MaxNoticeScroll => Math.Max(0, FilteredNotices.Count - VisibleNoticeRows);

        private void ClampNoticeScroll()
        {
            if (_noticeScroll < 0) _noticeScroll = 0;
            int max = MaxNoticeScroll;
            if (_noticeScroll > max) _noticeScroll = max;
        }

        private void SetScrollFromThumbTop(int thumbTop)
        {
            if (_scrollTrackRect.Height <= 0 || _scrollThumbRect.Height <= 0) return;

            int maxScroll = MaxNoticeScroll;
            if (maxScroll == 0)
            {
                _noticeScroll = 0;
                return;
            }

            int travel = Math.Max(1, _scrollTrackRect.Height - _scrollThumbRect.Height);
            int localTop = Math.Max(0, Math.Min(travel, thumbTop - _scrollTrackRect.Top));
            _noticeScroll = (int)Math.Round(localTop / (double)travel * maxScroll);
            ClampNoticeScroll();
        }

        private void RebuildCategories()
        {
            _categories = _notices
                .Select(x => string.IsNullOrWhiteSpace(x.Tag) ? NoticeTitle : x.Tag)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(4)
                .ToList();

            if (_categories.Count == 0) _categories.Add(NoticeTitle);
            if (string.IsNullOrEmpty(_selectedCategory) || !_categories.Contains(_selectedCategory))
                _selectedCategory = _categories[0];
            _noticeScroll = 0;
            _categoryTextTimer?.Stop();
            _categoryTextProgress.Clear();
            _categoryTextFrom.Clear();
            foreach (var category in _categories)
                _categoryTextProgress[category] = string.Equals(category, _selectedCategory, StringComparison.OrdinalIgnoreCase) ? 1F : 0F;
            _categoryUnderlineInitialized = false;
        }

        private void PaintDots(Graphics g, Rectangle rect)
        {
            if (_banners.Count <= 1) return;

            int dotW = 18;
            int dotH = 4;
            int gap = 5;
            int totalW = _banners.Count * dotW + (_banners.Count - 1) * gap;
            int x = rect.Left + (rect.Width - totalW) / 2;
            int y = rect.Bottom - 14;

            for (int i = 0; i < _banners.Count; i++)
            {
                using var brush = new SolidBrush(i == _selectedBannerIndex
                    ? Color.FromArgb(235, 255, 255, 255)
                    : Color.FromArgb(95, 255, 255, 255));
                using var path = RoundedRect(new Rectangle(x + i * (dotW + gap), y, dotW, dotH), 2);
                g.FillPath(brush, path);
            }
        }

        private static void DrawCoverImage(Graphics g, Image image, Rectangle dst)
        {
            if (dst.Width <= 0 || dst.Height <= 0) return;
            if (image == null)
            {
                using var empty = new LinearGradientBrush(dst, Color.FromArgb(40, 80, 120), Color.FromArgb(18, 20, 26), 45F);
                g.FillRectangle(empty, dst);
                return;
            }

            // The viewport follows the active image's aspect ratio. Each adjacent
            // slide also uses its own aspect ratio rather than adding letterboxes.
            float width = dst.Height * (float)image.Width / image.Height;
            var fitted = new RectangleF(dst.X + (dst.Width - width) / 2F,
                dst.Y, width, dst.Height);
            g.DrawImage(image, fitted, new RectangleF(0, 0, image.Width, image.Height), GraphicsUnit.Pixel);
        }

        private static GraphicsPath RoundedRect(Rectangle rect, int radius)
        {
            int d = radius * 2;
            var path = new GraphicsPath();
            path.AddArc(rect.X, rect.Y, d, d, 180, 90);
            path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
            path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
            path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        private bool IsInsidePanel(Point location)
        {
            if (Width <= 0 || Height <= 0) return false;
            using var path = RoundedRect(new Rectangle(1, 1, Width - 3, Height - 3),
                IsCollapsed ? LogicalToDeviceUnits(18) : 16);
            return path.IsVisible(location);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _timer.Stop();
                _timer.Dispose();
                _slideTimer.Stop();
                _slideTimer.Dispose();
                _bannerSlideStopwatch.Stop();
                _categoryUnderlineTimer.Stop();
                _categoryUnderlineTimer.Dispose();
                _categoryTextTimer.Stop();
                _categoryTextTimer.Dispose();
                foreach (var item in _banners)
                    if (item.OwnsImage) item.Image?.Dispose();
            }
            base.Dispose(disposing);
        }

        private void DisposeReplacedBannerImages(List<NoticeBannerItem> replacement)
        {
            foreach (var current in _banners)
            {
                if (replacement.Any(x => ReferenceEquals(x.Image, current.Image))) continue;
                if (current.OwnsImage) current.Image?.Dispose();
            }
        }

        private readonly struct NoticeHit
        {
            public NoticeHit(Rectangle rect, NoticeItem item, int sourceIndex)
            {
                Rect = rect;
                Item = item;
                SourceIndex = sourceIndex;
            }

            public Rectangle Rect { get; }
            public NoticeItem Item { get; }
            public int SourceIndex { get; }
        }

        private readonly struct CategoryHit
        {
            public CategoryHit(Rectangle rect, string category)
            {
                Rect = rect;
                Category = category;
            }

            public Rectangle Rect { get; }
            public string Category { get; }
        }
    }
}
