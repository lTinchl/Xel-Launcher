using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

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

        string marker = Path.Combine(DataDir, ".migration-v1");
        if (File.Exists(marker)) return;
        foreach (string name in new[] { "load", "img", "logs" })
        {
            string target = Path.Combine(DataDir, name);
            if (DataDir == fallback)
                CopyMissing(Path.Combine(InstallDir, "Data", name), target);
            CopyMissing(Path.Combine(InstallDir, name), target);
            if (InstallDir != ProgramDir)
                CopyMissing(Path.Combine(ProgramDir, name), target);
        }
        // Seed only absent profiles. Never merge packaged files into an updated server profile.
        string seed = Path.Combine(ResourcesDir, "PayloadDefaults");
        if (Directory.Exists(seed))
        {
            RejectLink(seed);
            foreach (string profile in Directory.EnumerateDirectories(seed))
            {
                string name = Path.GetFileName(profile);
                if (name.StartsWith('.')) continue;
                string target = Path.Combine(PayloadDir, name);
                if (Directory.Exists(target)) continue;
                RejectLink(profile);
                string staging = Path.Combine(DataDir, ".seed-" + name);
                CopyMissing(profile, staging);
                EnsureDirectory(PayloadDir);
                string state = Path.Combine(seed, ".state", name + ".json");
                if (File.Exists(state))
                {
                    RejectLink(Path.GetDirectoryName(state)!);
                    string states = Path.Combine(PayloadDir, ".state");
                    EnsureDirectory(states);
                    CopyFile(state, Path.Combine(states, name + ".json"));
                }
                Directory.Move(staging, target);
            }
        }
        using var complete = File.Open(marker, FileMode.CreateNew, FileAccess.Write, FileShare.None);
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
