using System.Net;
using System.Net.Sockets;
using System.Reflection;
using XelLauncher.Models;

public class BackgroundUpdateTests
{
    [Theory]
    [InlineData(false, "cnb", "cnb", "", true, false)]
    [InlineData(true, "cnb", "cnb", "", true, true)]
    [InlineData(true, "github", "github", "", true, true)]
    [InlineData(true, "netdisk", "netdisk", "", true, false)]
    [InlineData(true, "cnb", "github", "", true, false)]
    [InlineData(true, "cnb", "cnb", "0.3.8", true, false)]
    [InlineData(true, "cnb", "cnb", "", false, false)]
    public void UpdateOnExitRequiresMatchingSourceAndConsent(bool enabled, string source,
        string savedSource, string skipped, bool available, bool expected)
    {
        var config = new AppConfig { UpdateDownloadSource = savedSource };
        Assert.False(config.InstallLauncherUpdatesOnExit);
        config.InstallLauncherUpdatesOnExit = enabled;
        var state = new AppUpdateState { LatestVersion = "0.3.8", HasUpdate = available, SkippedVersion = skipped };
        var type = typeof(AppUpdateState).Assembly.GetType("XelLauncher.Helpers.LauncherDownload");
        var check = type.GetMethod("ShouldPrepare", BindingFlags.Static | BindingFlags.NonPublic);
        Assert.Equal(expected, (bool)check.Invoke(null, new object[] { state, source, config, true }));
        state.SetupDownloadUrl = "https://example.org/setup.exe";
        Assert.False((bool)check.Invoke(null, new object[] { state, source, config, false }));
        config.DownloadLauncherSetupInBackground = enabled;
        Assert.Equal(expected, (bool)check.Invoke(null, new object[] { state, source, config, false }));
    }

    [Fact]
    public async Task UpdateContinuesWithoutView()
    {
        using var server = new TcpListener(IPAddress.Loopback, 0);
        server.Start();
        var state = new AppUpdateState { LatestVersion = "0.3.6", PortableDownloadUrl = $"http://{server.LocalEndpoint}/update" };
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        var type = typeof(AppUpdateState).Assembly.GetType("XelLauncher.Helpers.LauncherDownload");
        var instance = Activator.CreateInstance(type);
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
        Task Start() => (Task)type.GetMethod("StartAsync", flags).Invoke(instance, new object[]{state, "github", false, path, null, false});
        int Percent() => (int)type.GetProperty("Percent", flags).GetValue(instance);
        var change = type.GetEvent("Changed", flags);
        var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Action view = () => { if (Percent() == 25) first.TrySetResult(); };
        change.GetAddMethod(true).Invoke(instance, new object[]{view});
        var task = Start();
        using var timeout = new CancellationTokenSource(5000);
        using var client = await server.AcceptTcpClientAsync(timeout.Token);
        var stream = client.GetStream();
        using var reader = new StreamReader(stream, leaveOpen: true);
        while (await reader.ReadLineAsync(timeout.Token) is { Length: > 0 }) { }
        await stream.WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 12\r\n\r\nabc"u8.ToArray());
        await first.Task.WaitAsync(timeout.Token);
        change.GetRemoveMethod(true).Invoke(instance, new object[]{view});
        await stream.WriteAsync("def"u8.ToArray());
        while (Percent() != 50) await Task.Delay(10, timeout.Token);
        var second = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Action reopened = () => { if (Percent() == 75) second.TrySetResult(); };
        change.GetAddMethod(true).Invoke(instance, new object[]{reopened});
        await Start().WaitAsync(timeout.Token);
        Assert.False(server.Pending());
        await stream.WriteAsync("ghi"u8.ToArray());
        await second.Task.WaitAsync(timeout.Token);
        type.GetMethod("Cancel", flags).Invoke(instance, null);
        await task.WaitAsync(timeout.Token);
        Assert.False(File.Exists(path + ".download"));
        Assert.False((bool)type.GetProperty("Fallback", flags).GetValue(instance));
    }
}
