using System;
using System.Collections.Generic;

namespace WirelessGearHub.Models;

public enum DeviceBrand
{
    ROG,
    Razer,
    ATK,
    Logitech,
    Sony,
    Moondrop,
    Other
}

public enum DeviceCategory
{
    Headset,
    Mouse,
    Keyboard,
    Gamepad,
    Other
}

public enum ConnectionType
{
    None,
    OmniReceiver,
    Wireless24G,
    Bluetooth,
    UsbWired
}

public enum DeviceUsageState
{
    Disconnected,
    Sleeping,
    ConnectedIdle,
    ActiveInUse,
    Charging
}

public static class DeviceSlotKeys
{
    public const string AutoPrefix = "auto:";
    public const string CustomPrefix = "custom:";
    public const string LogiPrefix = "logi:";
    public const string GamepadPrefix = "gamepad:";

    public static bool IsAutoSlot(string? slotKey) =>
        !string.IsNullOrEmpty(slotKey) && slotKey.StartsWith(AutoPrefix, StringComparison.OrdinalIgnoreCase);

    public static bool IsGamepadSlot(string? slotKey) =>
        !string.IsNullOrEmpty(slotKey) && slotKey.StartsWith(GamepadPrefix, StringComparison.OrdinalIgnoreCase);

    public static bool IsDynamicSlot(string? slotKey) =>
        !string.IsNullOrEmpty(slotKey) &&
        (slotKey.StartsWith(AutoPrefix, StringComparison.OrdinalIgnoreCase) ||
         slotKey.StartsWith(CustomPrefix, StringComparison.OrdinalIgnoreCase) ||
         slotKey.StartsWith(LogiPrefix, StringComparison.OrdinalIgnoreCase) ||
         slotKey.StartsWith(GamepadPrefix, StringComparison.OrdinalIgnoreCase));
}

public sealed class HardwareReading
{
    public string SlotKey { get; set; } = string.Empty;
    public DeviceBrand Brand { get; set; }
    public string? BrandLabelOverride { get; set; }
    public DeviceCategory Category { get; set; }
    public string ModelName { get; set; } = string.Empty;
    public bool IsConnected { get; set; }
    public bool DonglePresent { get; set; }
    public int? BatteryPercent { get; set; }
    public bool IsCharging { get; set; }
    public ConnectionType ConnectionType { get; set; }
    public string Source { get; set; } = string.Empty;
    public string? ExtraInfo { get; set; }
}

public sealed class AudioEndpointStatus
{
    public bool IsPresent { get; set; }
    public bool IsDefaultPlayback { get; set; }
    public bool IsDefaultCapture { get; set; }
    public bool IsAudioPlaying { get; set; }
    public float PeakLevel { get; set; }
    public int VolumePercent { get; set; }
    public bool IsMuted { get; set; }
    public string EndpointName { get; set; } = string.Empty;
}

public sealed class DailyUsageRecord
{
    public string DateKey { get; set; } = DateTime.Today.ToString("yyyy-MM-dd");
    public Dictionary<string, int> SecondsBySlot { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}
