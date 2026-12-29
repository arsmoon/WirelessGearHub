using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using WirelessGearHub.Models;

namespace WirelessGearHub.Services.Backends;

public sealed class BluetoothBatteryBackend
{
    [StructLayout(LayoutKind.Sequential)]
    private struct DEVPROPKEY
    {
        public Guid fmtid;
        public uint pid;
    }

    private const uint CR_SUCCESS = 0;
    private const uint CM_GETIDLIST_FILTER_PRESENT = 0x100;
    private const uint CM_LOCATE_DEVNODE_NORMAL = 0;

    private static readonly DEVPROPKEY DEVPKEY_Bluetooth_Battery = new()
    {
        fmtid = new Guid("104EA319-6EE2-4701-BD47-8DDBF425BBE5"),
        pid = 2
    };

    private static readonly DEVPROPKEY DEVPKEY_Device_FriendlyName = new()
    {
        fmtid = new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"),
        pid = 14
    };

    private static readonly DEVPROPKEY DEVPKEY_Device_DeviceDesc = new()
    {
        fmtid = new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"),
        pid = 2
    };

    private static readonly DEVPROPKEY DEVPKEY_Device_IsConnected = new()
    {
        fmtid = new Guid("83DA6326-97A6-4088-9453-A1923F573B29"),
        pid = 15
    };

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Get_Device_ID_List_SizeW(out uint pulLen, string? pszFilter, uint ulFlags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Get_Device_ID_ListW(string? pszFilter, char[] buffer, uint bufferLen, uint ulFlags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Locate_DevNodeW(out uint pdnDevInst, string pDeviceID, uint ulFlags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Get_DevNode_PropertyW(
        uint dnDevInst,
        ref DEVPROPKEY propertyKey,
        out uint propertyType,
        byte[]? propertyBuffer,
        ref uint propertyBufferSize,
        uint ulFlags);

    public List<HardwareReading> PollBluetoothDevices()
    {
        var results = new List<HardwareReading>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        try
        {
            if (CM_Get_Device_ID_List_SizeW(out uint len, null, CM_GETIDLIST_FILTER_PRESENT) != CR_SUCCESS || len == 0)
                return results;

            var buffer = new char[len];
            if (CM_Get_Device_ID_ListW(null, buffer, len, CM_GETIDLIST_FILTER_PRESENT) != CR_SUCCESS)
                return results;

            foreach (var id in SplitMultiSz(buffer))
            {
                if (!id.StartsWith("BTHENUM\\", StringComparison.OrdinalIgnoreCase) &&
                    !id.StartsWith("BTHLE\\", StringComparison.OrdinalIgnoreCase) &&
                    !id.StartsWith("BTHLEDEVICE\\", StringComparison.OrdinalIgnoreCase))
                    continue;

                if (CM_Locate_DevNodeW(out uint devInst, id, CM_LOCATE_DEVNODE_NORMAL) != CR_SUCCESS)
                    continue;

                // P0-2 FIX: Strictly check DEVPKEY_Device_IsConnected == true.
                // Windows caches DEVPKEY_Bluetooth_Battery even after a device disconnects.
                bool? isConnected = ReadBoolProperty(devInst, DEVPKEY_Device_IsConnected);
                if (isConnected != true)
                    continue;

                byte? battery = ReadByteProperty(devInst, DEVPKEY_Bluetooth_Battery);
                string? name = ReadStringProperty(devInst, DEVPKEY_Device_FriendlyName);
                if (string.IsNullOrWhiteSpace(name))
                    name = ReadStringProperty(devInst, DEVPKEY_Device_DeviceDesc);

                if (string.IsNullOrWhiteSpace(name) || IsGenericBtServiceName(name))
                    continue;

                bool hasBattery = battery.HasValue && battery.Value <= 100;
                var (slotKey, brand, category) = ClassifyBluetoothDevice(name, id);
                string cleanName = CleanBluetoothName(name);
                string dedupKey = slotKey + ":" + cleanName;

                if (seen.Add(dedupKey))
                {
                    results.Add(new HardwareReading
                    {
                        SlotKey = slotKey,
                        Brand = brand,
                        Category = category,
                        ModelName = cleanName,
                        IsConnected = true,
                        DonglePresent = false,
                        BatteryPercent = hasBattery ? battery!.Value : null,
                        IsCharging = false,
                        ConnectionType = ConnectionType.Bluetooth,
                        Source = "Windows 蓝牙"
                    });
                }
            }
        }
        catch
        {
        }

        return results;
    }

    private static (string SlotKey, DeviceBrand Brand, DeviceCategory Category) ClassifyBluetoothDevice(string name, string instanceId)
    {
        string upper = name.ToUpperInvariant();
        string idUpper = instanceId.ToUpperInvariant();

        if (upper.Contains("INZONE") || upper.Contains("H9 II") || upper.Contains("H9II") || upper.Contains("WH-G9"))
            return ("sony_h9ii", DeviceBrand.Sony, DeviceCategory.Headset);

        if (upper.Contains("GM01") || upper.Contains("MOONDROP") || upper.Contains("MAESTRO") || name.Contains("水月雨"))
            return ("moondrop_gm01pro", DeviceBrand.Moondrop, DeviceCategory.Headset);

        if (upper.Contains("ATK") || upper.Contains("VXE") || upper.Contains("VGN") || upper.Contains("DRAGONFLY") ||
            upper.Contains("MAD R") || upper.Contains("FIERCE X") || upper.Contains("DUCKBILL") ||
            upper.Contains("NEPTUNE N9") || upper.Contains("MERCURY M1") || idUpper.Contains("373B") || idUpper.Contains("3554"))
        {
            if (upper.Contains("NEPTUNE") || upper.Contains("MERCURY") || upper.Contains("HEADSET") || upper.Contains("N9 PRO") || upper.Contains("M1"))
                return ("atk_headset", DeviceBrand.ATK, DeviceCategory.Headset);
            if (upper.Contains("ATK68") || upper.Contains("ATK75") || upper.Contains("RS7") || upper.Contains("Z87") ||
                upper.Contains("V75") || upper.Contains("S99") || upper.Contains("N75") || upper.Contains("EDGE") ||
                upper.Contains("KEYBOARD") || upper.Contains("VXE75"))
                return ("atk_keyboard", DeviceBrand.ATK, DeviceCategory.Keyboard);
            return ("atk_mouse", DeviceBrand.ATK, DeviceCategory.Mouse);
        }

        if (upper.Contains("RAZER") || upper.Contains("DEATHADDER") || upper.Contains("VIPER") || upper.Contains("BASILISK") ||
            upper.Contains("COBRA PRO") || upper.Contains("NAGA") || upper.Contains("OROCHI") || upper.Contains("PRO CLICK") ||
            upper.Contains("BLACKWIDOW") || upper.Contains("DEATHSTALKER") || upper.Contains("PRO TYPE") ||
            upper.Contains("BLACKSHARK") || upper.Contains("BARRACUDA") || upper.Contains("KRAKEN") || upper.Contains("HAMMERHEAD") ||
            idUpper.Contains("1532"))
        {
            if (upper.Contains("BLACKWIDOW") || upper.Contains("DEATHSTALKER") || upper.Contains("PRO TYPE") || upper.Contains("KEYBOARD"))
                return ("razer_keyboard", DeviceBrand.Razer, DeviceCategory.Keyboard);
            if (upper.Contains("BLACKSHARK") || upper.Contains("BARRACUDA") || upper.Contains("KRAKEN") ||
                upper.Contains("NARI") || upper.Contains("HAMMERHEAD") || upper.Contains("OPUS") || upper.Contains("HEADSET"))
                return ("razer_headset", DeviceBrand.Razer, DeviceCategory.Headset);
            return ("razer_mouse", DeviceBrand.Razer, DeviceCategory.Mouse);
        }

        if (upper.Contains("ROG") || upper.Contains("ASUS") || idUpper.Contains("0B05"))
        {
            if (upper.Contains("AZOTH") || upper.Contains("FALCHION") || upper.Contains("SCOPE") || upper.Contains("KEYBOARD") || upper.Contains("CLAYMORE"))
                return ("rog_keyboard", DeviceBrand.ROG, DeviceCategory.Keyboard);
            if (upper.Contains("PELTA") || upper.Contains("DELTA") || upper.Contains("CETRA") || upper.Contains("STRIX GO") || upper.Contains("GJALLAR") || upper.Contains("HEADSET"))
                return ("rog_headset", DeviceBrand.ROG, DeviceCategory.Headset);
            return ("rog_mouse", DeviceBrand.ROG, DeviceCategory.Mouse);
        }

        var cat = DeviceCategory.Other;
        if (upper.Contains("CONTROLLER") || upper.Contains("DUALSENSE") || upper.Contains("DUALSHOCK") ||
            upper.Contains("XBOX") || upper.Contains("GAMEPAD") || upper.Contains("JOY-CON") ||
            upper.Contains("8BITDO") || upper.Contains("FLYDIGI") || upper.Contains("VADER") || upper.Contains("APEX") ||
            upper.Contains("GAMESIR") || upper.Contains("BEITONG") || upper.Contains("GULIKIT") ||
            upper.Contains("BIGBIG") || upper.Contains("RAIKIRI") || name.Contains("手柄") || name.Contains("飞智"))
            cat = DeviceCategory.Gamepad;
        else if (upper.Contains("HEADSET") || upper.Contains("HEADPHONE") || upper.Contains("EARPHONE") || upper.Contains("BUDS") || upper.Contains("AIRPODS") || upper.Contains("WH-"))
            cat = DeviceCategory.Headset;
        else if (upper.Contains("MOUSE") || upper.Contains("MX MASTER"))
            cat = DeviceCategory.Mouse;
        else if (upper.Contains("KEYBOARD"))
            cat = DeviceCategory.Keyboard;

        var brand = (upper.Contains("DUALSENSE") || upper.Contains("SONY")) ? DeviceBrand.Sony : DeviceBrand.Other;
        return ("extra_bt_" + SanitizeKey(CleanBluetoothName(name)), brand, cat);
    }

    private static bool IsGenericBtServiceName(string name)
    {
        return name.Contains("蓝牙 LE 通用属性", StringComparison.OrdinalIgnoreCase)
            || name.Contains("通用访问配置文件", StringComparison.OrdinalIgnoreCase)
            || name.Contains("通用属性配置文件", StringComparison.OrdinalIgnoreCase)
            || name.Contains("设备标识服务", StringComparison.OrdinalIgnoreCase)
            || name.Contains("设备信息服务", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Generic Attribute", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Device Information Service", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Device Identification Service", StringComparison.OrdinalIgnoreCase)
            || (name.Contains("Bluetooth", StringComparison.OrdinalIgnoreCase) && name.Contains("Adapter", StringComparison.OrdinalIgnoreCase))
            || name.Contains("枚举器", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Enumerator", StringComparison.OrdinalIgnoreCase)
            || name.Contains("RFCOMM", StringComparison.OrdinalIgnoreCase)
            || name.Equals("蓝牙 HID 设备", StringComparison.OrdinalIgnoreCase);
    }

    private static string CleanBluetoothName(string name)
    {
        return name
            .Replace(" Hands-Free AG Audio", "", StringComparison.OrdinalIgnoreCase)
            .Replace(" Hands-Free AG", "", StringComparison.OrdinalIgnoreCase)
            .Replace(" Hands-Free", "", StringComparison.OrdinalIgnoreCase)
            .Replace(" Stereo", "", StringComparison.OrdinalIgnoreCase)
            .Replace(" Avrcp Transport", "", StringComparison.OrdinalIgnoreCase)
            .Trim();
    }

    private static string SanitizeKey(string s)
    {
        var sb = new StringBuilder();
        foreach (char c in s.ToLowerInvariant())
            if (char.IsLetterOrDigit(c)) sb.Append(c);
        return sb.Length > 0 ? sb.ToString() : "device";
    }

    private static byte? ReadByteProperty(uint devInst, DEVPROPKEY key)
    {
        uint size = 16;
        var buf = new byte[size];
        if (CM_Get_DevNode_PropertyW(devInst, ref key, out _, buf, ref size, 0) == CR_SUCCESS && size >= 1)
            return buf[0];
        return null;
    }

    private static bool? ReadBoolProperty(uint devInst, DEVPROPKEY key)
    {
        uint size = 16;
        var buf = new byte[size];
        if (CM_Get_DevNode_PropertyW(devInst, ref key, out _, buf, ref size, 0) == CR_SUCCESS && size >= 1)
            return buf[0] != 0;
        return null;
    }

    private static string? ReadStringProperty(uint devInst, DEVPROPKEY key)
    {
        uint size = 0;
        CM_Get_DevNode_PropertyW(devInst, ref key, out _, null, ref size, 0);
        if (size < 2 || size > 4096) return null;
        var buf = new byte[size];
        if (CM_Get_DevNode_PropertyW(devInst, ref key, out _, buf, ref size, 0) == CR_SUCCESS)
            return Encoding.Unicode.GetString(buf).TrimEnd('\0');
        return null;
    }

    private static List<string> SplitMultiSz(char[] buffer)
    {
        var list = new List<string>();
        int start = 0;
        for (int i = 0; i < buffer.Length; i++)
        {
            if (buffer[i] == '\0')
            {
                if (i == start) break;
                list.Add(new string(buffer, start, i - start));
                start = i + 1;
            }
        }
        return list;
    }
}
