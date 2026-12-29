using System;
using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

namespace WirelessGearHub.Services;

public static class AutoStartService
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "WirelessGearHub";
    private static bool? _cachedState;
    private static long _cachedAtTick;

    public static string GetAutoStartCommand()
    {
        var baseDir = AppContext.BaseDirectory;
        var vbs = Path.Combine(baseDir, "LaunchSilent.vbs");
        if (File.Exists(vbs)) return $"wscript.exe \"{vbs}\"";

        var exe = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exe))
        {
            using var proc = Process.GetCurrentProcess();
            exe = proc.MainModule?.FileName ?? string.Empty;
        }
        if (exe.EndsWith("dotnet.exe", StringComparison.OrdinalIgnoreCase))
        {
            var dll = Path.Combine(baseDir, "WirelessGearHub.dll");
            return $"\"{exe}\" \"{dll}\" --silent";
        }
        return !string.IsNullOrWhiteSpace(exe) ? $"\"{exe}\" --silent" : string.Empty;
    }

    public static bool IsEnabled(bool forceRefresh = false)
    {
        if (!forceRefresh && _cachedState.HasValue && Environment.TickCount64 - _cachedAtTick < 30_000)
            return _cachedState.Value;

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            bool enabled = !string.IsNullOrWhiteSpace(key?.GetValue(ValueName) as string);
            _cachedState = enabled;
            _cachedAtTick = Environment.TickCount64;
            return enabled;
        }
        catch
        {
            return false;
        }
    }

    public static bool SetEnabled(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true)
                ?? Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true);
            if (key == null) return false;

            if (enabled)
            {
                var cmd = GetAutoStartCommand();
                if (string.IsNullOrWhiteSpace(cmd)) return false;
                key.SetValue(ValueName, cmd, RegistryValueKind.String);
            }
            else
            {
                key.DeleteValue(ValueName, throwOnMissingValue: false);
            }
            _cachedState = enabled;
            _cachedAtTick = Environment.TickCount64;
            return true;
        }
        catch
        {
            return false;
        }
    }
}
