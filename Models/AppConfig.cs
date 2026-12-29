using System.Collections.Generic;

namespace WirelessGearHub.Models;

public sealed class AppConfig
{
    public bool AutoStartEnabled { get; set; } = true;
    public int RefreshIntervalSeconds { get; set; } = 30;
    public int LowBatteryThreshold { get; set; } = 20;
    public bool EnableLowBatteryNotification { get; set; } = true;
    public bool EnableFullChargeNotification { get; set; }
    public bool EnableAutoDiscovery { get; set; } = true;
    public bool EnableBatterySmoothing { get; set; } = true;
    public string ThemeMode { get; set; } = "System";

    // Taskbar Per-Device Display Strip (Single Windows Tray Icon + In-App Per-Device Controls)
    public bool EnableTaskbarDeviceBar { get; set; } = true;
    public bool TaskbarBarCompactMode { get; set; } = false;
    public bool HideOfflineInTaskbarBar { get; set; } = true;
    public bool AutoHideBarInFullscreen { get; set; } = true;
    public int TaskbarBarOffsetPx { get; set; } = 6;

    // Per-device activation & taskbar visibility lists (managed inside the app)
    public List<string> DeactivatedDeviceSlots { get; set; } = new();
    public List<string> TaskbarExcludedSlots { get; set; } = new();

    public List<string> KnownAutoSlots { get; set; } = new();
    public List<string> HiddenDeviceSlots { get; set; } = new();
    public Dictionary<string, string> DeviceAliases { get; set; } = new();
    public bool ShowExtraDetectedDevices { get; set; }
    public bool HideOfflineTrayIcons { get; set; } = true;
    public bool ShowOfflineDevicesInMain { get; set; } = true;
    public int ConfigSchemaVersion { get; set; } = 5;
    public Dictionary<string, string> CustomDriverTargets { get; set; } = new();
}
