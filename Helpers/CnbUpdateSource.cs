using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Velopack;
using Velopack.Logging;
using Velopack.Sources;

namespace XelLauncher.Helpers;

// Only the verified main-branch manifest advances the stable channel. A CNB
// release can already be visible while its attachments are still uploading.
internal sealed class CnbUpdateSource : IUpdateSource
{
    private const string Repo = "https://cnb.cool/Tinch.bit/Xel-Launcher/-/";
    private static readonly HttpClient Client = new()
    {
        Timeout = TimeSpan.FromSeconds(20),
        MaxResponseContentBufferSize = 8 * 1024 * 1024
    };
    private readonly JsonElement assets;
    private readonly string downloadBase;
    internal Models.UpdateInfo Info { get; }

    internal static async Task<CnbUpdateSource> LatestAsync(CancellationToken ct = default, bool includeDate = false)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, Repo + "git/raw/main/latest.json");
        request.Headers.CacheControl = new() { NoCache = true };
        using var response = await Client.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
        var source = new CnbUpdateSource(await response.Content.ReadAsStringAsync(ct));
        if (includeDate && source.Info.PublishedAt == null)
        {
            // Old mirrors predate publishedAt. Never block an update on optional page metadata.
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            try
            {
                var html = await Client.GetStringAsync(source.Info.ReleasePageUrl, timeout.Token);
                source.Info.PublishedAt = ReadMirrorDate(html, source.Info.LatestVersion);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested &&
                ex is HttpRequestException or OperationCanceledException or JsonException or InvalidOperationException)
            {
                System.Diagnostics.Debug.WriteLine(ex.Message);
            }
        }
        return source;
    }

    internal static DateTimeOffset? ReadMirrorDate(string html, string version)
    {
        int script = html.IndexOf("<script id=\"__NEXT_DATA__\"", StringComparison.Ordinal);
        if (script < 0) return null;
        int start = html.IndexOf('>', script) + 1;
        int end = html.IndexOf("</script>", start, StringComparison.Ordinal);
        if (start == 0 || end <= start) return null;
        using var doc = JsonDocument.Parse(html.AsMemory(start, end - start));
        if (doc.RootElement.TryGetProperty("props", out var props) &&
            props.TryGetProperty("pageProps", out var page) &&
            page.TryGetProperty("tagName", out var tag) && tag.GetString() == "v" + version &&
            page.TryGetProperty("releasesDetailData", out var detail) &&
            detail.TryGetProperty("release", out var release) &&
            release.TryGetProperty("publishedAt", out var date) &&
            date.ValueKind == JsonValueKind.String && date.TryGetDateTimeOffset(out var time))
            return time;
        return null;
    }

    internal CnbUpdateSource(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var version = root.GetProperty("version").GetString();
        if (root.GetProperty("schema").GetInt32() != 1 ||
            root.GetProperty("product").GetString() != "XelLauncher" ||
            !Version.TryParse(version, out var parsed) || parsed.Build < 0 || parsed.ToString() != version)
            throw new InvalidDataException("Invalid CNB release");
        assets = root.GetProperty("assets").Clone();
        downloadBase = Repo + "releases/download/v" + version + "/";
        string Url(string key, string suffix)
        {
            var name = assets.GetProperty(key).GetProperty("fileName").GetString();
            if (!new[] { "-", ".", "-v", ".v" }.Any(sep => name == $"XelLauncher{sep}{version}-{suffix}"))
                throw new InvalidDataException("Invalid CNB installer name");
            return downloadBase + name;
        }
        Info = new Models.UpdateInfo
        {
            LatestVersion = version,
            Changelog = root.GetProperty("releaseNotes").GetString() ?? "",
            PublishedAt = root.TryGetProperty("publishedAt", out var date) &&
                date.ValueKind == JsonValueKind.String && date.TryGetDateTimeOffset(out var time) ? time : null,
            ReleasePageUrl = Repo + "releases/tag/v" + version,
            SetupDownloadUrl = Url("setup", "Setup.exe"),
            PortableDownloadUrl = Url("portable", "Portable.zip"),
            SetupSizeBytes = assets.GetProperty("setup").GetProperty("size").GetInt64(),
            PortableSizeBytes = assets.GetProperty("portable").GetProperty("size").GetInt64()
        };
    }

    private void Validate(string key, string name, long size, string hash)
    {
        var expected = assets.GetProperty(key);
        if (size <= 0 || expected.GetProperty("size").GetInt64() != size ||
            expected.GetProperty("fileName").GetString() != name || hash?.Length != 64 ||
            !hash.All(Uri.IsHexDigit) ||
            !hash.Equals(expected.GetProperty("sha256").GetString(), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("CNB asset mismatch: " + key);
    }

    internal string InstallerHash(bool setup)
    {
        string key = setup ? "setup" : "portable";
        var item = assets.GetProperty(key);
        var hash = item.GetProperty("sha256").GetString();
        Validate(key, item.GetProperty("fileName").GetString(), item.GetProperty("size").GetInt64(), hash);
        return hash;
    }

    private void ValidatePackage(VelopackAsset asset)
    {
        string key = asset.Type == VelopackAssetType.Full ? "full" : "delta";
        if (asset.Type is not (VelopackAssetType.Full or VelopackAssetType.Delta) ||
            asset.PackageId != "XelLauncher" || asset.Version.ToString() != Info.LatestVersion ||
            asset.FileName != $"XelLauncher-{Info.LatestVersion}-{key}.nupkg")
            throw new InvalidDataException("Unexpected CNB package");
        Validate(key, asset.FileName, asset.Size, asset.SHA256);
    }

    internal VelopackAssetFeed ParseFeed(byte[] bytes)
    {
        Validate("index", "releases.win.json", bytes.Length, Convert.ToHexString(SHA256.HashData(bytes)));
        var feed = VelopackAssetFeed.FromJson(Encoding.UTF8.GetString(bytes));
        if (feed.Assets.Count(a => a.Type == VelopackAssetType.Full) != 1 || feed.Assets.Length > 2)
            throw new InvalidDataException("Invalid CNB feed");
        foreach (var asset in feed.Assets) ValidatePackage(asset);
        return feed;
    }

    public async Task<VelopackAssetFeed> GetReleaseFeed(IVelopackLogger logger, string appId,
        string channel, Guid? stagingId, VelopackAsset latestLocalRelease)
    {
        if (appId != "XelLauncher" || (!string.IsNullOrEmpty(channel) && channel != "win"))
            throw new InvalidDataException("CNB only serves stable Windows releases");
        return ParseFeed(await Client.GetByteArrayAsync(downloadBase + "releases.win.json"));
    }

    public Task DownloadReleaseEntry(IVelopackLogger logger, VelopackAsset asset, string localFile,
        Action<int> progress, CancellationToken cancellationToken)
    {
        ValidatePackage(asset);
        return new SimpleWebSource(downloadBase).DownloadReleaseEntry(logger, asset, localFile, progress, cancellationToken);
    }
}
