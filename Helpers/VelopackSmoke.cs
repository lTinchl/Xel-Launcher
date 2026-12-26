#if XEL_VPK_SMOKE
using System;
using System.IO;
using System.Threading.Tasks;
using Velopack.Sources;
using System.Windows.Forms;

namespace XelLauncher.Helpers;

// Only compiled into isolated verification packages, never enabled by a runtime flag.
internal static class VelopackSmoke
{
    internal static async Task RunAsync()
    {
        var root = Directory.GetParent(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory))!.FullName;
        var lab = Directory.GetParent(root)!.FullName;
        if (!File.Exists(Path.Combine(lab, ".xel-smoke"))) return;
        Environment.SetEnvironmentVariable("XELLAUNCHER_CONFIG_DIR", Path.Combine(root, "TestConfig"));
        void Log(string line) => File.AppendAllText(Path.Combine(root, "smoke.log"), line + Environment.NewLine);
        try
        {
            var paths = AppPaths.Current;
            if (paths.InstallDir != root) throw new IOException("Unexpected installation layout");
            paths.Initialize();
            var service = new LauncherUpdates(new SimpleFileSource(new DirectoryInfo(Path.Combine(lab, "feed"))));
            var probe = Path.Combine(paths.DataDir, "keep.txt");
            if (service.Version == "0.4.0") File.WriteAllText(probe, "preserved");
            Log($"version={service.Version} portable={service.Portable} data={File.ReadAllText(probe)} " +
                $"payloads={Directory.GetFiles(paths.PayloadDir, "*", SearchOption.AllDirectories).Length}");
            if (File.Exists(Path.Combine(lab, ".ui")))
            {
                Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
                AntdUI.Localization.Provider = new Localizer();
                AntdUI.Localization.SetLanguage("zh-CN");
                ConfigHelper.Update(cfg => cfg.UpdateState = new Models.AppUpdateState
                {
                    LatestVersion = "0.4.1", HasUpdate = service.Version == "0.4.0",
                    Changelog = "Velopack · Local verification 0.4.0 → 0.4.1"
                });
                using var window = new AntdUI.BaseForm { Text = "Xel Velopack UI " + service.Version,
                    StartPosition = FormStartPosition.CenterScreen };
                using var settings = new Setting(window, service);
                window.ClientSize = settings.Size;
                window.Controls.Add(settings);
                settings.NavigateToUpdate();
                window.Shown += async (_, _) =>
                {
                    try
                    {
                        await Task.Delay(1200);
                        var primary = settings.Controls.Find("btnDownloadSetup", true)[0];
                        var portable = settings.Controls.Find("btnDownloadPortable", true)[0];
                        Log($"primary={primary.Text} visible={primary.Visible} enabled={primary.Enabled} portableButton={portable.Visible}");
                        if (service.Version == "0.4.1")
                        {
                            Log(primary.Visible ? "FAILED stale update" : "UI PASS");
                            window.Close();
                            return;
                        }
                        if (!primary.Visible || !primary.Enabled || portable.Visible ||
                            primary.Text != Localizer.GetRequiredString("App.Update.ApplyRestart"))
                            throw new InvalidOperationException("Unexpected update buttons");
                        if (!File.Exists(Path.Combine(lab, ".click-test"))) return;
                        // Exercise the bound WinForms Click event rather than calling the update service.
                        typeof(Control).GetMethod("OnClick", System.Reflection.BindingFlags.NonPublic |
                            System.Reflection.BindingFlags.Instance)!.Invoke(primary, new object[] { EventArgs.Empty });
                        Log("Click dispatched");
                        if (File.Exists(Path.Combine(lab, ".close-test")))
                        {
                            window.Close();
                            if (window.IsDisposed || !window.Visible)
                                throw new InvalidOperationException("Download window closed during transfer");
                            Log("Close blocked");
                        }
                        await Task.Delay(TimeSpan.FromMinutes(2));
                        Log("FAILED restart timeout");
                        window.Close();
                    }
                    catch (Exception e) { Log("FAILED " + e); window.Close(); }
                };
                Application.Run(window);
                return;
            }
            if (service.Version != "0.4.0") return;
            var update = await service.PrepareAsync("0.4.1", null, default);
            Log($"deltas={update.DeltasToTarget.Length}");
            if (!service.TryRestart(update)) Log("worker active");
        }
        catch (Exception e) { Log("FAILED " + e); }
    }
}
#endif
