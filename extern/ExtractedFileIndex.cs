using System;
using System.Collections.Generic;
using System.IO;

namespace Hi3Helper.Hypergryph.Core.Management;

// The installer checks the exact path first. Extracted assets may also
// have a package prefix such as vfs_files/vfs_patch or vfs_files/files.
internal sealed class ExtractedFileIndex(string root)
{
    private readonly Dictionary<string, List<string>> _files = new(StringComparer.OrdinalIgnoreCase);

    public void Add(string file)
    {
        string name = Path.GetFileName(file);
        if (!_files.TryGetValue(name, out var paths))
            _files.Add(name, paths = new());
        paths.Add(file);
    }

    public bool TryGetValue(string manifestPath, out string path)
    {
        path = string.Empty;
        string relative = manifestPath.Replace('/', Path.DirectorySeparatorChar);
        if (!_files.TryGetValue(Path.GetFileName(relative), out var candidates))
            return false;

        string suffix = Path.DirectorySeparatorChar + relative;
        foreach (var candidate in candidates)
        {
            string local = Path.DirectorySeparatorChar + Path.GetRelativePath(root, candidate);
            if (!local.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) continue;
            if (path.Length != 0)
                throw new InvalidDataException($"Ambiguous extracted path: {manifestPath}");
            path = candidate;
        }
        return path.Length != 0;
    }
}
