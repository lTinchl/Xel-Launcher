using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Threading;
using System.Windows.Forms;
using XelLauncher.Helpers;
using Media = System.Windows.Media;
using RenderTarget = System.Windows.Media.Imaging.RenderTargetBitmap;

namespace XelLauncher.Forms;

public partial class GamePage
{
    private string _videoUrl;
    private string _customVideoPath;
    private bool _preferVideo;
    private bool _dynamicBackgroundEnabled;

    internal void ApplyDynamicBackground(bool enabled)
    {
        if (IsDisposed || _dynamicBackgroundEnabled == enabled) return;
        _dynamicBackgroundEnabled = enabled;
        if (!enabled) StopVideo();
        _preferVideo = enabled;
        SetVideoUrl(_videoUrl);
    }

    private MediaSwitch _mediaSwitch;
    private CancellationTokenSource _videoRequest;
    private Media.MediaPlayer _player;
    private RenderTarget _target;
    private Media.DrawingVisual _visual;
    private System.Windows.Forms.Timer _frameTimer;
    private int _mediaVersion;
    private Action _collapseMediaSwitch;

    private void BuildMediaSwitch()
    {
        _mediaSwitch = new MediaSwitch(_coverPictureBox);
        _coverPictureBox.Paint += (_, e) => _mediaSwitch.Draw(e);
        float progress = 0;
        bool expanded = false;
        int slideVersion = 0;
        bool NearSwitch()
        {
            var point = _coverPictureBox.PointToClient(Cursor.Position);
            int extra = LogicalToDeviceUnits(progress > 0 ? 30 : 18);
            return _coverPictureBox.ClientRectangle.Contains(point) &&
                Math.Abs(point.X - _coverPictureBox.Width / 2) <= _mediaSwitch.Bounds.Width / 2 + extra &&
                point.Y <= LogicalToDeviceUnits(56) + extra;
        }
        void Position()
        {
            int height = LogicalToDeviceUnits(42);
            int top = (int)Math.Round((height + LogicalToDeviceUnits(14)) * progress) - height;
            _mediaSwitch.MoveTo(new Rectangle((_coverPictureBox.Width - LogicalToDeviceUnits(118)) / 2,
                top, LogicalToDeviceUnits(118), height));
        }
        Position();
        _coverPictureBox.SizeChanged += (_, _) => Position();
        void UpdateHover(object sender, EventArgs args)
        {
            _mediaSwitch.UpdateCursor();
            bool show = !_switchAnimationActive && _mediaSwitch.Visible && NearSwitch();
            if (expanded == show) return;
            expanded = show;
            int version = ++slideVersion;
            _ = AnimateSwitchProgressAsync(progress, show ? 1F : 0F,
                () => version == slideVersion && !_coverPictureBox.IsDisposed,
                value => { progress = value; Position(); });
        }
        _coverPictureBox.MouseMove += UpdateHover;
        _coverPictureBox.MouseLeave += UpdateHover;
        _collapseMediaSwitch = () => UpdateHover(null, EventArgs.Empty);
        _coverPictureBox.VisibleChanged += (_, _) =>
        {
            if (_coverPictureBox.Visible || _coverPictureBox.IsDisposed || Disposing) return;
            ++slideVersion;
            expanded = false;
            progress = 0;
            Position();
        };
        _coverPictureBox.MouseClick += (_, e) =>
        {
            if (_switchAnimationActive || e.Button != MouseButtons.Left ||
                !_mediaSwitch.Visible || !_mediaSwitch.Bounds.Contains(e.Location)) return;
            _preferVideo = e.X < _mediaSwitch.Bounds.Left + _mediaSwitch.Bounds.Width / 2;
            if (_preferVideo) PlayVideo();
            else StopVideo();
        };
        _frameTimer = new() { Interval = 40 };
        _frameTimer.Tick += (_, _) => DrawVideo();
        VisibleChanged += UpdateVideoPlayback;
        _overview.Resize += UpdateVideoPlayback;
        Disposed += (_, _) =>
        {
            _overview.Resize -= UpdateVideoPlayback;
            StopVideo();
            _frameTimer.Dispose();
        };
        _customVideoPath = FindCustomVideo();
        SetVideoUrl(GameCoverCache.LoadVideoUrl(_game.IconName));
    }

    private void UpdateVideoPlayback(object sender, EventArgs e)
    {
        if (_player == null || !_player.HasVideo || Disposing || IsDisposed) return;
        bool play = IsPageActive;
        if (play == _frameTimer.Enabled) return;
        if (play) { _player.Play(); _frameTimer.Start(); }
        else { _frameTimer.Stop(); _player.Pause(); }
    }

    private string FindCustomVideo()
    {
        var path = GameCoverCache.GetCustomVideoPath(_game.IconName);
        return System.IO.File.Exists(path) ? path : null;
    }

    internal void ReleaseCustomVideo()
    {
        if (_customVideoPath != null) StopVideo();
    }

    internal void ReloadCustomVideo()
    {
        if (IsDisposed || _mediaSwitch == null) return;
        StopVideo();
        _customVideoPath = FindCustomVideo();
        _preferVideo = true;
        SetVideoUrl(_videoUrl);
    }

    private void SetVideoUrl(string url)
    {
        if (_mediaSwitch == null) return;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            url = null;
        if (_customVideoPath == null && (url != _videoUrl || HasCustomBackground)) StopVideo();
        _videoUrl = url;
        _mediaSwitch.Visible = _dynamicBackgroundEnabled &&
            (_customVideoPath != null || (url != null && !HasCustomBackground));
        _mediaSwitch.Invalidate();
        TryPlayPreferredVideo();
    }

    private void TryPlayPreferredVideo()
    {
        // The API may supply the video before or after the page finishes entering.
        if (_preferVideo && !_switchAnimationActive && !IsDisposed && !Disposing &&
            _mediaSwitch?.Visible == true && _videoRequest == null)
            PlayVideo();
    }

    private async void PlayVideo()
    {
        if (_videoRequest != null || (_customVideoPath == null && _videoUrl == null)) return;
        var request = _videoRequest = CancellationTokenSource.CreateLinkedTokenSource(_coverCts.Token);
        _mediaSwitch.Cursor = Cursors.AppStarting;
        _mediaSwitch.UpdateCursor();
        try
        {
            var path = _customVideoPath ??
                await GameCoverCache.DownloadVideoAsync(_game.IconName, _videoUrl, request.Token);
            if (request != _videoRequest || request.IsCancellationRequested || IsDisposed) return;
            var player = _player = new Media.MediaPlayer { IsMuted = true };
            player.MediaFailed += (_, e) =>
            {
                if (player == _player) VideoFailed(e.ErrorException);
            };
            player.MediaEnded += (_, _) =>
            {
                if (player != _player) return;
                player.Position = TimeSpan.Zero;
                if (IsPageActive) player.Play();
            };
            player.MediaOpened += (_, _) =>
            {
                if (player != _player) return;
                if (!player.HasVideo) { VideoFailed(new InvalidOperationException("No video track")); return; }
                _mediaSwitch.Cursor = Cursors.Hand;
                UpdateVideoPlayback(player, EventArgs.Empty);
            };
            player.Open(new Uri(path));
        }
        catch (Exception ex)
        {
            if (request == _videoRequest && !IsDisposed) VideoFailed(ex);
        }
    }

    private void VideoFailed(Exception ex)
    {
        LogHelper.LogError(ex, "Promo video");
        StopVideo();
        _mediaSwitch.Cursor = Cursors.No;
    }

    private async void AnimateMedia(bool video)
    {
        int version = ++_mediaVersion;
        float start = _mediaSwitch.Selection;
        float opacity = _coverPictureBox.VideoOpacity;
        float target = video ? 1F : 0F;
        if (_coverPictureBox.VideoFrame == null || (target == opacity && target == start))
        {
            _mediaSwitch.Selection = target;
            _mediaSwitch.Invalidate();
            if (!video) ClearVideoFrame();
            return;
        }
        await AnimateSwitchProgressAsync(0F, 1F, () => version == _mediaVersion, t =>
        {
            _mediaSwitch.Selection = start + (target - start) * t;
            _coverPictureBox.VideoOpacity = opacity + (target - opacity) * t;
            _coverPictureBox.Invalidate(true);
        });
        if (!video && version == _mediaVersion && !IsDisposed)
            ClearVideoFrame();
    }

    private void ClearVideoFrame()
    {
        _coverPictureBox.VideoFrame?.Dispose();
        _coverPictureBox.VideoFrame = null;
        _coverPictureBox.VideoOpacity = 0;
    }

    private void StopVideo()
    {
        if (_videoRequest == null && !IsDisposed && !Disposing) return;
        _videoRequest?.Cancel();
        _videoRequest?.Dispose();
        _videoRequest = null;
        _frameTimer.Stop();
        var player = _player;
        _player = null;
        player?.Close();
        _target = null;
        _visual = null;
        if (IsDisposed || Disposing)
        {
            ++_mediaVersion;
            ClearVideoFrame();
            return;
        }
        AnimateMedia(false);
        _mediaSwitch.Cursor = Cursors.Hand;
        _mediaSwitch.Invalidate();
        _coverPictureBox.Invalidate(true);
    }

    private void DrawVideo()
    {
        var player = _player;
        int w = _coverPictureBox.Width, h = _coverPictureBox.Height;
        if (player == null || w <= 0 || h <= 0 || !player.HasVideo || !IsPageActive) return;
        try
        {
            if (player.NaturalVideoWidth <= 0 || player.NaturalVideoHeight <= 0 ||
                (_target == null && player.Position <= TimeSpan.Zero)) return;
            bool firstFrame = _target == null;
            if (firstFrame || _target.PixelWidth != w || _target.PixelHeight != h)
            {
                _target = new RenderTarget(w, h, 96, 96, Media.PixelFormats.Pbgra32);
                _coverPictureBox.VideoFrame?.Dispose();
                _coverPictureBox.VideoFrame = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
                double scale = Math.Max((double)w / player.NaturalVideoWidth, (double)h / player.NaturalVideoHeight);
                double width = player.NaturalVideoWidth * scale, height = player.NaturalVideoHeight * scale;
                _visual = new Media.DrawingVisual();
                using var context = _visual.RenderOpen();
                context.DrawVideo(player, new System.Windows.Rect((w - width)/2, (h - height)/2, width, height));
            }
            _target.Render(_visual);
            var frame = _coverPictureBox.VideoFrame;
            var bits = frame.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, frame.PixelFormat);
            try { _target.CopyPixels(System.Windows.Int32Rect.Empty, bits.Scan0, bits.Stride * h, bits.Stride); }
            finally { frame.UnlockBits(bits); }
            if (firstFrame) AnimateMedia(true);
            _coverPictureBox.Invalidate(true);
        }
        catch (Exception ex) { VideoFailed(ex); }
    }

    // Paint the capsule and its background into the same back buffer.
    private sealed class MediaSwitch(CoverPictureBox owner)
    {
        public float Selection;
        public bool Visible;
        public Rectangle Bounds { get; private set; }
        public Cursor Cursor { get; set; } = Cursors.Hand;

        public void MoveTo(Rectangle next)
        {
            if (Bounds == next) return;
            var dirty = Rectangle.Union(Bounds, next);
            Bounds = next;
            owner.Invalidate(dirty);
            UpdateCursor();
        }

        public void UpdateCursor()
        {
            if (!owner.IsHandleCreated || owner.IsDisposed) return;
            owner.Cursor = Visible && Bounds.Contains(owner.PointToClient(System.Windows.Forms.Cursor.Position))
                ? Cursor : Cursors.Default;
        }

        public void Invalidate()
        {
            if (Bounds.Bottom > 0) owner.Invalidate(Bounds);
            UpdateCursor();
        }

        public void Draw(PaintEventArgs e)
        {
            if (!Visible || Bounds.Bottom <= 0 || !e.ClipRectangle.IntersectsWith(Bounds)) return;
            var g = e.Graphics;
            var state = g.Save();
            g.TranslateTransform(Bounds.X, Bounds.Y);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.ScaleTransform(Bounds.Width / 118f, Bounds.Height / 42f);
            using var glass = new SolidBrush(Color.FromArgb(125, 55, 47, 61));
            using var dark = new SolidBrush(Color.FromArgb(195, 15, 14, 20));
            using var edge = new Pen(Color.FromArgb(120, Color.White));
            using var pen = new Pen(Color.White, 2);
            using var outer = Capsule(1, 1, 116, 40);
            using var inner = Capsule(62 - 57 * Selection, 5, 51, 32);
            g.FillPath(glass, outer);
            g.DrawPath(edge, outer);
            g.FillPath(dark, inner);
            g.DrawRectangle(pen, 22, 14, 18, 14);
            g.FillPolygon(Brushes.White, new Point[] { new(29,17), new(29,25), new(35,21) });
            g.DrawRectangle(pen, 78, 14, 18, 14);
            g.FillEllipse(Brushes.White, 81, 17, 4, 4);
            g.DrawLines(pen, new Point[] { new(81,28), new(90,20), new(96,25) });
            g.Restore(state);
        }

        private static GraphicsPath Capsule(float x, float y, float width, float height)
        {
            var path = new GraphicsPath();
            path.AddArc(x, y, height, height, 90, 180);
            path.AddArc(x + width - height, y, height, height, 270, 180);
            path.CloseFigure();
            return path;
        }
    }
}
