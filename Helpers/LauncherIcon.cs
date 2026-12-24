using System;
using System.Drawing;
using System.IO;

namespace XelLauncher.Helpers;

internal static class LauncherIcon
{
    public static Bitmap LoadGame(string key)
    {
        var file = string.Equals(key, "official", StringComparison.OrdinalIgnoreCase)
            ? "official.ico" : GameChannelCatalog.Get(key)?.IconFileName;
        if (string.IsNullOrEmpty(file)) return null;
        var root = Path.Combine(AppContext.BaseDirectory, "Resources");
        var path = Path.Combine(root, "Icon", file);
        return LoadSource(File.Exists(path) ? path : Path.Combine(root, file));
    }

    // Keep the largest standard ICO frame. The caller owns the returned bitmap.
    public static Bitmap LoadSource(string path)
    {
        if (!File.Exists(path)) return null;
        try
        {
            using var icon = Icon.ExtractIcon(path, 0, 256) ?? new Icon(path, new Size(256, 256));
            return icon.ToBitmap();
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException
            or System.Runtime.InteropServices.ExternalException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }
}
