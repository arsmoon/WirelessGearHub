using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using HidSharp;
using HidSharp.Reports;
using Microsoft.Win32.SafeHandles;
using WirelessGearHub.Models;

namespace WirelessGearHub.Services.Backends;

public sealed class AutoDiscoveryBackend
{
	private const byte CompxReportId = 8;

	private const byte CompxBatteryCmd = 4;

	private const int CompxLen = 17;

	private const byte EvisionReportId = 4;

	private const byte EvisionBatteryCmd = 26;

	private const int EvisionLen = 32;

	private const uint GENERIC_READ = 2147483648u;

	private const uint GENERIC_WRITE = 1073741824u;

	private const uint FILE_SHARE_READ = 1u;

	private const uint FILE_SHARE_WRITE = 2u;

	private const uint OPEN_EXISTING = 3u;

	private static readonly HashSet<int> ClaimedVendorIds = new HashSet<int>
	{
		2821, 5426, 14139, 13652, 12815, 13357, 1133, 1356, 1118, 1406,
		14295, 1204, 13784
	};

	private static readonly Dictionary<int, string> VendorBrands = new Dictionary<int, string>
	{
		[4152] = "SteelSeries",
		[6940] = "Corsair",
		[2385] = "HyperX",
		[1008] = "HP / HyperX",
		[9610] = "Glorious",
		[13364] = "Keychron",
		[14096] = "Pulsar",
		[14256] = "LAMZU",
		[13991] = "WLmouse",
		[12625] = "AJAZZ",
		[7511] = "Attack Shark",
		[14142] = "Attack Shark",
		[13159] = "Endgame Gear",
		[12375] = "VAXEE",
		[9639] = "Rapoo / Delux",
		[13097] = "Audeze",
		[7793] = "NZXT",
		[1165] = "Redragon",
		[12136] = "Wooting",
		[3787] = "JBL",
		[13552] = "Skullcandy",
		[2888] = "MSI",
		[5218] = "MSI",
		[1267] = "EWEADN",
		[14391] = "MCHOSE",
		[21075] = "MCHOSE",
		[10525] = "MCHOSE"
	};

	private static readonly HashSet<int> MchoseFeaturePids = new HashSet<int> { 4106, 4107, 16408 };

	private const int MaxChannelFailures = 3;

	private readonly ConcurrentDictionary<string, byte> _everSeenOnline = new ConcurrentDictionary<string, byte>(StringComparer.OrdinalIgnoreCase);

	private readonly ConcurrentDictionary<(int Vid, int Pid), string> _cachedPath = new ConcurrentDictionary<(int, int), string>();

	private readonly ConcurrentDictionary<(int Vid, int Pid), int> _cachedFailures = new ConcurrentDictionary<(int, int), int>();

	private readonly ConcurrentDictionary<(int Vid, int Pid), byte> _unsupportedCache = new ConcurrentDictionary<(int, int), byte>();

	private readonly ConfigStore? _configStore;

	[DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
	private static extern SafeFileHandle CreateFileW(string lpFileName, uint dwDesiredAccess, uint dwShareMode, nint lpSecurityAttributes, uint dwCreationDisposition, uint dwFlagsAndAttributes, nint hTemplateFile);

	[DllImport("hid.dll", SetLastError = true)]
	private static extern bool HidD_SetOutputReport(SafeFileHandle hidDeviceObject, byte[] lpReportBuffer, uint reportBufferLength);

	[DllImport("hid.dll", SetLastError = true)]
	private static extern bool HidD_SetFeature(SafeFileHandle hidDeviceObject, byte[] lpReportBuffer, uint reportBufferLength);

	public AutoDiscoveryBackend(ConfigStore? configStore = null)
	{
		_configStore = configStore;
	}

	public void ResetCaches()
	{
		_cachedPath.Clear();
		_cachedFailures.Clear();
		_unsupportedCache.Clear();
	}

	private bool IsKnownSlot(string slotKey)
	{
		if (!_everSeenOnline.ContainsKey(slotKey))
		{
			if (_configStore != null)
			{
				return _configStore.IsKnownAutoSlot(slotKey);
			}
			return false;
		}
		return true;
	}

	private void RememberSlot(string slotKey)
	{
		_everSeenOnline[slotKey] = 1;
		_configStore?.AddKnownAutoSlot(slotKey);
	}

	private static bool IsVirtualOrSystemNode(string productName)
	{
		if (string.IsNullOrWhiteSpace(productName))
		{
			return true;
		}
		string text = productName.ToUpperInvariant();
		if (!text.Contains("VHF") && !text.Contains("VIRTUAL") && !text.Contains("UUYC") && !text.Contains("ROOT") && !text.Contains("SYSTEM CONTROL") && !text.Contains("AURA LED") && !text.Contains("MYSTIC LIGHT"))
		{
			return text.Contains("RGB CONTROLLER");
		}
		return true;
	}

	private static OpenConfiguration SharedOpenConfig()
	{
		OpenConfiguration openConfiguration = new OpenConfiguration();
		openConfiguration.SetOption(OpenOption.Exclusive, false);
		openConfiguration.SetOption(OpenOption.Interruptible, true);
		openConfiguration.SetOption(OpenOption.Priority, 10);
		return openConfiguration;
	}

	public List<HardwareReading> PollAll(IReadOnlyList<HidDevice>? allHidSnapshot = null)
	{
		List<HardwareReading> list = new List<HardwareReading>();
		List<HidDevice> list2;
		try
		{
			list2 = allHidSnapshot != null ? allHidSnapshot.ToList() : DeviceList.Local.GetHidDevices().ToList();
		}
		catch
		{
			return list;
		}
		if (list2.Count == 0)
		{
			return list;
		}
		foreach (IGrouping<(int, int), HidDevice> item2 in from d in list2
			where d.VendorID > 0 && !ClaimedVendorIds.Contains(d.VendorID)
			group d by (VendorID: d.VendorID, ProductID: d.ProductID))
		{
			IGrouping<(int VendorID, int ProductID), HidDevice> group = item2;
			string slotKey = $"{"auto:"}{group.Key.VendorID:X4}:{group.Key.ProductID:X4}";
			if (_unsupportedCache.ContainsKey(group.Key) && !IsKnownSlot(slotKey))
			{
				continue;
			}
			List<HidDevice> list3 = group.ToList();
			string text = FirstProductName(list3);
			if (IsVirtualOrSystemNode(text))
			{
				_unsupportedCache[group.Key] = 1;
				continue;
			}
			DeviceCategory category = GuessCategory(list3, text);
			if (category == DeviceCategory.Other)
			{
				_unsupportedCache[group.Key] = 1;
				continue;
			}
			if (!list3.Any((HidDevice d) => SafeMaxOutputLen(d) >= 17 || SafeMaxFeatureLen(d) >= 17 || SafeMaxInputLen(d) >= 17))
			{
				_unsupportedCache[group.Key] = 1;
				continue;
			}
			string value;
			string text2 = (VendorBrands.TryGetValue(group.Key.VendorID, out value) ? value : "第三方品牌");
			_cachedPath.TryGetValue(group.Key, out string pinnedPath);
			int valueOrDefault = _cachedFailures.GetValueOrDefault(group.Key);
			List<HidDevice> list4 = (from d in list3
				where SafeMaxOutputLen(d) >= 17 || SafeMaxInputLen(d) >= 17 || SafeMaxFeatureLen(d) >= 17
				orderby pinnedPath != null && d.DevicePath.Equals(pinnedPath, StringComparison.OrdinalIgnoreCase) descending, d.DevicePath.Contains("mi_02", StringComparison.OrdinalIgnoreCase) descending, d.DevicePath.Contains("mi_01", StringComparison.OrdinalIgnoreCase) descending
				select d).ThenByDescending(SupportsReportId).ToList();
			(int?, bool, bool, string)? tuple = null;
			if (pinnedPath != null && valueOrDefault < 3)
			{
				HidDevice hidDevice = list4.FirstOrDefault((HidDevice d) => d.DevicePath.Equals(pinnedPath, StringComparison.OrdinalIgnoreCase));
				if (hidDevice != null)
				{
					tuple = ProbeNode(hidDevice);
					if (tuple.HasValue && tuple.GetValueOrDefault().Item3)
					{
						_cachedFailures[group.Key] = 0;
					}
					else
					{
						_cachedFailures[group.Key] = valueOrDefault + 1;
						if (_cachedFailures[group.Key] < 3)
						{
							tuple = null;
						}
					}
				}
				else
				{
					_cachedFailures[group.Key] = 3;
				}
			}
			if (!tuple.HasValue && (pinnedPath == null || _cachedFailures.GetValueOrDefault(group.Key) >= 3))
			{
				foreach (HidDevice item3 in list4)
				{
					(int?, bool, bool, string)? tuple2 = ProbeNode(item3);
					if (tuple2.HasValue && tuple2.GetValueOrDefault().Item3)
					{
						tuple = tuple2;
						_cachedPath[group.Key] = item3.DevicePath;
						_cachedFailures[group.Key] = 0;
						break;
					}
				}
				if (!tuple.HasValue)
				{
					_cachedFailures[group.Key] = 0;
				}
			}
			string modelName = (string.IsNullOrWhiteSpace(text) ? (text2 + " 无线" + CategoryChinese(category)) : text.Trim());
			bool flag = tuple?.Item3 ?? false;
			int? batteryPercent = tuple?.Item1;
			if (flag && batteryPercent.HasValue && batteryPercent.GetValueOrDefault() > 0)
			{
				RememberSlot(slotKey);
				list.Add(new HardwareReading
				{
					SlotKey = slotKey,
					Brand = DeviceBrand.Other,
					BrandLabelOverride = text2,
					Category = category,
					ModelName = modelName,
					IsConnected = true,
					DonglePresent = true,
					BatteryPercent = batteryPercent,
					IsCharging = tuple.Value.Item2,
					ConnectionType = ConnectionType.Wireless24G,
					Source = tuple.Value.Item4
				});
			}
			else if (flag || IsKnownSlot(slotKey))
			{
				if (flag)
				{
					RememberSlot(slotKey);
				}
				list.Add(new HardwareReading
				{
					SlotKey = slotKey,
					Brand = DeviceBrand.Other,
					BrandLabelOverride = text2,
					Category = category,
					ModelName = modelName,
					IsConnected = false,
					DonglePresent = true,
					BatteryPercent = null,
					IsCharging = false,
					ConnectionType = ConnectionType.Wireless24G,
					Source = (flag ? "自动检测（设备休眠）" : "自动检测")
				});
			}
			else
			{
				_unsupportedCache[group.Key] = 1;
			}
			(int? Percent, bool Charging, bool Answered, string Source)? ProbeNode(HidDevice node)
			{
				int item = group.Key.VendorID;
				bool flag2 = ((item == 14391 || item == 21075) ? true : false);
				if (flag2 && MchoseFeaturePids.Contains(group.Key.ProductID))
				{
					(int?, bool, bool, string)? result = TryMchoseBattery(node);
					if (result.HasValue && result.GetValueOrDefault().Item3)
					{
						return result;
					}
				}
				(int, bool, string)? tuple3 = TryCompxBattery(node);
				if (tuple3.HasValue)
				{
					return (tuple3.Value.Item1, tuple3.Value.Item2, true, tuple3.Value.Item3);
				}
				if (category == DeviceCategory.Keyboard)
				{
					(int, bool, string)? tuple4 = TryEvisionKeyboardBattery(node);
					if (tuple4.HasValue)
					{
						return (tuple4.Value.Item1, tuple4.Value.Item2, true, tuple4.Value.Item3);
					}
				}
				return TryStandardHidBattery(node);
			}
		}
		return list;
	}

	public static (int Percent, bool Charging)? ParseMchoseResponse(byte[] buf)
	{
		if (buf.Length < 13)
		{
			return null;
		}
		if (buf[0] != 17 && buf[0] != 18)
		{
			return null;
		}
		if (buf[1] != 249)
		{
			return null;
		}
		byte[] array = new byte[buf.Length - 2];
		for (int i = 0; i < array.Length; i++)
		{
			array[i] = (byte)(buf[i + 2] ^ 0xFFu);
		}
		if (array.Length < 11)
		{
			return null;
		}
		int num = array[0] | (array[1] << 8);
		if (num != 14391 && num != 21075)
		{
			return null;
		}
		int num2 = array[9];
		int num3 = array[10];
		bool flag = ((num2 < 1 || num2 > 100) ? true : false);
		if (flag || num3 > 1)
		{
			return null;
		}
		return (num2, num3 == 1);
	}

	public static (int Percent, bool Charging)? ParseCompx(byte[] buf, int len)
	{
		if (len < 8)
		{
			return null;
		}
		if ((buf[0] == 8 || buf[0] == 9) && buf[1] == 4)
		{
			int num = buf[6];
			if (num >= 1 && num <= 100)
			{
				return (num, buf[7] == 1);
			}
		}
		return null;
	}

	public static (int Percent, bool Charging)? ParseEvision(byte[] buf, int len, byte seqLo, byte seqHi)
	{
		if (len < 10 || buf[0] != 4)
		{
			return null;
		}
		if (buf[1] != seqLo || buf[2] != seqHi || buf[3] != 26)
		{
			return null;
		}
		if (buf[5] != 0 || buf[6] != 0)
		{
			return null;
		}
		int num = buf[8];
		int num2 = buf[9];
		bool flag = ((num < 1 || num > 100) ? true : false);
		if (flag || num2 > 2)
		{
			return null;
		}
		int item = num;
		flag = (uint)(num2 - 1) <= 1u;
		return (item, flag);
	}

	private static (int? Percent, bool Charging, bool Answered, string Source)? TryMchoseBattery(HidDevice dev)
	{
		byte[] array = new byte[2] { 17, 18 };
		foreach (byte b in array)
		{
			int num = ((b == 17) ? 20 : 64);
			try
			{
				int num2 = SafeMaxFeatureLen(dev);
				if (num2 < num + 1)
				{
					continue;
				}
				if (!HidSafeOpener.TryOpen(dev, SharedOpenConfig(), out HidStream? hidStream) || hidStream == null)
				{
					continue;
				}
				using (hidStream)
				{
					hidStream.ReadTimeout = 300;
					hidStream.WriteTimeout = 300;
					for (int j = 0; j < 3; j++)
					{
						byte[] array2 = new byte[num2];
						array2[0] = b;
						array2[1] = 249;
						for (int k = 2; k <= num && k < num2; k++)
						{
							array2[k] = byte.MaxValue;
						}
						hidStream.SetFeature(array2);
						Thread.Sleep(120);
						byte[] array3 = new byte[num2];
						array3[0] = b;
						hidStream.GetFeature(array3);
						if (array3.Length >= 3 && array3[1] == 249)
						{
							(int, bool)? tuple = ParseMchoseResponse(array3);
							return (!tuple.HasValue) ? new(int?, bool, bool, string)?((null, false, true, "自动检测（设备休眠）")) : new(int?, bool, bool, string)?((tuple.Value.Item1, tuple.Value.Item2, true, "自动检测 (MCHOSE)"));
						}
					}
				}
			}
			catch
			{
			}
		}
		return null;
	}

	private static (int? Percent, bool Charging, bool Answered, string Source)? TryStandardHidBattery(HidDevice dev)
	{
		try
		{
			ReportDescriptor? reportDescriptor = HidSafeOpener.GetReportDescriptor(dev);
			if (reportDescriptor == null) return null;
			foreach (Report report in reportDescriptor.Reports)
			{
				if (report.ReportType != ReportType.Feature)
				{
					continue;
				}
				int num = 0;
				int num2 = -1;
				int num3 = 0;
				foreach (DataItem dataItem in report.DataItems)
				{
					if (dataItem.Usages.GetAllValues().Any((uint u) => (u >> 16 == 6 && (u & 0xFFFF) == 32) || (u >> 16 == 13 && (u & 0xFFFF) == 59)) && dataItem.ElementBits >= 8)
					{
						num2 = num / 8;
						num3 = dataItem.LogicalMaximum;
						break;
					}
					num += dataItem.TotalBits;
				}
				bool flag = num2 < 0;
				if (!flag)
				{
					bool flag2 = ((num3 < 20 || num3 > 100) ? true : false);
					flag = flag2;
				}
				if (flag)
				{
					continue;
				}
				int num4 = SafeMaxFeatureLen(dev);
				int num5 = (reportDescriptor.ReportsUseID ? 1 : 0) + num2;
				if (num4 < 2 || num5 >= num4)
				{
					continue;
				}
				if (!HidSafeOpener.TryOpen(dev, SharedOpenConfig(), out HidStream? hidStream) || hidStream == null)
				{
					return null;
				}
				using (hidStream)
				{
					hidStream.ReadTimeout = 250;
					hidStream.WriteTimeout = 250;
					byte[] array = new byte[num4];
					if (reportDescriptor.ReportsUseID)
					{
						array[0] = report.ReportID;
					}
					hidStream.GetFeature(array);
					byte[] array2 = new byte[num4];
					if (reportDescriptor.ReportsUseID)
					{
						array2[0] = report.ReportID;
					}
					hidStream.GetFeature(array2);
					if (array[num5] == array2[num5])
					{
						int num6 = ((num3 == 100) ? array[num5] : ((int)Math.Round((double)(int)array[num5] * 100.0 / (double)num3)));
						if ((num6 >= 1 && num6 <= 100) || 1 == 0)
						{
							return (num6, false, true, "自动检测 (HID 标准电量)");
						}
					}
				}
			}
		}
		catch
		{
		}
		return null;
	}

	private static (int Percent, bool Charging, string Source)? TryCompxBattery(HidDevice dev)
	{
		byte[] array = BuildCompxPacket();
		try
		{
			int num = Math.Max(17, SafeMaxInputLen(dev));
			if (!HidSafeOpener.TryOpen(dev, SharedOpenConfig(), out HidStream? hidStream) || hidStream == null)
			{
				return null;
			}
			using (hidStream)
			{
				hidStream.ReadTimeout = 70;
				hidStream.WriteTimeout = 300;
				if (!WriteReport(dev.DevicePath, array))
				{
					return null;
				}
				byte[] array2 = new byte[num];
				for (int i = 0; i < 12; i++)
				{
					try
					{
						int len = hidStream.Read(array2, 0, array2.Length);
						(int, bool)? tuple = ParseCompx(array2, len);
						if (tuple.HasValue)
						{
							return (tuple.Value.Item1, tuple.Value.Item2, "自动检测 (CompX)");
						}
					}
					catch (TimeoutException)
					{
						if (i >= 5)
						{
							break;
						}
					}
				}
				try
				{
					byte[] array3 = new byte[Math.Max(17, SafeMaxFeatureLen(dev))];
					Array.Copy(array, array3, array.Length);
					hidStream.GetFeature(array3);
					(int, bool)? tuple2 = ParseCompx(array3, array3.Length);
					if (tuple2.HasValue)
					{
						return (tuple2.Value.Item1, tuple2.Value.Item2, "自动检测 (CompX-Feature)");
					}
				}
				catch
				{
				}
			}
		}
		catch
		{
		}
		return null;
	}

	private static (int Percent, bool Charging, string Source)? TryEvisionKeyboardBattery(HidDevice dev)
	{
		ushort num = (ushort)(Environment.TickCount % 65534 + 1);
		byte[] array = new byte[32];
		array[0] = 4;
		array[1] = (byte)(num & 0xFFu);
		array[2] = (byte)(num >> 8);
		array[3] = 26;
		try
		{
			int num2 = Math.Max(32, SafeMaxInputLen(dev));
			if (!HidSafeOpener.TryOpen(dev, SharedOpenConfig(), out HidStream? hidStream) || hidStream == null)
			{
				return null;
			}
			using (hidStream)
			{
				hidStream.ReadTimeout = 90;
				hidStream.WriteTimeout = 300;
				if (!WriteReport(dev.DevicePath, array))
				{
					return null;
				}
				byte[] array2 = new byte[num2];
				for (int i = 0; i < 10; i++)
				{
					try
					{
						int len = hidStream.Read(array2, 0, array2.Length);
						(int, bool)? tuple = ParseEvision(array2, len, (byte)(num & 0xFFu), (byte)(num >> 8));
						if (tuple.HasValue)
						{
							return (tuple.Value.Item1, tuple.Value.Item2, "自动检测 (Evision)");
						}
					}
					catch (TimeoutException)
					{
						if (i >= 4)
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
		return null;
	}

	private static bool WriteReport(string devicePath, byte[] report)
	{
		try
		{
			using SafeFileHandle safeFileHandle = CreateFileW(devicePath, 3221225472u, 3u, IntPtr.Zero, 3u, 0u, IntPtr.Zero);
			if (safeFileHandle.IsInvalid)
			{
				return false;
			}
			return HidD_SetOutputReport(safeFileHandle, report, (uint)report.Length) || HidD_SetFeature(safeFileHandle, report, (uint)report.Length);
		}
		catch
		{
			return false;
		}
	}

	public static byte[] BuildCompxPacket()
	{
		byte[] array = new byte[17]
		{
			8, 4, 0, 0, 0, 0, 0, 0, 0, 0,
			0, 0, 0, 0, 0, 0, 0
		};
		int num = 0;
		for (int i = 0; i < 16; i++)
		{
			num += array[i];
		}
		array[16] = (byte)((uint)(85 - (num & 0xFF)) & 0xFFu);
		return array;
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

	private static DeviceCategory GuessCategory(IEnumerable<HidDevice> nodes, string productName)
	{
		string text = productName.ToUpperInvariant();
		if (text.Contains("MOUSE") || text.Contains("MICE") || text.Contains("TRACKBALL"))
		{
			return DeviceCategory.Mouse;
		}
		if (text.Contains("HEADSET") || text.Contains("HEADPHONE") || text.Contains("EARBUD") || text.Contains("BUDS"))
		{
			return DeviceCategory.Headset;
		}
		if (text.Contains("KEYBOARD") || text.Contains("KBD") || text.Contains("KEYCHRON") || text.Contains("WOOTING"))
		{
			return DeviceCategory.Keyboard;
		}
		if (text.Contains("GAMEPAD") || text.Contains("CONTROLLER") || text.Contains("JOYSTICK"))
		{
			return DeviceCategory.Gamepad;
		}
		if (text.StartsWith("MCHOSE") || text.Contains("MCHOSE "))
		{
			if (text.Contains("V9") || text.Contains("X9"))
			{
				return DeviceCategory.Headset;
			}
			if (text.Contains(" K99") || text.Contains(" K87") || text.Contains(" K7"))
			{
				return DeviceCategory.Keyboard;
			}
			return DeviceCategory.Mouse;
		}
		bool flag = false;
		bool flag2 = false;
		bool flag3 = false;
		foreach (HidDevice node in nodes)
		{
			ReportDescriptor? desc = HidSafeOpener.GetReportDescriptor(node);
			if (desc == null) continue;
			foreach (DeviceItem deviceItem in desc.DeviceItems)
			{
				foreach (uint allValue in deviceItem.Usages.GetAllValues())
				{
					uint num = allValue >> 16;
					uint num2 = allValue & 0xFFFFu;
					if (num == 1)
					{
						switch (num2)
						{
						case 2u:
							flag = true;
							break;
						case 6u:
							flag2 = true;
							break;
						case 5u:
							flag3 = true;
							break;
						}
					}
				}
			}
		}
		if (flag)
		{
			return DeviceCategory.Mouse;
		}
		if (flag2)
		{
			return DeviceCategory.Keyboard;
		}
		if (flag3)
		{
			return DeviceCategory.Gamepad;
		}
		return DeviceCategory.Other;
	}

	private static string CategoryChinese(DeviceCategory category)
	{
		return category switch
		{
			DeviceCategory.Mouse => "鼠标", 
			DeviceCategory.Keyboard => "键盘", 
			DeviceCategory.Headset => "耳机", 
			DeviceCategory.Gamepad => "手柄", 
			_ => "设备", 
		};
	}

	private static bool SupportsReportId(HidDevice dev)
	{
		ReportDescriptor? reportDescriptor = HidSafeOpener.GetReportDescriptor(dev);
		return reportDescriptor != null && (reportDescriptor.OutputReports.Any((Report r) => r.ReportID == 8) || reportDescriptor.InputReports.Any((Report r) => r.ReportID == 8) || reportDescriptor.OutputReports.Any((Report r) => r.ReportID == 4));
	}

	private static int SafeMaxOutputLen(HidDevice dev) => HidSafeOpener.GetMaxOutputLen(dev);

	private static int SafeMaxInputLen(HidDevice dev) => HidSafeOpener.GetMaxInputLen(dev);

	private static int SafeMaxFeatureLen(HidDevice dev) => HidSafeOpener.GetMaxFeatureLen(dev);
}
