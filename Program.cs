using Microsoft.Win32;
using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using XelLauncher.Forms;
using XelLauncher.Helpers;

namespace XelLauncher
{
    static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            // No UI, configuration, DNS setup or elevation relaunch in the worker.
            // It must outlive the launcher window to retain Endfield's parent.
            if (args.Length > 0 && args[0] == EndfieldLaunchWorker.Command)
            {
                EndfieldLaunchWorker.Run(args);
                return;
            }

            Application.ThreadException += (s, e) =>
                LogHelper.LogError(e.Exception, "UI ThreadException");

            AppDomain.CurrentDomain.UnhandledException += (s, e) =>
            {
                if (e.ExceptionObject is Exception ex)
                    LogHelper.LogError(ex, "UnhandledException");
            };

            TaskScheduler.UnobservedTaskException += (s, e) =>
            {
                LogHelper.LogError(e.Exception, "UnobservedTaskException");
                e.SetObserved();
            };

            PluginDnsResolver.Configure();

            if (args.Any(arg => string.Equals(arg, "--skyland-auto-sign", StringComparison.OrdinalIgnoreCase)))
            {
                SkylandAutoSignCommandRunner.Run();
                return;
            }

            if (args.Any(arg => string.Equals(arg, "--skport-auto-sign", StringComparison.OrdinalIgnoreCase)))
            {
                SkportAutoSignCommandRunner.Run();
                return;
            }

            if (!IsWindows10Version22H2OrLater())
            {
                MessageBox.Show(
                    "XelLauncher 需要 Windows 10 22H2（内部版本 19045）或更高版本。\r\n\r\n请升级系统后再运行。",
                    "系统版本不受支持",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
                return;
            }

            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
#if !NET10_0
            //ComWrappers.RegisterForMarshalling(WinFormsComInterop.WinFormsComWrappers.Instance);
#endif
            var command = string.Join(" ", args);
            AntdUI.Localization.DefaultLanguage = "zh-CN";
            if (!IsRunningAsAdministrator())
            {
                try
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = Environment.ProcessPath!,
                        Arguments = string.Join(" ", args.Select(QuoteArgument)),
                        UseShellExecute = true,
                        Verb = "runas"
                    });
                    return;
                }
                catch (System.ComponentModel.Win32Exception)
                {
                    // Continue normally if the user declines the UAC prompt.
                }
            }
            // Acquire only after elevation so the relaunched process is not blocked
            // by its parent. Worker and scheduled sign-in commands bypass this gate.
            using var singleInstance = TryCreateSingleInstance();
            if (singleInstance == null)
            {
                MessageBox.Show("XelLauncher 已在运行，请勿重复打开。", "XelLauncher",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            var cfg = ConfigHelper.Load();
            var lang = !string.IsNullOrEmpty(cfg.Language)
                ? cfg.Language
                : AntdUI.Localization.CurrentLanguage;
            AntdUI.Localization.Provider = new Localizer();
            AntdUI.Localization.SetLanguage(lang);
            AntdUI.Config.Theme()
                .Dark(AppTheme.DarkBackground, AppTheme.DarkForeground)
                .Light(AppTheme.LightBackground, AppTheme.LightForeground)
                .FormBorderColor(AppTheme.LightBorder, AppTheme.DarkBorder);
            AntdUI.Config.IsDark = cfg.ThemeMode switch
            {
                "dark" => true,
                "light" => false,
                _ => IsSystemDarkMode()
            };
            AcrylicPopupHelper.SyncThemeBackgrounds();
            AntdUI.Config.ShowInWindow = true;
            AntdUI.Config.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            AntdUI.Config.TextRenderingHighQuality = CanRenderInputGlyphs();
            AntdUI.Config.SetEmptyImageSvg(Properties.Resources.icon_empty, Properties.Resources.icon_empty_dark);
            AntdUI.SvgDb.Emoji = AntdUI.FluentFlat.Emoji;
            if (!string.IsNullOrEmpty(cfg.PrimaryColor))
                AntdUI.Style.SetPrimary(System.Drawing.ColorTranslator.FromHtml(cfg.PrimaryColor));

            if (command == "m") Application.Run(new Main());
            else Application.Run(new Overview(command == "t"));
        }

        // AntdUI draws inputs and selects one glyph at a time. Some GDI+ builds
        // produce empty paths at their own measured advance. In that case use
        // anti-aliased DrawString rather than silently dropping typed characters.
        private static bool CanRenderInputGlyphs()
        {
            try
            {
                using var graphics = Graphics.FromHwnd(IntPtr.Zero);
                graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                using var font = new Font("Microsoft YaHei UI", 10.5F);
                var canvas = new AntdUI.Core.CanvasGDI(graphics);
                var format = AntdUI.Helper.TF(AntdUI.FormatFlags.Default);
                var height = canvas.MeasureString(AntdUI.Config.NullText, font).Height;
                using var path = new GraphicsPath();
                foreach (char sample in "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789中文")
                {
                    string glyph = sample.ToString();
                    int width = canvas.MeasureString(glyph, font).Width;
                    path.Reset();
                    path.AddString(glyph, font.FontFamily, (int)font.Style, font.Size * (graphics.DpiY / 72F),
                        new Rectangle(0, 0, width, height), format);
                    if (path.PointCount == 0) return false;
                }
                return true;
            }
            catch (Exception ex) when (ex is ArgumentException or ExternalException)
            {
                return false;
            }
        }

        private static Mutex TryCreateSingleInstance()
        {
            try
            {
                // Keep the named handle alive for the entire UI lifetime. Windows
                // also closes it on a crash, allowing the next launch to proceed.
                var mutex = new Mutex(false, @"Local\XelLauncher.SingleInstance", out var createdNew);
                if (createdNew) return mutex;
                mutex.Dispose();
                return null;
            }
            catch (UnauthorizedAccessException)
            {
                // An elevated instance can own the object when UAC was declined.
                return null;
            }
        }

        static bool IsWindows10Version22H2OrLater()
        {
            return OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19045);
        }

        private static bool IsRunningAsAdministrator()
        {
            using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
            var principal = new System.Security.Principal.WindowsPrincipal(identity);
            return principal.IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
        }

        private static string QuoteArgument(string argument) =>
            string.IsNullOrEmpty(argument) || argument.Any(char.IsWhiteSpace) || argument.Contains('"')
                ? '"' + argument.Replace("\\", "\\\\").Replace("\"", "\\\"") + '"'
                : argument;

        static bool IsSystemDarkMode()
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", false);
                var val = key?.GetValue("AppsUseLightTheme");
                return val is int i && i == 0;
            }
            catch
            {
                return false;
            }
        }

        [DllImport("psapi.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool EmptyWorkingSet(IntPtr hProcess);

        public static void TrimMemory()
        {
            try
            {
                SixLabors.ImageSharp.Configuration.Default.MemoryAllocator.ReleaseRetainedResources();
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced);
                GC.WaitForPendingFinalizers();

                if (Environment.OSVersion.Platform == PlatformID.Win32NT)
                    EmptyWorkingSet(Process.GetCurrentProcess().Handle);
            }
            catch { }
        }
    }
}
