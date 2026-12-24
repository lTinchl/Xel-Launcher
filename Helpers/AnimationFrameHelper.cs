using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Diagnostics;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;
using System.Windows.Forms;

namespace XelLauncher.Helpers
{
    internal static class AnimationFrameHelper
    {
        private const int Vrefresh = 116;
        private const int DefaultRefreshRate = 60;
        private const int MinRefreshRate = 30;
        private const int MaxRefreshRate = 240;
        private const int MinFrameIntervalMs = 4;
        private const int MaxFrameIntervalMs = 33;

        public static int GetFrameInterval(Control control = null)
        {
            int refreshRate = GetRefreshRate(control);
            refreshRate = Math.Max(MinRefreshRate, Math.Min(MaxRefreshRate, refreshRate));
            int interval = (int)Math.Round(1000D / refreshRate);
            return Math.Max(MinFrameIntervalMs, Math.Min(MaxFrameIntervalMs, interval));
        }

        public static void ApplyFrameInterval(Timer timer, Control control = null)
        {
            if (timer == null) return;
            timer.Interval = GetFrameInterval(control);
        }

        public static float ScaleEase(float baseEase, Timer timer, int baselineIntervalMs = 15)
        {
            baseEase = Math.Max(0F, Math.Min(1F, baseEase));
            int interval = Math.Max(1, timer?.Interval ?? baselineIntervalMs);
            double scale = interval / (double)Math.Max(1, baselineIntervalMs);
            return (float)(1D - Math.Pow(1D - baseEase, scale));
        }

        // Use the monitor containing the window. A desktop DC can report the
        // primary monitor's mode even when the window is on another screen.
        [StructLayout(LayoutKind.Explicit, Size = 220)]
        private struct DisplayMode
        {
            [FieldOffset(68)] public ushort Size;
            [FieldOffset(184)] public int Frequency;
        }

        [DllImport("user32.dll", EntryPoint = "EnumDisplaySettingsW", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern bool EnumDisplaySettings(string device, int mode, ref DisplayMode settings);

        private static int GetRefreshRate(Control control)
        {
            try
            {
                if (control != null && control.IsHandleCreated && !control.IsDisposed)
                {
                    var mode = new DisplayMode { Size = (ushort)Marshal.SizeOf<DisplayMode>() };
                    if (EnumDisplaySettings(Screen.FromControl(control).DeviceName, -1, ref mode) && mode.Frequency > 1)
                        return mode.Frequency;
                }
                using var graphics = control != null && control.IsHandleCreated && !control.IsDisposed
                    ? control.CreateGraphics()
                    : Graphics.FromHwnd(IntPtr.Zero);
                IntPtr hdc = graphics.GetHdc();
                try
                {
                    int refreshRate = GetDeviceCaps(hdc, Vrefresh);
                    return refreshRate > 1 ? refreshRate : DefaultRefreshRate;
                }
                finally
                {
                    graphics.ReleaseHdc(hdc);
                }
            }
            catch
            {
                return DefaultRefreshRate;
            }
        }

        [DllImport("gdi32.dll")]
        private static extern int GetDeviceCaps(IntPtr hdc, int nIndex);

        internal sealed class FrameClock : IDisposable
        {
            private const uint HighResolution = 2;
            private const uint ModifyAndSynchronize = 0x100002;
            private readonly SafeWaitHandle timer;
            private readonly Stopwatch watch;
            private readonly double period;

            public FrameClock(Control owner)
            {
                period = 1000d / Math.Clamp(GetRefreshRate(owner), MinRefreshRate, 1000);
                timer = CreateWaitableTimerExW(IntPtr.Zero, null, HighResolution, ModifyAndSynchronize);
                watch = Stopwatch.StartNew();
            }

            public double ElapsedMs => watch.Elapsed.TotalMilliseconds;

            public Task NextAsync()
            {
                // Absolute frame boundaries avoid accumulating scheduling and paint delays.
                double deadline = (Math.Floor(ElapsedMs / period) + 1) * period;
                long due = -(long)Math.Max(1, (deadline - ElapsedMs) * 10000);
                if (timer.IsInvalid || !SetWaitableTimer(timer, ref due, 0, IntPtr.Zero, IntPtr.Zero, false))
                    return Task.Delay(Math.Max(1, (int)Math.Round(period)));

                // Only one outstanding wait per transition. Resume on the UI context.
                return Task.Run(() => WaitForSingleObject(timer, 100));
            }

            public void Dispose() => timer.Dispose();

            [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
            private static extern SafeWaitHandle CreateWaitableTimerExW(IntPtr attributes, string name, uint flags, uint access);
            [DllImport("kernel32.dll")]
            private static extern bool SetWaitableTimer(SafeWaitHandle timer, ref long due, int period, IntPtr callback, IntPtr state, bool resume);
            [DllImport("kernel32.dll")]
            private static extern uint WaitForSingleObject(SafeWaitHandle handle, uint milliseconds);
        }
    }
}
