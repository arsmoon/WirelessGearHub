using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using HidSharp;
using WirelessGearHub.Models;

namespace WirelessGearHub.Services.Backends;

public sealed class RazerHidBackend
{
    private sealed record RazerDeviceInfo(string Name, DeviceCategory Category, ConnectionType Connection, byte PreferredTxId);

    private const int RazerVendorId = 0x1532;
    private const int FeatureReportLength = 91;

    // P2 FIX: Cache Synapse 4 log file signature so we don't re-read 512KB every 30s when unchanged.
    private string? _cachedSynapse4Path;
    private DateTime _cachedSynapse4WriteUtc;
    private long _cachedSynapse4Length;
    private List<HardwareReading> _cachedSynapse4Readings = new();

    // Cache Synapse process checks (180s TTL) to avoid NtQuerySystemInformation full process scans every 30s
    private const long ProcessCacheTtlMs = 180_000L;
    private long _lastSynapse4CheckTick;
    private bool _cachedSynapse4Running;
    private long _lastSynapse3CheckTick;
    private bool _cachedSynapse3Running;

    public bool HasActiveLogCache => _cachedSynapse4Readings.Count > 0;

    private static readonly Dictionary<int, RazerDeviceInfo> KnownDevices = new()
    {
        [183] = new("Razer DeathAdder V3 Pro", DeviceCategory.Mouse, ConnectionType.Wireless24G, 31),
        [182] = new("Razer DeathAdder V3 Pro", DeviceCategory.Mouse, ConnectionType.UsbWired, 31),
        [191] = new("Razer DeathAdder V4 Pro", DeviceCategory.Mouse, ConnectionType.Wireless24G, 31),
        [190] = new("Razer DeathAdder V4 Pro", DeviceCategory.Mouse, ConnectionType.UsbWired, 31),
        [193] = new("Razer Viper V3 Pro", DeviceCategory.Mouse, ConnectionType.Wireless24G, 31),
        [192] = new("Razer Viper V3 Pro", DeviceCategory.Mouse, ConnectionType.UsbWired, 31),
        [166] = new("Razer Viper V2 Pro", DeviceCategory.Mouse, ConnectionType.Wireless24G, 31),
        [165] = new("Razer Viper V2 Pro", DeviceCategory.Mouse, ConnectionType.UsbWired, 31),
        [179] = new("Razer HyperPolling 无线鼠标", DeviceCategory.Mouse, ConnectionType.Wireless24G, 31),
        [171] = new("Razer Basilisk V3 Pro", DeviceCategory.Mouse, ConnectionType.Wireless24G, 31),
        [170] = new("Razer Basilisk V3 Pro", DeviceCategory.Mouse, ConnectionType.UsbWired, 31),
        [205] = new("Razer Basilisk V3 Pro 35K", DeviceCategory.Mouse, ConnectionType.Wireless24G, 31),
        [204] = new("Razer Basilisk V3 Pro 35K", DeviceCategory.Mouse, ConnectionType.UsbWired, 31),
        [176] = new("Razer Cobra Pro", DeviceCategory.Mouse, ConnectionType.Wireless24G, 31),
        [175] = new("Razer Cobra Pro", DeviceCategory.Mouse, ConnectionType.UsbWired, 31),
        [168] = new("Razer Naga V2 Pro", DeviceCategory.Mouse, ConnectionType.Wireless24G, 31),
        [167] = new("Razer Naga V2 Pro", DeviceCategory.Mouse, ConnectionType.UsbWired, 31),
        [144] = new("Razer Naga Pro", DeviceCategory.Mouse, ConnectionType.Wireless24G, 31),
        [143] = new("Razer Naga Pro", DeviceCategory.Mouse, ConnectionType.UsbWired, 31),
        [178] = new("Razer DeathAdder V3 HyperSpeed", DeviceCategory.Mouse, ConnectionType.Wireless24G, 31),
        [203] = new("Razer Viper V3 HyperSpeed", DeviceCategory.Mouse, ConnectionType.Wireless24G, 31),
        [202] = new("Razer Viper V3 HyperSpeed", DeviceCategory.Mouse, ConnectionType.UsbWired, 31),
        [209] = new("Razer Pro Click V2", DeviceCategory.Mouse, ConnectionType.Wireless24G, 31),
        [208] = new("Razer Pro Click V2", DeviceCategory.Mouse, ConnectionType.UsbWired, 31),
        [136] = new("Razer Basilisk Ultimate", DeviceCategory.Mouse, ConnectionType.Wireless24G, 31),
        [134] = new("Razer Basilisk Ultimate", DeviceCategory.Mouse, ConnectionType.UsbWired, 31),
        [123] = new("Razer Viper Ultimate", DeviceCategory.Mouse, ConnectionType.Wireless24G, 63),
        [122] = new("Razer Viper Ultimate", DeviceCategory.Mouse, ConnectionType.UsbWired, 63),
        [125] = new("Razer DeathAdder V2 Pro", DeviceCategory.Mouse, ConnectionType.Wireless24G, 63),
        [124] = new("Razer DeathAdder V2 Pro", DeviceCategory.Mouse, ConnectionType.UsbWired, 63),
        [148] = new("Razer Orochi V2", DeviceCategory.Mouse, ConnectionType.Wireless24G, 31),
        [111] = new("Razer Lancehead Wireless", DeviceCategory.Mouse, ConnectionType.Wireless24G, 31),
        [604] = new("Razer BlackWidow V3 Pro", DeviceCategory.Keyboard, ConnectionType.Wireless24G, 31),
        [602] = new("Razer BlackWidow V3 Pro", DeviceCategory.Keyboard, ConnectionType.UsbWired, 31),
        [626] = new("Razer BlackWidow V3 Mini HyperSpeed", DeviceCategory.Keyboard, ConnectionType.Wireless24G, 31),
        [625] = new("Razer BlackWidow V3 Mini HyperSpeed", DeviceCategory.Keyboard, ConnectionType.UsbWired, 31),
        [678] = new("Razer BlackWidow V4 Pro 75%", DeviceCategory.Keyboard, ConnectionType.Wireless24G, 31),
        [677] = new("Razer BlackWidow V4 Pro 75%", DeviceCategory.Keyboard, ConnectionType.UsbWired, 31),
        [657] = new("Razer DeathStalker V2 Pro", DeviceCategory.Keyboard, ConnectionType.Wireless24G, 31),
        [656] = new("Razer DeathStalker V2 Pro", DeviceCategory.Keyboard, ConnectionType.UsbWired, 31),
        [663] = new("Razer DeathStalker V2 Pro TKL", DeviceCategory.Keyboard, ConnectionType.Wireless24G, 31),
        [662] = new("Razer DeathStalker V2 Pro TKL", DeviceCategory.Keyboard, ConnectionType.UsbWired, 31),
        [653] = new("Razer Pro Type Ultra", DeviceCategory.Keyboard, ConnectionType.Wireless24G, 31),
        [652] = new("Razer Pro Type Ultra", DeviceCategory.Keyboard, ConnectionType.UsbWired, 31),
        [1320] = new("Razer BlackShark V2 Pro", DeviceCategory.Headset, ConnectionType.Wireless24G, 31),
        [1365] = new("Razer BlackShark V2 Pro (2023)", DeviceCategory.Headset, ConnectionType.Wireless24G, 31),
        [1330] = new("Razer Barracuda Pro", DeviceCategory.Headset, ConnectionType.Wireless24G, 31),
        [1350] = new("Razer Barracuda X", DeviceCategory.Headset, ConnectionType.Wireless24G, 31),
        [1358] = new("Razer Kraken V3 Pro", DeviceCategory.Headset, ConnectionType.Wireless24G, 31),
        [1312] = new("Razer Nari", DeviceCategory.Headset, ConnectionType.Wireless24G, 31),
        [1319] = new("Razer Nari Ultimate", DeviceCategory.Headset, ConnectionType.Wireless24G, 31)
    };

    private static OpenConfiguration SharedOpenConfig()
    {
        var cfg = new OpenConfiguration();
        cfg.SetOption(OpenOption.Exclusive, false);
        cfg.SetOption(OpenOption.Interruptible, true);
        cfg.SetOption(OpenOption.Priority, 10);
        return cfg;
    }

    public void ResetCaches()
    {
        _cachedSynapse4Path = null;
        _cachedSynapse4Readings.Clear();
        _lastSynapse4CheckTick = 0;
        _lastSynapse3CheckTick = 0;
    }

    public List<HardwareReading> PollAll(IReadOnlyList<HidDevice>? allHidSnapshot = null)
    {
        var results = new List<HardwareReading>();
        List<HidDevice> razerDevices;
        try
        {
            razerDevices = allHidSnapshot != null
                ? allHidSnapshot.Where(d => d.VendorID == RazerVendorId).ToList()
                : DeviceList.Local.GetHidDevices(RazerVendorId).ToList();
        }
        catch { razerDevices = new List<HidDevice>(); }

        bool hasUsbRazer = razerDevices.Count > 0;

        // Try Synapse 4 logs directly first without scanning system processes if a fresh log exists
        results.AddRange(PollSynapse4Logs(hasUsbRazer));

        if (results.Count == 0 && (hasUsbRazer || IsSynapse3RunningCached()))
        {
            results.AddRange(PollSynapse3Logs());
        }

        if (hasUsbRazer)
        {
            PollDirectHid(razerDevices, results);
        }

        return results;
    }

    private List<HardwareReading> PollSynapse4Logs(bool hasUsbRazer)
    {
        try
        {
            string logDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Razer", "RazerAppEngine", "User Data", "Logs");
            if (!Directory.Exists(logDir)) return new List<HardwareReading>();

            var candidates = Directory.GetFiles(logDir, "systray_systrayv*.log")
                .Select(f => new FileInfo(f))
                .Where(fi => fi.Length > 0)
                .OrderByDescending(fi => fi.LastWriteTimeUtc)
                .Take(3)
                .ToList();
            if (candidates.Count == 0) return new List<HardwareReading>();

            var newest = candidates[0];
            bool recentlyWritten = (DateTime.UtcNow - newest.LastWriteTimeUtc).TotalMinutes <= 10.0;
            if (!recentlyWritten && !IsSynapse4RunningCached(forceAllowed: hasUsbRazer))
                return new List<HardwareReading>();

            // Reuse cached parse when log file hasn't changed
            if (string.Equals(_cachedSynapse4Path, newest.FullName, StringComparison.OrdinalIgnoreCase) &&
                _cachedSynapse4WriteUtc == newest.LastWriteTimeUtc &&
                _cachedSynapse4Length == newest.Length &&
                _cachedSynapse4Readings.Count > 0)
            {
                return _cachedSynapse4Readings.Select(CloneReading).ToList();
            }

            string? tail = null;
            int idx = -1;
            foreach (var fi in candidates)
            {
                var content = ReadFileTailUtf8(fi.FullName, 524288);
                int pos = content.LastIndexOf("[SYNAPSE_DEVICES_SET]", StringComparison.Ordinal);
                if (pos >= 0) { tail = content; idx = pos; break; }
            }
            if (tail == null || idx < 0) return new List<HardwareReading>();

            int jsonStart = tail.IndexOf('{', idx);
            if (jsonStart < 0) return new List<HardwareReading>();
            int jsonEnd = tail.IndexOf('\n', jsonStart);
            string jsonLine = (jsonEnd <= jsonStart ? tail[jsonStart..] : tail[jsonStart..jsonEnd]).Trim();

            var parsed = new List<HardwareReading>();
            using var doc = JsonDocument.Parse(jsonLine);
            if (!doc.RootElement.TryGetProperty("devices", out var devs) || devs.ValueKind != JsonValueKind.Array)
                return parsed;

            foreach (var dev in devs.EnumerateArray())
            {
                bool hasBatteryProp = dev.TryGetProperty("hasBattery", out var hb) && hb.ValueKind == JsonValueKind.True;
                int? level = null;
                bool charging = false;
                if (dev.TryGetProperty("powerStatus", out var ps) && ps.ValueKind == JsonValueKind.Object)
                {
                    if (ps.TryGetProperty("level", out var lvl) && lvl.TryGetInt32(out int v) && v >= 0 && v <= 100)
                        level = v;
                    if (ps.TryGetProperty("chargingStatus", out var cs) && cs.ValueKind == JsonValueKind.String)
                        charging = string.Equals(cs.GetString(), "Charging", StringComparison.OrdinalIgnoreCase);
                }

                if (!hasBatteryProp && !level.HasValue) continue;

                string modelName = ExtractSynapseDeviceName(dev);
                string catStr = dev.TryGetProperty("category", out var cEl) ? (cEl.GetString() ?? string.Empty) : string.Empty;
                bool useBle = dev.TryGetProperty("useBle", out var bleEl) && bleEl.ValueKind == JsonValueKind.True;
                var (slotKey, category) = MapRazerCategory(catStr, modelName);

                // P1-2 FIX: Do NOT force online when level == 0 & not charging (sleeping mouse with dongle plugged in)
                bool isOnline = level.HasValue && (level.Value > 0 || charging);

                if (!parsed.Any(r => r.SlotKey == slotKey))
                {
                    parsed.Add(new HardwareReading
                    {
                        SlotKey = slotKey,
                        Brand = DeviceBrand.Razer,
                        Category = category,
                        ModelName = modelName,
                        IsConnected = isOnline,
                        DonglePresent = true,
                        BatteryPercent = level is > 0 ? level : null,
                        IsCharging = charging,
                        ConnectionType = useBle ? ConnectionType.Bluetooth : ConnectionType.Wireless24G,
                        Source = "Razer Synapse 4"
                    });
                }
            }

            _cachedSynapse4Path = newest.FullName;
            _cachedSynapse4WriteUtc = newest.LastWriteTimeUtc;
            _cachedSynapse4Length = newest.Length;
            _cachedSynapse4Readings = parsed.Select(CloneReading).ToList();
            return parsed;
        }
        catch { return new List<HardwareReading>(); }
    }

    private static HardwareReading CloneReading(HardwareReading r) => new()
    {
        SlotKey = r.SlotKey,
        Brand = r.Brand,
        BrandLabelOverride = r.BrandLabelOverride,
        Category = r.Category,
        ModelName = r.ModelName,
        IsConnected = r.IsConnected,
        DonglePresent = r.DonglePresent,
        BatteryPercent = r.BatteryPercent,
        IsCharging = r.IsCharging,
        ConnectionType = r.ConnectionType,
        Source = r.Source,
        ExtraInfo = r.ExtraInfo
    };

    private static List<HardwareReading> PollSynapse3Logs()
    {
        var list = new List<HardwareReading>();
        try
        {
            string logPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Razer", "Synapse3", "Log", "Razer Synapse 3.log");
            if (!File.Exists(logPath)) return list;
            if ((DateTime.UtcNow - new FileInfo(logPath).LastWriteTimeUtc).TotalMinutes > 15.0) return list;

            string modelName = "Razer 无线鼠标";
            foreach (var line in ReadFileTailUtf8(logPath, 262144).Split('\n'))
            {
                var mName = Regex.Match(line, @"(Razer\s+[A-Za-z0-9\s\-\+]+?)(?:,|\[|\(|$)", RegexOptions.IgnoreCase);
                if (mName.Success)
                {
                    var candidate = mName.Groups[1].Value.Trim();
                    if (candidate.Length is >= 7 and <= 42) modelName = candidate;
                }
                var mBat = Regex.Match(line, @"(?:Battery(?:Level|Percentage)?|PowerLevel)\s*[:=]\s*(\d{1,3})", RegexOptions.IgnoreCase);
                if (mBat.Success && int.TryParse(mBat.Groups[1].Value, out int pct) && pct is >= 1 and <= 100)
                {
                    bool charging = line.Contains("Charging", StringComparison.OrdinalIgnoreCase) &&
                                    !line.Contains("NotCharging", StringComparison.OrdinalIgnoreCase) &&
                                    !line.Contains("NoCharge", StringComparison.OrdinalIgnoreCase);
                    var (slotKey, category) = MapRazerCategory(string.Empty, modelName);
                    list.RemoveAll(r => r.SlotKey == slotKey);
                    list.Add(new HardwareReading
                    {
                        SlotKey = slotKey,
                        Brand = DeviceBrand.Razer,
                        Category = category,
                        ModelName = modelName,
                        IsConnected = true,
                        DonglePresent = true,
                        BatteryPercent = pct,
                        IsCharging = charging,
                        ConnectionType = ConnectionType.Wireless24G,
                        Source = "Razer Synapse 3"
                    });
                }
            }
        }
        catch { }
        return list;
    }

    private void PollDirectHid(List<HidDevice> razerDevices, List<HardwareReading> results)
    {
        foreach (var group in razerDevices.GroupBy(d => d.ProductID))
        {
            var info = ResolveDeviceInfo(group.Key, group);
            if (info == null) continue;

            string slotKey = info.Category switch
            {
                DeviceCategory.Keyboard => "razer_keyboard",
                DeviceCategory.Headset => "razer_headset",
                _ => "razer_mouse"
            };
            if (results.Any(r => r.SlotKey == slotKey && r.IsConnected)) continue;

            var nodes = group.Where(d => SafeMaxFeatureLen(d) >= FeatureReportLength)
                .OrderByDescending(d => d.DevicePath.Contains("mi_00", StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(d => d.DevicePath.Contains("mi_01", StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(d => d.DevicePath.Contains("mi_02", StringComparison.OrdinalIgnoreCase))
                .ToList();

            (int? Battery, bool Charging, bool Answered)? hit = null;
            foreach (var node in nodes)
            {
                hit = TryQueryRazerBattery(node, info.PreferredTxId);
                if (hit.HasValue && (hit.Value.Battery.HasValue || hit.Value.Charging)) break;
            }

            if (hit.HasValue && (hit.Value.Battery.HasValue || hit.Value.Charging))
            {
                results.Add(new HardwareReading
                {
                    SlotKey = slotKey,
                    Brand = DeviceBrand.Razer,
                    Category = info.Category,
                    ModelName = info.Name,
                    IsConnected = true,
                    DonglePresent = true,
                    BatteryPercent = hit.Value.Battery,
                    IsCharging = hit.Value.Charging,
                    ConnectionType = info.Connection,
                    Source = "Razer HID"
                });
            }
            else if (info.Connection == ConnectionType.UsbWired)
            {
                results.Add(new HardwareReading
                {
                    SlotKey = slotKey,
                    Brand = DeviceBrand.Razer,
                    Category = info.Category,
                    ModelName = info.Name,
                    IsConnected = true,
                    DonglePresent = true,
                    IsCharging = hit?.Charging ?? false,
                    ConnectionType = ConnectionType.UsbWired,
                    Source = "Razer USB"
                });
            }
            else if (!results.Any(r => r.SlotKey == slotKey))
            {
                results.Add(new HardwareReading
                {
                    SlotKey = slotKey,
                    Brand = DeviceBrand.Razer,
                    Category = info.Category,
                    ModelName = info.Name,
                    IsConnected = false,
                    DonglePresent = true,
                    ConnectionType = info.Connection,
                    Source = "Razer HID"
                });
            }
        }
    }

    private static string ExtractSynapseDeviceName(JsonElement devEl)
    {
        if (devEl.TryGetProperty("name", out var n))
        {
            if (n.ValueKind == JsonValueKind.Object && n.TryGetProperty("en", out var en) && !string.IsNullOrWhiteSpace(en.GetString()))
                return en.GetString()!.Trim();
            if (n.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(n.GetString()))
                return n.GetString()!.Trim();
        }
        if (devEl.TryGetProperty("productName", out var pn) && pn.ValueKind == JsonValueKind.Object &&
            pn.TryGetProperty("en", out var pEn) && !string.IsNullOrWhiteSpace(pEn.GetString()))
            return pEn.GetString()!.Trim();
        return "Razer 无线设备";
    }

    private static (string SlotKey, DeviceCategory Category) MapRazerCategory(string categoryStr, string modelName)
    {
        string c = categoryStr.ToUpperInvariant();
        string m = modelName.ToUpperInvariant();
        if (c.Contains("KEYBOARD") || m.Contains("BLACKWIDOW") || m.Contains("DEATHSTALKER") || m.Contains("HUNTSMAN") || m.Contains("PRO TYPE"))
            return ("razer_keyboard", DeviceCategory.Keyboard);
        if (c.Contains("HEADSET") || c.Contains("AUDIO") || m.Contains("BLACKSHARK") || m.Contains("BARRACUDA") || m.Contains("KRAKEN") || m.Contains("NARI") || m.Contains("HAMMERHEAD"))
            return ("razer_headset", DeviceCategory.Headset);
        return ("razer_mouse", DeviceCategory.Mouse);
    }

    private static string ReadFileTailUtf8(string filePath, int maxBytes)
    {
        using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        long start = Math.Max(0L, fs.Length - maxBytes);
        fs.Seek(start, SeekOrigin.Begin);
        var buf = new byte[fs.Length - start];
        int total = 0;
        while (total < buf.Length)
        {
            int read = fs.Read(buf, total, buf.Length - total);
            if (read <= 0) break;
            total += read;
        }
        return Encoding.UTF8.GetString(buf, 0, total);
    }

    private bool IsSynapse4RunningCached(bool forceAllowed)
    {
        long now = Environment.TickCount64;
        if (_lastSynapse4CheckTick != 0 && now - _lastSynapse4CheckTick < ProcessCacheTtlMs)
            return _cachedSynapse4Running;
        if (!forceAllowed && _lastSynapse4CheckTick != 0 && now - _lastSynapse4CheckTick < ProcessCacheTtlMs * 2)
            return _cachedSynapse4Running;
        _cachedSynapse4Running = IsProcessRunning("RazerAppEngine");
        _lastSynapse4CheckTick = now;
        return _cachedSynapse4Running;
    }

    private bool IsSynapse3RunningCached()
    {
        long now = Environment.TickCount64;
        if (_lastSynapse3CheckTick != 0 && now - _lastSynapse3CheckTick < ProcessCacheTtlMs)
            return _cachedSynapse3Running;
        _cachedSynapse3Running = IsProcessRunning("Razer Synapse 3");
        _lastSynapse3CheckTick = now;
        return _cachedSynapse3Running;
    }

    // P2 FIX: Always dispose Process objects returned by GetProcessesByName to prevent handle leaks.
    private static bool IsProcessRunning(string processName)
    {
        try
        {
            var procs = Process.GetProcessesByName(processName);
            bool running = procs.Length > 0;
            foreach (var p in procs) p.Dispose();
            return running;
        }
        catch { return false; }
    }

    private static (int? Battery, bool Charging, bool Answered)? TryQueryRazerBattery(HidDevice dev, byte preferredTxId)
    {
        byte[] txIds = preferredTxId != 63 ? new byte[] { 31, 63, 255 } : new byte[] { 63, 31, 255 };
        try
        {
            if (!HidSafeOpener.TryOpen(dev, SharedOpenConfig(), out var stream) || stream == null)
                return null;
            using (stream)
            {
                stream.ReadTimeout = 700;
                stream.WriteTimeout = 700;
                foreach (byte txId in txIds)
                {
                    var resp = TransactFeature(stream, txId, 7, 128, 300);
                    if (resp == null) continue;
                    bool ok = (resp[1] == 2 && resp[7] == 7 && resp[8] == 128) ||
                              (resp[1] == 0 && resp[7] == 7 && resp[8] == 128 && resp[10] > 0);
                    if (ok)
                    {
                        int pct = Math.Clamp((int)Math.Round(resp[10] / 255.0 * 100.0), 0, 100);
                        bool chg = false;
                        var cResp = TransactFeature(stream, txId, 7, 132, 200);
                        if (cResp != null && (cResp[1] == 2 || cResp[1] == 0) && cResp[7] == 7 && cResp[8] == 132)
                            chg = cResp[10] != 0;
                        return (pct > 0 ? pct : null, chg, true);
                    }
                }
            }
        }
        catch { }
        return null;
    }

    private static byte[]? TransactFeature(HidStream stream, byte txId, byte cmdClass, byte cmdId, int delayMs)
    {
        try
        {
            stream.SetFeature(BuildRazerReport(txId, cmdClass, cmdId));
            Thread.Sleep(delayMs);
            var buf = new byte[FeatureReportLength];
            for (int i = 0; i < 3; i++)
            {
                buf[0] = 0;
                stream.GetFeature(buf);
                if (buf[1] is 2 or 3 or 5) return buf;
                Thread.Sleep(160);
            }
            return buf;
        }
        catch { return null; }
    }

    private static byte[] BuildRazerReport(byte txId, byte cmdClass, byte cmdId)
    {
        var buf = new byte[FeatureReportLength];
        buf[2] = txId;
        buf[6] = 2;
        buf[7] = cmdClass;
        buf[8] = cmdId;
        byte crc = 0;
        for (int i = 3; i <= 88; i++) crc ^= buf[i];
        buf[89] = crc;
        return buf;
    }

    private static RazerDeviceInfo? ResolveDeviceInfo(int pid, IEnumerable<HidDevice> nodes)
    {
        if (KnownDevices.TryGetValue(pid, out var known)) return known;
        string name = string.Empty;
        foreach (var n in nodes)
        {
            var p = HidSafeOpener.GetProductName(n);
            if (!string.IsNullOrWhiteSpace(p)) { name = p.Trim(); break; }
        }
        if (string.IsNullOrWhiteSpace(name)) return null;
        string u = name.ToUpperInvariant();
        if (u.Contains("BLACKWIDOW") || u.Contains("DEATHSTALKER") || u.Contains("HUNTSMAN") || u.Contains("PRO TYPE") || u.Contains("KEYBOARD"))
            return new(name, DeviceCategory.Keyboard, ConnectionType.Wireless24G, 31);
        if (u.Contains("BLACKSHARK") || u.Contains("BARRACUDA") || u.Contains("KRAKEN") || u.Contains("NARI") || u.Contains("HEADSET"))
            return new(name, DeviceCategory.Headset, ConnectionType.Wireless24G, 31);
        if (u.Contains("DEATHADDER") || u.Contains("VIPER") || u.Contains("BASILISK") || u.Contains("COBRA") || u.Contains("NAGA") || u.Contains("OROCHI") || u.Contains("PRO CLICK") || u.Contains("HYPERPOLLING") || u.Contains("MOUSE"))
            return new(name, DeviceCategory.Mouse, ConnectionType.Wireless24G, 31);
        return null;
    }

    private static int SafeMaxFeatureLen(HidDevice dev) => HidSafeOpener.GetMaxFeatureLen(dev);
}
