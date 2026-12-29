using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using HidSharp;
using WirelessGearHub.Models;

namespace WirelessGearHub.Services.Backends;

public sealed class RogHidBackend
{
    private const int AsusVendorId = 0x0B05;
    private const int OmniReceiverPid = 0x1ACE;
    private readonly ConcurrentDictionary<int, byte> _wiredNoBatteryPids = new();

    private static readonly Dictionary<int, string> OmniMousePids = new()
    {
        [6938] = "ROG Keris II Ace",
        [6936] = "ROG Keris II Ace",
        [7013] = "ROG Harpe Ace Mini",
        [6804] = "ROG Harpe Ace Aim Lab",
        [7016] = "ROG Harpe Ace Extreme",
        [7017] = "ROG Harpe Ace Extreme",
        [6871] = "ROG Strix Impact III Wireless",
        [6770] = "ROG Gladius III Aimpoint",
        [6760] = "ROG Keris Wireless Aimpoint",
        [6762] = "ROG Keris Wireless Aimpoint",
        [7182] = "ROG Keris II Origin",
        [7502] = "ROG Keris II Origin KJP"
    };

    private static readonly Dictionary<int, string> OmniKeyboardPids = new()
    {
        [6789] = "ROG Azoth",
        [6978] = "ROG Azoth Extreme",
        [7409] = "ROG Azoth Extreme SE",
        [6832] = "ROG Strix Scope II 96 Wireless",
        [7034] = "ROG Strix Scope II 96 RX",
        [6918] = "ROG Falchion RX Low Profile"
    };

    private static readonly Dictionary<int, (string Name, string Endpoint, byte ReportId, ConnectionType Conn)> DirectKeyboards = new()
    {
        [6787] = ("ROG Azoth", "mi_01", 0, ConnectionType.UsbWired),
        [6789] = ("ROG Azoth", "mi_01", 0, ConnectionType.Wireless24G),
        [6975] = ("ROG Azoth Extreme", "mi_01", 0, ConnectionType.UsbWired),
        [7407] = ("ROG Azoth Extreme SE", "mi_01", 0, ConnectionType.UsbWired),
        [7204] = ("ROG Azoth X", "mi_01", 0, ConnectionType.UsbWired),
        [7205] = ("ROG Azoth X", "mi_01", 0, ConnectionType.Wireless24G),
        [6832] = ("ROG Strix Scope II 96", "mi_01", 0, ConnectionType.Wireless24G),
        [7034] = ("ROG Strix Scope II 96 RX", "mi_01", 0, ConnectionType.Wireless24G),
        [6460] = ("ROG Falchion", "mi_01", 0, ConnectionType.UsbWired),
        [6462] = ("ROG Falchion", "mi_01", 0, ConnectionType.Wireless24G),
        [6918] = ("ROG Falchion RX", "mi_01", 0, ConnectionType.Wireless24G),
        [0x1C7D] = ("ROG Falchion Ace 75 HE", "mi_01", 0, ConnectionType.UsbWired),
        [6507] = ("ROG Claymore II", "mi_01", 0, ConnectionType.Wireless24G)
    };

    private static readonly Dictionary<int, (string Name, string Endpoint, byte ReportId, ConnectionType Conn)> DirectMice = new()
    {
        [6864] = ("ROG Harpe II Ace", "mi_02&col03", 3, ConnectionType.Wireless24G),
        [7273] = ("ROG Harpe II Ace", "mi_00", 0, ConnectionType.UsbWired),
        [6934] = ("ROG Keris II Ace", "mi_00", 0, ConnectionType.UsbWired),
        [6938] = ("ROG Keris II Ace", "mi_00", 0, ConnectionType.Wireless24G),
        [6802] = ("ROG Harpe Ace Aim Lab", "mi_00", 0, ConnectionType.UsbWired),
        [6804] = ("ROG Harpe Ace Aim Lab", "mi_00", 0, ConnectionType.Wireless24G),
        [6768] = ("ROG Gladius III Aimpoint", "mi_00", 0, ConnectionType.UsbWired),
        [6770] = ("ROG Gladius III Aimpoint", "mi_00", 0, ConnectionType.Wireless24G),
        [6682] = ("ROG Chakram X", "mi_00", 0, ConnectionType.UsbWired),
        [6684] = ("ROG Chakram X", "mi_00", 0, ConnectionType.Wireless24G),
        [6521] = ("ROG Spatha X", "mi_00", 0, ConnectionType.Wireless24G),
        [6550] = ("ROG Gladius III Wireless", "mi_00", 0, ConnectionType.Wireless24G),
        [6496] = ("ROG Keris Wireless", "mi_00", 0, ConnectionType.Wireless24G)
    };

    private static readonly Dictionary<int, string> HeadsetPids = new()
    {
        [7044] = "ROG Pelta",
        [6906] = "ROG Delta II",
        [7059] = "ROG Delta II KJP",
        [6867] = "ROG Cetra SpeedNova",
        [6431] = "ROG Strix Go 2.4",
        [6633] = "ROG Delta S Wireless",
        [0x1CB0] = "ROG Gjallar"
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
        _wiredNoBatteryPids.Clear();
    }

    public List<HardwareReading> PollAll(IReadOnlyList<HidDevice>? allHidSnapshot = null)
    {
        var results = new List<HardwareReading>();
        List<HidDevice> asusDevices;
        try
        {
            asusDevices = allHidSnapshot != null
                ? allHidSnapshot.Where(d => d.VendorID == AsusVendorId).ToList()
                : DeviceList.Local.GetHidDevices(AsusVendorId).ToList();
        }
        catch { return results; }

        if (asusDevices.Count == 0) return results;

        PollOmniReceivers(asusDevices, results);
        if (!results.Any(r => r.SlotKey == "rog_keyboard" && r.IsConnected))
            PollDirectKeyboards(asusDevices, results);
        if (!results.Any(r => r.SlotKey == "rog_mouse" && r.IsConnected))
            PollDirectMice(asusDevices, results);
        PollHeadsets(asusDevices, results);
        return results;
    }

    private void PollOmniReceivers(List<HidDevice> asusDevices, List<HardwareReading> results)
    {
        foreach (var item in asusDevices.Where(d => d.ProductID == OmniReceiverPid && d.DevicePath.Contains("mi_02&col01", StringComparison.OrdinalIgnoreCase)).ToList())
        {
            string instanceKey = GetOmniInstance(item.DevicePath);
            string? mouseModel = null;
            string? kbModel = null;
            try
            {
                var resp = ExchangeReport(item, new byte[] { 1, 160, 0, 0 }, 160, null, 600);
                if (resp != null && resp.Length >= 17)
                {
                    for (int i = 5; i + 3 < Math.Min(resp.Length, 25); i += 4)
                    {
                        int pid = resp[i] | (resp[i + 1] << 8);
                        if (pid == 0 || pid == 65535) break;
                        if (OmniMousePids.TryGetValue(pid, out var m)) mouseModel = m;
                        else if (OmniKeyboardPids.TryGetValue(pid, out var k)) kbModel = k;
                    }
                }
            }
            catch { }

            var mouseNode = asusDevices.FirstOrDefault(d => d.ProductID == OmniReceiverPid && d.DevicePath.Contains("mi_02&col03", StringComparison.OrdinalIgnoreCase) && GetOmniInstance(d.DevicePath) == instanceKey);
            if (mouseNode != null)
            {
                var resp = ExchangeReport(mouseNode, new byte[] { 3, 18, 7 }, 18, 7, 650, 3);
                if (resp != null && resp.Length > 10 && resp[5] >= 1 && resp[5] <= 100)
                {
                    results.Add(new HardwareReading
                    {
                        SlotKey = "rog_mouse",
                        Brand = DeviceBrand.ROG,
                        Category = DeviceCategory.Mouse,
                        ModelName = mouseModel ?? "ROG 无线鼠标 (Omni)",
                        IsConnected = true,
                        DonglePresent = true,
                        BatteryPercent = resp[5],
                        IsCharging = resp[10] > 0,
                        ConnectionType = ConnectionType.OmniReceiver,
                        Source = "ROG Omni HID"
                    });
                }
                else if (mouseModel != null)
                {
                    results.Add(new HardwareReading
                    {
                        SlotKey = "rog_mouse",
                        Brand = DeviceBrand.ROG,
                        Category = DeviceCategory.Mouse,
                        ModelName = mouseModel,
                        IsConnected = false,
                        DonglePresent = true,
                        ConnectionType = ConnectionType.OmniReceiver,
                        Source = "ROG Omni HID"
                    });
                }
            }

            var kbNode = asusDevices.FirstOrDefault(d => d.ProductID == OmniReceiverPid && d.DevicePath.Contains("mi_02&col02", StringComparison.OrdinalIgnoreCase) && GetOmniInstance(d.DevicePath) == instanceKey);
            if (kbNode == null || (kbModel == null && asusDevices.Any(d => DirectKeyboards.ContainsKey(d.ProductID))))
                continue;

            var kbResp = ExchangeReport(kbNode, new byte[] { 2, 18, 1 }, 18, 1, 650, 3);
            if (kbResp != null && kbResp.Length > 9 && kbResp[6] >= 1 && kbResp[6] <= 100)
            {
                results.Add(new HardwareReading
                {
                    SlotKey = "rog_keyboard",
                    Brand = DeviceBrand.ROG,
                    Category = DeviceCategory.Keyboard,
                    ModelName = kbModel ?? "ROG 无线键盘 (Omni)",
                    IsConnected = true,
                    DonglePresent = true,
                    BatteryPercent = kbResp[6],
                    IsCharging = kbResp[9] == 1,
                    ConnectionType = ConnectionType.OmniReceiver,
                    Source = "ROG Omni HID"
                });
            }
            else if (kbModel != null)
            {
                results.Add(new HardwareReading
                {
                    SlotKey = "rog_keyboard",
                    Brand = DeviceBrand.ROG,
                    Category = DeviceCategory.Keyboard,
                    ModelName = kbModel,
                    IsConnected = false,
                    DonglePresent = true,
                    ConnectionType = ConnectionType.OmniReceiver,
                    Source = "ROG Omni HID"
                });
            }
        }
    }

    private void PollDirectKeyboards(List<HidDevice> asusDevices, List<HardwareReading> results)
    {
        foreach (var (pid, info) in DirectKeyboards)
        {
            var nodes = asusDevices.Where(d => d.ProductID == pid)
                .OrderByDescending(d => d.DevicePath.Contains(info.Endpoint, StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(d => HasUsagePage(d, 0xFF00))
                .ToList();
            if (nodes.Count == 0) continue;

            if (info.Conn == ConnectionType.UsbWired && _wiredNoBatteryPids.ContainsKey(pid))
            {
                results.Add(new HardwareReading
                {
                    SlotKey = "rog_keyboard",
                    Brand = DeviceBrand.ROG,
                    Category = DeviceCategory.Keyboard,
                    ModelName = info.Name,
                    IsConnected = true,
                    DonglePresent = true,
                    ConnectionType = info.Conn,
                    Source = "ROG Keyboard USB"
                });
                return;
            }

            foreach (var node in nodes.Take(2))
            {
                if (SafeMaxOutputLen(node) < 64) continue;
                var resp = ExchangeReport(node, new byte[] { info.ReportId, 18, 1 }, 18, 1, 250);
                if (resp != null && resp.Length > 9 && resp[6] <= 100)
                {
                    int pct = resp[6];
                    results.Add(new HardwareReading
                    {
                        SlotKey = "rog_keyboard",
                        Brand = DeviceBrand.ROG,
                        Category = DeviceCategory.Keyboard,
                        ModelName = info.Name,
                        IsConnected = pct > 0 || info.Conn == ConnectionType.UsbWired,
                        DonglePresent = true,
                        BatteryPercent = pct > 0 ? pct : null,
                        IsCharging = resp[9] == 1,
                        ConnectionType = info.Conn,
                        Source = "ROG Keyboard HID"
                    });
                    return;
                }
            }

            if (info.Conn == ConnectionType.UsbWired)
                _wiredNoBatteryPids[pid] = 1;

            results.Add(new HardwareReading
            {
                SlotKey = "rog_keyboard",
                Brand = DeviceBrand.ROG,
                Category = DeviceCategory.Keyboard,
                ModelName = info.Name,
                IsConnected = info.Conn == ConnectionType.UsbWired,
                DonglePresent = true,
                ConnectionType = info.Conn,
                Source = "ROG Keyboard USB"
            });
            return;
        }
    }

    private void PollDirectMice(List<HidDevice> asusDevices, List<HardwareReading> results)
    {
        foreach (var (pid, info) in DirectMice)
        {
            var nodes = asusDevices.Where(d => d.ProductID == pid)
                .OrderByDescending(d => d.DevicePath.Contains(info.Endpoint, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (nodes.Count == 0) continue;

            if (info.Conn == ConnectionType.UsbWired && _wiredNoBatteryPids.ContainsKey(pid))
            {
                results.Add(new HardwareReading
                {
                    SlotKey = "rog_mouse",
                    Brand = DeviceBrand.ROG,
                    Category = DeviceCategory.Mouse,
                    ModelName = info.Name,
                    IsConnected = true,
                    DonglePresent = true,
                    ConnectionType = info.Conn,
                    Source = "ROG Mouse USB"
                });
                return;
            }

            foreach (var node in nodes)
            {
                if (SafeMaxOutputLen(node) < 64) continue;
                byte[] rids = info.ReportId != 0 ? new byte[] { info.ReportId, 0 } : new byte[] { 0, 3 };
                foreach (byte rid in rids)
                {
                    var resp = ExchangeReport(node, new byte[] { rid, 18, 7 }, 18, 7, 650, 2);
                    if (resp != null && resp.Length > 10 && resp[5] >= 1 && resp[5] <= 100)
                    {
                        results.Add(new HardwareReading
                        {
                            SlotKey = "rog_mouse",
                            Brand = DeviceBrand.ROG,
                            Category = DeviceCategory.Mouse,
                            ModelName = info.Name,
                            IsConnected = true,
                            DonglePresent = true,
                            BatteryPercent = resp[5],
                            IsCharging = resp[10] > 0,
                            ConnectionType = info.Conn,
                            Source = "ROG Mouse HID"
                        });
                        return;
                    }
                }
            }

            if (info.Conn == ConnectionType.UsbWired)
                _wiredNoBatteryPids[pid] = 1;

            results.Add(new HardwareReading
            {
                SlotKey = "rog_mouse",
                Brand = DeviceBrand.ROG,
                Category = DeviceCategory.Mouse,
                ModelName = info.Name,
                IsConnected = info.Conn == ConnectionType.UsbWired,
                DonglePresent = true,
                ConnectionType = info.Conn,
                Source = "ROG Mouse USB"
            });
            return;
        }
    }

    private void PollHeadsets(List<HidDevice> asusDevices, List<HardwareReading> results)
    {
        foreach (var (pid, modelName) in HeadsetPids)
        {
            var nodes = asusDevices.Where(d => d.ProductID == pid)
                .OrderByDescending(d => HasUsagePage(d, 0xFF00))
                .ToList();
            if (nodes.Count == 0) continue;

            foreach (var node in nodes.Take(2))
            {
                if (SafeMaxOutputLen(node) < 64) continue;
                var resp = ExchangeReport(node, new byte[] { 204, 18, 7 }, 18, 7, 300, 1);
                if (resp == null || resp.Length <= 8) continue;
                byte pct = resp[6];
                if (pct >= 1 && pct <= 100 && (resp[5] != 0xFF || resp[6] != 0xAA))
                {
                    bool isCharging = false;
                    var chg = ExchangeReport(node, new byte[] { 204, 18, 8 }, 18, 8, 500);
                    if (chg != null && chg.Length > 6 && (chg[5] != 0xFF || chg[6] != 0xAA))
                        isCharging = chg[5] == 1;

                    results.Add(new HardwareReading
                    {
                        SlotKey = "rog_headset",
                        Brand = DeviceBrand.ROG,
                        Category = DeviceCategory.Headset,
                        ModelName = modelName,
                        IsConnected = true,
                        DonglePresent = true,
                        BatteryPercent = pct,
                        IsCharging = isCharging,
                        ConnectionType = ConnectionType.Wireless24G,
                        Source = "ROG SpeedNova HID"
                    });
                    return;
                }
            }

            results.Add(new HardwareReading
            {
                SlotKey = "rog_headset",
                Brand = DeviceBrand.ROG,
                Category = DeviceCategory.Headset,
                ModelName = modelName,
                IsConnected = false,
                DonglePresent = true,
                ConnectionType = ConnectionType.Wireless24G,
                Source = "ROG SpeedNova HID"
            });
            return;
        }
    }

    private static byte[]? ExchangeReport(HidDevice dev, byte[] command, byte expectCmd1, byte? expectCmd2, int timeoutMs, int retries = 1)
    {
        try
        {
            int outLen = Math.Max(64, SafeMaxOutputLen(dev));
            int inLen = Math.Max(64, SafeMaxInputLen(dev));
            if (!HidSafeOpener.TryOpen(dev, SharedOpenConfig(), out var stream) || stream == null)
                return null;
            using (stream)
            {
                stream.ReadTimeout = timeoutMs;
                stream.WriteTimeout = timeoutMs;
                var outBuf = new byte[outLen];
                Array.Copy(command, outBuf, Math.Min(command.Length, outBuf.Length));

                for (int i = 0; i < retries; i++)
                {
                    try
                    {
                        stream.Write(outBuf, 0, outBuf.Length);
                        var inBuf = new byte[inLen];
                        for (int j = 0; j < 10; j++)
                        {
                            if (stream.Read(inBuf, 0, inBuf.Length) >= 5)
                            {
                                if (inBuf[1] == 0xFF && inBuf[2] == 0xAA) return null;
                                if (inBuf[1] == expectCmd1 && (!expectCmd2.HasValue || inBuf[2] == expectCmd2.Value))
                                    return inBuf;
                            }
                        }
                    }
                    catch (TimeoutException)
                    {
                        if (i + 1 < retries) Thread.Sleep(120);
                    }
                }
            }
        }
        catch { }
        return null;
    }

    private static string GetOmniInstance(string devicePath)
    {
        var parts = devicePath.Split('#');
        if (parts.Length < 3) return devicePath;
        int idx = parts[2].LastIndexOf('&');
        return idx <= 0 ? parts[2] : parts[2][..idx];
    }

    private static bool HasUsagePage(HidDevice dev, uint usagePage)
    {
        var desc = HidSafeOpener.GetReportDescriptor(dev);
        return desc != null && desc.DeviceItems.Any(i => i.Usages.GetAllValues().Any(u => (u >> 16) == usagePage));
    }

    private static int SafeMaxOutputLen(HidDevice dev) => HidSafeOpener.GetMaxOutputLen(dev);
    private static int SafeMaxInputLen(HidDevice dev) => HidSafeOpener.GetMaxInputLen(dev);
}
