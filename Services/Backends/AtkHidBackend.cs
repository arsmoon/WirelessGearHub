using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using HidSharp;
using HidSharp.Reports;
using Microsoft.Win32.SafeHandles;
using WirelessGearHub.Models;

namespace WirelessGearHub.Services.Backends;

public sealed class AtkHidBackend
{
	private sealed record AtkDeviceMeta(string Name, DeviceCategory Category, ConnectionType Connection);

	private const int AtkVendorId = 14139;

	private const int VgnVendorId = 13652;

	private const int AtkKeyboardVendorId = 12815;

	private const int VxeKeyboardVendorId = 13357;

	private const byte ReportId = 8;

	private const byte BatteryCmd = 4;

	private const int PacketLen = 17;

	private const byte EvisionReportId = 4;

	private const byte EvisionBatteryCmd = 26;

	private const int EvisionPacketLen = 32;

	private const uint GENERIC_READ = 2147483648u;

	private const uint GENERIC_WRITE = 1073741824u;

	private const uint FILE_SHARE_READ = 1u;

	private const uint FILE_SHARE_WRITE = 2u;

	private const uint OPEN_EXISTING = 3u;

	private static readonly Dictionary<(int Vid, int Pid), AtkDeviceMeta> KnownDevices = new Dictionary<(int, int), AtkDeviceMeta>
	{
		[(14139, 4122)] = new AtkDeviceMeta("ATK 1K 无线鼠标", DeviceCategory.Mouse, ConnectionType.Wireless24G),
		[(14139, 4123)] = new AtkDeviceMeta("ATK 8K 无线鼠标", DeviceCategory.Mouse, ConnectionType.Wireless24G),
		[(14139, 4145)] = new AtkDeviceMeta("ATK F1 Extreme/Ultimate", DeviceCategory.Mouse, ConnectionType.Wireless24G),
		[(14139, 4160)] = new AtkDeviceMeta("VXE MAD R 无线鼠标", DeviceCategory.Mouse, ConnectionType.Wireless24G),
		[(14139, 4229)] = new AtkDeviceMeta("ATK / VXE 1K 无线鼠标", DeviceCategory.Mouse, ConnectionType.Wireless24G),
		[(14139, 4297)] = new AtkDeviceMeta("ATK 星闪 NearLink 无线鼠标", DeviceCategory.Mouse, ConnectionType.Wireless24G),
		[(14139, 4519)] = new AtkDeviceMeta("ATK 8K Ultimate 无线鼠标", DeviceCategory.Mouse, ConnectionType.Wireless24G),
		[(14139, 4116)] = new AtkDeviceMeta("ATK F1 PRO", DeviceCategory.Mouse, ConnectionType.UsbWired),
		[(14139, 4117)] = new AtkDeviceMeta("ATK F1 PRO MAX", DeviceCategory.Mouse, ConnectionType.UsbWired),
		[(14139, 4118)] = new AtkDeviceMeta("ATK X1 PRO", DeviceCategory.Mouse, ConnectionType.UsbWired),
		[(14139, 4119)] = new AtkDeviceMeta("ATK X1 PRO MAX", DeviceCategory.Mouse, ConnectionType.UsbWired),
		[(14139, 4120)] = new AtkDeviceMeta("ATK Z1 PRO", DeviceCategory.Mouse, ConnectionType.UsbWired),
		[(14139, 4121)] = new AtkDeviceMeta("ATK Z1 PRO MAX", DeviceCategory.Mouse, ConnectionType.UsbWired),
		[(14139, 4142)] = new AtkDeviceMeta("ATK F1 Ultimate", DeviceCategory.Mouse, ConnectionType.UsbWired),
		[(14139, 4143)] = new AtkDeviceMeta("ATK X1 Ultra", DeviceCategory.Mouse, ConnectionType.UsbWired),
		[(14139, 4144)] = new AtkDeviceMeta("ATK FIERCE X", DeviceCategory.Mouse, ConnectionType.UsbWired),
		[(14139, 4156)] = new AtkDeviceMeta("ATK F1 Ultra", DeviceCategory.Mouse, ConnectionType.UsbWired),
		[(14139, 4157)] = new AtkDeviceMeta("ATK X1 Ultimate", DeviceCategory.Mouse, ConnectionType.UsbWired),
		[(14139, 4158)] = new AtkDeviceMeta("VXE MAD R MAJOR", DeviceCategory.Mouse, ConnectionType.UsbWired),
		[(14139, 4159)] = new AtkDeviceMeta("VXE MAD R", DeviceCategory.Mouse, ConnectionType.UsbWired),
		[(14139, 4165)] = new AtkDeviceMeta("ATK F1 EXTREME", DeviceCategory.Mouse, ConnectionType.UsbWired),
		[(14139, 4170)] = new AtkDeviceMeta("ATK Z1 Ultra", DeviceCategory.Mouse, ConnectionType.UsbWired),
		[(14139, 4171)] = new AtkDeviceMeta("VXE MAD R+", DeviceCategory.Mouse, ConnectionType.UsbWired),
		[(14139, 4172)] = new AtkDeviceMeta("VXE MAD R MAJOR+", DeviceCategory.Mouse, ConnectionType.UsbWired),
		[(14139, 4187)] = new AtkDeviceMeta("ATK F1 LEVIATAN", DeviceCategory.Mouse, ConnectionType.UsbWired),
		[(14139, 4225)] = new AtkDeviceMeta("ATK V1 Ultimate", DeviceCategory.Mouse, ConnectionType.UsbWired),
		[(14139, 4227)] = new AtkDeviceMeta("ATK V1 PRO MAX", DeviceCategory.Mouse, ConnectionType.UsbWired),
		[(14139, 4228)] = new AtkDeviceMeta("VXE R1S+", DeviceCategory.Mouse, ConnectionType.UsbWired),
		[(14139, 4230)] = new AtkDeviceMeta("ATK U2 MINI", DeviceCategory.Mouse, ConnectionType.UsbWired),
		[(14139, 4231)] = new AtkDeviceMeta("ATK U2 Ultimate", DeviceCategory.Mouse, ConnectionType.UsbWired),
		[(14139, 4268)] = new AtkDeviceMeta("ATK U2 Ultra", DeviceCategory.Mouse, ConnectionType.UsbWired),
		[(14139, 4295)] = new AtkDeviceMeta("VXE R1 NearLink", DeviceCategory.Mouse, ConnectionType.UsbWired),
		[(14139, 4326)] = new AtkDeviceMeta("ATK V3 NearLink", DeviceCategory.Mouse, ConnectionType.UsbWired),
		[(14139, 4327)] = new AtkDeviceMeta("ATK V3 NearLink Pro", DeviceCategory.Mouse, ConnectionType.UsbWired),
		[(14139, 4328)] = new AtkDeviceMeta("ATK V3 NearLink Pro Max", DeviceCategory.Mouse, ConnectionType.UsbWired),
		[(14139, 4329)] = new AtkDeviceMeta("ATK X1 EXTREME", DeviceCategory.Mouse, ConnectionType.UsbWired),
		[(14139, 4349)] = new AtkDeviceMeta("ATK Y9 PRO MAX", DeviceCategory.Mouse, ConnectionType.UsbWired),
		[(14139, 4350)] = new AtkDeviceMeta("ATK Y9 PRO MAX Ultra", DeviceCategory.Mouse, ConnectionType.UsbWired),
		[(14139, 4358)] = new AtkDeviceMeta("ATK X1 S NearLink", DeviceCategory.Mouse, ConnectionType.UsbWired),
		[(14139, 4359)] = new AtkDeviceMeta("ATK X1 SE NearLink", DeviceCategory.Mouse, ConnectionType.UsbWired),
		[(14139, 4365)] = new AtkDeviceMeta("ATK U2 Plus NearLink", DeviceCategory.Mouse, ConnectionType.UsbWired),
		[(14139, 4366)] = new AtkDeviceMeta("ATK U2 NearLink", DeviceCategory.Mouse, ConnectionType.UsbWired),
		[(14139, 4373)] = new AtkDeviceMeta("ATK A9 Plus NearLink", DeviceCategory.Mouse, ConnectionType.UsbWired),
		[(14139, 4374)] = new AtkDeviceMeta("ATK A9 NearLink", DeviceCategory.Mouse, ConnectionType.UsbWired),
		[(14139, 4375)] = new AtkDeviceMeta("ATK A9 Pro Max", DeviceCategory.Mouse, ConnectionType.UsbWired),
		[(14139, 4377)] = new AtkDeviceMeta("ATK A9 Ultra", DeviceCategory.Mouse, ConnectionType.UsbWired),
		[(14139, 4405)] = new AtkDeviceMeta("ATK A9 SE NearLink", DeviceCategory.Mouse, ConnectionType.UsbWired),
		[(14139, 4414)] = new AtkDeviceMeta("ATK X1 Lite", DeviceCategory.Mouse, ConnectionType.UsbWired),
		[(14139, 4415)] = new AtkDeviceMeta("ATK X1E", DeviceCategory.Mouse, ConnectionType.UsbWired),
		[(14139, 4425)] = new AtkDeviceMeta("ATK U2 SE NearLink", DeviceCategory.Mouse, ConnectionType.UsbWired),
		[(14139, 4426)] = new AtkDeviceMeta("ATK Dragonfly F1 V2 Plus", DeviceCategory.Mouse, ConnectionType.UsbWired),
		[(14139, 4427)] = new AtkDeviceMeta("ATK Dragonfly F1 V2", DeviceCategory.Mouse, ConnectionType.UsbWired),
		[(14139, 4428)] = new AtkDeviceMeta("ATK Dragonfly F1 V2 SE", DeviceCategory.Mouse, ConnectionType.UsbWired),
		[(14139, 4439)] = new AtkDeviceMeta("ATK A9", DeviceCategory.Mouse, ConnectionType.UsbWired),
		[(14139, 4440)] = new AtkDeviceMeta("ATK U2 Pro Max", DeviceCategory.Mouse, ConnectionType.UsbWired),
		[(14139, 4443)] = new AtkDeviceMeta("ATK Y9 Plus NearLink", DeviceCategory.Mouse, ConnectionType.UsbWired),
		[(14139, 4444)] = new AtkDeviceMeta("ATK Y9 NearLink", DeviceCategory.Mouse, ConnectionType.UsbWired),
		[(14139, 4445)] = new AtkDeviceMeta("ATK Y9 SE NearLink", DeviceCategory.Mouse, ConnectionType.UsbWired),
		[(14139, 4516)] = new AtkDeviceMeta("ATK Y9 Pro Max", DeviceCategory.Mouse, ConnectionType.UsbWired),
		[(14139, 4517)] = new AtkDeviceMeta("ATK Duckbill", DeviceCategory.Mouse, ConnectionType.UsbWired),
		[(14139, 4518)] = new AtkDeviceMeta("ATK Duckbill Ultra", DeviceCategory.Mouse, ConnectionType.UsbWired),
		[(14139, 4522)] = new AtkDeviceMeta("ATK U2", DeviceCategory.Mouse, ConnectionType.UsbWired),
		[(14139, 4523)] = new AtkDeviceMeta("ATK Dragonfly F1 V2 PRO MAX", DeviceCategory.Mouse, ConnectionType.UsbWired),
		[(14139, 4534)] = new AtkDeviceMeta("ATK A9 Ultimate", DeviceCategory.Mouse, ConnectionType.UsbWired),
		[(14139, 4556)] = new AtkDeviceMeta("ATK ZERO EX", DeviceCategory.Mouse, ConnectionType.UsbWired),
		[(14139, 4559)] = new AtkDeviceMeta("ATK Y9 Ultimate", DeviceCategory.Mouse, ConnectionType.UsbWired),
		[(14139, 4562)] = new AtkDeviceMeta("VXE R1 Ultra", DeviceCategory.Mouse, ConnectionType.UsbWired),
		[(14139, 4573)] = new AtkDeviceMeta("ATK A9 Ultra Max 2.0", DeviceCategory.Mouse, ConnectionType.UsbWired),
		[(14139, 4580)] = new AtkDeviceMeta("ATK F1 Ultimate 2.0", DeviceCategory.Mouse, ConnectionType.UsbWired),
		[(14139, 4583)] = new AtkDeviceMeta("ATK X1 Ultimate 2.0", DeviceCategory.Mouse, ConnectionType.UsbWired),
		[(14139, 4606)] = new AtkDeviceMeta("ATK A9 Max Ultra 2.0", DeviceCategory.Mouse, ConnectionType.Wireless24G),
		[(14139, 4297)] = new AtkDeviceMeta("ATK 星闪 NearLink 无线鼠标", DeviceCategory.Mouse, ConnectionType.Wireless24G),
		[(14139, 4630)] = new AtkDeviceMeta("ATK/VXE NK NANO 星闪无线鼠标", DeviceCategory.Mouse, ConnectionType.Wireless24G),
		[(13652, 62858)] = new AtkDeviceMeta("VXE R1 1K 无线鼠标", DeviceCategory.Mouse, ConnectionType.Wireless24G),
		[(13652, 62861)] = new AtkDeviceMeta("VXE R1 PRO MAX (4K)", DeviceCategory.Mouse, ConnectionType.Wireless24G),
		[(13652, 62725)] = new AtkDeviceMeta("VGN R1 / F1 4K 无线鼠标", DeviceCategory.Mouse, ConnectionType.Wireless24G),
		[(13652, 62722)] = new AtkDeviceMeta("ATK Dragonfly F1 PRO", DeviceCategory.Mouse, ConnectionType.UsbWired),
		[(13652, 62726)] = new AtkDeviceMeta("ATK Dragonfly F1 PRO MAX", DeviceCategory.Mouse, ConnectionType.UsbWired),
		[(13652, 62730)] = new AtkDeviceMeta("ATK Dragonfly F1S", DeviceCategory.Mouse, ConnectionType.UsbWired),
		[(13652, 62860)] = new AtkDeviceMeta("VXE R1 PRO / PRO MAX", DeviceCategory.Mouse, ConnectionType.UsbWired),
		[(13652, 62863)] = new AtkDeviceMeta("VXE R1 / R1SE", DeviceCategory.Mouse, ConnectionType.UsbWired),
		[(12815, 20616)] = new AtkDeviceMeta("ATK V75X / VGN N75 PRO (2.4G)", DeviceCategory.Keyboard, ConnectionType.Wireless24G),
		[(12815, 20565)] = new AtkDeviceMeta("ATK V75X", DeviceCategory.Keyboard, ConnectionType.UsbWired),
		[(12815, 16401)] = new AtkDeviceMeta("ROYUAN / ATK 无线键盘", DeviceCategory.Keyboard, ConnectionType.Wireless24G),
		[(13357, 58290)] = new AtkDeviceMeta("VXE75 无线键盘", DeviceCategory.Keyboard, ConnectionType.Wireless24G),
		[(13357, 58385)] = new AtkDeviceMeta("VXE75 / Red Square 无线键盘", DeviceCategory.Keyboard, ConnectionType.Wireless24G)
	};

	private readonly ConcurrentDictionary<(int Vid, int Pid), string> _cachedPath = new ConcurrentDictionary<(int, int), string>();

	private const int MaxCachedChannelFailures = 3;

	private readonly ConcurrentDictionary<(int Vid, int Pid), int> _cachedFailures = new ConcurrentDictionary<(int, int), int>();

	[DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
	private static extern SafeFileHandle CreateFileW(string lpFileName, uint dwDesiredAccess, uint dwShareMode, nint lpSecurityAttributes, uint dwCreationDisposition, uint dwFlagsAndAttributes, nint hTemplateFile);

	[DllImport("hid.dll", SetLastError = true)]
	private static extern bool HidD_SetOutputReport(SafeFileHandle hidDeviceObject, byte[] lpReportBuffer, uint reportBufferLength);

	[DllImport("hid.dll", SetLastError = true)]
	private static extern bool HidD_SetFeature(SafeFileHandle hidDeviceObject, byte[] lpReportBuffer, uint reportBufferLength);

	[DllImport("hid.dll", SetLastError = true)]
	private static extern bool HidD_GetFeature(SafeFileHandle hidDeviceObject, byte[] lpReportBuffer, uint reportBufferLength);

	private static OpenConfiguration SharedOpenConfig()
	{
		OpenConfiguration openConfiguration = new OpenConfiguration();
		openConfiguration.SetOption(OpenOption.Exclusive, false);
		openConfiguration.SetOption(OpenOption.Interruptible, true);
		openConfiguration.SetOption(OpenOption.Priority, 10);
		return openConfiguration;
	}

	public void ResetCaches()
	{
		_cachedPath.Clear();
		_cachedFailures.Clear();
	}

	public List<HardwareReading> PollAll(IReadOnlyList<HidDevice>? allHidSnapshot = null)
	{
		List<HardwareReading> list = new List<HardwareReading>();
		List<HidDevice> list2 = new List<HidDevice>();
		try
		{
			if (allHidSnapshot != null)
			{
				list2.AddRange(allHidSnapshot.Where(d => d.VendorID is 14139 or 13652 or 12815 or 13357));
			}
			else
			{
				list2.AddRange(DeviceList.Local.GetHidDevices(14139));
				list2.AddRange(DeviceList.Local.GetHidDevices(13652));
				list2.AddRange(DeviceList.Local.GetHidDevices(12815));
				list2.AddRange(DeviceList.Local.GetHidDevices(13357));
			}
		}
		catch
		{
			return list;
		}
		if (list2.Count == 0)
		{
			return list;
		}
		foreach (IGrouping<(int, int), HidDevice> item in from d in list2
			group d by (VendorID: d.VendorID, ProductID: d.ProductID))
		{
			AtkDeviceMeta atkDeviceMeta = ResolveMeta(item.Key.Item1, item.Key.Item2, item);
			if ((object)atkDeviceMeta == null)
			{
				continue;
			}
			string slotKey = atkDeviceMeta.Category switch
			{
				DeviceCategory.Keyboard => "atk_keyboard", 
				DeviceCategory.Headset => "atk_headset", 
				_ => "atk_mouse", 
			};
			if (list.Any((HardwareReading r) => r.SlotKey == slotKey && r.IsConnected))
			{
				continue;
			}
			bool isKeyboard = atkDeviceMeta.Category == DeviceCategory.Keyboard;
			int minLen = (isKeyboard ? 32 : 17);
			_cachedPath.TryGetValue(item.Key, out string cached);
			int valueOrDefault = _cachedFailures.GetValueOrDefault(item.Key);
			List<HidDevice> list3 = (from d in item
				where SafeMaxInputLen(d) >= minLen || SafeMaxOutputLen(d) >= minLen || SafeMaxFeatureLen(d) >= minLen
				orderby cached != null && d.DevicePath.Equals(cached, StringComparison.OrdinalIgnoreCase) descending
				select d).ThenByDescending(SupportsReportId08).ThenByDescending((HidDevice d) => d.DevicePath.Contains("mi_01", StringComparison.OrdinalIgnoreCase)).ThenByDescending((HidDevice d) => d.DevicePath.Contains("mi_02", StringComparison.OrdinalIgnoreCase))
				.ToList();
			(int, bool)? tuple = null;
			if (cached != null && valueOrDefault < 3)
			{
				HidDevice hidDevice = list3.FirstOrDefault((HidDevice d) => d.DevicePath.Equals(cached, StringComparison.OrdinalIgnoreCase));
				if (hidDevice != null)
				{
					tuple = Probe(hidDevice);
					if (tuple.HasValue)
					{
						_cachedFailures[item.Key] = 0;
					}
					else
					{
						_cachedFailures[item.Key] = valueOrDefault + 1;
					}
				}
				else
				{
					_cachedFailures[item.Key] = 3;
				}
			}
			if (!tuple.HasValue && (cached == null || _cachedFailures.GetValueOrDefault(item.Key) >= 3))
			{
				foreach (HidDevice item2 in list3)
				{
					tuple = Probe(item2);
					if (tuple.HasValue)
					{
						_cachedPath[item.Key] = item2.DevicePath;
						_cachedFailures[item.Key] = 0;
						break;
					}
				}
				if (!tuple.HasValue)
				{
					_cachedFailures[item.Key] = 0;
				}
			}
			if (tuple.HasValue && tuple.Value.Item1 > 0)
			{
				list.Add(new HardwareReading
				{
					SlotKey = slotKey,
					Brand = DeviceBrand.ATK,
					Category = atkDeviceMeta.Category,
					ModelName = atkDeviceMeta.Name,
					IsConnected = true,
					DonglePresent = true,
					BatteryPercent = tuple.Value.Item1,
					IsCharging = tuple.Value.Item2,
					ConnectionType = atkDeviceMeta.Connection,
					Source = "ATK HID"
				});
			}
			else if (atkDeviceMeta.Connection == ConnectionType.UsbWired)
			{
				list.Add(new HardwareReading
				{
					SlotKey = slotKey,
					Brand = DeviceBrand.ATK,
					Category = atkDeviceMeta.Category,
					ModelName = atkDeviceMeta.Name,
					IsConnected = true,
					DonglePresent = true,
					BatteryPercent = null,
					IsCharging = true,
					ConnectionType = ConnectionType.UsbWired,
					Source = "ATK USB"
				});
			}
			else
			{
				list.Add(new HardwareReading
				{
					SlotKey = slotKey,
					Brand = DeviceBrand.ATK,
					Category = atkDeviceMeta.Category,
					ModelName = atkDeviceMeta.Name,
					IsConnected = false,
					DonglePresent = true,
					BatteryPercent = null,
					IsCharging = false,
					ConnectionType = atkDeviceMeta.Connection,
					Source = "ATK HID"
				});
			}
			(int Percent, bool Charging)? Probe(HidDevice node)
			{
				return (isKeyboard ? QueryEvisionKeyboardBattery(node) : null) ?? QueryCompxBattery(node);
			}
		}
		return list;
	}

	private static (int Percent, bool Charging)? QueryEvisionKeyboardBattery(HidDevice dev)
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
				if (!SendViaWin32OutputOrFeature(dev.DevicePath, array))
				{
					try
					{
						byte[] array2 = new byte[Math.Max(32, SafeMaxOutputLen(dev))];
						Array.Copy(array, array2, array.Length);
						hidStream.Write(array2, 0, array2.Length);
					}
					catch
					{
						try
						{
							hidStream.SetFeature(array);
						}
						catch
						{
							return null;
						}
					}
				}
				byte[] array3 = new byte[num2];
				for (int i = 0; i < 12; i++)
				{
					try
					{
						int len = hidStream.Read(array3, 0, array3.Length);
						(int, bool)? result = ParseEvisionResponse(array3, len, (byte)(num & 0xFFu), (byte)(num >> 8));
						if (result.HasValue)
						{
							return result;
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
			}
		}
		catch
		{
		}
		return null;
	}

	public static (int Percent, bool Charging)? ParseEvisionResponse(byte[] buf, int len, byte seqLo, byte seqHi)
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

	private static (int Percent, bool Charging)? QueryCompxBattery(HidDevice dev)
	{
		byte[] array = BuildBatteryPacket();
		try
		{
			int num = Math.Max(17, SafeMaxInputLen(dev));
			if (!HidSafeOpener.TryOpen(dev, SharedOpenConfig(), out HidStream? hidStream) || hidStream == null)
			{
				return null;
			}
			using (hidStream)
			{
				hidStream.ReadTimeout = 60;
				hidStream.WriteTimeout = 300;
				bool flag = SendViaWin32OutputOrFeature(dev.DevicePath, array);
				if (!flag)
				{
					try
					{
						byte[] array2 = new byte[Math.Max(17, SafeMaxOutputLen(dev))];
						Array.Copy(array, array2, array.Length);
						hidStream.Write(array2, 0, array2.Length);
						flag = true;
					}
					catch
					{
						try
						{
							hidStream.SetFeature(array);
							flag = true;
						}
						catch
						{
						}
					}
				}
				if (!flag)
				{
					return null;
				}
				byte[] array3 = new byte[num];
				for (int i = 0; i < 12; i++)
				{
					try
					{
						int len = hidStream.Read(array3, 0, array3.Length);
						(int, bool)? result = ParseBatteryResponse(array3, len);
						if (result.HasValue)
						{
							return result;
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
					byte[] array4 = new byte[Math.Max(17, SafeMaxFeatureLen(dev))];
					array4[0] = 8;
					hidStream.GetFeature(array4);
					(int, bool)? result2 = ParseBatteryResponse(array4, array4.Length);
					if (result2.HasValue)
					{
						return result2;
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

	private static bool SendViaWin32OutputOrFeature(string devicePath, byte[] report)
	{
		try
		{
			using SafeFileHandle safeFileHandle = CreateFileW(devicePath, 3221225472u, 3u, IntPtr.Zero, 3u, 0u, IntPtr.Zero);
			if (safeFileHandle.IsInvalid)
			{
				return false;
			}
			if (HidD_SetOutputReport(safeFileHandle, report, (uint)report.Length))
			{
				return true;
			}
			if (HidD_SetFeature(safeFileHandle, report, (uint)report.Length))
			{
				return true;
			}
		}
		catch
		{
		}
		return false;
	}

	public static byte[] BuildBatteryPacket()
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

	public static (int Percent, bool Charging)? ParseBatteryResponse(byte[] buf, int len)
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
				bool item = buf[7] == 1;
				return (num, item);
			}
		}
		return null;
	}

	private static AtkDeviceMeta? ResolveMeta(int vid, int pid, IEnumerable<HidDevice> nodes)
	{
		string text = string.Empty;
		foreach (HidDevice node in nodes)
		{
			string productName = HidSafeOpener.GetProductName(node);
			if (!string.IsNullOrWhiteSpace(productName))
			{
				text = productName.Trim();
				break;
			}
		}
		if (KnownDevices.TryGetValue((vid, pid), out AtkDeviceMeta value))
		{
			string name = ((!string.IsNullOrWhiteSpace(text) && !text.Equals("Compx", StringComparison.OrdinalIgnoreCase) && !text.Equals("USB Receiver", StringComparison.OrdinalIgnoreCase) && (text.Contains("ATK", StringComparison.OrdinalIgnoreCase) || text.Contains("VXE", StringComparison.OrdinalIgnoreCase) || text.Contains("VGN", StringComparison.OrdinalIgnoreCase) || text.Contains("Dragonfly", StringComparison.OrdinalIgnoreCase) || text.Contains("MAD R", StringComparison.OrdinalIgnoreCase))) ? text : value.Name);
			return value with
			{
				Name = name
			};
		}
		string text2 = text.ToUpperInvariant();
		bool flag;
		switch (vid)
		{
		case 12815:
		case 13357:
		case 13652:
		case 14139:
			flag = true;
			break;
		default:
			flag = false;
			break;
		}
		if (flag || text2.Contains("ATK") || text2.Contains("VXE") || text2.Contains("VGN") || text2.Contains("DRAGONFLY"))
		{
			flag = ((vid == 12815 || vid == 13357) ? true : false);
			if (flag || text2.Contains("KEYBOARD") || text2.Contains("ATK68") || text2.Contains("ATK75") || text2.Contains("RS7") || text2.Contains("Z87") || text2.Contains("V75") || text2.Contains("S99") || text2.Contains("N75") || text2.Contains("VXE75"))
			{
				return new AtkDeviceMeta((!string.IsNullOrWhiteSpace(text)) ? text : ((vid == 13357) ? "VXE75 无线键盘" : "ATK 无线键盘"), DeviceCategory.Keyboard, ConnectionType.Wireless24G);
			}
			if (text2.Contains("HEADSET") || text2.Contains("NEPTUNE") || text2.Contains("MERCURY") || text2.Contains("AUDIO"))
			{
				return new AtkDeviceMeta(string.IsNullOrWhiteSpace(text) ? "ATK 无线耳机" : text, DeviceCategory.Headset, ConnectionType.Wireless24G);
			}
			return new AtkDeviceMeta(string.IsNullOrWhiteSpace(text) ? $"ATK 无线鼠标 ({pid:X4})" : text, DeviceCategory.Mouse, ConnectionType.Wireless24G);
		}
		return null;
	}

	private static bool SupportsReportId08(HidDevice dev)
	{
		ReportDescriptor? reportDescriptor = HidSafeOpener.GetReportDescriptor(dev);
		return reportDescriptor != null && (reportDescriptor.OutputReports.Any((Report r) => r.ReportID == 8) || reportDescriptor.InputReports.Any((Report r) => r.ReportID == 8) || reportDescriptor.FeatureReports.Any((Report r) => r.ReportID == 8));
	}

	private static int SafeMaxOutputLen(HidDevice dev) => HidSafeOpener.GetMaxOutputLen(dev);

	private static int SafeMaxInputLen(HidDevice dev) => HidSafeOpener.GetMaxInputLen(dev);

	private static int SafeMaxFeatureLen(HidDevice dev) => HidSafeOpener.GetMaxFeatureLen(dev);
}
