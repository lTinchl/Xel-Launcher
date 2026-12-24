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
    private MediaSwitch _mediaSwitch;
    private CancellationTokenSource _videoRequest;
    private Media.MediaPlayer _player;
    private RenderTarget _target;
    private Media.DrawingVisual _visual;
    private System.Windows.Forms.Timer _frameTimer;

    private void BuildMediaSwitch()
    {
        _mediaSwitch = new MediaSwitch();
        _coverPictureBox.Controls.Add(_mediaSwitch);
        void Position()
        {
            int margin = LogicalToDeviceUnits(14);
            _mediaSwitch.SetBounds((_coverPictureBox.Width - LogicalToDeviceUnits(118)) / 2,
                margin, LogicalToDeviceUnits(118), LogicalToDeviceUnits(42));
        }
        Position();
        _coverPictureBox.SizeChanged += (_, _) => Position();
        _mediaSwitch.MouseClick += (_, e) =>
        {
            if (e.Button != MouseButtons.Left) return;
            if (e.X < _mediaSwitch.Width / 2) PlayVideo();
            else StopVideo();
        };
        _frameTimer = new() { Interval = 40 };
        _frameTimer.Tick += (_, _) => DrawVideo();
        VisibleChanged += (_, _) =>
        {
            if (_player == null) return;
            if (Visible) { _player.Play(); _frameTimer.Start(); }
            else { _frameTimer.Stop(); _player.Pause(); }
        };
        Disposed += (_, _) => { StopVideo(); _frameTimer.Dispose(); };
        SetVideoUrl(GameCoverCache.LoadVideoUrl(_game.IconName));
    }

    private void SetVideoUrl(string url)
    {
        if (_mediaSwitch == null) return;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            url = null;
        if (url != _videoUrl || HasCustomBackground) StopVideo();
        _videoUrl = url;
        _mediaSwitch.Visible = url != null && !HasCustomBackground;
    }

    private async void PlayVideo()
    {
        if (_videoRequest != null || _videoUrl == null) return;
        var request = _videoRequest = CancellationTokenSource.CreateLinkedTokenSource(_coverCts.Token);
        _mediaSwitch.Cursor = Cursors.AppStarting;
        _mediaSwitch.SelectedVideo = true;
        _mediaSwitch.Invalidate();
        try
        {
            var path = await GameCoverCache.DownloadVideoAsync(_game.IconName, _videoUrl, request.Token);
            if (request != _videoRequest || request.IsCancellationRequested || IsDisposed) return;
            var player = _player = new Media.MediaPlayer { IsMuted = true };
            player.MediaFailed += (_, e) =>
            {
                if (player == _player) VideoFailed(e.ErrorException);
            };
            player.MediaEnded += (_, _) =>
            {
                if (player != _player || !Visible) return;
                player.Position = TimeSpan.Zero;
                player.Play();
            };
            player.MediaOpened += (_, _) =>
            {
                if (player != _player) return;
                if (!player.HasVideo) { VideoFailed(new InvalidOperationException("No video track")); return; }
                _mediaSwitch.Cursor = Cursors.Hand;
                if (Visible) { player.Play(); _frameTimer.Start(); }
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

    private void StopVideo()
    {
        _videoRequest?.Cancel();
        _videoRequest?.Dispose();
        _videoRequest = null;
        _frameTimer.Stop();
        var player = _player;
        _player = null;
        player?.Close();
        _target = null;
        _visual = null;
        _coverPictureBox.VideoFrame?.Dispose();
        _coverPictureBox.VideoFrame = null;
        if (IsDisposed || Disposing) return;
        _mediaSwitch.SelectedVideo = false;
        _mediaSwitch.Cursor = Cursors.Hand;
        _mediaSwitch.Invalidate();
        _coverPictureBox.Invalidate(true);
    }

    private void DrawVideo()
    {
        var player = _player;
        int w = _coverPictureBox.Width, h = _coverPictureBox.Height;
        if (player == null || w <= 0 || h <= 0 || !player.HasVideo || FindForm()?.WindowState == FormWindowState.Minimized) return;
        try
        {
            if (player.NaturalVideoWidth <= 0 || player.NaturalVideoHeight <= 0) return;
            if (_target == null || _target.PixelWidth != w || _target.PixelHeight != h)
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
            _coverPictureBox.Invalidate(true);
        }
        catch (Exception ex) { VideoFailed(ex); }
    }

    private sealed class MediaSwitch : Control
    {
        public bool SelectedVideo;
        public MediaSwitch()
        {
            SetStyle(ControlStyles.SupportsTransparentBackColor | ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.AllPaintingInWmPaint | ControlStyles.ResizeRedraw, true);
            BackColor = Color.Transparent;
            Cursor = Cursors.Hand;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.ScaleTransform(Width / 118f, Height / 42f);
            using var glass = new SolidBrush(Color.FromArgb(125, 55, 47, 61));
            using var dark = new SolidBrush(Color.FromArgb(195, 15, 14, 20));
            using var edge = new Pen(Color.FromArgb(120, Color.White));
            using var pen = new Pen(Color.White, 2);
            g.FillRoundedRectangle(glass, new Rectangle(1, 1, 116, 40), new Size(20, 20));
            g.DrawRoundedRectangle(edge, new Rectangle(1, 1, 116, 40), new Size(20, 20));
            g.FillRoundedRectangle(dark, new Rectangle(SelectedVideo ? 5 : 62, 5, 51, 32), new Size(16, 16));
            g.DrawRectangle(pen, 22, 14, 18, 14);
            g.FillPolygon(Brushes.White, new Point[] { new(29,17), new(29,25), new(35,21) });
            g.DrawRectangle(pen, 78, 14, 18, 14);
            g.FillEllipse(Brushes.White, 81, 17, 4, 4);
            g.DrawLines(pen, new Point[] { new(81,28), new(90,20), new(96,25) });
        }
    }
}
