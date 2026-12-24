using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.InteropServices;
using Hi3Helper.Hypergryph.Shared;
using Hi3Helper.Plugin.Core;

namespace XelLauncher.Helpers;

internal static class PluginLoggerBridge
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void LoggerSetter(nint callback);

    // Plugin.Core 46ce610 stores only the native address of a temporary
    // delegate. Give diagnostics a rooted setter before any game tasks start.
    private static readonly LoggerSetter SetLogger = typeof(SharedStatic)
        .GetMethod("SetLoggerCallback", BindingFlags.Static | BindingFlags.NonPublic,
            null, new[] { typeof(nint) }, null)
        ?.CreateDelegate<LoggerSetter>()
        ?? throw new MissingMethodException(nameof(SharedStatic), "SetLoggerCallback");

    public static void Initialize()
    {
        var field = typeof(SharedStatic).GetField("RegisteredApiExports",
            BindingFlags.Static | BindingFlags.NonPublic);
        if (field?.GetValue(null) is not Dictionary<string, nint> exports ||
            !exports.ContainsKey("SetLoggerCallback"))
            throw new InvalidOperationException("Incompatible Plugin.Core logger exports.");

        exports["SetLoggerCallback"] = Marshal.GetFunctionPointerForDelegate(SetLogger);
        PluginDiagnostics.Initialize();
    }
}