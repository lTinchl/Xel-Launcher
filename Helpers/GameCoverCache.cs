using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using SixLabors.ImageSharp.Formats;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.Formats.Webp;
using SixLabors.ImageSharp.PixelFormats;
using ImageSharpImage = SixLabors.ImageSharp.Image;

namespace XelLauncher.Helpers
{
    internal readonly record struct ClientCoverUpdateResult(string CachePath, bool RefreshSucceeded);

    internal static class GameCoverCache
    {
        private const string ClientCoverPattern = "client-cover-*";
        private const string NoticeBannerPattern = "notice-banner-*";
        private const string NoticeContentFileName = "launcher-notice.json";
        private const string ClientCoverRefreshStampFileName = "client-cover-refresh.txt";
        private const string SuccessfulCoverRefreshStampPrefix = "success:";

        private static readonly object CoverRefreshLock = new();
        private static readonly object LauncherArchiveLock = new();
        private static readonly HashSet<string> CoverRefreshAttempts = new(StringComparer.OrdinalIgnoreCase);
        private static readonly HashSet<string> OrganizedArchiveDirectories = new(StringComparer.OrdinalIgnoreCase);

        private static readonly HttpClient Client = new()
        {
            Timeout = TimeSpan.FromSeconds(20)
        };

        private static readonly string[] ImageExtensions =
            [".jpg", ".jpeg", ".png", ".bmp", ".gif", ".webp"];

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            WriteIndented = true
        };

        public static string GetCachedCoverPath(string iconName)
        {
            var dir = GetGameCoverDir(iconName);
            if (!Directory.Exists(dir)) return null;

            return Directory.GetFiles(dir, ClientCoverPattern)
                .Where(IsLikelyImagePath)
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .FirstOrDefault();
        }

        public static string GetCustomBackgroundPath(string iconName) =>
            Path.Combine(AppPaths.Current.BackgroundDir, SanitizeFileName(iconName) + ".png");

        public static string GetCustomVideoPath(string iconName) =>
            Path.ChangeExtension(GetCustomBackgroundPath(iconName), ".mp4");

        public static System.Drawing.Image LoadPreferredCover(string iconName, out string imagePath)
        {
            imagePath = GetCustomBackgroundPath(iconName);
            if (File.Exists(imagePath) && TryLoadImage(imagePath) is { } custom)
                return custom;

            return TryLoadCachedCover(iconName, out imagePath);
        }

        public static System.Drawing.Image TryLoadCachedCover(string iconName, out string imagePath)
        {
            imagePath = null;
            try
            {
                var dir = GetGameCoverDir(iconName);
                if (!Directory.Exists(dir)) return null;

                foreach (var path in Directory.GetFiles(dir, ClientCoverPattern)
                             .Where(IsLikelyImagePath)
                             .OrderByDescending(File.GetLastWriteTimeUtc))
                {
                    var image = TryLoadImage(path);
                    if (image == null) continue;

                    imagePath = path;
                    return image;
                }
            }
            catch (Exception ex)
            {
                LogHelper.LogError(ex, $"GameCoverCache.TryLoadCachedCover({iconName})");
            }

            return null;
        }

        public static LauncherNoticeContent GetCachedLauncherNoticeContent(string iconName)
        {
            try
            {
                var path = GetNoticeContentPath(iconName);
                if (!File.Exists(path)) return null;

                var json = File.ReadAllText(path, Encoding.UTF8);
                var dto = JsonSerializer.Deserialize<LauncherNoticeCacheDto>(json, JsonOptions);
                if (dto == null) return null;

                return new LauncherNoticeContent(
                    dto.Banners ?? new List<LauncherBannerItem>(),
                    dto.Notices ?? new List<LauncherNoticeItem>());
            }
            catch
            {
                return null;
            }
        }

        public static async Task SaveLauncherNoticeContentAsync(string iconName, LauncherNoticeContent content, CancellationToken ct = default)
        {
            if (content == null) return;

            try
            {
                var dir = GetNoticeDir(iconName);
                Directory.CreateDirectory(dir);

                var dto = new LauncherNoticeCacheDto
                {
                    Banners = content.Banners?.ToList() ?? new List<LauncherBannerItem>(),
                    Notices = content.Notices?.ToList() ?? new List<LauncherNoticeItem>()
                };

                var json = JsonSerializer.Serialize(dto, JsonOptions);
                await File.WriteAllTextAsync(GetNoticeContentPath(iconName), json, Encoding.UTF8, ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                LogHelper.LogError(ex, $"GameCoverCache.SaveLauncherNoticeContentAsync({iconName})");
            }
        }

        public static string GetCachedNoticeBannerPath(string iconName, string imageUrl)
        {
            if (string.IsNullOrWhiteSpace(imageUrl)) return null;

            var dir = GetNoticeDir(iconName);
            if (!Directory.Exists(dir)) return null;

            var baseTarget = Path.Combine(dir, $"notice-banner-{HashUrl(imageUrl)}");
            return GetCachedPathCandidates(baseTarget, GetImageExtension(imageUrl))
                .FirstOrDefault(File.Exists);
        }

        public static System.Drawing.Image TryLoadCachedNoticeBanner(string iconName, string imageUrl)
        {
            if (string.IsNullOrWhiteSpace(imageUrl)) return null;

            var dir = GetNoticeDir(iconName);
            if (!Directory.Exists(dir)) return null;

            var baseTarget = Path.Combine(dir, $"notice-banner-{HashUrl(imageUrl)}");
            foreach (var path in GetCachedPathCandidates(baseTarget, GetImageExtension(imageUrl)))
            {
                if (!File.Exists(path)) continue;
                var image = TryLoadImage(path);
                if (image == null) continue;

                ArchiveLauncherImageIfEnabled(iconName, imageUrl, path, "notice-banner");
                return image;
            }

            return null;
        }

        public static System.Drawing.Image TryLoadImage(string path)
        {
            try
            {
                using var stream = File.OpenRead(path);
                using var image = System.Drawing.Image.FromStream(stream);
                return new Bitmap(image);
            }
            catch
            {
                var pngPath = Path.ChangeExtension(path, ".png");
                if (string.Equals(path, pngPath, StringComparison.OrdinalIgnoreCase))
                    return null;

                if (!File.Exists(pngPath) && !TryConvertImageToPng(path, pngPath))
                    return null;

                try
                {
                    using var stream = File.OpenRead(pngPath);
                    using var image = System.Drawing.Image.FromStream(stream);
                    return new Bitmap(image);
                }
                catch
                {
                    return null;
                }
            }
        }

        public static bool TryBeginDailyCoverRefresh(string iconName)
        {
            var dir = GetGameCoverDir(iconName);
            var today = DateTime.Now.ToString("yyyy-MM-dd");
            var attemptKey = $"{dir}|{today}";
            var cachedPath = GetCachedCoverPath(iconName);
            var archiveBackfillNeeded = IsLauncherImageArchiveBackfillNeeded(iconName, cachedPath, "client-cover");

            lock (CoverRefreshLock)
            {
                if (CoverRefreshAttempts.Contains(attemptKey) && !archiveBackfillNeeded)
                    return false;

                if (!archiveBackfillNeeded &&
                    File.Exists(Path.Combine(dir, "video.url.txt")) &&
                    !string.IsNullOrEmpty(cachedPath) &&
                    string.Equals(
                        ReadCoverRefreshStamp(dir),
                        GetSuccessfulCoverRefreshStamp(today),
                        StringComparison.Ordinal))
                    return false;

                CoverRefreshAttempts.Add(attemptKey);
                return true;
            }
        }

        public static void CompleteDailyCoverRefresh(string iconName, bool refreshSucceeded)
        {
            var dir = GetGameCoverDir(iconName);
            var today = DateTime.Now.ToString("yyyy-MM-dd");
            var attemptKey = $"{dir}|{today}";

            try
            {
                lock (CoverRefreshLock)
                {
                    if (refreshSucceeded)
                    {
                        Directory.CreateDirectory(dir);
                        File.WriteAllText(
                            GetCoverRefreshStampPath(dir),
                            GetSuccessfulCoverRefreshStamp(today),
                            Encoding.UTF8);
                    }

                    CoverRefreshAttempts.Remove(attemptKey);
                }
            }
            catch (Exception ex)
            {
                lock (CoverRefreshLock)
                    CoverRefreshAttempts.Remove(attemptKey);

                LogHelper.LogError(ex, $"GameCoverCache.CompleteDailyCoverRefresh({iconName})");
            }
        }

        public static async Task<ClientCoverUpdateResult> UpdateAsync(string iconName, string imageUrl, TimeSpan? refreshAfter = null, CancellationToken ct = default, bool forceRefresh = false)
        {
            if (string.IsNullOrWhiteSpace(imageUrl)) return new ClientCoverUpdateResult(null, false);

            var dir = GetGameCoverDir(iconName);
            Directory.CreateDirectory(dir);

            var urlExtension = GetImageExtension(imageUrl);
            var baseTarget = Path.Combine(dir, $"client-cover-{HashUrl(imageUrl)}");
            var cachedPath = TryGetCachedPath(baseTarget, urlExtension);
            if (cachedPath != null && !forceRefresh && !IsCacheExpired(cachedPath, refreshAfter))
            {
                ArchiveLauncherImageIfEnabled(iconName, imageUrl, cachedPath, "client-cover");
                return new ClientCoverUpdateResult(cachedPath, true);
            }

            var temp = baseTarget + ".download.tmp";
            try
            {
                var metadata = LoadClientCoverMetadata(baseTarget);
                if (cachedPath != null && await IsRemoteCoverUnchangedAsync(imageUrl, metadata, ct).ConfigureAwait(false))
                {
                    ArchiveLauncherImageIfEnabled(iconName, imageUrl, cachedPath, "client-cover");
                    LogHelper.Log($"Game cover unchanged, skip download: {iconName} -> {cachedPath}");
                    return new ClientCoverUpdateResult(cachedPath, true);
                }

                using var request = new HttpRequestMessage(HttpMethod.Get, imageUrl);
                ApplyConditionalHeaders(request, metadata);

                using var response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                if (response.StatusCode == HttpStatusCode.NotModified && cachedPath != null)
                {
                    ArchiveLauncherImageIfEnabled(iconName, imageUrl, cachedPath, "client-cover");
                    LogHelper.Log($"Game cover not modified, skip download: {iconName} -> {cachedPath}");
                    return new ClientCoverUpdateResult(cachedPath, true);
                }

                response.EnsureSuccessStatusCode();

                await using (var source = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
                await using (var dest = File.Create(temp))
                {
                    await source.CopyToAsync(dest, ct).ConfigureAwait(false);
                }

                var contentType = response.Content.Headers.ContentType?.MediaType;
                var extension = GetImageExtensionFromContentType(contentType);
                if (string.IsNullOrEmpty(extension) && IsSupportedImageExtension(urlExtension))
                    extension = urlExtension;
                if (string.IsNullOrEmpty(extension))
                    extension = ".jpg";

                if (cachedPath != null && AreImageContentsEqual(temp, cachedPath))
                {
                    TryDelete(temp);
                    SaveClientCoverMetadata(baseTarget, response);
                    ArchiveLauncherImageIfEnabled(iconName, imageUrl, cachedPath, "client-cover");
                    LogHelper.Log($"Game cover content unchanged, keep cached image: {iconName} -> {cachedPath}");
                    return new ClientCoverUpdateResult(cachedPath, true);
                }

                if (IsWebpFile(extension, temp))
                {
                    var pngPath = baseTarget + ".png";
                    if (TryConvertImageToPng(temp, pngPath))
                    {
                        TryDelete(temp);
                        ArchiveLauncherImageIfEnabled(iconName, imageUrl, pngPath, "client-cover");
                        CleanupOldCovers(dir, pngPath);
                        SaveClientCoverMetadata(baseTarget, response);
                        LogHelper.Log($"Game cover cached: {iconName} -> {pngPath}");
                        return new ClientCoverUpdateResult(pngPath, true);
                    }

                    var webpPath = baseTarget + ".webp";
                    MoveReplacing(temp, webpPath);
                    ArchiveLauncherImageIfEnabled(iconName, imageUrl, webpPath, "client-cover");
                    CleanupOldCovers(dir, webpPath);
                    SaveClientCoverMetadata(baseTarget, response);
                    LogHelper.Log($"Game cover cached (WebP fallback): {iconName} -> {webpPath}");
                    return new ClientCoverUpdateResult(webpPath, true);
                }

                var target = baseTarget + NormalizeImageExtension(extension);
                if (!IsLoadableImage(temp))
                {
                    var pngPath = baseTarget + ".png";
                    if (TryConvertImageToPng(temp, pngPath))
                    {
                        TryDelete(temp);
                        ArchiveLauncherImageIfEnabled(iconName, imageUrl, pngPath, "client-cover");
                        CleanupOldCovers(dir, pngPath);
                        SaveClientCoverMetadata(baseTarget, response);
                        LogHelper.Log($"Game cover cached: {iconName} -> {pngPath}");
                        return new ClientCoverUpdateResult(pngPath, true);
                    }

                    TryDelete(temp);
                    return new ClientCoverUpdateResult(cachedPath, false);
                }

                MoveReplacing(temp, target);
                ArchiveLauncherImageIfEnabled(iconName, imageUrl, target, "client-cover");
                CleanupOldCovers(dir, target);
                SaveClientCoverMetadata(baseTarget, response);
                LogHelper.Log($"Game cover cached: {iconName} -> {target}");
                return new ClientCoverUpdateResult(target, true);
            }
            catch (Exception ex)
            {
                TryDelete(temp);
                if (ex is OperationCanceledException)
                    return new ClientCoverUpdateResult(cachedPath, false);

                LogHelper.LogError(ex, $"GameCoverCache.UpdateAsync({iconName})");
                ArchiveLauncherImageIfEnabled(iconName, imageUrl, cachedPath, "client-cover");
                return new ClientCoverUpdateResult(cachedPath, false);
            }
        }

        public static async Task<string> UpdateNoticeBannerAsync(string iconName, string imageUrl, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(imageUrl)) return null;

            var dir = GetNoticeDir(iconName);
            Directory.CreateDirectory(dir);

            var urlExtension = GetImageExtension(imageUrl);
            var baseTarget = Path.Combine(dir, $"notice-banner-{HashUrl(imageUrl)}");
            var cachedPath = TryGetCachedPath(baseTarget, urlExtension);
            if (cachedPath != null)
            {
                ArchiveLauncherImageIfEnabled(iconName, imageUrl, cachedPath, "notice-banner");
                return cachedPath;
            }

            var temp = baseTarget + ".download.tmp";
            try
            {
                using var response = await Client.GetAsync(imageUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();

                await using (var source = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
                await using (var dest = File.Create(temp))
                {
                    await source.CopyToAsync(dest, ct).ConfigureAwait(false);
                }

                var contentType = response.Content.Headers.ContentType?.MediaType;
                var extension = GetImageExtensionFromContentType(contentType);
                if (string.IsNullOrEmpty(extension) && IsSupportedImageExtension(urlExtension))
                    extension = urlExtension;
                if (string.IsNullOrEmpty(extension))
                    extension = ".jpg";

                if (IsWebpFile(extension, temp))
                {
                    var pngPath = baseTarget + ".png";
                    if (TryConvertImageToPng(temp, pngPath))
                    {
                        TryDelete(temp);
                        ArchiveLauncherImageIfEnabled(iconName, imageUrl, pngPath, "notice-banner");
                        LogHelper.Log($"Notice banner cached: {iconName} -> {pngPath}");
                        return pngPath;
                    }

                    var webpPath = baseTarget + ".webp";
                    MoveReplacing(temp, webpPath);
                    ArchiveLauncherImageIfEnabled(iconName, imageUrl, webpPath, "notice-banner");
                    LogHelper.Log($"Notice banner cached (WebP fallback): {iconName} -> {webpPath}");
                    return webpPath;
                }

                var target = baseTarget + NormalizeImageExtension(extension);
                if (!IsLoadableImage(temp))
                {
                    var pngPath = baseTarget + ".png";
                    if (TryConvertImageToPng(temp, pngPath))
                    {
                        TryDelete(temp);
                        ArchiveLauncherImageIfEnabled(iconName, imageUrl, pngPath, "notice-banner");
                        LogHelper.Log($"Notice banner cached: {iconName} -> {pngPath}");
                        return pngPath;
                    }

                    TryDelete(temp);
                    return null;
                }

                MoveReplacing(temp, target);
                ArchiveLauncherImageIfEnabled(iconName, imageUrl, target, "notice-banner");
                LogHelper.Log($"Notice banner cached: {iconName} -> {target}");
                return target;
            }
            catch (Exception ex)
            {
                TryDelete(temp);
                if (ex is OperationCanceledException)
                    return null;

                LogHelper.LogError(ex, $"GameCoverCache.UpdateNoticeBannerAsync({iconName})");
                return null;
            }
        }

        public static void CleanupNoticeBanners(string iconName, IEnumerable<string> keepImageUrls)
        {
            try
            {
                var dir = GetNoticeDir(iconName);
                if (!Directory.Exists(dir)) return;

                var keepHashes = new HashSet<string>(
                    (keepImageUrls ?? Array.Empty<string>())
                        .Where(x => !string.IsNullOrWhiteSpace(x))
                        .Select(HashUrl),
                    StringComparer.OrdinalIgnoreCase);

                foreach (var file in Directory.GetFiles(dir, NoticeBannerPattern))
                {
                    var fileName = Path.GetFileNameWithoutExtension(file);
                    var hash = fileName.StartsWith("notice-banner-", StringComparison.OrdinalIgnoreCase)
                        ? fileName["notice-banner-".Length..]
                        : "";
                    if (!keepHashes.Contains(hash))
                        TryDelete(file);
                }
            }
            catch { }
        }

        private static bool IsLoadableImage(string path)
        {
            using var image = TryLoadImage(path);
            return image != null;
        }

        private static string TryGetCachedPath(string baseTarget, string preferredExtension)
        {
            foreach (var path in GetCachedPathCandidates(baseTarget, preferredExtension))
            {
                if (File.Exists(path) && IsLoadableImage(path))
                    return path;
            }

            return null;
        }

        private static IEnumerable<string> GetCachedPathCandidates(string baseTarget, string preferredExtension)
        {
            return ImageExtensions
                .Prepend(".png")
                .Prepend(NormalizeImageExtension(preferredExtension))
                .Where(IsSupportedImageExtension)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Select(extension => baseTarget + extension);
        }

        private static bool TryConvertImageToPng(string sourcePath, string pngPath)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(pngPath)!);
                var tempPng = pngPath + ".tmp";
                using (var image = ImageSharpImage.Load(sourcePath))
                using (var output = File.Create(tempPng))
                {
                    image.Save(output, new PngEncoder());
                }

                MoveReplacing(tempPng, pngPath);
                return true;
            }
            catch (Exception ex)
            {
                TryDelete(pngPath + ".tmp");
                Debug.WriteLine($"[GameCoverCache] Image to PNG conversion failed: {ex.Message}");
                return false;
            }
        }

        private static bool IsWebpFile(string extension, string path)
        {
            if (extension.Equals(".webp", StringComparison.OrdinalIgnoreCase))
                return true;

            try
            {
                Span<byte> header = stackalloc byte[12];
                using var stream = File.OpenRead(path);
                if (stream.Read(header) < header.Length) return false;

                return header[0] == 'R' && header[1] == 'I' && header[2] == 'F' && header[3] == 'F' &&
                       header[8] == 'W' && header[9] == 'E' && header[10] == 'B' && header[11] == 'P';
            }
            catch
            {
                return false;
            }
        }

        public static string LoadVideoUrl(string iconName)
        {
            try
            {
                var path = Path.Combine(GetGameCoverDir(iconName), "video.url.txt");
                return File.Exists(path) ? File.ReadAllText(path) : null;
            }
            catch (Exception ex) { LogHelper.LogError(ex, "LoadVideoUrl"); return null; }
        }

        public static void SaveVideoUrl(string iconName, string url)
        {
            try
            {
                var dir = GetGameCoverDir(iconName);
                Directory.CreateDirectory(dir);
                File.WriteAllText(Path.Combine(dir, "video.url.txt"), url ?? "");
            }
            catch (Exception ex) { LogHelper.LogError(ex, "SaveVideoUrl"); }
        }

        public static async Task<string> DownloadVideoAsync(string iconName, string url, CancellationToken token)
        {
            var dir = GetGameCoverDir(iconName);
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, $"promo-{HashUrl(url)}.mp4");
            if (File.Exists(path)) return path;
            var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromMinutes(5));
            var ct = timeout.Token;
            using var response = await Client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            const int limit = 512 * 1024 * 1024;
            if (response.Content.Headers.ContentLength > limit) throw new InvalidDataException();
            try
            {
                await using var input = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                await using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true))
                {
                    var buffer = new byte[81920];
                    await input.ReadExactlyAsync(buffer.AsMemory(0, 12), ct).ConfigureAwait(false);
                    if (!buffer.AsSpan(4, 4).SequenceEqual("ftyp"u8)) throw new InvalidDataException("Invalid MP4");
                    await output.WriteAsync(buffer.AsMemory(0, 12), ct).ConfigureAwait(false);
                    int count;
                    while ((count = await input.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                    {
                        if (output.Position + count > limit) throw new InvalidDataException();
                        await output.WriteAsync(buffer.AsMemory(0, count), ct).ConfigureAwait(false);
                    }
                }
                ct.ThrowIfCancellationRequested();
                File.Move(temp, path, true);
                return path;
            }
            finally { File.Delete(temp); }
        }

        private static string GetNoticeDir(string iconName) =>
            Path.Combine(AppPaths.Current.NoticeCacheDir, SanitizeFileName(iconName));

        private static string GetGameCoverDir(string iconName)
        {
            // Covers and the daily refresh stamp are channel-specific.
            // Sharing this directory lets one channel suppress another channel's refresh.
            return Path.Combine(AppPaths.Current.CoverDir, SanitizeFileName(iconName));
        }

        internal static string LauncherArchiveRoot => AppPaths.Current.ImageDir;

        private static void ArchiveLauncherImageIfEnabled(string iconName, string imageUrl, string sourcePath, string kind)
        {
            try
            {
                if (!ConfigHelper.Load().ArchiveLauncherImages) return;
                if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath)) return;

                lock (LauncherArchiveLock)
                {
                    var now = DateTime.Now;
                    var gameArchiveDir = Path.Combine(
                        LauncherArchiveRoot,
                        NormalizeArchiveGameName(iconName));
                    var archiveDir = Path.Combine(gameArchiveDir, now.ToString("yyyy-MM-dd"));
                    Directory.CreateDirectory(archiveDir);
                    OrganizeLauncherArchiveDirectories(gameArchiveDir);

                    var visualHash = Convert.ToHexString(ComputeVisualImageHash(sourcePath))
                        .ToLowerInvariant()[..16];
                    var existingWebp = FindArchivedLauncherImage(gameArchiveDir, kind, visualHash, ".webp");
                    var existingPng = FindArchivedLauncherImage(gameArchiveDir, kind, visualHash, ".png");
                    if (existingWebp != null && existingPng != null) return;

                    var existingPath = existingWebp ?? existingPng;
                    var pairArchiveDir = existingPath == null
                        ? archiveDir
                        : GetArchiveDateDirectory(gameArchiveDir, existingPath);
                    var archiveFileName = existingPath == null
                        ? $"{now:HHmmss}-{kind}-{HashUrl(imageUrl)}-{visualHash}"
                        : Path.GetFileNameWithoutExtension(existingPath);
                    var webpDir = Path.Combine(pairArchiveDir, "webp");
                    var pngDir = Path.Combine(pairArchiveDir, "png");
                    Directory.CreateDirectory(webpDir);
                    Directory.CreateDirectory(pngDir);

                    var webpPath = existingWebp ?? Path.Combine(webpDir, archiveFileName + ".webp");
                    var pngPath = existingPng ?? Path.Combine(pngDir, archiveFileName + ".png");
                    bool createdWebp = false;
                    bool createdPng = false;

                    try
                    {
                        using var image = ImageSharpImage.Load(sourcePath);
                        if (!File.Exists(webpPath))
                        {
                            SaveArchiveVariant(image, webpPath, new WebpEncoder { Quality = 90 });
                            createdWebp = true;
                        }
                        if (!File.Exists(pngPath))
                        {
                            SaveArchiveVariant(image, pngPath, new PngEncoder());
                            createdPng = true;
                        }
                    }
                    catch
                    {
                        if (createdWebp) TryDelete(webpPath);
                        if (createdPng) TryDelete(pngPath);
                        throw;
                    }

                    LogHelper.Log($"Launcher image archived: {iconName} -> {webpPath}; {pngPath}");
                }
            }
            catch (Exception ex)
            {
                LogHelper.LogError(ex, $"GameCoverCache.ArchiveLauncherImageIfEnabled({iconName})");
            }
        }

        private static bool IsLauncherImageArchiveBackfillNeeded(string iconName, string sourcePath, string kind)
        {
            try
            {
                if (!ConfigHelper.Load().ArchiveLauncherImages) return false;
                if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath)) return false;

                lock (LauncherArchiveLock)
                {
                    var gameArchiveDir = Path.Combine(
                        LauncherArchiveRoot,
                        NormalizeArchiveGameName(iconName));
                    OrganizeLauncherArchiveDirectories(gameArchiveDir);
                    var visualHash = Convert.ToHexString(ComputeVisualImageHash(sourcePath))
                        .ToLowerInvariant()[..16];

                    return FindArchivedLauncherImage(gameArchiveDir, kind, visualHash, ".webp") == null ||
                           FindArchivedLauncherImage(gameArchiveDir, kind, visualHash, ".png") == null;
                }
            }
            catch (Exception ex)
            {
                LogHelper.LogError(ex, $"GameCoverCache.IsLauncherImageArchiveBackfillNeeded({iconName})");
                return false;
            }
        }

        private static void OrganizeLauncherArchiveDirectories(string gameArchiveDir)
        {
            if (!Directory.Exists(gameArchiveDir) ||
                OrganizedArchiveDirectories.Contains(gameArchiveDir))
                return;

            foreach (var dateDir in Directory.EnumerateDirectories(gameArchiveDir))
            {
                if (!DateTime.TryParseExact(
                        Path.GetFileName(dateDir),
                        "yyyy-MM-dd",
                        null,
                        System.Globalization.DateTimeStyles.None,
                        out _))
                    continue;

                MoveArchiveFilesToFormatDirectory(dateDir, ".webp", "webp");
                MoveArchiveFilesToFormatDirectory(dateDir, ".png", "png");
                MoveArchiveFilesToFormatDirectory(dateDir, ".jpg", "jpg");
            }

            OrganizedArchiveDirectories.Add(gameArchiveDir);
        }

        private static void MoveArchiveFilesToFormatDirectory(
            string archiveDateDir,
            string extension,
            string formatDirectoryName)
        {
            var files = Directory.EnumerateFiles(
                    archiveDateDir,
                    $"*{extension}",
                    SearchOption.TopDirectoryOnly)
                .ToList();
            if (files.Count == 0) return;

            var formatDir = Path.Combine(archiveDateDir, formatDirectoryName);
            Directory.CreateDirectory(formatDir);
            foreach (var sourcePath in files)
            {
                var targetPath = Path.Combine(formatDir, Path.GetFileName(sourcePath));
                if (File.Exists(targetPath)) continue;

                File.Move(sourcePath, targetPath);
            }
        }

        private static string GetArchiveDateDirectory(string gameArchiveDir, string archivePath)
        {
            var relativePath = Path.GetRelativePath(gameArchiveDir, archivePath);
            var separatorIndex = relativePath.IndexOfAny(
                [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar]);
            return separatorIndex < 0
                ? gameArchiveDir
                : Path.Combine(gameArchiveDir, relativePath[..separatorIndex]);
        }

        private static string FindArchivedLauncherImage(
            string gameArchiveDir,
            string kind,
            string visualHash,
            string extension)
        {
            if (!Directory.Exists(gameArchiveDir)) return null;

            return Directory.EnumerateFiles(
                    gameArchiveDir,
                    $"*-{kind}-*-{visualHash}{extension}",
                    SearchOption.AllDirectories)
                .FirstOrDefault();
        }

        private static void SaveArchiveVariant(ImageSharpImage image, string targetPath, IImageEncoder encoder)
        {
            var tempPath = targetPath + ".tmp";
            try
            {
                using (var output = File.Create(tempPath))
                    image.Save(output, encoder);
                MoveReplacing(tempPath, targetPath);
            }
            catch
            {
                TryDelete(tempPath);
                throw;
            }
        }

        private static bool AreImageContentsEqual(string leftPath, string rightPath)
        {
            try
            {
                var leftHash = ComputeVisualImageHash(leftPath);
                var rightHash = ComputeVisualImageHash(rightPath);
                return CryptographicOperations.FixedTimeEquals(leftHash, rightHash);
            }
            catch
            {
                return false;
            }
        }

        private static byte[] ComputeVisualImageHash(string imagePath)
        {
            using var image = ImageSharpImage.Load<Rgba32>(imagePath);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            Span<byte> dimensions = stackalloc byte[8];
            BinaryPrimitives.WriteInt32LittleEndian(dimensions[..4], image.Width);
            BinaryPrimitives.WriteInt32LittleEndian(dimensions[4..], image.Height);
            hash.AppendData(dimensions);
            image.ProcessPixelRows(accessor =>
            {
                for (int y = 0; y < accessor.Height; y++)
                    hash.AppendData(MemoryMarshal.AsBytes(accessor.GetRowSpan(y)));
            });
            return hash.GetHashAndReset();
        }

        private static string NormalizeArchiveGameName(string iconName)
        {
            return iconName switch
            {
                "Arknights" or "BiliArknights" => "Arknights",
                "Endfield" or "BiliEndfield" => "Endfield",
                "GlobalEndfield" or "PlayEndfield" or "SteamEndfield" => "GlobalEndfield",
                _ => SanitizeFileName(iconName)
            };
        }

        private static bool IsCacheExpired(string path, TimeSpan? refreshAfter)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return true;
            if (!refreshAfter.HasValue || refreshAfter.Value <= TimeSpan.Zero) return false;

            try
            {
                return DateTime.UtcNow - File.GetLastWriteTimeUtc(path) >= refreshAfter.Value;
            }
            catch
            {
                return true;
            }
        }

        private static async Task<bool> IsRemoteCoverUnchangedAsync(string imageUrl, ClientCoverMetadata metadata, CancellationToken ct)
        {
            if (metadata == null || !metadata.HasValidator) return false;

            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Head, imageUrl);
                using var response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode) return false;

                var remote = CreateClientCoverMetadata(response);
                return remote.HasValidator && metadata.Matches(remote);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Debug.WriteLine($"[GameCoverCache] HEAD duplicate check failed: {ex.Message}");
                return false;
            }
        }

        private static void ApplyConditionalHeaders(HttpRequestMessage request, ClientCoverMetadata metadata)
        {
            if (metadata == null) return;

            if (!string.IsNullOrWhiteSpace(metadata.ETag))
            {
                try { request.Headers.TryAddWithoutValidation("If-None-Match", metadata.ETag); }
                catch { }
            }

            if (!string.IsNullOrWhiteSpace(metadata.LastModified))
            {
                try { request.Headers.TryAddWithoutValidation("If-Modified-Since", metadata.LastModified); }
                catch { }
            }
        }

        private static ClientCoverMetadata LoadClientCoverMetadata(string baseTarget)
        {
            try
            {
                var path = GetClientCoverMetadataPath(baseTarget);
                if (!File.Exists(path)) return null;

                return JsonSerializer.Deserialize<ClientCoverMetadata>(File.ReadAllText(path, Encoding.UTF8), JsonOptions);
            }
            catch
            {
                return null;
            }
        }

        private static void SaveClientCoverMetadata(string baseTarget, HttpResponseMessage response)
        {
            try
            {
                var metadata = CreateClientCoverMetadata(response);
                if (!metadata.HasValidator) return;

                File.WriteAllText(GetClientCoverMetadataPath(baseTarget), JsonSerializer.Serialize(metadata, JsonOptions), Encoding.UTF8);
            }
            catch { }
        }

        private static ClientCoverMetadata CreateClientCoverMetadata(HttpResponseMessage response)
        {
            var lastModified = response.Content.Headers.LastModified?.ToString() ?? "";
            if (string.IsNullOrWhiteSpace(lastModified) && response.Headers.TryGetValues("Last-Modified", out var values))
                lastModified = values.FirstOrDefault() ?? "";

            return new ClientCoverMetadata
            {
                ETag = response.Headers.ETag?.ToString() ?? "",
                LastModified = lastModified,
                ContentLength = response.Content.Headers.ContentLength
            };
        }

        private static string GetClientCoverMetadataPath(string baseTarget)
        {
            return baseTarget + ".metadata.json";
        }

        private static string GetNoticeContentPath(string iconName)
        {
            return Path.Combine(GetNoticeDir(iconName), NoticeContentFileName);
        }

        private static string GetCoverRefreshStampPath(string dir)
        {
            return Path.Combine(dir, ClientCoverRefreshStampFileName);
        }

        private static string GetSuccessfulCoverRefreshStamp(string date)
        {
            return SuccessfulCoverRefreshStampPrefix + date;
        }

        private static string ReadCoverRefreshStamp(string dir)
        {
            try
            {
                var path = GetCoverRefreshStampPath(dir);
                return File.Exists(path) ? File.ReadAllText(path, Encoding.UTF8).Trim() : "";
            }
            catch
            {
                return "";
            }
        }

        private static bool IsLikelyImagePath(string pathOrUrl)
        {
            var extension = GetImageExtension(pathOrUrl);
            return IsSupportedImageExtension(extension);
        }

        private static bool IsSupportedImageExtension(string extension)
        {
            if (string.IsNullOrWhiteSpace(extension)) return false;
            return ImageExtensions.Contains(NormalizeImageExtension(extension), StringComparer.OrdinalIgnoreCase);
        }

        private static string NormalizeImageExtension(string extension)
        {
            if (string.IsNullOrWhiteSpace(extension)) return string.Empty;
            return extension.StartsWith('.') ? extension.ToLowerInvariant() : "." + extension.ToLowerInvariant();
        }

        private static string GetImageExtension(string pathOrUrl)
        {
            try
            {
                if (Uri.TryCreate(pathOrUrl, UriKind.Absolute, out var uri))
                    return NormalizeImageExtension(Path.GetExtension(uri.LocalPath));
            }
            catch { }

            return NormalizeImageExtension(Path.GetExtension(pathOrUrl));
        }

        private static string GetImageExtensionFromContentType(string contentType)
        {
            return contentType?.ToLowerInvariant() switch
            {
                "image/jpeg" or "image/pjpeg" => ".jpg",
                "image/png" or "image/x-png" => ".png",
                "image/bmp" or "image/x-ms-bmp" => ".bmp",
                "image/gif" => ".gif",
                "image/webp" => ".webp",
                _ => string.Empty
            };
        }

        private static string HashUrl(string imageUrl)
        {
            var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(imageUrl));
            return Convert.ToHexString(bytes).ToLowerInvariant()[..16];
        }

        private static string SanitizeFileName(string value)
        {
            foreach (var c in Path.GetInvalidFileNameChars())
                value = value.Replace(c, '_');
            return string.IsNullOrWhiteSpace(value) ? "Unknown" : value;
        }

        private static void CleanupOldCovers(string dir, string keepPath)
        {
            foreach (var file in Directory.GetFiles(dir, ClientCoverPattern))
            {
                if (string.Equals(file, keepPath, StringComparison.OrdinalIgnoreCase)) continue;
                TryDelete(file);
            }

            foreach (var file in Directory.GetFiles(dir, "cover-*"))
                TryDelete(file);
        }

        private static void MoveReplacing(string source, string destination)
        {
            if (File.Exists(destination)) File.Delete(destination);
            File.Move(source, destination);
        }

        private static void TryDelete(string path)
        {
            try
            {
                if (File.Exists(path)) File.Delete(path);
            }
            catch { }
        }

        private sealed class LauncherNoticeCacheDto
        {
            public List<LauncherBannerItem> Banners { get; set; } = new();
            public List<LauncherNoticeItem> Notices { get; set; } = new();
        }

        private sealed class ClientCoverMetadata
        {
            public string ETag { get; set; } = "";
            public string LastModified { get; set; } = "";
            public long? ContentLength { get; set; }

            public bool HasValidator =>
                !string.IsNullOrWhiteSpace(ETag) ||
                !string.IsNullOrWhiteSpace(LastModified) ||
                ContentLength.HasValue;

            public bool Matches(ClientCoverMetadata other)
            {
                if (other == null) return false;

                if (!string.IsNullOrWhiteSpace(ETag) && !string.IsNullOrWhiteSpace(other.ETag))
                    return string.Equals(ETag, other.ETag, StringComparison.Ordinal);

                if (!string.IsNullOrWhiteSpace(LastModified) && !string.IsNullOrWhiteSpace(other.LastModified))
                    return string.Equals(LastModified, other.LastModified, StringComparison.Ordinal);

                return ContentLength.HasValue &&
                       other.ContentLength.HasValue &&
                       ContentLength.Value == other.ContentLength.Value;
            }
        }
    }
}
