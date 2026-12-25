using Microsoft.Win32;
using System;
using System.Diagnostics;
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
        private static bool InitializePaths()
        {
            try
            {
                AppPaths.Current.InitializeConfig();
                AppPaths.Current.Initialize();
                return true;
            }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
            {
                MessageBox.Show(string.Format(Localizer.GetRequiredString("App.Startup.DataInitializationFailed"), ex.Message),
                    "XelLauncher", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return false;
            }
        }

        [STAThread]
        static void Main(string[] args)
        {
            // Handle installer hooks before singleton checks, UAC and worker commands.
            Velopack.VelopackApp.Build().SetAutoApplyOnStartup(false).Run();
#if XEL_VPK_SMOKE
            VelopackSmoke.RunAsync().GetAwaiter().GetResult();
            return;
#endif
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
            PluginLoggerBridge.Initialize();

            if (args.Any(arg => string.Equals(arg, "--skyland-auto-sign", StringComparison.OrdinalIgnoreCase)))
            {
                if (InitializePaths()) SkylandAutoSignCommandRunner.Run();
                return;
            }

            if (args.Any(arg => string.Equals(arg, "--skport-auto-sign", StringComparison.OrdinalIgnoreCase)))
            {
                if (InitializePaths()) SkportAutoSignCommandRunner.Run();
                return;
            }

            if (!IsWindows10Version22H2OrLater())
            {
                MessageBox.Show(
                    Localizer.GetRequiredString("App.Startup.UnsupportedWindows"),
                    Localizer.GetRequiredString("App.Startup.UnsupportedWindowsTitle"),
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
                MessageBox.Show(Localizer.GetRequiredString("App.Startup.AlreadyRunning"), "XelLauncher",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            if (!InitializePaths()) return;
            var cfg = ConfigHelper.Load();
            var lang = !string.IsNullOrEmpty(cfg.Language)
                ? cfg.Language
                : AntdUI.Localization.CurrentLanguage;
            AntdUI.Localization.Provider = new Localizer();
            AntdUI.Localization.SetLanguage(lang);
            try
            {
                if (AppPaths.Current.InstallDir != AppPaths.Current.ProgramDir)
                    Setting.ApplyStartWithWindows(true, refreshOnly: true);
                if (cfg.SkylandStartupSignEnabled) SkylandAutoSignHelper.ApplyStartupRegistration(true, refreshOnly: true);
                if (cfg.SkportStartupSignEnabled) SkportAutoSignHelper.ApplyStartupRegistration(true, refreshOnly: true);
            }
            catch (Exception ex) { LogHelper.LogError(ex, "Startup registration"); }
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
            AntdUI.Config.TextRenderingHighQuality = true;
            AntdUI.Config.ShowInWindow = true;
            AntdUI.Config.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            AntdUI.Config.SetEmptyImageSvg(Properties.Resources.icon_empty, Properties.Resources.icon_empty_dark);
            AntdUI.SvgDb.Emoji = AntdUI.FluentFlat.Emoji;
            if (!string.IsNullOrEmpty(cfg.PrimaryColor))
                AntdUI.Style.SetPrimary(System.Drawing.ColorTranslator.FromHtml(cfg.PrimaryColor));

            if (command == "m") Application.Run(new Main());
            else Application.Run(new Overview(command == "t"));
        }

        private static Mutex TryCreateSingleInstance()
        {
            try
            {
                // Keep the named handle alive for the entire UI lifetime. Windows
                // also closes it on a crash, allowing the next launch to proceed.
                var mutex = new Mutex(false, @"Local\" + LauncherUpdates.AppId + ".SingleInstance", out var createdNew);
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
