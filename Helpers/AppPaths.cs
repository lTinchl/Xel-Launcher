using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace XelLauncher.Helpers;

internal sealed class AppPaths
{
    internal static AppPaths Current { get; } = new(AppContext.BaseDirectory, ConfigHelper.ConfigDir);
    internal string ProgramDir { get; }
    internal string InstallDir { get; }
    internal string DataDir { get; private set; }
    internal string PayloadDir => Path.Combine(DataDir, "load");
    internal string ImageDir => Path.Combine(DataDir, "img");
    internal string LogDir => Path.Combine(DataDir, "logs");
    internal string ResourcesDir => Path.Combine(ProgramDir, "Resources");
    internal string LibraryDir => Path.Combine(ProgramDir, "Lib");
    internal string EntryPoint => Path.Combine(InstallDir, "XelLauncher.exe");
    private readonly string configDir;
    private readonly string fallback;

    internal AppPaths(string programDir, string configDir)
    {
        this.configDir = configDir;
        ProgramDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(programDir));
        var parent = Directory.GetParent(ProgramDir);
        InstallDir = parent != null && Path.GetFileName(ProgramDir).Equals("current", StringComparison.OrdinalIgnoreCase)
            && File.Exists(Path.Combine(ProgramDir, "sq.version"))
            && File.Exists(Path.Combine(parent.FullName, "Update.exe"))
            && File.Exists(Path.Combine(parent.FullName, "XelLauncher.exe"))
            ? parent.FullName : ProgramDir;
        var id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(InstallDir.ToUpperInvariant())));
        fallback = Path.Combine(configDir, "Installations", id, "Data");
        DataDir = Directory.Exists(fallback) ? fallback : Path.Combine(InstallDir, "Data");
    }

    internal void Initialize()
    {
        try
        {
            EnsureDirectory(DataDir);
            using var probe = new FileStream(Path.Combine(DataDir, Path.GetRandomFileName()),
                FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
        }
        catch (UnauthorizedAccessException) when (DataDir != fallback)
        {
            DataDir = fallback;
            EnsureDirectory(DataDir);
        }

        MigrateLegacyFiles();
        ImportSteamRelease();
        CleanLegacyLayout();
    }

    // Kept independent of .migration-v1: earlier builds copied without cleaning.
    private void CleanLegacyLayout()
    {
        if (InstallDir == ProgramDir || DataDir == fallback) return;
        string marker = Path.Combine(DataDir, ".cleanup-v2");
        if (File.Exists(marker)) return;
        try
        {
            RejectLink(InstallDir);
            RejectLink(ProgramDir);
            bool complete = CleanDuplicates(Path.Combine(InstallDir, "img"), ImageDir, "img");
            complete &= CleanDuplicates(Path.Combine(InstallDir, "logs"), LogDir, "logs", disposable: true);
            complete &= CleanDuplicates(Path.Combine(InstallDir, "load"), PayloadDir, "load", disposable: true);
            complete &= CleanDuplicates(Path.Combine(InstallDir, "Lib"), LibraryDir, "Lib");
            complete &= CleanDuplicates(Path.Combine(InstallDir, "Resources"), ResourcesDir, "Resources");
            if (Directory.Exists(ResourcesDir))
            {
                RejectLink(ResourcesDir);
                complete &= CleanDuplicates(Path.Combine(ResourcesDir, "PayloadDefaults"), PayloadDir, "load");
            }
            if (complete)
                using (File.Open(marker, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Cleanup is optional. Retry after a lock or permission issue clears.
            System.Diagnostics.Debug.WriteLine(ex);
        }
    }

    private static bool CleanDuplicates(string source, string target, string relative, bool disposable = false)
    {
        if (!Directory.Exists(source) || IsLink(source)) return true;
        if (!disposable && (!Directory.Exists(target) || IsLink(target))) return true;
        bool complete = true;
        foreach (string entry in Directory.GetFileSystemEntries(source))
        {
            try
            {
                if (IsLink(entry)) continue;
                string name = Path.GetFileName(entry);
                string dest = Path.Combine(target, name);
                string key = relative + "/" + name;
                if (Directory.Exists(entry))
                {
                    if (name == ".staging")
                    {
                        if (relative == "load" && !Directory.EnumerateFileSystemEntries(entry).Any())
                            Directory.Delete(entry);
                        continue;
                    }
                    complete &= CleanDuplicates(entry, dest, key, disposable);
                    continue;
                }
                if (!IsLauncherFile(key)) continue;
                if (disposable)
                {
                    File.Delete(entry);
                    continue;
                }
                if (!File.Exists(dest) || IsLink(dest)) continue;
                using var original = File.Open(entry, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                using var copy = File.OpenRead(dest);
                if (original.Length == copy.Length &&
                    CryptographicOperations.FixedTimeEquals(SHA256.HashData(original), SHA256.HashData(copy)))
                    File.Delete(entry);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                complete = false;
                System.Diagnostics.Debug.WriteLine(ex);
            }
        }
        if (!Directory.EnumerateFileSystemEntries(source).Any()) Directory.Delete(source);
        return complete;
    }

    private static bool IsLink(string path) =>
        (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;

    private static bool IsLauncherFile(string key)
    {
        const RegexOptions options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
        string[] parts = key.Split('/');
        string file = parts[^1];
        switch (parts[0])
        {
            case "logs": return key is "logs/app.log" or "logs/app.log.bak";
            case "Lib": return key is "Lib/7z.dll" or "Lib/linux-x64/libzstd.so" or "Lib/linux-x64/libzstd-bmi2.so";
            case "Resources":
                return parts.Length == 3 && parts[1] == "Icon" &&
                    Path.GetExtension(file).ToLowerInvariant() is ".ico" or ".svg" or ".jpg" or ".png";
            case "img":
                return parts.Length == 5 && parts[3] is "png" or "webp" &&
                    Regex.IsMatch(parts[2], @"^\d{4}-\d{2}-\d{2}$") &&
                    Regex.IsMatch(file, @"^\d{6}-.+-[a-f0-9]{16}-[a-f0-9]{16}\.(png|webp)$", options);
            case "load":
                if (parts.Length < 3) return false;
                if (parts[1] == ".state")
                    return parts.Length == 3 && IsChannel(file.Split('.')[0]) &&
                        (file == file.Split('.')[0] + ".json" || file == file.Split('.')[0] + ".games.json");
                if (!IsChannel(parts[1])) return false;
                if (parts.Length > 3 && parts[2] is not ("sdkdata" or "U8Data" or "BLPlatform64" or
                    "Arknights_Data" or "WebviewConfig")) return false;
                return Regex.IsMatch(file,
                    @"^(?:(?:PCGameSDK|PlatformProcess|U8CoreUI|U8SDK|u8_channel|webviewsdk|chrome_elf|" +
                    @"d3dcompiler_47|libcef|libEGL|libGLESv2|baselib|GameAssembly|hgdownloadsdk|QCefView|" +
                    @"QtUIFrame|UnityPlayer|kernel_api64|msvcp140_loc|vcdepend|xinput|hgsdk|HGP|OneChannelLC|" +
                    @"gfsdk|glfoundation|glextra|play_pc_sdk|steam_api64)\.dll|" +
                    @"(?:PlatformProcess|game_security_protection|PCGamePlatform|Arknights)\.exe|" +
                    @"(?:config|u8ExtraConfig|sdk_(?:hg|gl)sdk_config|[a-f0-9]{16}|Web(?:Portal|view)(?:Sign|Config)|" +
                    @"snapshot_blob|v8_context_snapshot)\.(?:bin|gryph)|(?:cef(?:_\w+)?|devtools_resources|[a-z]{2,3}(?:-(?:[a-z]{2,4}|\d{3}))?)\.pak|" +
                    @"(?:icudtl|global-metadata|(?:mscorlib|Newtonsoft\.Json)\.dll-resources)\.dat|" +
                    @"PLLog\.db|SPLog\.db|eld_Endfield\.db|steam_appid\.txt|Launcher\.meta|game_files(?:_[\d_]+)?|" +
                    @"manifest\.(?:json|xml)|game-launcher-config\.json|\.collapse_yostar_state\.json|app\.info|globalgamemanagers(?:\.assets)?)$", options);
            default: return false;
        }

        static bool IsChannel(string name) => name is "ArkOfficial" or "ArkBilibili" or "ArkGlobal" or
            "EndOfficial" or "EndBilibili" or "EndGlobal" or "EndPlay" or "EndSteam";
    }

    private void MigrateLegacyFiles()
    {
        string marker = Path.Combine(DataDir, ".migration-v1");
        if (File.Exists(marker)) return;
        foreach (string name in new[] { "load", "img", "logs" })
        {
            string target = Path.Combine(DataDir, name);
            if (DataDir == fallback)
                CopyMissing(Path.Combine(InstallDir, "Data", name), target);
            // Packaged installations supply fresh resources. Never merge obsolete
            // channel files or old logs into the active Data directory.
            if (InstallDir == ProgramDir || DataDir == fallback || name == "img")
                CopyMissing(Path.Combine(InstallDir, name), target);
            if (InstallDir != ProgramDir)
                CopyMissing(Path.Combine(ProgramDir, name), target);
        }
        using var complete = File.Open(marker, FileMode.CreateNew, FileAccess.Write, FileShare.None);
    }

    // Only Steam ships with program updates. Consume it before the one-time
    // legacy migration guard, without touching the online-managed channels.
    private void ImportSteamRelease()
    {
        if (ProgramDir == InstallDir) return;
        string source = Path.Combine(ProgramDir, "EndSteam");
        if (!Directory.Exists(source)) return;
        string stamp = Path.Combine(PayloadDir, ".steam-version");
        string version = null;
        if (DataDir == fallback)
        {
            version = File.ReadAllText(Path.Combine(ProgramDir, "sq.version"));
            if (File.Exists(stamp) && File.ReadAllText(stamp) == version &&
                Directory.Exists(Path.Combine(PayloadDir, "EndSteam"))) return;
        }
        ValidateTree(source);
        if (!File.Exists(Path.Combine(source, "steam_api64.dll")) ||
            !File.Exists(Path.Combine(source, "steam_appid.txt")))
            throw new IOException(source);

        EnsureDirectory(PayloadDir);
        string target = Path.Combine(PayloadDir, "EndSteam");
        string backup = Path.Combine(PayloadDir, ".steam-" + Guid.NewGuid().ToString("N"));
        if (DataDir == fallback)
        {
            string staging = backup + ".new";
            CopyMissing(source, staging);
            source = staging;
        }
        if (Directory.Exists(target))
        {
            ValidateTree(target);
            Directory.Move(target, backup);
        }
        try
        {
            Directory.Move(source, target);
        }
        catch
        {
            if (Directory.Exists(backup)) Directory.Move(backup, target);
            throw;
        }
        if (Directory.Exists(backup)) Directory.Delete(backup, true);
        if (DataDir == fallback)
        {
            if (File.Exists(stamp)) RejectLink(stamp);
            File.WriteAllText(stamp, version);
        }
    }

    private static void ValidateTree(string path)
    {
        RejectLink(path);
        foreach (string entry in Directory.EnumerateFileSystemEntries(path))
        {
            if (Directory.Exists(entry)) ValidateTree(entry);
            else RejectLink(entry);
        }
    }

    private static void RejectLink(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException(string.Format(Localizer.GetRequiredString("App.Startup.MigrationLink"), path));
    }

    private static void EnsureDirectory(string path)
    {
        Directory.CreateDirectory(path);
        RejectLink(path);
    }

    private static void CopyMissing(string source, string target)
    {
        if (!Directory.Exists(source)) return;
        if (Path.GetFullPath(target).StartsWith(Path.GetFullPath(source) + Path.DirectorySeparatorChar,
            StringComparison.OrdinalIgnoreCase))
            throw new IOException(string.Format(Localizer.GetRequiredString("App.Startup.NestedMigrationTarget"), target));
        RejectLink(source);
        EnsureDirectory(target);
        foreach (var entry in Directory.EnumerateFileSystemEntries(source))
        {
            string name = Path.GetFileName(entry);
            if (name == ".staging") continue;
            RejectLink(entry);
            string dest = Path.Combine(target, name);
            if (Directory.Exists(entry)) CopyMissing(entry, dest);
            else CopyFile(entry, dest);
        }
    }

    private static void CopyFile(string source, string target)
    {
        RejectLink(source);
        if (File.Exists(target)) { RejectLink(target); return; }
        string temp = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using var input = File.OpenRead(source);
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            {
                input.CopyTo(output);
                input.Position = output.Position = 0;
                if (!CryptographicOperations.FixedTimeEquals(SHA256.HashData(input), SHA256.HashData(output)))
                    throw new IOException(string.Format(Localizer.GetRequiredString("App.Startup.CopyVerificationFailed"), source));
            }
            File.Move(temp, target);
        }
        finally { File.Delete(temp); }
    }

    internal bool NeedsStartupRefresh(string command, string arguments)
    {
        if (InstallDir == ProgramDir || string.IsNullOrWhiteSpace(command) ||
            !command.EndsWith(arguments, StringComparison.OrdinalIgnoreCase)) return false;
        var path = command[..^arguments.Length].Trim().Trim('"');
        return string.Equals(path, Path.Combine(ProgramDir, "XelLauncher.exe"), StringComparison.OrdinalIgnoreCase);
    }

    internal bool IsProtected(string root)
    {
        static bool Inside(string path, string parent) =>
            path.Equals(parent, StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith(Path.EndsInDirectorySeparator(parent) ? parent : parent + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase);
        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        return Inside(InstallDir, root) || Inside(root, ProgramDir) && InstallDir != ProgramDir ||
            Inside(root, DataDir) || Inside(DataDir, root) || Inside(root, configDir) || Inside(configDir, root) ||
            Inside(root, ResourcesDir) || Inside(root, LibraryDir) || Inside(root, Path.Combine(InstallDir, "packages"));
    }
}
