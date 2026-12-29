using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using HidSharp;
using HidSharp.Reports;
using WirelessGearHub.Models;

namespace WirelessGearHub.Services.Backends;

public sealed class GamepadBackend
{
	private struct XINPUT_BATTERY_INFORMATION
	{
		public byte BatteryType;

		public byte BatteryLevel;
	}

	private struct XINPUT_GAMEPAD
	{
		public ushort wButtons;

		public byte bLeftTrigger;

		public byte bRightTrigger;

		public short sThumbLX;

		public short sThumbLY;

		public short sThumbRX;

		public short sThumbRY;
	}

	private struct XINPUT_STATE
	{
		public uint dwPacketNumber;

		public XINPUT_GAMEPAD Gamepad;
	}

	public sealed record FlydigiInfoResult(bool IsOnline, byte DeviceId, string ModelName, int? BatteryPercent, bool IsCharging, ConnectionType ConnectionType);

	public const int SonyVendorId = 1356;

	public const int NintendoVendorId = 1406;

	public const int MicrosoftVendorId = 1118;

	public const int FlydigiV1VendorId = 1204;

	public const int FlydigiV2VendorId = 14295;

	private const uint FlydigiVendorUsagePage = 65440u;

	public static readonly HashSet<int> SonyGamepadPids = new HashSet<int> { 3302, 3570, 1476, 2508, 2976 };

	public static readonly HashSet<int> NintendoGamepadPids = new HashSet<int> { 8198, 8199, 8201, 8206 };

	private static readonly Dictionary<int, string> GamepadVendorBrands = new Dictionary<int, string>
	{
		[1118] = "Xbox",
		[1356] = "PlayStation",
		[1406] = "Nintendo",
		[1204] = "飞智 Flydigi",
		[14295] = "飞智 Flydigi",
		[11720] = "8BitDo",
		[13623] = "GameSir",
		[8380] = "北通 Beitong",
		[12068] = "谷粒 GuliKit",
		[13920] = "墨将 BIGBIG WON",
		[3695] = "PDP",
		[8406] = "PowerA",
		[2821] = "ROG",
		[5426] = "Razer"
	};

	private const byte BATTERY_DEVTYPE_GAMEPAD = 0;

	private const byte BATTERY_TYPE_DISCONNECTED = 0;

	private const byte BATTERY_TYPE_WIRED = 1;

	private const byte BATTERY_TYPE_ALKALINE = 2;

	private const byte BATTERY_TYPE_NIMH = 3;

	private readonly ConcurrentDictionary<uint, XINPUT_GAMEPAD> _lastXInputGamepad = new ConcurrentDictionary<uint, XINPUT_GAMEPAD>();

	private readonly ConcurrentDictionary<string, DateTime> _lastActivityUtc = new ConcurrentDictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);

	private readonly ConcurrentDictionary<string, byte> _activeFlydigiSlots = new ConcurrentDictionary<string, byte>(StringComparer.OrdinalIgnoreCase);

	private int _lastXInputConnectedMask = -1;

	private int _activityPollTick;

	private const int TriggerActivityDeadzone = 12;

	private const int StickActivityDeadzone = 3200;

	private static bool HasMeaningfulInput(in XINPUT_GAMEPAD prev, in XINPUT_GAMEPAD curr)
	{
		if (curr.wButtons != prev.wButtons) return true;
		if (Math.Abs(curr.bLeftTrigger - prev.bLeftTrigger) >= TriggerActivityDeadzone) return true;
		if (Math.Abs(curr.bRightTrigger - prev.bRightTrigger) >= TriggerActivityDeadzone) return true;
		if (Math.Abs(curr.sThumbLX - prev.sThumbLX) >= StickActivityDeadzone) return true;
		if (Math.Abs(curr.sThumbLY - prev.sThumbLY) >= StickActivityDeadzone) return true;
		if (Math.Abs(curr.sThumbRX - prev.sThumbRX) >= StickActivityDeadzone) return true;
		if (Math.Abs(curr.sThumbRY - prev.sThumbRY) >= StickActivityDeadzone) return true;
		return false;
	}

	[DllImport("xinput1_4.dll")]
	private static extern uint XInputGetState(uint dwUserIndex, out XINPUT_STATE pState);

	[DllImport("xinput1_4.dll")]
	private static extern uint XInputGetBatteryInformation(uint dwUserIndex, byte devType, out XINPUT_BATTERY_INFORMATION pBatteryInformation);

	private static OpenConfiguration SharedOpenConfig()
	{
		OpenConfiguration openConfiguration = new OpenConfiguration();
		openConfiguration.SetOption(OpenOption.Exclusive, false);
		openConfiguration.SetOption(OpenOption.Interruptible, true);
		openConfiguration.SetOption(OpenOption.Priority, 5);
		return openConfiguration;
	}

	public void ResetCaches()
	{
		_lastXInputGamepad.Clear();
		_lastXInputConnectedMask = -1;
	}

	public bool PollLiveActivity()
	{
		_activityPollTick++;
		int prevMask = _lastXInputConnectedMask;
		// When no XInput controller is attached, check slot 0 every tick and slots 1..3 every 3rd tick (6s)
		uint maxSlots = (prevMask == 0 && _activityPollTick % 3 != 0) ? 1u : 4u;
		int mask = prevMask == -1 ? 0 : (maxSlots == 1u ? 0 : 0);
		try
		{
			for (uint i = 0u; i < maxSlots; i++)
			{
				if (XInputGetState(i, out var pState) == 0)
				{
					mask |= 1 << (int)i;
					string key = $"{"gamepad:"}xinput:{i}";
					// Compare actual buttons/triggers/sticks (NOT raw dwPacketNumber!) so resting Hall-effect
					// sticks on charging docks emitting ±1~15 LSB jitter don't inflate usage stats.
					if (_lastXInputGamepad.TryGetValue(i, out var prevPad) && HasMeaningfulInput(prevPad, pState.Gamepad))
					{
						DateTime now = DateTime.UtcNow;
						_lastActivityUtc[key] = now;
						foreach (string flyKey in _activeFlydigiSlots.Keys)
						{
							_lastActivityUtc[flyKey] = now;
						}
					}
					_lastXInputGamepad[i] = pState.Gamepad;
				}
				else
				{
					_lastXInputGamepad.TryRemove(i, out _);
				}
			}
		}
		catch
		{
		}
		int oldMask = Interlocked.Exchange(ref _lastXInputConnectedMask, mask);
		if (oldMask != -1)
		{
			return oldMask != mask;
		}
		return false;
	}

	public double SecondsSinceLastActivity(string slotKey)
	{
		if (_lastActivityUtc.TryGetValue(slotKey, out var value))
		{
			return Math.Max(0.0, (DateTime.UtcNow - value).TotalSeconds);
		}
		return double.MaxValue;
	}

	public (List<HardwareReading> Readings, HashSet<string> ConsumedBtSlots) PollAll(IReadOnlyList<HardwareReading> btReadings, IReadOnlyList<HidDevice>? allHidSnapshot = null)
	{
		List<HardwareReading> list = new List<HardwareReading>();
		HashSet<string> hashSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		List<HardwareReading> list2 = btReadings.Where((HardwareReading r) => r.Category == DeviceCategory.Gamepad && r.IsConnected).ToList();
		List<HidDevice> allHid;
		try
		{
			allHid = allHidSnapshot != null ? allHidSnapshot.ToList() : DeviceList.Local.GetHidDevices().ToList();
		}
		catch
		{
			allHid = new List<HidDevice>();
		}
		int skipFirstXInputCount = PollFlydigiControllers(allHid, list2, list, hashSet);
		PollPlayStationControllers(allHid, list2, list, hashSet);
		PollNintendoControllers(allHid, list2, list, hashSet);
		PollXInputControllers(allHid, list2, list, hashSet, skipFirstXInputCount);
		foreach (HardwareReading item in list2)
		{
			if (!hashSet.Contains(item.SlotKey))
			{
				hashSet.Add(item.SlotKey);
				string brandLabelOverride = InferGamepadBrandLabel(item.ModelName, 0);
				list.Add(new HardwareReading
				{
					SlotKey = "gamepad:bt:" + SanitizeKey(item.ModelName),
					Brand = item.Brand,
					BrandLabelOverride = brandLabelOverride,
					Category = DeviceCategory.Gamepad,
					ModelName = item.ModelName,
					IsConnected = true,
					DonglePresent = false,
					BatteryPercent = item.BatteryPercent,
					IsCharging = item.IsCharging,
					ConnectionType = ConnectionType.Bluetooth,
					Source = "Windows 蓝牙手柄电量"
				});
			}
		}
		return (Readings: list, ConsumedBtSlots: hashSet);
	}

	private int PollFlydigiControllers(List<HidDevice> allHid, List<HardwareReading> btGamepads, List<HardwareReading> results, HashSet<string> consumedBt)
	{
		HashSet<string> consumedBt2 = consumedBt;
		int num = 0;
		foreach (IGrouping<int, HidDevice> item in from d in allHid
			where d.VendorID == 14295
			group d by d.ProductID)
		{
			int key = item.Key;
			List<HidDevice> list = item.OrderByDescending(IsFlydigiVendorCollection).ThenByDescending((HidDevice d) => SafeMaxOutputLen(d) >= 6 && SafeMaxInputLen(d) >= 16).ToList();
			string prodName = FirstProductName(list);
			// P1-2 FIX: Exclude Flydigi charging docks (e.g. PID 0x6001 "Flydigi CD2") so they don't show up as ghost offline gamepads.
			if (key == 0x6001 || prodName.Contains("CD2", StringComparison.OrdinalIgnoreCase) || prodName.Contains("DOCK", StringComparison.OrdinalIgnoreCase) || prodName.Contains("CHARGER", StringComparison.OrdinalIgnoreCase))
			{
				continue;
			}
			FlydigiInfoResult flydigiInfoResult = null;
			foreach (HidDevice item2 in list)
			{
				flydigiInfoResult = QueryFlydigiV2Info(item2, key);
				if ((object)flydigiInfoResult != null)
				{
					break;
				}
			}
			string slotKey = $"{"gamepad:"}flydigi:{14295:X4}:{key:X4}";
			if ((object)flydigiInfoResult != null && flydigiInfoResult.IsOnline)
			{
				num++;
				_activeFlydigiSlots[slotKey] = 1;
				results.Add(new HardwareReading
				{
					SlotKey = slotKey,
					Brand = DeviceBrand.Other,
					BrandLabelOverride = "飞智 Flydigi",
					Category = DeviceCategory.Gamepad,
					ModelName = flydigiInfoResult.ModelName,
					IsConnected = true,
					DonglePresent = true,
					BatteryPercent = flydigiInfoResult.BatteryPercent,
					IsCharging = flydigiInfoResult.IsCharging,
					ConnectionType = flydigiInfoResult.ConnectionType,
					Source = "飞智 HID V2 (5A A5)"
				});
			}
			else
			{
				_activeFlydigiSlots.TryRemove(slotKey, out _);
				results.Add(new HardwareReading
				{
					SlotKey = slotKey,
					Brand = DeviceBrand.Other,
					BrandLabelOverride = "飞智 Flydigi",
					Category = DeviceCategory.Gamepad,
					ModelName = ResolveFlydigiModelName(0, key, prodName),
					IsConnected = false,
					DonglePresent = true,
					BatteryPercent = null,
					IsCharging = false,
					ConnectionType = ConnectionType.Wireless24G,
					Source = "飞智接收器（休眠/未开机）"
				});
			}
		}
		foreach (IGrouping<int, HidDevice> item3 in from d in allHid
			where d.VendorID == 1204 && (d.ProductID == 9234 || IsFlydigiVendorCollection(d))
			group d by d.ProductID)
		{
			int key2 = item3.Key;
			List<HidDevice> list2 = item3.OrderByDescending(IsFlydigiVendorCollection).ThenByDescending((HidDevice d) => d.DevicePath.Contains("mi_02", StringComparison.OrdinalIgnoreCase)).ToList();
			FlydigiInfoResult flydigiInfoResult2 = null;
			foreach (HidDevice item4 in list2)
			{
				flydigiInfoResult2 = QueryFlydigiV1Info(item4, key2);
				if ((object)flydigiInfoResult2 != null)
				{
					break;
				}
			}
			HardwareReading hardwareReading = btGamepads.FirstOrDefault((HardwareReading b) => !consumedBt2.Contains(b.SlotKey) && (b.ModelName.Contains("Flydigi", StringComparison.OrdinalIgnoreCase) || b.ModelName.Contains("Vader", StringComparison.OrdinalIgnoreCase) || b.ModelName.Contains("Apex", StringComparison.OrdinalIgnoreCase) || b.ModelName.Contains("飞智")));
			if (hardwareReading != null)
			{
				consumedBt2.Add(hardwareReading.SlotKey);
			}
			if ((object)flydigiInfoResult2 != null && flydigiInfoResult2.IsOnline)
			{
				num++;
				results.Add(new HardwareReading
				{
					SlotKey = $"{"gamepad:"}flydigi:{1204:X4}:{key2:X4}",
					Brand = DeviceBrand.Other,
					BrandLabelOverride = "飞智 Flydigi",
					Category = DeviceCategory.Gamepad,
					ModelName = flydigiInfoResult2.ModelName,
					IsConnected = true,
					DonglePresent = true,
					BatteryPercent = (flydigiInfoResult2.BatteryPercent ?? hardwareReading?.BatteryPercent),
					IsCharging = flydigiInfoResult2.IsCharging,
					ConnectionType = flydigiInfoResult2.ConnectionType,
					Source = (flydigiInfoResult2.BatteryPercent.HasValue ? "飞智 HID V1" : ((hardwareReading != null) ? "飞智 HID V1 + 蓝牙电量" : "飞智 HID V1"))
				});
			}
		}
		return num;
	}

	public static byte[] BuildFlydigiV2Packet(byte reportId, byte cmd, byte[]? payload = null, int totalLen = 32)
	{
		int num = ((payload != null) ? payload.Length : 0);
		int val = 5 + num + 1;
		byte[] array = new byte[Math.Max(totalLen, val)];
		array[0] = reportId;
		array[1] = 90;
		array[2] = 165;
		array[3] = cmd;
		array[4] = (byte)(num + 2);
		if (payload != null && num > 0)
		{
			Array.Copy(payload, 0, array, 5, num);
		}
		int num2 = 0;
		for (int i = 3; i < 5 + num; i++)
		{
			num2 = (num2 + array[i]) & 0xFF;
		}
		array[5 + num] = (byte)num2;
		return array;
	}

	public static FlydigiInfoResult? ParseFlydigiV2InfoReply(byte[] buf, int len, int pid, string? fallbackProduct = null)
	{
		if (buf == null || len < 12)
		{
			return null;
		}
		int num = -1;
		for (int i = 0; i <= Math.Min(4, len - 12); i++)
		{
			if (buf[i] == 90 && buf[i + 1] == 165)
			{
				num = i;
				break;
			}
		}
		if (num < 0 || num + 12 > len)
		{
			return null;
		}
		if (buf[num + 2] != 1)
		{
			return null;
		}
		if (buf[num + 3] == 0)
		{
			return null;
		}
		byte b = buf[num + 5];
		byte b2 = buf[num + 6];
		byte num2 = buf[num + 11];
		int num3 = (num2 >> 4) & 0xF;
		int num4 = num2 & 0xF;
		bool flag = pid == 9474 || (b >= 149 && b <= 165) || num4 > 5;
		int num5 = num3;
		int? num6;
		if ((uint)num5 > 1u)
		{
			if (num5 != 2)
			{
				goto IL_00dd;
			}
			num6 = 100;
		}
		else
		{
			if (num4 <= 0)
			{
				goto IL_00dd;
			}
			num6 = Math.Clamp(flag ? (num4 * 10) : (num4 * 20), 5, 100);
		}
		goto IL_00e9;
		IL_00dd:
		num6 = null;
		goto IL_00e9;
		IL_00e9:
		int? batteryPercent = num6;
		bool flag2 = (uint)(num3 - 1) <= 1u;
		bool isCharging = flag2;
		if (b == 0 && !batteryPercent.HasValue)
		{
			return null;
		}
		ConnectionType connectionType = ((b2 != 0) ? ConnectionType.Wireless24G : ConnectionType.UsbWired);
		string modelName = ResolveFlydigiModelName(b, pid, fallbackProduct);
		return new FlydigiInfoResult(IsOnline: true, b, modelName, batteryPercent, isCharging, connectionType);
	}

	public static FlydigiInfoResult? ParseFlydigiV1InfoReply(byte[] buf, int len, int pid, string? fallbackProduct = null)
	{
		if (buf == null || len < 16)
		{
			return null;
		}
		int num = (((buf[0] != 4 && buf[0] != 5) || len < 16 || buf[15] != 236) ? ((len >= 17 && buf[16] == 236) ? 1 : (-1)) : 0);
		if (num < 0)
		{
			return null;
		}
		byte b = buf[num + 3];
		if (b == 0)
		{
			return null;
		}
		ConnectionType connectionType = ((buf[num + 13] != 1) ? ConnectionType.Wireless24G : ConnectionType.UsbWired);
		string modelName = ResolveFlydigiModelName(b, pid, fallbackProduct);
		return new FlydigiInfoResult(IsOnline: true, b, modelName, null, IsCharging: false, connectionType);
	}

	public static string ResolveFlydigiModelName(byte deviceId, int pid, string? fallbackProduct = null)
	{
		string text;
		switch (deviceId)
		{
		case 19:
			text = "飞智 八爪鱼 2 (Apex 2)";
			break;
		case 24:
		case 26:
		case 29:
			text = "飞智 八爪鱼 3 (Apex 3)";
			break;
		case 84:
			text = "飞智 八爪鱼 4 (Apex 4)";
			break;
		case 128:
		case 129:
		case 133:
		case 134:
			text = "飞智 八爪鱼 5 (Apex 5)";
			break;
		case 149:
			text = "飞智 八爪鱼 6 (Apex 6)";
			break;
		case 150:
			text = "飞智 八爪鱼 6 Pro (Apex 6 Pro)";
			break;
		case 152:
			text = "飞智 八爪鱼 6 Pro 影之刃零版";
			break;
		case 153:
			text = "飞智 绝区零联名手柄";
			break;
		case 154:
			text = "飞智 崩铁白厄联名手柄";
			break;
		case 155:
		case 156:
			text = "飞智 八爪鱼 6 终末地联名版";
			break;
		case 157:
			text = "飞智 八爪鱼 6 Pro EVA 联名版";
			break;
		case 20:
		case 21:
		case 23:
			text = "飞智 黑武士 2 (Vader 2)";
			break;
		case 22:
			text = "飞智 黑武士 2 Pro (Vader 2 Pro)";
			break;
		case 28:
			text = "飞智 黑武士 3 (Vader 3)";
			break;
		case 80:
		case 81:
			text = "飞智 黑武士 3 Pro (Vader 3 Pro)";
			break;
		case 85:
		case 91:
		case 105:
			text = "飞智 黑武士 4 Pro (Vader 4 Pro)";
			break;
		case 130:
			text = "飞智 黑武士 5 Pro (Vader 5 Pro)";
			break;
		default:
			text = null;
			break;
		}
		string text2 = text;
		if (text2 != null)
		{
			return text2;
		}
		switch (pid)
		{
		case 9474:
			return "飞智 八爪鱼 6 (Apex 6)";
		case 9473:
			return "飞智 八爪鱼 5 (Apex 5)";
		case 9217:
			return "飞智 黑武士 5 Pro (Vader 5 Pro)";
		default:
			if (!string.IsNullOrWhiteSpace(fallbackProduct))
			{
				return fallbackProduct;
			}
			return $"飞智无线手柄 ({pid:X4})";
		}
	}

	private static FlydigiInfoResult? QueryFlydigiV2Info(HidDevice dev, int pid)
	{
		int num = SafeMaxOutputLen(dev);
		int num2 = SafeMaxInputLen(dev);
		if (num < 6 || num2 < 12)
		{
			return null;
		}
		List<byte> list = new List<byte>();
		try
		{
			ReportDescriptor? desc = HidSafeOpener.GetReportDescriptor(dev);
			if (desc != null)
			{
				foreach (Report outputReport in desc.OutputReports)
				{
					if (!list.Contains(outputReport.ReportID))
					{
						list.Add(outputReport.ReportID);
					}
				}
			}
		}
		catch
		{
		}
		byte[] array = new byte[3] { 3, 0, 33 };
		foreach (byte item in array)
		{
			if (!list.Contains(item))
			{
				list.Add(item);
			}
		}
		string fallbackProduct = HidSafeOpener.GetProductName(dev);
		try
		{
			if (!HidSafeOpener.TryOpen(dev, SharedOpenConfig(), out HidStream? hidStream) || hidStream == null)
			{
				return null;
			}
			using (hidStream)
			{
				hidStream.ReadTimeout = 100;
				hidStream.WriteTimeout = 200;
				foreach (byte item2 in list)
				{
					try
					{
						byte[] array2 = BuildFlydigiV2Packet(item2, 1, null, num);
						hidStream.Write(array2, 0, array2.Length);
						byte[] array3 = new byte[num2];
						for (int j = 0; j < 6; j++)
						{
							int len;
							try
							{
								len = hidStream.Read(array3, 0, array3.Length);
							}
							catch (TimeoutException)
							{
								break;
							}
							FlydigiInfoResult? flydigiInfoResult = ParseFlydigiV2InfoReply(array3, len, pid, fallbackProduct);
							if ((object?)flydigiInfoResult != null)
							{
								return flydigiInfoResult;
							}
						}
					}
					catch
					{
					}
				}
			}
		}
		catch
		{
		}
		return null;
	}

	private static FlydigiInfoResult? QueryFlydigiV1Info(HidDevice dev, int pid)
	{
		int num = SafeMaxOutputLen(dev);
		int num2 = SafeMaxInputLen(dev);
		if (num < 12 || num2 < 16)
		{
			return null;
		}
		string fallbackProduct = HidSafeOpener.GetProductName(dev);
		try
		{
			if (!HidSafeOpener.TryOpen(dev, SharedOpenConfig(), out HidStream? hidStream) || hidStream == null)
			{
				return null;
			}
			using (hidStream)
			{
				hidStream.ReadTimeout = 80;
				hidStream.WriteTimeout = 200;
				byte[] array = new byte[num];
				array[0] = 5;
				array[1] = 236;
				hidStream.Write(array, 0, array.Length);
				byte[] array2 = new byte[num2];
				for (int i = 0; i < 8; i++)
				{
					int len;
					try
					{
						len = hidStream.Read(array2, 0, array2.Length);
					}
					catch (TimeoutException)
					{
						break;
					}
					FlydigiInfoResult? flydigiInfoResult = ParseFlydigiV1InfoReply(array2, len, pid, fallbackProduct);
					if ((object?)flydigiInfoResult != null)
					{
						return flydigiInfoResult;
					}
				}
			}
		}
		catch
		{
		}
		return null;
	}

	private static bool IsFlydigiVendorCollection(HidDevice dev)
	{
		ReportDescriptor? desc = HidSafeOpener.GetReportDescriptor(dev);
		if (desc == null) return false;
		foreach (DeviceItem deviceItem in desc.DeviceItems)
		{
			foreach (uint allValue in deviceItem.Usages.GetAllValues())
			{
				if (allValue >> 16 == 65440)
				{
					return true;
				}
			}
		}
		return false;
	}

	private static int SafeMaxOutputLen(HidDevice dev) => HidSafeOpener.GetMaxOutputLen(dev);

	public static string DumpFlydigiDiagnostics()
	{
		StringBuilder stringBuilder = new StringBuilder();
		try
		{
			List<HidDevice> list = DeviceList.Local.GetHidDevices(14295).Concat(DeviceList.Local.GetHidDevices(1204)).ToList();
			StringBuilder stringBuilder2 = stringBuilder;
			StringBuilder stringBuilder3 = stringBuilder2;
			StringBuilder.AppendInterpolatedStringHandler handler = new StringBuilder.AppendInterpolatedStringHandler(49, 1, stringBuilder2);
			handler.AppendLiteral("\n[飞智 Flydigi HID 诊断] 共 ");
			handler.AppendFormatted(list.Count);
			handler.AppendLiteral(" 个节点 (VID 0x37D7 / 0x04B4)");
			stringBuilder3.AppendLine(ref handler);
			foreach (HidDevice item in list)
			{
				string value = "";
				try
				{
					value = item.GetProductName() ?? "";
				}
				catch
				{
				}
				bool value2 = IsFlydigiVendorCollection(item);
				stringBuilder2 = stringBuilder;
				StringBuilder stringBuilder4 = stringBuilder2;
				handler = new StringBuilder.AppendInterpolatedStringHandler(39, 7, stringBuilder2);
				handler.AppendLiteral("  VID=0x");
				handler.AppendFormatted(item.VendorID, "X4");
				handler.AppendLiteral(" PID=0x");
				handler.AppendFormatted(item.ProductID, "X4");
				handler.AppendLiteral(" '");
				handler.AppendFormatted(value);
				handler.AppendLiteral("' FFA0=");
				handler.AppendFormatted(value2);
				handler.AppendLiteral(" Out=");
				handler.AppendFormatted(SafeMaxOutputLen(item));
				handler.AppendLiteral(" In=");
				handler.AppendFormatted(SafeMaxInputLen(item));
				handler.AppendLiteral(" Path=");
				handler.AppendFormatted(item.DevicePath);
				stringBuilder4.AppendLine(ref handler);
			}
		}
		catch (Exception ex)
		{
			StringBuilder stringBuilder2 = stringBuilder;
			StringBuilder stringBuilder5 = stringBuilder2;
			StringBuilder.AppendInterpolatedStringHandler handler = new StringBuilder.AppendInterpolatedStringHandler(10, 1, stringBuilder2);
			handler.AppendLiteral("  飞智诊断异常: ");
			handler.AppendFormatted(ex.Message);
			stringBuilder5.AppendLine(ref handler);
		}
		return stringBuilder.ToString();
	}

	private void PollPlayStationControllers(List<HidDevice> allHid, List<HardwareReading> btGamepads, List<HardwareReading> results, HashSet<string> consumedBt)
	{
		HashSet<string> consumedBt2 = consumedBt;
		foreach (IGrouping<int, HidDevice> item in from d in allHid
			where d.VendorID == 1356 && SonyGamepadPids.Contains(d.ProductID)
			group d by d.ProductID)
		{
			int key = item.Key;
			bool flag = ((key == 3302 || key == 3570) ? true : false);
			bool flag2 = flag;
			string modelName = key switch
			{
				3302 => "Sony DualSense 无线手柄", 
				3570 => "Sony DualSense Edge 手柄", 
				1476 => "Sony DualShock 4 (v1)", 
				2508 => "Sony DualShock 4 (v2)", 
				2976 => "Sony DualShock 4 无线适配器", 
				_ => "Sony PlayStation 手柄", 
			};
			(int, bool, ConnectionType)? tuple = null;
			foreach (HidDevice item2 in item)
			{
				int num = SafeMaxInputLen(item2);
				if (num < 10)
				{
					continue;
				}
				try
				{
					if (HidSafeOpener.TryOpen(item2, SharedOpenConfig(), out HidStream? hidStream) && hidStream != null)
					{
						using (hidStream)
						{
							hidStream.ReadTimeout = 120;
							byte[] array = new byte[num];
							for (int i = 0; i < 3; i++)
							{
								int num2 = hidStream.Read(array, 0, array.Length);
								if (num2 > 0)
								{
									tuple = (flag2 ? ParseDualSenseReport(array, num2) : ParseDualShock4Report(array, num2));
									if (tuple.HasValue)
									{
										break;
									}
								}
							}
						}
					}
				}
				catch
				{
				}
				if (tuple.HasValue)
				{
					break;
				}
			}
			HardwareReading hardwareReading = btGamepads.FirstOrDefault((HardwareReading b) => !consumedBt2.Contains(b.SlotKey) && (b.ModelName.Contains("DualSense", StringComparison.OrdinalIgnoreCase) || b.ModelName.Contains("Wireless Controller", StringComparison.OrdinalIgnoreCase) || b.ModelName.Contains("DualShock", StringComparison.OrdinalIgnoreCase)));
			if (hardwareReading != null)
			{
				consumedBt2.Add(hardwareReading.SlotKey);
			}
			int? batteryPercent = (tuple.HasValue ? new int?(tuple.GetValueOrDefault().Item1) : hardwareReading?.BatteryPercent);
			bool isCharging = tuple?.Item2 ?? false;
			ConnectionType connectionType = (ConnectionType)(((int?)tuple?.Item3) ?? ((hardwareReading != null) ? 3 : 4));
			results.Add(new HardwareReading
			{
				SlotKey = $"{"gamepad:"}sony:{key:X4}",
				Brand = DeviceBrand.Sony,
				BrandLabelOverride = "PlayStation",
				Category = DeviceCategory.Gamepad,
				ModelName = modelName,
				IsConnected = true,
				DonglePresent = true,
				BatteryPercent = batteryPercent,
				IsCharging = isCharging,
				ConnectionType = connectionType,
				Source = (tuple.HasValue ? "PlayStation HID" : "Windows 蓝牙手柄电量")
			});
		}
	}

	private void PollNintendoControllers(List<HidDevice> allHid, List<HardwareReading> btGamepads, List<HardwareReading> results, HashSet<string> consumedBt)
	{
		HashSet<string> consumedBt2 = consumedBt;
		foreach (IGrouping<int, HidDevice> item in from d in allHid
			where d.VendorID == 1406 && NintendoGamepadPids.Contains(d.ProductID)
			group d by d.ProductID)
		{
			int key = item.Key;
			string modelName = key switch
			{
				8201 => "Nintendo Switch Pro 手柄", 
				8198 => "Nintendo Joy-Con (L)", 
				8199 => "Nintendo Joy-Con (R)", 
				_ => "Nintendo Switch 手柄", 
			};
			(int, bool)? tuple = null;
			foreach (HidDevice item2 in item)
			{
				int num = SafeMaxInputLen(item2);
				if (num < 12)
				{
					continue;
				}
				try
				{
					if (HidSafeOpener.TryOpen(item2, SharedOpenConfig(), out HidStream? hidStream) && hidStream != null)
					{
						using (hidStream)
						{
							hidStream.ReadTimeout = 120;
							byte[] array = new byte[num];
							for (int i = 0; i < 3; i++)
							{
								int len = hidStream.Read(array, 0, array.Length);
								tuple = ParseSwitchProReport(array, len);
								if (tuple.HasValue)
								{
									break;
								}
							}
						}
					}
				}
				catch
				{
				}
				if (tuple.HasValue)
				{
					break;
				}
			}
			HardwareReading hardwareReading = btGamepads.FirstOrDefault((HardwareReading b) => !consumedBt2.Contains(b.SlotKey) && (b.ModelName.Contains("Pro Controller", StringComparison.OrdinalIgnoreCase) || b.ModelName.Contains("Joy-Con", StringComparison.OrdinalIgnoreCase)));
			if (hardwareReading != null)
			{
				consumedBt2.Add(hardwareReading.SlotKey);
			}
			results.Add(new HardwareReading
			{
				SlotKey = $"{"gamepad:"}nintendo:{key:X4}",
				Brand = DeviceBrand.Other,
				BrandLabelOverride = "Nintendo",
				Category = DeviceCategory.Gamepad,
				ModelName = modelName,
				IsConnected = true,
				DonglePresent = true,
				BatteryPercent = (tuple.HasValue ? new int?(tuple.GetValueOrDefault().Item1) : hardwareReading?.BatteryPercent),
				IsCharging = (tuple?.Item2 ?? false),
				ConnectionType = ((hardwareReading == null) ? ConnectionType.Wireless24G : ConnectionType.Bluetooth),
				Source = (tuple.HasValue ? "Nintendo Switch HID" : "Windows 蓝牙手柄电量")
			});
		}
	}

	private void PollXInputControllers(List<HidDevice> allHid, List<HardwareReading> btGamepads, List<HardwareReading> results, HashSet<string> consumedBt, int skipFirstXInputCount = 0)
	{
		HashSet<string> consumedBt2 = consumedBt;
		List<(int, int, string, bool)> list = (from d in allHid
			where d.VendorID > 0 && d.VendorID != 1356 && d.VendorID != 1406 && d.VendorID != 14295 && d.VendorID != 1204
			group d by (VendorID: d.VendorID, ProductID: d.ProductID) into g
			select (Vid: g.Key.VendorID, Pid: g.Key.ProductID, Name: FirstProductName(g), IsStandardPad: g.Any(IsHidGamepadNode)) into x
			where x.IsStandardPad || (x.Vid != 1118 && GamepadVendorBrands.ContainsKey(x.Vid)) || LooksLikeThirdPartyGamepadName(x.Name)
			orderby x.Vid != 1118 descending, !string.IsNullOrWhiteSpace(x.Name) descending
			select x).ToList();
		int num = 0;
		int num2 = 0;
		for (uint num3 = 0u; num3 < 4; num3++)
		{
			XINPUT_STATE pState;
			try
			{
				if (XInputGetState(num3, out pState) != 0)
				{
					continue;
				}
			}
			catch
			{
				break;
			}
			string text = $"{"gamepad:"}xinput:{num3}";
			if (_lastXInputGamepad.TryGetValue(num3, out var prevPad) && HasMeaningfulInput(prevPad, pState.Gamepad))
			{
				DateTime utcNow = DateTime.UtcNow;
				_lastActivityUtc[text] = utcNow;
				foreach (HardwareReading item in results.Where((HardwareReading x) => x.SlotKey.StartsWith("gamepad:flydigi:", StringComparison.OrdinalIgnoreCase)))
				{
					_lastActivityUtc[item.SlotKey] = utcNow;
				}
			}
			_lastXInputGamepad[num3] = pState.Gamepad;
			if (num2 < skipFirstXInputCount)
			{
				num2++;
				continue;
			}
			string slotKey = text;
			XINPUT_BATTERY_INFORMATION pBatteryInformation = default(XINPUT_BATTERY_INFORMATION);
			bool flag = false;
			try
			{
				flag = XInputGetBatteryInformation(num3, 0, out pBatteryInformation) == 0;
			}
			catch
			{
			}
			(int?, bool, ConnectionType) tuple = (flag ? MapXInputBattery(pBatteryInformation.BatteryType, pBatteryInformation.BatteryLevel) : (null, false, ConnectionType.Wireless24G));
			HardwareReading hardwareReading = btGamepads.FirstOrDefault((HardwareReading b) => !consumedBt2.Contains(b.SlotKey) && !b.ModelName.Contains("DualSense", StringComparison.OrdinalIgnoreCase) && !b.ModelName.Contains("DualShock", StringComparison.OrdinalIgnoreCase) && !b.ModelName.Contains("Pro Controller", StringComparison.OrdinalIgnoreCase) && !b.ModelName.Contains("Joy-Con", StringComparison.OrdinalIgnoreCase));
			int? batteryPercent = tuple.Item1;
			ConnectionType connectionType = tuple.Item3;
			string source = "Windows XInput";
			string text2 = string.Empty;
			string text3 = "XInput 手柄";
			if (hardwareReading != null && tuple.Item3 != ConnectionType.UsbWired)
			{
				consumedBt2.Add(hardwareReading.SlotKey);
				if (hardwareReading.BatteryPercent.HasValue)
				{
					batteryPercent = hardwareReading.BatteryPercent;
					source = "XInput + Windows 蓝牙电量";
				}
				connectionType = ConnectionType.Bluetooth;
				text2 = hardwareReading.ModelName;
				text3 = InferGamepadBrandLabel(text2, 0);
			}
			else if (num < list.Count)
			{
				(int, int, string, bool) tuple2 = list[num++];
				text2 = (string.IsNullOrWhiteSpace(tuple2.Item3) ? $"{InferGamepadBrandLabel("", tuple2.Item1)} 手柄 ({tuple2.Item1:X4}:{tuple2.Item2:X4})" : tuple2.Item3);
				text3 = InferGamepadBrandLabel(text2, tuple2.Item1);
				if (tuple2.Item1 != 1118 && connectionType == ConnectionType.UsbWired)
				{
					connectionType = ConnectionType.Wireless24G;
				}
			}
			if (string.IsNullOrWhiteSpace(text2))
			{
				text2 = ((num3 == 0) ? "通用 XInput 手柄" : $"通用 XInput 手柄 #{num3 + 1}");
			}
			results.Add(new HardwareReading
			{
				SlotKey = slotKey,
				Brand = ((!(text3 == "ROG")) ? ((text3 == "Razer") ? DeviceBrand.Razer : DeviceBrand.Other) : DeviceBrand.ROG),
				BrandLabelOverride = text3,
				Category = DeviceCategory.Gamepad,
				ModelName = text2,
				IsConnected = true,
				DonglePresent = true,
				BatteryPercent = batteryPercent,
				IsCharging = tuple.Item2,
				ConnectionType = connectionType,
				Source = source
			});
		}
	}

	private static bool LooksLikeThirdPartyGamepadName(string? name)
	{
		if (string.IsNullOrWhiteSpace(name))
		{
			return false;
		}
		string text = name.ToUpperInvariant();
		if (!text.Contains("FLYDIGI") && !text.Contains("VADER") && !text.Contains("APEX") && !text.Contains("DIREWOLF") && !text.Contains("8BITDO") && !text.Contains("GAMESIR") && !text.Contains("CYCLONE") && !text.Contains("TARANTULA") && !text.Contains("NOVA LITE") && !text.Contains("BEITONG") && !text.Contains("ZEUS") && !text.Contains("ASURA") && !text.Contains("GULIKIT") && !text.Contains("KK3") && !text.Contains("BIGBIG") && !text.Contains("RAINBOW") && !text.Contains("GALE") && !text.Contains("RAIKIRI") && !text.Contains("WOLVERINE") && !text.Contains("MACHENIKE") && !text.Contains("EASYSMX") && !text.Contains("DAREU") && !text.Contains("PXN") && !name.Contains("飞智") && !name.Contains("北通") && !name.Contains("小鸡") && !name.Contains("墨将") && !name.Contains("谷粒") && !name.Contains("八位堂"))
		{
			return name.Contains("手柄");
		}
		return true;
	}

	public static (int Percent, bool Charging, ConnectionType Conn)? ParseDualSenseReport(byte[] buf, int len)
	{
		if (buf == null || len < 54)
		{
			return null;
		}
		int num;
		ConnectionType item;
		if (buf[0] == 1 && len >= 54)
		{
			num = 53;
			item = ConnectionType.UsbWired;
		}
		else
		{
			if (buf[0] != 49 || len < 55)
			{
				return null;
			}
			num = 54;
			item = ConnectionType.Bluetooth;
		}
		byte num2 = buf[num];
		int num3 = num2 & 0xF;
		int num4 = (num2 >> 4) & 0xF;
		if (num4 > 2 && num4 != 10 && num4 != 11)
		{
			return null;
		}
		int item2 = ((num4 == 2) ? 100 : Math.Clamp((num3 >= 10) ? 100 : (num3 * 10 + 5), 5, 100));
		bool flag = (uint)(num4 - 1) <= 1u;
		bool item3 = flag;
		return (item2, item3, item);
	}

	public static (int Percent, bool Charging, ConnectionType Conn)? ParseDualShock4Report(byte[] buf, int len)
	{
		if (buf == null || len < 31)
		{
			return null;
		}
		int num;
		ConnectionType item;
		if (buf[0] == 1 && len >= 31)
		{
			num = 30;
			item = ConnectionType.UsbWired;
		}
		else
		{
			if (buf[0] != 17 || len < 33)
			{
				return null;
			}
			num = 32;
			item = ConnectionType.Bluetooth;
		}
		byte num2 = buf[num];
		bool flag = (num2 & 0x10) != 0;
		int num3 = num2 & 0xF;
		return (flag ? Math.Clamp((num3 >= 10) ? 100 : (num3 * 10), 5, 100) : Math.Clamp((num3 >= 10) ? 100 : (num3 * 10 + 5), 5, 100), flag, item);
	}

	public static (int Percent, bool Charging)? ParseSwitchProReport(byte[] buf, int len)
	{
		if (buf == null || len < 4)
		{
			return null;
		}
		if (buf[0] != 48 && buf[0] != 33)
		{
			return null;
		}
		int num = (buf[2] >> 4) & 0xF;
		bool item = (num & 1) != 0;
		int num2 = (num >> 1) & 7;
		int item2 = ((num2 >= 4) ? 100 : (num2 switch
		{
			3 => 75, 
			2 => 50, 
			1 => 25, 
			_ => 5, 
		}));
		return (item2, item);
	}

	public static (int? Percent, bool Charging, ConnectionType Connection) MapXInputBattery(byte batteryType, byte batteryLevel)
	{
		bool flag;
		switch (batteryType)
		{
		case 1:
			return (Percent: null, Charging: false, Connection: ConnectionType.UsbWired);
		case 2:
		case 3:
			flag = true;
			break;
		default:
			flag = false;
			break;
		}
		if (flag)
		{
			return (Percent: batteryLevel switch
			{
				0 => 5, 
				1 => 25, 
				2 => 65, 
				_ => 100, 
			}, Charging: false, Connection: ConnectionType.Wireless24G);
		}
		if (batteryType == 0)
		{
			return (Percent: null, Charging: false, Connection: ConnectionType.None);
		}
		return (Percent: null, Charging: false, Connection: ConnectionType.Wireless24G);
	}

	private static string InferGamepadBrandLabel(string name, int vid)
	{
		string text = (name ?? string.Empty).ToUpperInvariant();
		if (text.Contains("XBOX") || text.Contains("MICROSOFT"))
		{
			return "Xbox";
		}
		if (text.Contains("DUALSENSE") || text.Contains("DUALSHOCK") || text.Contains("PLAYSTATION"))
		{
			return "PlayStation";
		}
		if (text.Contains("NINTENDO") || text.Contains("PRO CONTROLLER") || text.Contains("JOY-CON"))
		{
			return "Nintendo";
		}
		if (text.Contains("FLYDIGI") || text.Contains("VADER") || text.Contains("APEX") || text.Contains("DIREWOLF") || name.Contains("飞智"))
		{
			return "飞智 Flydigi";
		}
		if (text.Contains("8BITDO") || name.Contains("八位堂"))
		{
			return "8BitDo";
		}
		if (text.Contains("GAMESIR") || text.Contains("CYCLONE") || text.Contains("TARANTULA") || name.Contains("小鸡"))
		{
			return "盖世小鸡 GameSir";
		}
		if (text.Contains("BEITONG") || text.Contains("ZEUS") || name.Contains("北通"))
		{
			return "北通 Beitong";
		}
		if (text.Contains("GULIKIT") || text.Contains("KK3") || name.Contains("谷粒"))
		{
			return "谷粒 GuliKit";
		}
		if (text.Contains("BIGBIG") || text.Contains("RAINBOW") || name.Contains("墨将"))
		{
			return "墨将 BIGBIG WON";
		}
		if (text.Contains("ROG") || text.Contains("RAIKIRI"))
		{
			return "ROG";
		}
		if (text.Contains("RAZER") || text.Contains("WOLVERINE"))
		{
			return "Razer";
		}
		if (GamepadVendorBrands.TryGetValue(vid, out string value))
		{
			return value;
		}
		return "无线手柄";
	}

	private static bool IsHidGamepadNode(HidDevice dev)
	{
		ReportDescriptor? desc = HidSafeOpener.GetReportDescriptor(dev);
		if (desc == null) return false;
		foreach (DeviceItem deviceItem in desc.DeviceItems)
		{
			foreach (uint allValue in deviceItem.Usages.GetAllValues())
			{
				uint num = allValue >> 16;
				uint num2 = allValue & 0xFFFFu;
				if (num == 1 && (num2 == 5 || num2 == 4))
				{
					return true;
				}
			}
		}
		return false;
	}

	private static string FirstProductName(IEnumerable<HidDevice> nodes)
	{
		foreach (HidDevice node in nodes)
		{
			string productName = HidSafeOpener.GetProductName(node);
			if (!string.IsNullOrWhiteSpace(productName))
			{
				return productName.Trim();
			}
		}
		return string.Empty;
	}

	private static int SafeMaxInputLen(HidDevice dev) => HidSafeOpener.GetMaxInputLen(dev);

	private static string SanitizeKey(string raw)
	{
		char[] array = (from c in (raw ?? "pad").ToLowerInvariant()
			where char.IsLetterOrDigit(c)
			select c).Take(24).ToArray();
		if (array.Length == 0)
		{
			return "pad";
		}
		return new string(array);
	}
}
