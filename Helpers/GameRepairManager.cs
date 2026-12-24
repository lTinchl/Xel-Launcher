using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace XelLauncher.Helpers
{
    public static class GameRepairManager
    {
        private static readonly object SyncRoot = new();
        private sealed record Repair(IDisposable Lease, CancellationTokenSource Cancellation, TaskCompletionSource Finished);
        private static readonly Dictionary<string, Repair> RepairingPaths =
            new(StringComparer.OrdinalIgnoreCase);

        public static bool TryStart(string iconName, string installPath)
        {
            LinkedClientPolicy.ThrowIfSharedClient(iconName, installPath);
            if (!LinkedClientOperationCoordinator.TryAcquire(
                    iconName, installPath, out var operationLease))
            {
                return false;
            }

            var key = GetKey(installPath);
            lock (SyncRoot)
            {
                if (RepairingPaths.ContainsKey(key))
                {
                    operationLease.Dispose();
                    return false;
                }

                RepairingPaths[key] = new Repair(operationLease, new(), new(TaskCreationOptions.RunContinuationsAsynchronously));
                return true;
            }
        }

        internal static CancellationToken GetToken(string path)
        {
            lock (SyncRoot) return RepairingPaths[GetKey(path)].Cancellation.Token;
        }

        internal static async Task CancelAsync(string path)
        {
            Task cancel, finished;
            lock (SyncRoot)
            {
                if (!RepairingPaths.TryGetValue(GetKey(path), out var repair)) return;
                cancel = repair.Cancellation.CancelAsync();
                finished = repair.Finished.Task;
            }
            await Task.WhenAll(cancel, finished).ConfigureAwait(false);
        }

        public static bool IsRepairing(string installPath)
        {
            if (string.IsNullOrWhiteSpace(installPath))
                return false;

            var key = GetKey(installPath);
            lock (SyncRoot)
            {
                return RepairingPaths.ContainsKey(key);
            }
        }

        public static void Complete(string installPath)
        {
            if (string.IsNullOrWhiteSpace(installPath))
                return;

            var key = GetKey(installPath);
            lock (SyncRoot)
            {
                if (RepairingPaths.Remove(key, out var repair))
                {
                    repair.Lease?.Dispose();
                    repair.Cancellation.Dispose();
                    repair.Finished.TrySetResult();
                }
            }
        }

        private static string GetKey(string installPath)
        {
            var fullPath = Path.GetFullPath(installPath ?? "");
            return fullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
    }
}
