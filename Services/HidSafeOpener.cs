using System;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using HidSharp;
using HidSharp.Reports;
using Microsoft.Win32.SafeHandles;

namespace WirelessGearHub.Services;

/// <summary>
/// Safe wrapper around HidSharp 2.1.0 WinHidDevice/WinHidStream.
/// 1) Pre-checks read/write access via CreateFileW (SafeFileHandle) BEFORE calling HidDevice.TryOpen,
///    completely preventing HidSharp's WinHidStream._closeEventHandle kernel handle leak on access-denied
///    exclusive keyboard/mouse nodes (e.g., ROG Falchion Ace 75 HE 0x1C7D).
/// 2) Caches denied paths (10-min TTL) so routine polls don't hit CreateFileW repeatedly.
/// 3) Caches report lengths, product names, and parsed ReportDescriptors per DevicePath to stop
///    HidSharp from cloning raw descriptor byte[] and rebuilding object trees on every poll.
/// </summary>
public static class HidSafeOpener
{
    private sealed class CachedHidMeta
    {
        public bool HasMaxInput;
        public int MaxInputLen;
        public bool HasMaxOutput;
        public int MaxOutputLen;
        public bool HasMaxFeature;
        public int MaxFeatureLen;
        public bool HasProductName;
        public string ProductName = string.Empty;
        public bool HasDescriptor;
        public ReportDescriptor? Descriptor;
    }

    private const uint GENERIC_READ = 0x80000000u;
    private const uint GENERIC_WRITE = 0x40000000u;
    private const uint FILE_SHARE_READ = 0x00000001u;
    private const uint FILE_SHARE_WRITE = 0x00000002u;
    private const uint OPEN_EXISTING = 3u;
    private const uint FILE_FLAG_OVERLAPPED = 0x40000000u;
    private const long DeniedTtlMs = 10 * 60 * 1000L;

    private static readonly ConcurrentDictionary<string, long> DeniedPaths = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, CachedHidMeta> MetaCache = new(StringComparer.OrdinalIgnoreCase);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        IntPtr lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        IntPtr hTemplateFile);

    public static void ClearCaches()
    {
        DeniedPaths.Clear();
        MetaCache.Clear();
    }

    public static bool CanOpenReadWrite(string? devicePath)
    {
        if (string.IsNullOrWhiteSpace(devicePath)) return false;

        long now = Environment.TickCount64;
        if (DeniedPaths.TryGetValue(devicePath, out long deniedAt))
        {
            if (now - deniedAt < DeniedTtlMs) return false;
            DeniedPaths.TryRemove(devicePath, out _);
        }

        try
        {
            using SafeFileHandle handle = CreateFileW(
                devicePath,
                GENERIC_READ | GENERIC_WRITE,
                FILE_SHARE_READ | FILE_SHARE_WRITE,
                IntPtr.Zero,
                OPEN_EXISTING,
                FILE_FLAG_OVERLAPPED,
                IntPtr.Zero);

            if (handle.IsInvalid)
            {
                DeniedPaths[devicePath] = now;
                return false;
            }
            return true;
        }
        catch
        {
            DeniedPaths[devicePath] = now;
            return false;
        }
    }

    public static bool TryOpen(HidDevice? dev, OpenConfiguration? config, out HidStream? stream)
    {
        stream = null;
        if (dev == null) return false;

        string path = dev.DevicePath;
        if (!CanOpenReadWrite(path)) return false;

        try
        {
            bool ok = config != null ? dev.TryOpen(config, out stream) : dev.TryOpen(out stream);
            if (!ok || stream == null)
            {
                DeniedPaths[path] = Environment.TickCount64;
                stream?.Dispose();
                stream = null;
                return false;
            }
            return true;
        }
        catch
        {
            DeniedPaths[path] = Environment.TickCount64;
            stream?.Dispose();
            stream = null;
            return false;
        }
    }

    public static int GetMaxInputLen(HidDevice dev)
    {
        var meta = MetaCache.GetOrAdd(dev.DevicePath, static _ => new CachedHidMeta());
        if (meta.HasMaxInput) return meta.MaxInputLen;
        int val = 0;
        try { val = dev.GetMaxInputReportLength(); } catch { }
        meta.MaxInputLen = val;
        meta.HasMaxInput = true;
        return val;
    }

    public static int GetMaxOutputLen(HidDevice dev)
    {
        var meta = MetaCache.GetOrAdd(dev.DevicePath, static _ => new CachedHidMeta());
        if (meta.HasMaxOutput) return meta.MaxOutputLen;
        int val = 0;
        try { val = dev.GetMaxOutputReportLength(); } catch { }
        meta.MaxOutputLen = val;
        meta.HasMaxOutput = true;
        return val;
    }

    public static int GetMaxFeatureLen(HidDevice dev)
    {
        var meta = MetaCache.GetOrAdd(dev.DevicePath, static _ => new CachedHidMeta());
        if (meta.HasMaxFeature) return meta.MaxFeatureLen;
        int val = 0;
        try { val = dev.GetMaxFeatureReportLength(); } catch { }
        meta.MaxFeatureLen = val;
        meta.HasMaxFeature = true;
        return val;
    }

    public static string GetProductName(HidDevice dev)
    {
        var meta = MetaCache.GetOrAdd(dev.DevicePath, static _ => new CachedHidMeta());
        if (meta.HasProductName) return meta.ProductName;
        string val = string.Empty;
        try { val = dev.GetProductName() ?? string.Empty; } catch { }
        meta.ProductName = val;
        meta.HasProductName = true;
        return val;
    }

    public static ReportDescriptor? GetReportDescriptor(HidDevice dev)
    {
        var meta = MetaCache.GetOrAdd(dev.DevicePath, static _ => new CachedHidMeta());
        if (meta.HasDescriptor) return meta.Descriptor;
        ReportDescriptor? desc = null;
        try { desc = dev.GetReportDescriptor(); } catch { }
        meta.Descriptor = desc;
        meta.HasDescriptor = true;
        return desc;
    }
}
