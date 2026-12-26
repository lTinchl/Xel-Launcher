using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using XelLauncher.Models;

namespace XelLauncher.Helpers
{
    public enum LinkedRuntimeHealth
    {
        Healthy,
        Degraded,
        Invalid,
        Stale
    }

    public enum SharedRootMutationKind
    {
        InstallOrUpdate,
        Repair,
        Preload
    }

    public enum LinkedRuntimeStorageKind
    {
        HardLink,
        Independent
    }

    public sealed class LinkedRuntimePlanEntry
    {
        public ServerGameManifestFile TargetFile { get; init; }
        public ServerGameManifestFile BaseFile { get; init; }
        public LinkedRuntimeStorageKind StorageKind { get; init; }
        public bool IsAuxiliary { get; init; }
        public bool IsLocalOnly { get; init; }
    }

    public sealed class LinkedRuntimePlan
    {
        public IReadOnlyList<LinkedRuntimePlanEntry> Files { get; init; } =
            Array.Empty<LinkedRuntimePlanEntry>();
        public int LinkedFileCount => Files.Count(file =>
            file.StorageKind == LinkedRuntimeStorageKind.HardLink);
        public int IndependentFileCount => Files.Count - LinkedFileCount;
    }

    public sealed class LinkedRuntimeResult
    {
        public string RuntimePath { get; init; } = "";
        public LinkedRuntimeHealth Health { get; init; }
        public int LinkedFileCount { get; init; }
        public int IndependentFileCount { get; init; }
        public int SkippedFileCount { get; init; }
        public bool Reconciled { get; init; }
    }

    /// <summary>
    /// Maintains disposable channel runtimes beside (but never inside) a user's
    /// physical game directory. Runtime files are derived from trusted manifests;
    /// the user's configured RootPath is never changed.
    /// </summary>
    public static class LinkedRuntimeService
    {
        private const int MarkerSchemaVersion = 1;
        private const string RuntimeContainerName = ".xel-linked-runtime";
        private const string MarkerFileName = ".xel-runtime.json";
        private const string StagingDirectoryName = ".staging";
        private const string PreviousDirectoryName = ".previous";
        private const string ArknightsPersistentBundlesPath =
            "Arknights_Data/PersistentData/Bundles";
        private const string ArknightsHotUpdateListName =
            "hot_update_list.json";
        private const string ArknightsPersistentResourceListName =
            "persistent_res_list.json";

        private static readonly JsonSerializerOptions MarkerJsonOptions = new()
        {
            WriteIndented = true,
            PropertyNameCaseInsensitive = true
        };

        private static readonly JsonSerializerOptions InternalManifestJsonOptions =
            new()
            {
                PropertyNameCaseInsensitive = true
            };

        public static string GetRuntimePath(
            string gameId,
            string sharedRootPath,
            string targetChannel)
        {
            var normalizedRoot = SharedRootManager.NormalizeRootPath(sharedRootPath);
            var parent = Directory.GetParent(normalizedRoot)?.FullName;
            if (string.IsNullOrWhiteSpace(parent))
                throw new NotSupportedException(
                    "磁盘根目录不能直接作为 Linked Runtime 的 Shared Root。");

            var sharedRootId = SharedRootManager.GetSharedRootId(
                gameId, normalizedRoot);
            return Path.Combine(
                parent,
                RuntimeContainerName,
                SanitizePathSegment(gameId),
                sharedRootId,
                SanitizePathSegment(targetChannel));
        }

        internal static IEnumerable<string> GetUninstallPaths(string gameId, string root)
        {
            var resolution = new SharedRootResolution { GameId = gameId, RootPath = root };
            foreach (var channel in GameChannelCatalog.Channels.Where(c => c.GameId == gameId))
            {
                var path = GetRuntimePath(gameId, root, channel.Channel);
                if (!Directory.Exists(path)) continue;
                RejectReparsePoints(path);
                var marker = TryReadMarker(path);
                if (MarkerMatchesSharedRoot(marker, resolution) &&
                    string.Equals(marker.TargetChannel, channel.Channel, StringComparison.OrdinalIgnoreCase))
                    yield return path;
            }
        }

        public static bool CanCreateLinkedRuntime(
            SharedRootResolution resolution,
            out string reason)
        {
            reason = "";
            if (resolution?.Mode != SharedRootMode.Shared ||
                resolution.Base == null || resolution.Target == null)
            {
                reason = "Shared Root 或 BaseChannel 不可用";
                return false;
            }

            if (!GameChannelCatalog.CanCreateLinkedRuntime(
                    resolution.Base.IconName, resolution.Target.IconName))
            {
                reason = "渠道不属于同一兼容组或缺少可比较 Manifest";
                return false;
            }

            string runtimePath;
            try
            {
                runtimePath = GetRuntimePath(
                    resolution.GameId,
                    resolution.RootPath,
                    resolution.Target.Channel);
            }
            catch (Exception ex)
            {
                reason = ex.Message;
                return false;
            }

            if (!ServerPayloadDeployment.CanUseHardLinks(
                    resolution.RootPath, runtimePath))
            {
                reason = "Shared Root 与 Runtime 不在同一磁盘分区";
                return false;
            }

            try
            {
                var root = Path.GetPathRoot(resolution.RootPath);
                if (string.IsNullOrWhiteSpace(root) ||
                    !string.Equals(new DriveInfo(root).DriveFormat, "NTFS",
                        StringComparison.OrdinalIgnoreCase))
                {
                    reason = "Linked Runtime 需要 NTFS 文件系统";
                    return false;
                }

                var attributes = File.GetAttributes(resolution.RootPath);
                if (attributes.HasFlag(FileAttributes.ReparsePoint))
                {
                    reason = "Shared Root 不能是符号链接或目录联接";
                    return false;
                }
            }
            catch (Exception ex)
            {
                reason = "无法检查 Shared Root 文件系统：" + ex.Message;
                return false;
            }

            return true;
        }

        public static async Task<LinkedRuntimeResult> EnsureLinkedRuntimeAsync(
            SharedRootResolution resolution,
            Action<string> onProgress = null,
            bool operationAlreadyCoordinated = false,
            CancellationToken cancellationToken = default,
            Func<string, int, long, long, bool> confirmCreation = null)
        {
            if (resolution?.Target == null ||
                string.IsNullOrWhiteSpace(resolution.RootPath))
            {
                throw new ArgumentException(
                    "Linked Runtime 缺少目标渠道或 Shared Root。",
                    nameof(resolution));
            }

            var runtimePath = GetRuntimePath(
                resolution.Target.GameId,
                resolution.RootPath,
                resolution.Target.Channel);
            IDisposable operationLease = null;
            if (!operationAlreadyCoordinated &&
                !LinkedClientOperationCoordinator.TryAcquirePaths(
                    new[] { resolution.RootPath, runtimePath },
                    out operationLease))
            {
                throw new InvalidOperationException(
                    "Shared Root 正在执行更新、校验、切服或 Runtime 维护。");
            }

            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                // The caller normally holds this lease already, but resolving
                // again here also makes the public API safe when used directly.
                resolution = SharedRootManager.ResolveAndPersist(
                    resolution.Target.IconName,
                    resolution.RootPath,
                    detectBaseChannel: true);
                if (!CanCreateLinkedRuntime(resolution, out var reason))
                    throw new NotSupportedException(reason);
                runtimePath = GetRuntimePath(
                    resolution.GameId,
                    resolution.RootPath,
                    resolution.Target.Channel);
                CleanupOrphanedTransactionDirectories(runtimePath);

                onProgress?.Invoke("正在检查共享运行环境...");

                var marker = TryReadMarker(runtimePath);
                if (marker != null &&
                    !HasValidMarkerFileList(marker, runtimePath))
                {
                    LogHelper.Log(
                        $"Linked Runtime marker is invalid and will be rebuilt: " +
                        $"GameId={resolution.GameId} | Runtime={runtimePath}");
                    marker = null;
                }
                if (marker == null && onProgress != null)
                {
                    var reportProgress = onProgress;
                    var creationTip = Localizer.GetRequiredString("App.LinkedRuntime.FirstCreationTip");
                    onProgress = message => reportProgress(
                        message + Environment.NewLine + creationTip);
                    onProgress("正在检查共享运行环境...");
                }

                var metadata = resolution.State.LinkedRuntimes.FirstOrDefault(item =>
                    string.Equals(item.Channel, resolution.Target.Channel,
                        StringComparison.OrdinalIgnoreCase));
                var payloadState = ServerPayloadUpdater.GetState(
                    resolution.Target.IconName);
                var localBaseVersion = SharedRootManager.ReadInstalledVersion(
                    resolution.RootPath);

                if (CanUseMarkerWithoutRemoteManifest(
                        marker, metadata, resolution, payloadState,
                        localBaseVersion))
                {
                    var auxiliaryCounters = await
                        ReconcileArknightsPersistentResourcesAsync(
                                resolution, runtimePath, marker,
                                cancellationToken)
                            .ConfigureAwait(false);
                    var auxiliaryReconciled =
                        auxiliaryCounters.Changed > 0 ||
                        auxiliaryCounters.Removed > 0;
                    if (auxiliaryReconciled)
                    {
                        marker.UpdatedAtUtc = DateTimeOffset.UtcNow;
                        LogPersistentResourceResult(
                            resolution, auxiliaryCounters);
                    }

                    var health = await InspectHealthAsync(
                            runtimePath, resolution.RootPath, marker,
                            onProgress,
                            cancellationToken, auxiliaryCounters, confirmCreation)
                        .ConfigureAwait(false);
                    if (auxiliaryCounters.RestoredLinks > 0)
                    {
                        marker.UpdatedAtUtc = DateTimeOffset.UtcNow;
                        LogHelper.Log($"Linked Runtime local repair: {runtimePath} | RestoredLinks={auxiliaryCounters.RestoredLinks}");
                    }
                    if (health != LinkedRuntimeHealth.Invalid)
                    {
                        WriteMarkerAtomic(runtimePath, marker);
                        var fastResult = CreateResult(
                            runtimePath, health, marker,
                            skippedFileCount: marker.Files.Count(file =>
                                !file.IsAuxiliary) - auxiliaryCounters.RestoredLinks +
                                auxiliaryCounters.AuxiliarySkipped,
                            reconciled: auxiliaryReconciled || auxiliaryCounters.RestoredLinks > 0);
                        PersistRuntimeMetadata(
                            resolution, marker, fastResult, payloadState,
                            isStale: false);
                        LogRuntimeResult(resolution, fastResult, "reused");
                        return fastResult;
                    }
                    LogHelper.Log($"Linked Runtime verification failed: {runtimePath} | {auxiliaryCounters.FailureReason}");
                }
                else
                {
                    LogHelper.Log($"Linked Runtime manifest refresh: {runtimePath} | " +
                        $"IdentityMatches={MarkerMatchesIdentity(marker, resolution)} | Stale={metadata?.IsStale} | " +
                        $"BaseVersion={marker?.BaseVersion} -> {localBaseVersion} | " +
                        $"PayloadMatches={string.Equals(marker?.PayloadManifestSha256, payloadState?.ManifestSha256, StringComparison.OrdinalIgnoreCase)}");
                }

                onProgress?.Invoke("正在获取渠道文件清单...");
                var baseManifestTask = ServerPayloadUpdater.GetGameManifestAsync(
                    resolution.Base.IconName, cancellationToken);
                var targetManifestTask = ServerPayloadUpdater.GetGameManifestAsync(
                    resolution.Target.IconName, cancellationToken);
                await Task.WhenAll(baseManifestTask, targetManifestTask)
                    .ConfigureAwait(false);
                var baseManifest = await baseManifestTask.ConfigureAwait(false);
                var targetManifest = await targetManifestTask.ConfigureAwait(false);

                if (string.IsNullOrWhiteSpace(localBaseVersion) ||
                    !string.Equals(localBaseVersion, baseManifest.Version,
                        StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException(
                        $"Shared Root 的 BaseChannel 版本不是最新版本：" +
                        $"local={localBaseVersion}, manifest={baseManifest.Version}");
                }

                onProgress?.Invoke("正在同步渠道资源文件...");
                await ServerPayloadUpdater.UpdateIfOutdatedAsync(
                        resolution.Target.PayloadProfile,
                        progress: null,
                        cancellationToken)
                    .ConfigureAwait(false);
                payloadState = ServerPayloadUpdater.GetState(
                    resolution.Target.IconName);
                if (payloadState == null ||
                    !string.Equals(
                        payloadState.ManifestSha256,
                        targetManifest.ManifestSha256,
                        StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException(
                        "目标渠道 Manifest 在 Runtime 构建期间发生变化，请重试。");
                }

                var markerMatchesIdentity = MarkerMatchesRuntimeIdentity(
                    marker, resolution);
                if (confirmCreation != null)
                {
                    var plan = BuildPlan(resolution.Target, baseManifest, targetManifest);
                    int count = 0;
                    long shared = 0, additional = 0;
                    foreach (var entry in plan.Files)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var file = entry.TargetFile;
                        if (IsPersistentPath(file.RelativePath)) continue;
                        var destination = SafeCombine(runtimePath, file.RelativePath);
                        if (ResolveStorageKindForSource(resolution.RootPath, entry) ==
                            LinkedRuntimeStorageKind.HardLink)
                        {
                            var source = SafeCombine(resolution.RootPath, entry.BaseFile.RelativePath);
                            if (File.Exists(destination) && IsSameFile(source, destination)) continue;
                            count++;
                            shared += file.Size;
                        }
                        else if (!File.Exists(destination) || new FileInfo(destination).Length != file.Size)
                            additional += file.Size;
                    }
                    if (count > 0 && !confirmCreation(runtimePath, count, shared, additional))
                        throw new OperationCanceledException();
                }
                RuntimeMarker updatedMarker;
                ReconcileCounters counters;
                if (Directory.Exists(runtimePath))
                {
                    onProgress?.Invoke("正在增量更新共享运行环境...");
                    (updatedMarker, counters) = await ReconcileAsync(
                            resolution,
                            runtimePath,
                            markerMatchesIdentity ? marker : null,
                            baseManifest,
                            targetManifest,
                            payloadState,
                            onProgress,
                            cancellationToken)
                        .ConfigureAwait(false);
                }
                else
                {
                    onProgress?.Invoke("正在创建共享运行环境...");
                    (updatedMarker, counters) = await BuildFreshAsync(
                            resolution,
                            runtimePath,
                            baseManifest,
                            targetManifest,
                            payloadState,
                            onProgress,
                            cancellationToken)
                        .ConfigureAwait(false);
                }

                var finalHealth = await InspectHealthAsync(
                        runtimePath, resolution.RootPath, updatedMarker,
                        onProgress,
                        cancellationToken)
                    .ConfigureAwait(false);
                if (finalHealth == LinkedRuntimeHealth.Invalid)
                    throw new InvalidDataException(
                        "Linked Runtime 创建后未通过必要文件检查。");

                WriteMarkerAtomic(runtimePath, updatedMarker);
                var result = new LinkedRuntimeResult
                {
                    RuntimePath = runtimePath,
                    Health = finalHealth,
                    LinkedFileCount = updatedMarker.Files.Count(file =>
                        file.StorageKind == LinkedRuntimeStorageKind.HardLink),
                    IndependentFileCount = updatedMarker.Files.Count(file =>
                        file.StorageKind == LinkedRuntimeStorageKind.Independent),
                    SkippedFileCount = counters.Skipped,
                    Reconciled = true
                };
                PersistRuntimeMetadata(
                    resolution, updatedMarker, result, payloadState,
                    isStale: false);
                LogHelper.Log(
                    $"Linked Runtime manifest diff: GameId={resolution.GameId} | " +
                    $"SharedRoot={resolution.RootPath} | BaseChannel={resolution.Base.Channel} | " +
                    $"TargetChannel={resolution.Target.Channel} | " +
                    $"CompatibilityGroup={resolution.Target.ClientCompatibilityGroup} | " +
                    $"Changed={counters.Changed} | Removed={counters.Removed} | " +
                    $"MissingLinks={counters.MissingLinks} | ReplacedLinks={counters.ReplacedLinks} | " +
                    $"Skipped={counters.Skipped} | " +
                    $"SourceFallbackDownloads=" +
                    $"{counters.SourceFallbackDownloads} | " +
                    $"PersistentLinked={counters.AuxiliaryLinked} | " +
                    $"PersistentSkipped={counters.AuxiliarySkipped} | " +
                    $"PersistentMetadataSeeded=" +
                    $"{counters.PersistentMetadataSeeded}");
                LogRuntimeResult(resolution, result, "reconciled");
                return result;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                MarkRuntimeFailure(resolution, runtimePath);
                LogHelper.LogError(ex,
                    $"Linked Runtime failed | " +
                    $"GameId={resolution?.GameId} | SharedRoot={resolution?.RootPath} | " +
                    $"BaseChannel={resolution?.Base?.Channel} | " +
                    $"TargetChannel={resolution?.Target?.Channel} | " +
                    $"CompatibilityGroup={resolution?.Target?.ClientCompatibilityGroup}");
                throw;
            }
            finally
            {
                operationLease?.Dispose();
            }
        }

        public static async Task PrepareSharedRootForMutationAsync(
            string effectiveIconName,
            string rootPath,
            SharedRootMutationKind mutationKind,
            CancellationToken cancellationToken = default)
        {
            var resolution = SharedRootManager.ResolveAndPersist(
                effectiveIconName, rootPath, detectBaseChannel: true);
            if (resolution.Mode != SharedRootMode.Shared ||
                resolution.Base == null)
            {
                return;
            }

            if (mutationKind == SharedRootMutationKind.Preload)
            {
                // Preload files are not part of the installed full-package
                // manifest and mutable/temp paths are never hard-linked.
                return;
            }

            var detached = 0;
            var runtimeChannels = resolution.ConfiguredChannels
                .Select(channel => channel.Channel)
                .Concat(resolution.State?.LinkedRuntimes?
                            .Select(runtime => runtime.Channel) ??
                        Array.Empty<string>())
                .Where(channel => !string.IsNullOrWhiteSpace(channel))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            foreach (var runtimeChannel in runtimeChannels)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var definition = GameChannelCatalog.GetByGameAndChannel(
                    resolution.GameId, runtimeChannel);
                if (definition == null) continue;

                var runtimePath = GetRuntimePath(
                    resolution.GameId,
                    resolution.RootPath,
                    definition.Channel);
                if (!Directory.Exists(runtimePath)) continue;

                var marker = TryReadMarker(runtimePath);
                if (!MarkerMatchesSharedRoot(marker, resolution) ||
                    !HasValidMarkerFileList(marker, runtimePath))
                {
                    throw new InvalidDataException(
                        $"运行目录标记无效，已保留文件。请先启动对应渠道修复：{runtimePath}");
                }

                if (definition.Family == GameFamily.Arknights)
                    detached += await IsolatePersistentFilesAsync(
                        runtimePath, false, cancellationToken).ConfigureAwait(false);
                foreach (var file in marker.Files.Where(file =>
                             file.StorageKind == LinkedRuntimeStorageKind.HardLink))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    // The current plugin uses delete+replace for delta files and
                    // repair downloads, but a full-package extraction can still
                    // open an existing destination for overwrite. Removing every
                    // shared directory entry is metadata-only (no 40 GB copy) and
                    // guarantees the formal installer never writes through a
                    // hard link into a runtime.
                    var mustDetach = mutationKind is
                        SharedRootMutationKind.Repair or
                        SharedRootMutationKind.InstallOrUpdate;
                    if (!mustDetach || file.IsAuxiliary || IsPersistentPath(file.RelativePath)) continue;

                    var sourcePath = SafeCombine(
                        resolution.RootPath, file.RelativePath);
                    var runtimeFile = SafeCombine(
                        runtimePath, file.RelativePath);
                    if (!File.Exists(runtimeFile) ||
                        !File.Exists(sourcePath) ||
                        !IsSameFile(sourcePath, runtimeFile))
                    {
                        continue;
                    }

                    File.Delete(runtimeFile);
                    detached++;
                }
            }

            ConfigHelper.Update(config =>
            {
                var state = SharedRootManager.FindState(
                    config, resolution.GameId, resolution.RootPath);
                SharedRootManager.MarkRuntimesStale(
                    state, mutationKind.ToString());
            });
            LogHelper.Log(
                $"Linked Runtime prepared for mutation: GameId={resolution.GameId} | " +
                $"SharedRoot={resolution.RootPath} | BaseChannel={resolution.Base.Channel} | " +
                $"Mutation={mutationKind} | DetachedLinks={detached}");
        }

        public static LinkedRuntimePlan BuildPlan(
            GameChannelDefinition targetChannel,
            ServerGameManifest baseManifest,
            ServerGameManifest targetManifest)
        {
            ArgumentNullException.ThrowIfNull(targetChannel);
            ArgumentNullException.ThrowIfNull(baseManifest);
            ArgumentNullException.ThrowIfNull(targetManifest);

            var baseFiles = baseManifest.Files.ToDictionary(
                file => NormalizeRelativePath(file.RelativePath),
                StringComparer.OrdinalIgnoreCase);
            var files = targetManifest.Files.Select(targetFile =>
            {
                baseFiles.TryGetValue(
                    NormalizeRelativePath(targetFile.RelativePath),
                    out var baseFile);
                var canLink = baseFile != null &&
                              ManifestFilesEqual(baseFile, targetFile) &&
                              IsSafeSharedPath(
                                  targetChannel,
                                  targetFile.RelativePath);
                return new LinkedRuntimePlanEntry
                {
                    TargetFile = targetFile,
                    BaseFile = baseFile,
                    StorageKind = canLink
                        ? LinkedRuntimeStorageKind.HardLink
                        : LinkedRuntimeStorageKind.Independent
                };
            }).ToArray();

            return new LinkedRuntimePlan { Files = files };
        }

        internal static IReadOnlyList<LinkedRuntimePlanEntry>
            BuildArknightsPersistentResourcePlan(
                GameChannelDefinition channel,
                string sharedRootPath)
        {
            if (channel?.Family != GameFamily.Arknights ||
                string.IsNullOrWhiteSpace(sharedRootPath))
            {
                return Array.Empty<LinkedRuntimePlanEntry>();
            }

            try
            {
                var bundlesRoot = SafeCombine(
                    sharedRootPath, ArknightsPersistentBundlesPath);
                var hotUpdatePath = SafeCombine(
                    bundlesRoot, ArknightsHotUpdateListName);
                var persistentListPath = SafeCombine(
                    bundlesRoot, ArknightsPersistentResourceListName);
                var hotUpdate = ReadArknightsResourceManifest(
                    hotUpdatePath, maxEntries: 50_000);
                var persistent = ReadArknightsResourceManifest(
                    persistentListPath, maxEntries: 10_000);
                if (hotUpdate == null || persistent == null ||
                    persistent.AbInfos.Count == 0)
                {
                    return Array.Empty<LinkedRuntimePlanEntry>();
                }

                var hotFiles = new Dictionary<string, ArknightsResourceEntry>(
                    StringComparer.OrdinalIgnoreCase);
                foreach (var entry in hotUpdate.AbInfos)
                {
                    var name = NormalizeInternalResourceName(entry.Name);
                    if (string.IsNullOrWhiteSpace(name) ||
                        !IsValidInternalResourceEntry(entry))
                    {
                        continue;
                    }

                    hotFiles.TryAdd(name, entry);
                }

                var selected = new Dictionary<string, ArknightsResourceEntry>(
                    StringComparer.OrdinalIgnoreCase);
                foreach (var entry in persistent.AbInfos)
                {
                    var name = NormalizeInternalResourceName(entry.Name);
                    if (string.IsNullOrWhiteSpace(name) ||
                        !IsValidInternalResourceEntry(entry) ||
                        !hotFiles.TryGetValue(name, out var current) ||
                        current.AbSize != entry.AbSize ||
                        !string.Equals(current.Md5, entry.Md5,
                            StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    selected.TryAdd(name, current);
                }

                var manifestName = NormalizeInternalResourceName(
                    persistent.ManifestName);
                if (!string.IsNullOrWhiteSpace(manifestName) &&
                    hotFiles.TryGetValue(manifestName, out var manifestEntry))
                {
                    selected.TryAdd(manifestName, manifestEntry);
                }

                var result = new List<LinkedRuntimePlanEntry>(selected.Count);
                long totalBytes = 0;
                foreach (var pair in selected.OrderBy(
                             item => item.Key,
                             StringComparer.OrdinalIgnoreCase))
                {
                    var relativePath = NormalizeRelativePath(
                        $"{ArknightsPersistentBundlesPath}/{pair.Key}");
                    var manifestFile = new ServerGameManifestFile
                    {
                        RelativePath = relativePath,
                        UrlPath = relativePath,
                        Size = pair.Value.AbSize,
                        Md5 = pair.Value.Md5
                    };
                    var sourcePath = SafeCombine(
                        sharedRootPath, relativePath);
                    if (!IsUsableManifestSource(sourcePath, manifestFile))
                        continue;

                    totalBytes = checked(totalBytes + manifestFile.Size);
                    if (totalBytes > 100L * 1024 * 1024 * 1024)
                        throw new InvalidDataException(
                            "Arknights PersistentData resource list is unexpectedly large.");

                    result.Add(new LinkedRuntimePlanEntry
                    {
                        BaseFile = manifestFile,
                        TargetFile = manifestFile,
                        StorageKind = LinkedRuntimeStorageKind.Independent,
                        IsAuxiliary = true,
                        IsLocalOnly = true
                    });
                }

                return result;
            }
            catch (Exception ex)
            {
                LogHelper.LogError(
                    ex, "Arknights persistent resource manifest parsing");
                return Array.Empty<LinkedRuntimePlanEntry>();
            }
        }

        private static ArknightsResourceManifest ReadArknightsResourceManifest(
            string path,
            int maxEntries)
        {
            if (!File.Exists(path)) return null;
            var info = new FileInfo(path);
            if (info.Length <= 0 || info.Length > 16L * 1024 * 1024)
                return null;

            var bytes = File.ReadAllBytes(path);
            using var reader = new StreamReader(new MemoryStream(bytes));
            var manifest = JsonSerializer.Deserialize<ArknightsResourceManifest>(
                reader.ReadToEnd(), InternalManifestJsonOptions);
            if (manifest?.AbInfos == null ||
                manifest.AbInfos.Count > maxEntries)
            {
                return null;
            }

            manifest.FileMd5 = Convert.ToHexString(MD5.HashData(bytes));
            return manifest;
        }

        private static bool IsValidInternalResourceEntry(
            ArknightsResourceEntry entry) =>
            entry != null &&
            entry.AbSize >= 0 &&
            entry.AbSize <= 8L * 1024 * 1024 * 1024 &&
            (IsHexHash(entry.Md5, 32) || IsAnonymousResource(entry));

        // V080 anon entries carry a four-character identifier, not a file MD5.
        private static bool IsAnonymousResource(ArknightsResourceEntry entry)
        {
            var name = NormalizeInternalResourceName(entry.Name);
            return entry.Meta == 1 && IsHexHash(entry.Md5, 4) &&
                   string.Equals(entry.Hash, entry.Md5, StringComparison.OrdinalIgnoreCase) &&
                   name.Length == 41 && name.StartsWith("anon/", StringComparison.OrdinalIgnoreCase) &&
                   name.EndsWith(".bin", StringComparison.OrdinalIgnoreCase) &&
                   IsHexHash(name[5..^4], 32);
        }

        private static string NormalizeInternalResourceName(string name)
        {
            if (string.IsNullOrWhiteSpace(name) || Path.IsPathRooted(name))
                return "";

            var normalized = NormalizeRelativePath(name).Trim('/');
            var segments = normalized.Split(
                '/', StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length == 0 ||
                segments.Any(segment =>
                    segment.EndsWith('.') || segment.EndsWith(' ') ||
                    segment.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
            {
                return "";
            }

            return string.Join('/', segments);
        }

        public static bool IsSafeSharedPath(
            GameChannelDefinition channel,
            string relativePath)
        {
            if (channel == null || string.IsNullOrWhiteSpace(relativePath))
                return false;
            var normalized = NormalizeRelativePath(relativePath);
            var dataDirectory = channel.Family == GameFamily.Endfield
                ? "Endfield_Data/"
                : "Arknights_Data/";
            if (!normalized.StartsWith(dataDirectory,
                    StringComparison.OrdinalIgnoreCase) ||
                ServerPayloadDeployment.IsManagedPath(
                    channel.Family, normalized))
            {
                return false;
            }

            var segments = normalized.Split('/',
                StringSplitOptions.RemoveEmptyEntries);
            if (segments.Any(segment => MutableDirectoryNames.Contains(segment)))
                return false;

            var fileName = Path.GetFileNameWithoutExtension(normalized);
            if (MutableNameFragments.Any(fragment =>
                    fileName.Contains(fragment,
                        StringComparison.OrdinalIgnoreCase)))
            {
                return false;
            }

            return !MutableExtensions.Contains(Path.GetExtension(normalized));
        }

        private static readonly HashSet<string> MutableDirectoryNames = new(
            new[]
            {
                "Cache", "Caches", "Logs", "Log", "Temp", "Temporary",
                "Save", "Saves", "Saved", "UserData", "PersistentData",
                "Crash", "Crashes"
            },
            StringComparer.OrdinalIgnoreCase);

        private static readonly string[] MutableNameFragments =
        {
            "config", "setting", "account", "login", "session", "save",
            "preference", "userdata"
        };

        private static readonly HashSet<string> MutableExtensions = new(
            new[]
            {
                ".ini", ".cfg", ".config", ".json", ".xml", ".log", ".tmp",
                ".lock", ".db", ".sqlite", ".sqlite3", ".info"
            },
            StringComparer.OrdinalIgnoreCase);

        private static async Task<(RuntimeMarker Marker, ReconcileCounters Counters)>
            BuildFreshAsync(
                SharedRootResolution resolution,
                string runtimePath,
                ServerGameManifest baseManifest,
                ServerGameManifest targetManifest,
                ServerPayloadState payloadState,
                Action<string> onProgress,
                CancellationToken cancellationToken)
        {
            var parent = Path.GetDirectoryName(runtimePath)!;
            Directory.CreateDirectory(parent);
            var staging = Path.Combine(parent, StagingDirectoryName + "-" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(staging);
                var result = await ReconcileAsync(
                        resolution, staging, oldMarker: null,
                        baseManifest, targetManifest, payloadState,
                        onProgress,
                        cancellationToken)
                    .ConfigureAwait(false);

                Directory.Move(staging, runtimePath);
                return result;
            }
            catch
            {
                if (Directory.Exists(staging))
                    DeleteInternalDirectory(staging, parent);
                throw;
            }
        }

        private static async Task<(RuntimeMarker Marker, ReconcileCounters Counters)>
            ReconcileAsync(
                SharedRootResolution resolution,
                string runtimePath,
                RuntimeMarker oldMarker,
                ServerGameManifest baseManifest,
                ServerGameManifest targetManifest,
                ServerPayloadState payloadState,
                Action<string> onProgress,
                CancellationToken cancellationToken)
        {
            Directory.CreateDirectory(runtimePath);
            var plan = BuildPlan(
                resolution.Target, baseManifest, targetManifest);
            if (plan.LinkedFileCount == 0)
                throw new InvalidDataException(
                    "两个渠道 Manifest 中没有可安全复用的公共资源。");

            var plannedFiles = plan.Files.Where(file =>
                !IsPersistentPath(file.TargetFile.RelativePath)).ToArray();
            var progressKey = oldMarker == null
                ? "App.LinkedRuntime.Progress.Creating"
                : "App.LinkedRuntime.Progress.Updating";
            var progressFallback = oldMarker == null
                ? "正在创建共享运行环境：{0}/{1}（{2}%）"
                : "正在更新共享运行环境：{0}/{1}（{2}%）";
            ReportRuntimeFileProgress(
                onProgress, progressKey, progressFallback,
                completedFiles: 0, plannedFiles.Length);

            var oldFiles = (oldMarker?.Files ?? new List<RuntimeFileRecord>())
                .ToDictionary(
                    file => NormalizeRelativePath(file.RelativePath),
                    StringComparer.OrdinalIgnoreCase);
            var counters = new ReconcileCounters();
            // Retired entries may have been replaced by the channel itself.
            // Drop their records without deleting unowned content.

            var records = new List<RuntimeFileRecord>(plannedFiles.Length);
            for (var index = 0; index < plannedFiles.Length; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var planned = plannedFiles[index];
                var targetFile = planned.TargetFile;
                var relativePath = NormalizeRelativePath(targetFile.RelativePath);
                var runtimeFile = SafeCombine(runtimePath, relativePath);
                oldFiles.TryGetValue(relativePath, out var oldRecord);
                var actualStorageKind = ResolveStorageKindForSource(
                    resolution.RootPath, planned);
                var managed = ServerPayloadDeployment.IsManagedPath(
                    resolution.Target.Family, relativePath);
                var reuse = !managed && actualStorageKind == LinkedRuntimeStorageKind.Independent &&
                    CanReuseIndependentFile(runtimeFile, oldRecord, targetFile);
                var sourceMatches = false;
                if (!managed && !reuse && ManifestFilesEqual(planned.BaseFile, targetFile))
                {
                    var source = SafeCombine(resolution.RootPath, planned.BaseFile.RelativePath);
                    sourceMatches = IsUsableManifestSource(source, planned.BaseFile) &&
                        await MatchesContentAsync(source, targetFile.Size, targetFile.Md5,
                            File.Exists(runtimeFile) && IsSameFile(source, runtimeFile)
                                ? oldRecord : null, FullVerification, cancellationToken)
                            .ConfigureAwait(false);
                }
                if (!sourceMatches)
                    actualStorageKind = LinkedRuntimeStorageKind.Independent;

                if (actualStorageKind == LinkedRuntimeStorageKind.HardLink)
                {
                    var sourceFile = SafeCombine(
                        resolution.RootPath, planned.BaseFile.RelativePath);
                    ValidateSourceFile(sourceFile, planned.BaseFile);
                    var exists = File.Exists(runtimeFile);
                    if (exists && IsSameFile(sourceFile, runtimeFile))
                    {
                        counters.Skipped++;
                    }
                    else
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(runtimeFile)!);
                        ReplaceHardLinkAtomic(runtimeFile, sourceFile,
                            preserveExisting: oldRecord == null);
                        if (exists) counters.ReplacedLinks++;
                        else counters.MissingLinks++;
                        counters.Changed++;
                    }
                }
                else if (managed)
                {
                    // UpdateIfOutdatedAsync already downloaded and verified the
                    // authoritative channel payload. DeployProfileAsync below
                    // replaces the complete managed set transactionally, so
                    // downloading the same SDK/config file here would duplicate
                    // network and disk I/O.
                    counters.Changed++;
                }
                else if (reuse)
                {
                    counters.Skipped++;
                }
                else
                {
                    var copiedFromSharedRoot = false;
                    if (planned.BaseFile != null &&
                        ManifestFilesEqual(planned.BaseFile, targetFile))
                    {
                        var sourceFile = SafeCombine(
                            resolution.RootPath, planned.BaseFile.RelativePath);
                        if (sourceMatches)
                        {
                            await CopyFileAtomicAsync(
                                    sourceFile, runtimeFile, cancellationToken,
                                    preserveExisting: oldRecord == null)
                                .ConfigureAwait(false);
                            copiedFromSharedRoot = true;
                        }
                        else
                        {
                            // This file is deliberately independent (for
                            // example a root-level DLL). A traditional server
                            // switch may leave a channel-specific version in
                            // Shared Root even when both game manifests list
                            // the same target content. Do not abort the whole
                            // runtime: obtain the authoritative target object
                            // from its manifest instead.
                            counters.SourceFallbackDownloads++;
                        }
                    }

                    if (!copiedFromSharedRoot)
                    {
                        await DownloadFileAtomicAsync(
                                targetManifest, targetFile, runtimeFile,
                                cancellationToken, preserveExisting: oldRecord == null)
                            .ConfigureAwait(false);
                    }
                    counters.Changed++;
                }

                var record = CreateRecord(planned, runtimeFile, actualStorageKind);
                record.ContentVerified = reuse || actualStorageKind == LinkedRuntimeStorageKind.HardLink;
                records.Add(record);
                ReportRuntimeFileProgress(
                    onProgress, progressKey, progressFallback,
                    index + 1, plannedFiles.Length);
            }

            onProgress?.Invoke(Localizer.GetRequiredString("App.LinkedRuntime.Progress.Finalizing"));


            WriteBytesAtomic(
                Path.Combine(runtimePath, "game_files"),
                targetManifest.EncryptedManifest);
            await ServerPayloadUpdater.UsePayloadDirectoryAsync(
                    resolution.Target.IconName,
                    async payloadDirectory =>
                    {
                        if (string.IsNullOrWhiteSpace(payloadDirectory) ||
                            !Directory.Exists(payloadDirectory))
                        {
                            throw new FileNotFoundException(
                                "Linked Runtime 缺少目标渠道切服资源文件。");
                        }

                        ServerPayloadDeployment.ValidateEndfieldVersion(
                            resolution.Target.PayloadProfile, targetManifest.Version,
                            ServerPayloadUpdater.GetState(resolution.Target.IconName));
                        await ServerPayloadDeployment.DeployProfileAsync(
                                resolution.Target.PayloadProfile,
                                payloadDirectory,
                                runtimePath,
                                preferHardLink: false)
                            .ConfigureAwait(false);
                        return true;
                    },
                    cancellationToken)
                .ConfigureAwait(false);

            var marker = new RuntimeMarker
            {
                SchemaVersion = MarkerSchemaVersion,
                GameId = resolution.GameId,
                SharedRootPath = resolution.RootPath,
                SharedRootId = SharedRootManager.GetSharedRootId(
                    resolution.GameId, resolution.RootPath),
                CompatibilityGroup = resolution.Target.ClientCompatibilityGroup,
                BaseChannel = resolution.Base.Channel,
                TargetChannel = resolution.Target.Channel,
                BaseVersion = baseManifest.Version,
                TargetVersion = targetManifest.Version,
                BaseManifestSha256 = baseManifest.ManifestSha256,
                TargetManifestSha256 = targetManifest.ManifestSha256,
                PayloadManifestSha256 = payloadState?.ManifestSha256 ?? "",
                UpdatedAtUtc = DateTimeOffset.UtcNow,
                Files = records
            };
            if (oldMarker != null)
                records.AddRange(oldMarker.Files.Where(file => file.IsAuxiliary));
            var auxiliary = await ReconcileArknightsPersistentResourcesAsync(
                resolution, runtimePath, marker, cancellationToken).ConfigureAwait(false);
            counters.Changed += auxiliary.Changed;
            counters.AuxiliarySkipped = auxiliary.AuxiliarySkipped;
            counters.PersistentMetadataSeeded = auxiliary.PersistentMetadataSeeded;
            WriteMarkerAtomic(runtimePath, marker);
            return (marker, counters);
        }

        private static async Task<ReconcileCounters>
            ReconcileArknightsPersistentResourcesAsync(
                SharedRootResolution resolution,
                string runtimePath,
                RuntimeMarker marker,
                CancellationToken cancellationToken)
        {
            var counters = new ReconcileCounters();
            if (resolution?.Target?.Family != GameFamily.Arknights ||
                marker?.Files == null)
            {
                return counters;
            }

            return await RepairPersistentResourcesAsync(
                resolution.RootPath, runtimePath, marker, false, FullVerification,
                cancellationToken).ConfigureAwait(false);
        }

        internal static bool IsDualLaunch(SharedRootResolution resolution,
            bool allowDualLaunch, Func<string, bool> isRunning)
        {
            if (resolution.Base == null || resolution.Target == null ||
                resolution.Mode != SharedRootMode.Shared) return false;

            var running = 0;
            foreach (var channel in resolution.ConfiguredChannels.Append(resolution.Base)
                         .Append(resolution.Target).DistinctBy(c => c.Channel, StringComparer.OrdinalIgnoreCase))
            {
                var directory = string.Equals(channel.Channel, resolution.Base.Channel,
                    StringComparison.OrdinalIgnoreCase) ? resolution.RootPath :
                    GetRuntimePath(resolution.GameId, resolution.RootPath, channel.Channel);
                if (!isRunning(directory)) continue;
                if (string.Equals(channel.Channel, resolution.Target.Channel,
                        StringComparison.OrdinalIgnoreCase) || ++running > 1)
                    throw new InvalidOperationException(
                        Localizer.GetRequiredString("App.Game.CloseClientBeforeSwitch"));
            }
            if (running == 0) return false;
            if (!allowDualLaunch)
                throw new InvalidOperationException(
                    Localizer.GetRequiredString("App.Game.DualLaunchDisabled"));
            return true;
        }

        internal static async Task IsolateChannelResourcesAsync(SharedRootResolution resolution)
        {
            var channels = resolution.ConfiguredChannels.Select(channel => channel.Channel)
                .Concat(resolution.State?.LinkedRuntimes?.Select(item => item.Channel) ??
                    Array.Empty<string>()).Distinct(StringComparer.OrdinalIgnoreCase);
            foreach (var channel in channels)
            {
                if (GameChannelCatalog.GetByGameAndChannel(resolution.GameId, channel) == null)
                    continue;
                var path = GetRuntimePath(resolution.GameId, resolution.RootPath, channel);
                var running = GameLauncher.IsGameRunningFromDirectory(path, isEndfield: false);
                var links = await IsolatePersistentFilesAsync(path, running, CancellationToken.None)
                    .ConfigureAwait(false);
                if (running && links > 0)
                    throw new InvalidOperationException(
                        Localizer.GetRequiredString("App.Game.CloseClientBeforeSwitch"));
            }
        }

        internal static async Task<string> PreviewRepairAsync(SharedRootResolution resolution)
        {
            var runtimePath = GetRuntimePath(resolution.GameId, resolution.RootPath,
                resolution.Target.Channel);
            var marker = TryReadMarker(runtimePath);
            var valid = MarkerMatchesRuntimeIdentity(marker, resolution) &&
                        HasValidMarkerFileList(marker, runtimePath);
            if (!valid) marker = new RuntimeMarker();
            var changes = resolution.Target.Family == GameFamily.Arknights
                ? (await RepairPersistentResourcesAsync(resolution.RootPath, runtimePath,
                    marker, true, FullVerification, CancellationToken.None).ConfigureAwait(false)).Changed
                : 0;
            marker.Files.RemoveAll(file => file.IsAuxiliary);
            var health = valid ? await InspectHealthAsync(runtimePath, resolution.RootPath,
                marker, null, CancellationToken.None).ConfigureAwait(false) : LinkedRuntimeHealth.Invalid;
            return $"预演完成，未启动游戏。热更新操作 {changes} 项，基础文件" +
                   (health == LinkedRuntimeHealth.Healthy ? "校验通过。" : "需重新核对远程清单。");
        }

        internal static bool FullVerification =>
            Environment.GetEnvironmentVariable("XEL_LINKED_FULL_VERIFY") == "1";

        private static bool IsPersistentPath(string path) =>
            NormalizeRelativePath(path).StartsWith("Arknights_Data/PersistentData/",
                StringComparison.OrdinalIgnoreCase);

        private static int ResourceVersion(ArknightsResourceManifest manifest)
        {
            var value = manifest?.ManifestVersion?.TrimStart('V', 'v');
            return int.TryParse(value, System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out var version)
                ? version : -1;
        }

        internal static async Task<int> IsolatePersistentFilesAsync(
            string runtimePath, bool dryRun, CancellationToken cancellationToken)
        {
            var root = SafeCombine(runtimePath, "Arknights_Data/PersistentData");
            if (!Directory.Exists(root)) return 0;
            var count = 0;
            var directories = new Stack<string>();
            directories.Push(root);
            while (directories.TryPop(out var directory))
            {
                RejectReparsePoints(directory);
                foreach (var entry in Directory.EnumerateFileSystemEntries(directory))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var attributes = File.GetAttributes(entry);
                    if ((attributes & FileAttributes.ReparsePoint) != 0)
                        throw new IOException($"无法安全隔离重解析点：{entry}");
                    if ((attributes & FileAttributes.Directory) != 0)
                    {
                        directories.Push(entry);
                        continue;
                    }
                    if (!WindowsHardLink.HasMultipleLinks(entry)) continue;
                    if (!dryRun)
                        await CopyFileAtomicAsync(entry, entry, cancellationToken)
                            .ConfigureAwait(false);
                    count++;
                }
            }
            return count;
        }

        private static void RejectReparsePoints(string path)
        {
            for (var current = path; current != null; current = Path.GetDirectoryName(current))
                if ((Directory.Exists(current) || File.Exists(current)) &&
                    File.GetAttributes(current).HasFlag(FileAttributes.ReparsePoint))
                    throw new IOException($"资源路径包含重解析点：{current}");
        }

        internal static async Task<ReconcileCounters> RepairPersistentResourcesAsync(
            string sharedRootPath, string runtimePath, RuntimeMarker marker,
            bool dryRun, bool fullVerification, CancellationToken cancellationToken)
        {
            var counters = new ReconcileCounters();
            var source = SafeCombine(sharedRootPath, ArknightsPersistentBundlesPath);
            var target = SafeCombine(runtimePath, ArknightsPersistentBundlesPath);
            RejectReparsePoints(source);
            RejectReparsePoints(target);
            var list = ArknightsPersistentResourceListName;
            var hot = ArknightsHotUpdateListName;
            ArknightsResourceManifest Read(string root, string name)
            {
                var path = SafeCombine(root, name);
                RejectReparsePoints(path);
                if (!File.Exists(path)) return null;
                return ReadArknightsResourceManifest(path, name == hot ? 50_000 : 10_000)
                    ?? throw new InvalidDataException($"资源清单无效，请校验游戏：{path}");
            }

            cancellationToken.ThrowIfCancellationRequested();
            var local = Read(target, list);
            var remote = Read(source, list);
            var localHot = Read(target, hot);
            var localVersion = ResourceVersion(local ?? localHot);
            var sourceHot = local == null || localHot == null ||
                            ResourceVersion(remote) > localVersion ? Read(source, hot) : null;
            var resume = local == null && localHot != null &&
                         localHot.FileMd5 == sourceHot?.FileMd5 && remote != null;
            var upgrade = (local == null && localHot == null) || resume ||
                (localVersion >= 0 && ResourceVersion(remote) > localVersion &&
                 ResourceVersion(remote) >= ResourceVersion(localHot));
            var desired = upgrade ? remote : local;
            var restoreHot = !upgrade && localHot == null && local != null &&
                             local.FileMd5 == remote?.FileMd5;
            var update = upgrade || restoreHot ? sourceHot : localHot;
            if (desired == null && localHot == null && remote == null && sourceHot == null)
            {
                counters.Changed = await IsolatePersistentFilesAsync(
                    runtimePath, dryRun, cancellationToken).ConfigureAwait(false);
                marker.Files.RemoveAll(file => file.IsAuxiliary);
                return counters;
            }
            if (desired == null || desired.AbInfos.Count == 0 || update == null ||
                (ResourceVersion(update) >= 0 && ResourceVersion(desired) >= 0 &&
                 ResourceVersion(update) != ResourceVersion(desired)))
                throw new InvalidDataException($"热更新清单缺失或版本不一致，请校验游戏：{target}");

            var entries = new Dictionary<string, ArknightsResourceEntry>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in desired.AbInfos)
            {
                var name = NormalizeInternalResourceName(entry?.Name);
                if (!IsValidInternalResourceEntry(entry) || name.Length == 0)
                    throw new InvalidDataException($"热更新清单条目无效：{entry?.Name}，大小 {entry?.AbSize}，校验值 {entry?.Md5}");
                if (!entries.TryAdd(name, entry))
                    throw new InvalidDataException($"热更新清单包含重复文件：{name}");
            }
            var pendingAnonymous = entries.Where(pair => IsAnonymousResource(pair.Value))
                .Select(pair => pair.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var index = NormalizeInternalResourceName(desired.ManifestName);
            foreach (var entry in update.AbInfos)
            {
                var name = NormalizeInternalResourceName(entry?.Name);
                if (name.Length == 0) continue;
                if (name.Equals(index, StringComparison.OrdinalIgnoreCase) &&
                    IsValidInternalResourceEntry(entry))
                    entries.TryAdd(name, entry);
                if (entries.TryGetValue(name, out var expected) &&
                    (expected.AbSize != entry.AbSize ||
                     IsAnonymousResource(expected) != IsAnonymousResource(entry) ||
                     !string.Equals(expected.Md5, entry.Md5, StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidDataException($"热更新清单校验值冲突：{name}");
                pendingAnonymous.Remove(name);
            }

            if (pendingAnonymous.Count > 0)
                throw new InvalidDataException($"热更新清单缺少匿名资源的对应记录：{pendingAnonymous.First()}");
            if (index.Length > 0 && !entries.ContainsKey(index))
                throw new InvalidDataException($"缺少资源索引校验信息：{index}");

            var previous = local?.AbInfos.Where(IsValidInternalResourceEntry)
                .Select(e => NormalizeInternalResourceName(e.Name))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var old = marker.Files.Where(f => f.IsAuxiliary)
                .ToDictionary(f => f.RelativePath, StringComparer.OrdinalIgnoreCase);
            var records = new List<RuntimeFileRecord>();
            var copies = new List<(string Source, string Target, RuntimeFileRecord Record)>();
            foreach (var (name, entry) in entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (name.Equals(list, StringComparison.OrdinalIgnoreCase) ||
                    name.Equals(hot, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"热更新资源与清单重名：{name}");
                var path = SafeCombine(target, name);
                RejectReparsePoints(path);
                var relative = $"{ArknightsPersistentBundlesPath}/{name}";
                var record = new RuntimeFileRecord
                {
                    RelativePath = relative, Size = entry.AbSize, Md5 = entry.Md5,
                    StorageKind = LinkedRuntimeStorageKind.Independent, IsAuxiliary = true
                };
                records.Add(record);
                old.TryGetValue(relative, out var cached);
                if (IsAnonymousResource(entry))
                {
                    // Bind the locally measured digest to this manifest generation.
                    // Never accept a changed file as a new baseline on a cache hit.
                    record.ResourceIdentity = $"{desired.ManifestVersion}/{desired.ManifestName}/{entry.Md5}";
                    if (cached?.ContentVerified == true && cached.Size == record.Size &&
                        cached.ResourceIdentity == record.ResourceIdentity && IsHexHash(cached.Md5, 32))
                    {
                        record.Md5 = cached.Md5;
                    }
                    else
                    {
                        var baseline = upgrade ? SafeCombine(source, name) : path;
                        if (!upgrade && !File.Exists(path) && remote?.FileMd5 == desired.FileMd5)
                            baseline = SafeCombine(source, name);
                        RejectReparsePoints(baseline);
                        if (!File.Exists(baseline) || new FileInfo(baseline).Length != record.Size)
                            throw new InvalidDataException($"缺少对应版本的匿名资源或大小不符：{baseline}");
                        record.Md5 = await ComputeFileMd5Async(baseline, cancellationToken)
                            .ConfigureAwait(false);
                        if (!upgrade && File.Exists(path))
                        {
                            counters.AuxiliarySkipped++;
                            continue;
                        }
                    }
                }
                if (await MatchesContentAsync(path, record.Size, record.Md5,
                        AuxiliaryRecordMatches(cached, record) ? cached : null,
                        fullVerification, cancellationToken).ConfigureAwait(false))
                {
                    counters.AuxiliarySkipped++;
                    continue;
                }
                if (upgrade && File.Exists(path) && previous?.Contains(name) != true &&
                    !name.Equals(local?.ManifestName, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"渠道存在同名独有文件，已保留并停止同步：{path}");
                var from = SafeCombine(source, name);
                RejectReparsePoints(from);
                if (!await MatchesContentAsync(from, record.Size, record.Md5,
                        null, true, cancellationToken).ConfigureAwait(false))
                    throw new InvalidDataException($"没有与渠道清单匹配的资源，请先修复游戏：{relative}");
                copies.Add((from, path, record));
            }

            // Preflight the entire set before changing any channel file. Commit
            // the persistent list last so an interrupted upgrade is retryable.
            counters.Changed = await IsolatePersistentFilesAsync(
                runtimePath, dryRun, cancellationToken).ConfigureAwait(false);
            counters.Changed += copies.Count;
            var seedHot = (upgrade || restoreHot) && update.FileMd5 != localHot?.FileMd5;
            if (seedHot) counters.Changed++;
            if (upgrade) counters.Changed++;
            if (dryRun) return counters;
            foreach (var copy in copies)
                await CopyFileAtomicAsync(copy.Source, copy.Target, cancellationToken,
                    copy.Record.Md5, preserveExisting: true).ConfigureAwait(false);
            if (seedHot || upgrade)
                await SeedArknightsPersistentMetadataAsync(source, target, counters,
                    seedHot ? update.FileMd5 : null, upgrade ? desired.FileMd5 : null,
                    cancellationToken).ConfigureAwait(false);

            foreach (var record in records)
            {
                record.LastWriteTimeUtcTicks = File.GetLastWriteTimeUtc(
                    SafeCombine(runtimePath, record.RelativePath)).Ticks;
                record.ContentVerified = true;
            }
            marker.Files.RemoveAll(file => file.IsAuxiliary);
            marker.Files.AddRange(records);
            return counters;
        }

        private static bool AuxiliaryRecordMatches(RuntimeFileRecord cached, RuntimeFileRecord desired) =>
            cached?.IsAuxiliary == true && cached.StorageKind == LinkedRuntimeStorageKind.Independent &&
            cached.Size == desired.Size &&
            string.Equals(cached.Md5, desired.Md5, StringComparison.OrdinalIgnoreCase);

        private static async Task SeedArknightsPersistentMetadataAsync(
            string source, string target, ReconcileCounters counters,
            string hotMd5, string listMd5, CancellationToken cancellationToken)
        {
            foreach (var (name, md5) in new[] { (ArknightsHotUpdateListName, hotMd5),
                         (ArknightsPersistentResourceListName, listMd5) })
            {
                if (md5 == null) continue;
                await CopyFileAtomicAsync(SafeCombine(source, name), SafeCombine(target, name),
                    cancellationToken, md5, preserveExisting: true).ConfigureAwait(false);
                counters.PersistentMetadataSeeded++;
            }
        }

        private static void LogPersistentResourceResult(
            SharedRootResolution resolution,
            ReconcileCounters counters)
        {
            LogHelper.Log(
                $"Linked Runtime persistent resources synchronized: " +
                $"GameId={resolution.GameId} | " +
                $"SharedRoot={resolution.RootPath} | " +
                $"BaseChannel={resolution.Base.Channel} | " +
                $"TargetChannel={resolution.Target.Channel} | " +
                $"Linked={counters.AuxiliaryLinked} | " +
                $"Skipped={counters.AuxiliarySkipped} | " +
                $"Removed={counters.Removed} | " +
                $"MetadataSeeded={counters.PersistentMetadataSeeded}");
        }

        private static RuntimeFileRecord CreateRecord(
            LinkedRuntimePlanEntry planned,
            string runtimeFile,
            LinkedRuntimeStorageKind storageKind)
        {
            return new RuntimeFileRecord
            {
                RelativePath = NormalizeRelativePath(
                    planned.TargetFile.RelativePath),
                Size = planned.TargetFile.Size,
                Md5 = planned.TargetFile.Md5,
                SourceSize = planned.BaseFile?.Size ?? -1,
                SourceMd5 = planned.BaseFile?.Md5 ?? "",
                StorageKind = storageKind,
                IsAuxiliary = planned.IsAuxiliary,
                LastWriteTimeUtcTicks = File.Exists(runtimeFile)
                    ? File.GetLastWriteTimeUtc(runtimeFile).Ticks
                    : 0
            };
        }

        internal static async Task<LinkedRuntimeHealth> InspectHealthAsync(
            string runtimePath,
            string sharedRootPath,
            RuntimeMarker marker,
            Action<string> onProgress,
            CancellationToken cancellationToken,
            ReconcileCounters repair = null,
            Func<string, int, long, long, bool> confirmCreation = null)
        {
            LinkedRuntimeHealth Invalid(string reason)
            {
                if (repair != null) repair.FailureReason = reason;
                return LinkedRuntimeHealth.Invalid;
            }

            var gameFilesPath = Path.Combine(runtimePath, "game_files");
            if (marker == null || !Directory.Exists(runtimePath) ||
                !File.Exists(gameFilesPath) ||
                !await HasExpectedSha256Async(
                        gameFilesPath,
                        marker.TargetManifestSha256,
                        cancellationToken)
                    .ConfigureAwait(false))
            {
                return Invalid("Missing runtime or invalid game_files");
            }

            var definition = GameChannelCatalog.GetByGameAndChannel(
                marker.GameId, marker.TargetChannel);
            var executableName = definition?.Family == GameFamily.Endfield
                ? "Endfield.exe"
                : "Arknights.exe";
            if (definition == null ||
                !File.Exists(Path.Combine(runtimePath, executableName)))
            {
                return Invalid($"Missing channel or executable: {executableName}");
            }

            var requiredContentPaths = new HashSet<string>(
                definition.PayloadProfile?.RequiredFiles
                    .Select(NormalizeRelativePath) ??
                Array.Empty<string>(),
                StringComparer.OrdinalIgnoreCase);
            requiredContentPaths.Add(NormalizeRelativePath(executableName));
            requiredContentPaths.Add("config.ini");
            var recordedPaths = new HashSet<string>(
                marker.Files.Select(file =>
                    NormalizeRelativePath(file.RelativePath)),
                StringComparer.OrdinalIgnoreCase);
            if (requiredContentPaths.Any(path => !recordedPaths.Contains(path)))
                return Invalid("Incomplete required file list");

            var degraded = false;
            const string progressKey = "App.LinkedRuntime.Progress.Verifying";
            const string progressFallback =
                "正在校验共享运行环境：{0}/{1}（{2}%）";
            ReportRuntimeFileProgress(
                onProgress, progressKey, progressFallback,
                completedFiles: 0, marker.Files.Count);
            for (var index = 0; index < marker.Files.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var record = marker.Files[index];
                var runtimeFile = SafeCombine(runtimePath, record.RelativePath);
                if (record.StorageKind == LinkedRuntimeStorageKind.HardLink &&
                    !IsSafeSharedPath(definition, record.RelativePath))
                    return Invalid($"Unsafe link: {record.RelativePath}");

                // Only the launch path with a current marker may restore a missing
                // immutable link. Preview and post-build verification stay read-only.
                if (!File.Exists(runtimeFile))
                {
                    if (repair == null || record.StorageKind != LinkedRuntimeStorageKind.HardLink ||
                        record.IsAuxiliary || record.SourceSize != record.Size ||
                        !string.Equals(record.SourceMd5, record.Md5, StringComparison.OrdinalIgnoreCase) ||
                        NormalizeInternalResourceName(record.RelativePath) != NormalizeRelativePath(record.RelativePath))
                        return Invalid($"Missing file: {record.RelativePath}");

                    var source = SafeCombine(sharedRootPath, record.RelativePath);
                    RejectReparsePoints(source);
                    RejectReparsePoints(runtimeFile);
                    if (!await MatchesContentAsync(source, record.Size, record.Md5,
                            null, true, cancellationToken).ConfigureAwait(false))
                        return Invalid($"Missing link and invalid source: {record.RelativePath}");
                    if (confirmCreation != null && repair.RestoredLinks == 0)
                    {
                        var missing = marker.Files.Skip(index).Where(item =>
                            !item.IsAuxiliary && item.StorageKind == LinkedRuntimeStorageKind.HardLink &&
                            !File.Exists(SafeCombine(runtimePath, item.RelativePath))).ToArray();
                        if (!confirmCreation(runtimePath, missing.Length, missing.Sum(item => item.Size), 0))
                            throw new OperationCanceledException();
                    }
                    cancellationToken.ThrowIfCancellationRequested();
                    Directory.CreateDirectory(Path.GetDirectoryName(runtimeFile)!);
                    if (!WindowsHardLink.TryCreate(runtimeFile, source, out var error))
                        throw new IOException($"无法补建硬链接：{runtimeFile}", new Win32Exception(error));
                    repair.RestoredLinks++;
                }
                else if (!await MatchesContentAsync(runtimeFile, record.Size, record.Md5,
                        record, FullVerification && !record.IsAuxiliary, cancellationToken)
                        .ConfigureAwait(false))
                {
                    record.ContentVerified = false;
                    return Invalid($"Size or MD5 mismatch: {record.RelativePath}");
                }
                record.LastWriteTimeUtcTicks = File.GetLastWriteTimeUtc(runtimeFile).Ticks;
                record.ContentVerified = true;
                if (record.StorageKind == LinkedRuntimeStorageKind.HardLink &&
                    !IsSameFile(SafeCombine(sharedRootPath, record.RelativePath), runtimeFile))
                    degraded = true;
                ReportRuntimeFileProgress(
                    onProgress, progressKey, progressFallback,
                    index + 1, marker.Files.Count);
            }

            return degraded
                ? LinkedRuntimeHealth.Degraded
                : LinkedRuntimeHealth.Healthy;
        }

        private static bool CanUseMarkerWithoutRemoteManifest(
            RuntimeMarker marker,
            LinkedRuntimeMetadata metadata,
            SharedRootResolution resolution,
            ServerPayloadState payloadState,
            string localBaseVersion)
        {
            if (!MarkerMatchesIdentity(marker, resolution) ||
                !Directory.Exists(GetRuntimePath(
                    resolution.GameId,
                    resolution.RootPath,
                    resolution.Target.Channel)) ||
                metadata?.IsStale == true)
            {
                return false;
            }

            return string.Equals(marker.BaseVersion, localBaseVersion,
                       StringComparison.OrdinalIgnoreCase) &&
                   string.Equals(marker.PayloadManifestSha256,
                       payloadState?.ManifestSha256 ?? "",
                       StringComparison.OrdinalIgnoreCase);
        }

        private static bool MarkerMatchesIdentity(
            RuntimeMarker marker,
            SharedRootResolution resolution) =>
            MarkerMatchesRuntimeIdentity(marker, resolution) &&
            string.Equals(marker.BaseChannel, resolution.Base?.Channel,
                StringComparison.OrdinalIgnoreCase);

        private static bool MarkerMatchesRuntimeIdentity(
            RuntimeMarker marker,
            SharedRootResolution resolution) =>
            MarkerMatchesSharedRoot(marker, resolution) &&
            string.Equals(marker.TargetChannel, resolution.Target?.Channel,
                StringComparison.OrdinalIgnoreCase) &&
            string.Equals(marker.CompatibilityGroup,
                resolution.Target?.ClientCompatibilityGroup,
                StringComparison.OrdinalIgnoreCase);

        private static bool MarkerMatchesSharedRoot(
            RuntimeMarker marker,
            SharedRootResolution resolution) =>
            marker != null && marker.SchemaVersion == MarkerSchemaVersion &&
            string.Equals(marker.GameId, resolution.GameId,
                StringComparison.OrdinalIgnoreCase) &&
            SharedRootManager.PathsEqual(
                marker.SharedRootPath, resolution.RootPath) &&
            string.Equals(marker.SharedRootId,
                SharedRootManager.GetSharedRootId(
                    resolution.GameId, resolution.RootPath),
                StringComparison.OrdinalIgnoreCase);

        private static RuntimeMarker TryReadMarker(string runtimePath)
        {
            try
            {
                var markerPath = Path.Combine(runtimePath, MarkerFileName);
                if (!File.Exists(markerPath)) return null;
                var marker = JsonSerializer.Deserialize<RuntimeMarker>(
                    File.ReadAllText(markerPath), MarkerJsonOptions);
                if (marker != null) marker.Files ??= new();
                return marker;
            }
            catch (Exception ex)
            {
                LogHelper.LogError(ex, "Linked Runtime marker read");
                return null;
            }
        }

        private static bool HasValidMarkerFileList(
            RuntimeMarker marker,
            string runtimePath)
        {
            if (marker?.Files == null || marker.Files.Count == 0 ||
                marker.Files.Count > 100_000 ||
                !IsHexHash(marker.BaseManifestSha256, 64) ||
                !IsHexHash(marker.TargetManifestSha256, 64))
            {
                return false;
            }

            var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var file in marker.Files)
            {
                if (file == null || file.Size < 0 ||
                    !IsHexHash(file.Md5, 32) ||
                    !Enum.IsDefined(
                        typeof(LinkedRuntimeStorageKind), file.StorageKind))
                {
                    return false;
                }
                if (file.StorageKind == LinkedRuntimeStorageKind.HardLink &&
                    (file.SourceSize != file.Size ||
                     !IsHexHash(file.SourceMd5, 32)))
                {
                    return false;
                }

                var normalized = NormalizeRelativePath(file.RelativePath);
                if (string.IsNullOrWhiteSpace(normalized) ||
                    !paths.Add(normalized))
                {
                    return false;
                }

                try
                {
                    _ = SafeCombine(runtimePath, normalized);
                }
                catch
                {
                    return false;
                }
            }

            return true;
        }

        private static void WriteMarkerAtomic(
            string runtimePath,
            RuntimeMarker marker)
        {
            var markerPath = Path.Combine(runtimePath, MarkerFileName);
            var tempPath = markerPath + ".tmp-" + Guid.NewGuid().ToString("N");
            File.WriteAllText(
                tempPath,
                JsonSerializer.Serialize(marker, MarkerJsonOptions));
            File.Move(tempPath, markerPath, overwrite: true);
        }

        private static void PersistRuntimeMetadata(
            SharedRootResolution resolution,
            RuntimeMarker marker,
            LinkedRuntimeResult result,
            ServerPayloadState payloadState,
            bool isStale)
        {
            ConfigHelper.Update(config =>
            {
                var state = SharedRootManager.FindState(
                    config, resolution.GameId, resolution.RootPath);
                if (state == null) return;
                state.LinkedRuntimes ??= new();
                var metadata = state.LinkedRuntimes.FirstOrDefault(item =>
                    string.Equals(item.Channel, resolution.Target.Channel,
                        StringComparison.OrdinalIgnoreCase));
                if (metadata == null)
                {
                    metadata = new LinkedRuntimeMetadata
                    {
                        Channel = resolution.Target.Channel
                    };
                    state.LinkedRuntimes.Add(metadata);
                }

                metadata.RuntimePath = result.RuntimePath;
                metadata.CompatibilityGroup =
                    resolution.Target.ClientCompatibilityGroup;
                metadata.BaseChannel = marker.BaseChannel;
                metadata.BaseManifestSha256 = marker.BaseManifestSha256;
                metadata.TargetManifestSha256 = marker.TargetManifestSha256;
                metadata.BaseVersion = marker.BaseVersion;
                metadata.TargetVersion = marker.TargetVersion;
                metadata.PayloadManifestSha256 =
                    payloadState?.ManifestSha256 ??
                    marker.PayloadManifestSha256;
                metadata.Health = result.Health.ToString();
                metadata.IsStale = isStale;
                metadata.LinkedFileCount = result.LinkedFileCount;
                metadata.IndependentFileCount = result.IndependentFileCount;
                metadata.SkippedFileCount = result.SkippedFileCount;
                metadata.UpdatedAtUtc = DateTimeOffset.UtcNow;
            });
        }

        private static void MarkRuntimeFailure(
            SharedRootResolution resolution,
            string runtimePath)
        {
            if (resolution?.State == null) return;
            try
            {
                ConfigHelper.Update(config =>
                {
                    var state = SharedRootManager.FindState(
                        config, resolution.GameId, resolution.RootPath);
                    if (state == null) return;
                    state.LinkedRuntimes ??= new();
                    var metadata = state.LinkedRuntimes.FirstOrDefault(item =>
                        string.Equals(item.Channel, resolution.Target.Channel,
                            StringComparison.OrdinalIgnoreCase));
                    if (metadata == null)
                    {
                        metadata = new LinkedRuntimeMetadata
                        {
                            Channel = resolution.Target.Channel,
                            RuntimePath = runtimePath
                        };
                        state.LinkedRuntimes.Add(metadata);
                    }
                    metadata.Health = "Invalid";
                    metadata.IsStale = true;
                    metadata.UpdatedAtUtc = DateTimeOffset.UtcNow;
                });
            }
            catch (Exception ex)
            {
                LogHelper.LogError(ex, "Linked Runtime failure metadata");
            }
        }

        private static LinkedRuntimeResult CreateResult(
            string runtimePath,
            LinkedRuntimeHealth health,
            RuntimeMarker marker,
            int skippedFileCount,
            bool reconciled) => new()
        {
            RuntimePath = runtimePath,
            Health = health,
            LinkedFileCount = marker.Files.Count(file =>
                file.StorageKind == LinkedRuntimeStorageKind.HardLink),
            IndependentFileCount = marker.Files.Count(file =>
                file.StorageKind == LinkedRuntimeStorageKind.Independent),
            SkippedFileCount = skippedFileCount,
            Reconciled = reconciled
        };

        private static void LogRuntimeResult(
            SharedRootResolution resolution,
            LinkedRuntimeResult result,
            string action)
        {
            LogHelper.Log(
                $"Linked Runtime {action}: GameId={resolution.GameId} | " +
                $"SharedRoot={resolution.RootPath} | BaseChannel={resolution.Base.Channel} | " +
                $"TargetChannel={resolution.Target.Channel} | " +
                $"CompatibilityGroup={resolution.Target.ClientCompatibilityGroup} | " +
                $"Runtime={result.RuntimePath} | Status={result.Health} | " +
                $"HardLinks={result.LinkedFileCount} | " +
                $"Independent={result.IndependentFileCount} | " +
                $"Skipped={result.SkippedFileCount}");
        }

        private static bool ManifestFilesEqual(
            ServerGameManifestFile left,
            ServerGameManifestFile right) =>
            left != null && right != null &&
            left.Size == right.Size &&
            string.Equals(left.Md5, right.Md5,
                StringComparison.OrdinalIgnoreCase);

        internal static async Task<bool> MatchesContentAsync(
            string path, long size, string md5, RuntimeFileRecord cached,
            bool fullVerification, CancellationToken cancellationToken)
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length != size ||
                info.Attributes.HasFlag(FileAttributes.ReparsePoint)) return false;
            if (!fullVerification && cached?.ContentVerified == true &&
                cached.Size == size && cached.LastWriteTimeUtcTicks != 0 &&
                cached.LastWriteTimeUtcTicks == info.LastWriteTimeUtc.Ticks &&
                string.Equals(cached.Md5, md5, StringComparison.OrdinalIgnoreCase))
                return true;
            return await HasExpectedMd5Async(path, md5, cancellationToken).ConfigureAwait(false);
        }

        private static bool CanReuseIndependentFile(
            string runtimeFile,
            RuntimeFileRecord oldRecord,
            ServerGameManifestFile targetFile)
        {
            if (oldRecord == null ||
                oldRecord.StorageKind != LinkedRuntimeStorageKind.Independent ||
                oldRecord.Size != targetFile.Size ||
                !string.Equals(oldRecord.Md5, targetFile.Md5,
                    StringComparison.OrdinalIgnoreCase) ||
                !File.Exists(runtimeFile))
            {
                return false;
            }

            var info = new FileInfo(runtimeFile);
            return !FullVerification && oldRecord.ContentVerified &&
                   info.Length == targetFile.Size && oldRecord.LastWriteTimeUtcTicks != 0 &&
                   info.LastWriteTimeUtc.Ticks == oldRecord.LastWriteTimeUtcTicks &&
                   !WindowsHardLink.HasMultipleLinks(runtimeFile);
        }

        private static void ReportRuntimeFileProgress(
            Action<string> onProgress,
            string resourceKey,
            string fallback,
            int completedFiles,
            int totalFiles)
        {
            if (onProgress == null) return;

            var total = Math.Max(0, totalFiles);
            var completed = Math.Clamp(completedFiles, 0, total);
            var percentage = total == 0
                ? 100
                : (int)((long)completed * 100 / total);
            if (completed > 1 && completed < total)
            {
                var previousPercentage =
                    (int)((long)(completed - 1) * 100 / total);
                if (percentage == previousPercentage) return;
            }

            var format = AntdUI.Localization.Get(resourceKey, fallback);
            onProgress(string.Format(
                format, completed, total, percentage));
        }

        private static void ValidateSourceFile(
            string sourcePath,
            ServerGameManifestFile manifestFile)
        {
            if (!IsUsableManifestSource(sourcePath, manifestFile))
            {
                throw new InvalidDataException(
                    $"Shared Root 文件缺失、大小错误或为重解析点：" +
                    manifestFile.RelativePath);
            }
        }

        internal static bool IsUsableManifestSource(
            string sourcePath,
            ServerGameManifestFile manifestFile)
        {
            if (string.IsNullOrWhiteSpace(sourcePath) || manifestFile == null)
                return false;

            try
            {
                var info = new FileInfo(sourcePath);
                return info.Exists &&
                       info.Length == manifestFile.Size &&
                       !info.Attributes.HasFlag(FileAttributes.ReparsePoint);
            }
            catch (IOException)
            {
                return false;
            }
            catch (UnauthorizedAccessException)
            {
                return false;
            }
        }

        internal static LinkedRuntimeStorageKind ResolveStorageKindForSource(
            string sharedRootPath,
            LinkedRuntimePlanEntry planned)
        {
            ArgumentNullException.ThrowIfNull(planned);
            if (planned.StorageKind != LinkedRuntimeStorageKind.HardLink)
                return planned.StorageKind;

            if (planned.BaseFile == null ||
                string.IsNullOrWhiteSpace(sharedRootPath))
            {
                return LinkedRuntimeStorageKind.Independent;
            }

            var sourceFile = SafeCombine(
                sharedRootPath, planned.BaseFile.RelativePath);
            return IsUsableManifestSource(sourceFile, planned.BaseFile)
                ? LinkedRuntimeStorageKind.HardLink
                : LinkedRuntimeStorageKind.Independent;
        }

        internal static void ReplaceHardLinkAtomic(
            string destinationPath, string sourcePath, bool preserveExisting)
        {
            var tempPath = destinationPath + ".link-" + Guid.NewGuid().ToString("N");
            if (!WindowsHardLink.TryCreate(tempPath, sourcePath, out var errorCode))
                throw new IOException($"无法建立硬链接，原文件已保留：{destinationPath}",
                    new Win32Exception(errorCode));
            try
            {
                CommitFile(tempPath, destinationPath, preserveExisting);
            }
            finally
            {
                DeleteFileIfExists(tempPath);
            }
        }

        private static void CommitFile(string tempPath, string destinationPath, bool preserveExisting)
        {
            if (preserveExisting && File.Exists(destinationPath))
                File.Replace(tempPath, destinationPath,
                    destinationPath + ".xel-backup-" + Guid.NewGuid().ToString("N"));
            else
                File.Move(tempPath, destinationPath, overwrite: !preserveExisting);
        }

        private static async Task CopyFileAtomicAsync(
            string sourcePath,
            string destinationPath,
            CancellationToken cancellationToken,
            string expectedMd5 = null, bool preserveExisting = false)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);
            var tempPath = destinationPath + ".copy-" + Guid.NewGuid().ToString("N");
            try
            {
                await using (var source = new FileStream(
                                 sourcePath, FileMode.Open, FileAccess.Read,
                                 FileShare.Read, 1024 * 1024,
                                 FileOptions.Asynchronous |
                                 FileOptions.SequentialScan))
                await using (var target = new FileStream(
                                 tempPath, FileMode.CreateNew, FileAccess.Write,
                                 FileShare.None, 1024 * 1024,
                                 FileOptions.Asynchronous |
                                 FileOptions.SequentialScan))
                {
                    await source.CopyToAsync(target, cancellationToken)
                        .ConfigureAwait(false);
                    await target.FlushAsync(cancellationToken)
                        .ConfigureAwait(false);
                }
                if (expectedMd5 != null &&
                    !await HasExpectedMd5Async(tempPath, expectedMd5, cancellationToken)
                        .ConfigureAwait(false))
                    throw new InvalidDataException($"复制期间资源已变化：{sourcePath}");
                cancellationToken.ThrowIfCancellationRequested();
                CommitFile(tempPath, destinationPath, preserveExisting);
            }
            finally
            {
                if (File.Exists(tempPath)) File.Delete(tempPath);
            }
        }

        private static async Task DownloadFileAtomicAsync(
            ServerGameManifest manifest,
            ServerGameManifestFile file,
            string destinationPath,
            CancellationToken cancellationToken, bool preserveExisting)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);
            var tempPath = destinationPath + ".new-" + Guid.NewGuid().ToString("N");
            try
            {
                await ServerPayloadUpdater.DownloadGameManifestFileAsync(
                        manifest, file, tempPath,
                        cancellationToken: cancellationToken)
                    .ConfigureAwait(false);
                CommitFile(tempPath, destinationPath, preserveExisting);
            }
            finally
            {
                if (File.Exists(tempPath)) File.Delete(tempPath);
            }
        }

        private static async Task<bool> HasExpectedMd5Async(
            string path,
            string expectedMd5,
            CancellationToken cancellationToken)
            => string.Equals(await ComputeFileMd5Async(path, cancellationToken)
                .ConfigureAwait(false), expectedMd5, StringComparison.OrdinalIgnoreCase);

        private static async Task<string> ComputeFileMd5Async(
            string path, CancellationToken cancellationToken)
        {
            await using var stream = new FileStream(
                path, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete,
                1024 * 1024,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            var hash = await MD5.HashDataAsync(stream, cancellationToken)
                .ConfigureAwait(false);
            return Convert.ToHexString(hash);
        }

        private static async Task<bool> HasExpectedSha256Async(
            string path,
            string expectedSha256,
            CancellationToken cancellationToken)
        {
            if (!IsHexHash(expectedSha256, 64)) return false;
            await using var stream = new FileStream(
                path, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete,
                1024 * 1024,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            var hash = await SHA256.HashDataAsync(stream, cancellationToken)
                .ConfigureAwait(false);
            return Convert.ToHexString(hash).Equals(
                expectedSha256, StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsHexHash(string value, int length) =>
            !string.IsNullOrWhiteSpace(value) && value.Length == length &&
            value.All(Uri.IsHexDigit);

        private static bool IsSameFile(string left, string right) =>
            WindowsHardLink.AreSameFile(left, right);

        private static void WriteBytesAtomic(string destinationPath, byte[] bytes)
        {
            if (bytes == null || bytes.Length == 0)
                throw new InvalidDataException("目标渠道 Manifest 为空。");
            Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);
            var tempPath = destinationPath + ".tmp-" + Guid.NewGuid().ToString("N");
            try
            {
                File.WriteAllBytes(tempPath, bytes);
                File.Move(tempPath, destinationPath, overwrite: true);
            }
            finally
            {
                if (File.Exists(tempPath)) File.Delete(tempPath);
            }
        }

        private static void DeleteFileIfExists(string path)
        {
            if (!File.Exists(path)) return;
            File.Delete(path);
        }

        private static void DeleteInternalDirectory(
            string path,
            string expectedParent)
        {
            var normalizedParent = SharedRootManager.NormalizeRootPath(
                expectedParent);
            var normalizedPath = SharedRootManager.NormalizeRootPath(path);
            var prefix = normalizedParent + Path.DirectorySeparatorChar;
            if (!normalizedPath.StartsWith(prefix,
                    StringComparison.OrdinalIgnoreCase) ||
                string.Equals(normalizedPath, normalizedParent,
                    StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    "Refusing to delete a directory outside Linked Runtime storage.");
            }

            DeleteDirectoryTree(normalizedPath);
        }

        private static void CleanupOrphanedTransactionDirectories(
            string runtimePath)
        {
            var runtimeParent = Path.GetDirectoryName(runtimePath);
            if (string.IsNullOrWhiteSpace(runtimeParent) ||
                !Directory.Exists(runtimeParent))
            {
                return;
            }

            // Older builds could leave a channel in .previous after a crash.
            // Never delete an orphan whose contents may belong to the game.
            var backup = Path.Combine(runtimeParent, PreviousDirectoryName);
            if (Directory.Exists(backup) && !Directory.Exists(runtimePath))
            {
                var marker = TryReadMarker(backup);
                if (marker != null && string.Equals(marker.TargetChannel,
                        Path.GetFileName(runtimePath), StringComparison.OrdinalIgnoreCase) &&
                    HasValidMarkerFileList(marker, backup))
                    Directory.Move(backup, runtimePath);
            }
        }

        private static void DeleteDirectoryTree(string path)
        {
            if (!Directory.Exists(path)) return;
            var attributes = File.GetAttributes(path);
            if (attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                Directory.Delete(path);
                return;
            }

            foreach (var file in Directory.EnumerateFiles(path))
                DeleteFileIfExists(file);
            foreach (var directory in Directory.EnumerateDirectories(path))
                DeleteDirectoryTree(directory);
            Directory.Delete(path);
        }

        private static string SafeCombine(string rootPath, string relativePath)
        {
            if (Path.IsPathRooted(relativePath))
                throw new InvalidDataException(
                    $"Runtime manifest contains rooted path: {relativePath}");
            var root = SharedRootManager.NormalizeRootPath(rootPath);
            var candidate = Path.GetFullPath(Path.Combine(
                root, relativePath.Replace('/', Path.DirectorySeparatorChar)));
            var prefix = root.EndsWith(Path.DirectorySeparatorChar)
                ? root
                : root + Path.DirectorySeparatorChar;
            if (!candidate.StartsWith(prefix,
                    StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException(
                    $"Runtime manifest path escapes root: {relativePath}");
            }
            return candidate;
        }

        private static string NormalizeRelativePath(string path) =>
            (path ?? "").Replace('\\', '/').TrimStart('/');

        private static string SanitizePathSegment(string value)
        {
            var invalid = Path.GetInvalidFileNameChars();
            var chars = (value ?? "Unknown")
                .Select(character => invalid.Contains(character)
                    ? '_'
                    : character)
                .ToArray();
            var result = new string(chars).Trim();
            return string.IsNullOrWhiteSpace(result) ? "Unknown" : result;
        }

        internal sealed class RuntimeMarker
        {
            public int SchemaVersion { get; set; }
            public string GameId { get; set; } = "";
            public string SharedRootPath { get; set; } = "";
            public string SharedRootId { get; set; } = "";
            public string CompatibilityGroup { get; set; } = "";
            public string BaseChannel { get; set; } = "";
            public string TargetChannel { get; set; } = "";
            public string BaseVersion { get; set; } = "";
            public string TargetVersion { get; set; } = "";
            public string BaseManifestSha256 { get; set; } = "";
            public string TargetManifestSha256 { get; set; } = "";
            public string PayloadManifestSha256 { get; set; } = "";
            public DateTimeOffset UpdatedAtUtc { get; set; }
            public List<RuntimeFileRecord> Files { get; set; } = new();
        }

        internal sealed class RuntimeFileRecord
        {
            public string RelativePath { get; set; } = "";
            public long Size { get; set; }
            public string Md5 { get; set; } = "";
            public long SourceSize { get; set; }
            public string SourceMd5 { get; set; } = "";
            public LinkedRuntimeStorageKind StorageKind { get; set; }
            public bool IsAuxiliary { get; set; }
            public bool ContentVerified { get; set; }
            public string ResourceIdentity { get; set; } = "";
            public long LastWriteTimeUtcTicks { get; set; }
        }

        private sealed class ArknightsResourceManifest
        {
            [System.Text.Json.Serialization.JsonIgnore]
            public string FileMd5 { get; set; } = "";
            public string ManifestVersion { get; set; } = "";
            public string ManifestName { get; set; } = "";
            public List<ArknightsResourceEntry> AbInfos { get; set; } = new();
        }

        private sealed class ArknightsResourceEntry
        {
            public int? Meta { get; set; }
            public string Hash { get; set; } = "";
            public string Name { get; set; } = "";
            public string Md5 { get; set; } = "";
            public long AbSize { get; set; }
        }

        internal sealed class ReconcileCounters
        {
            public int RestoredLinks { get; set; }
            public int MissingLinks { get; set; }
            public int ReplacedLinks { get; set; }
            public string FailureReason { get; set; }
            public int Changed { get; set; }
            public int Removed { get; set; }
            public int Skipped { get; set; }
            public int SourceFallbackDownloads { get; set; }
            public int AuxiliaryLinked { get; set; }
            public int AuxiliarySkipped { get; set; }
            public int PersistentMetadataSeeded { get; set; }
        }
    }
}
