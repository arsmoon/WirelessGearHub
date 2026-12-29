using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using HidSharp;
using HidSharp.Reports;
using WirelessGearHub.Models;

namespace WirelessGearHub.Services.Backends;

public sealed class MoondropGm01Backend
{
	private const int MoondropVendorId = 13784;

	private const int Gm01ProProductId = 307;

	private const byte ReportId = 75;

	private const byte OpRead = 128;

	private const byte CmdBatteryLevel = 39;

	private const byte CmdDongleStatus = 49;

	private static OpenConfiguration SharedOpenConfig()
	{
		OpenConfiguration openConfiguration = new OpenConfiguration();
		openConfiguration.SetOption(OpenOption.Exclusive, false);
		openConfiguration.SetOption(OpenOption.Interruptible, true);
		return openConfiguration;
	}

	public HardwareReading? Poll(IReadOnlyList<HidDevice>? allHidSnapshot = null)
	{
		List<HidDevice> list;
		try
		{
			if (allHidSnapshot != null)
			{
				list = allHidSnapshot.Where(d => d.VendorID == 13784 && d.ProductID == 307).ToList();
				if (list.Count == 0) list = allHidSnapshot.Where(d => d.VendorID == 13784).ToList();
			}
			else
			{
				list = DeviceList.Local.GetHidDevices(13784, 307).ToList();
				if (list.Count == 0)
				{
					list = DeviceList.Local.GetHidDevices(13784).ToList();
				}
			}
		}
		catch
		{
			return null;
		}
		if (list.Count == 0)
		{
			return null;
		}
		HidDevice hidDevice = list.OrderByDescending(SupportsReportId4B).ThenByDescending(SafeMaxOutputLen).FirstOrDefault((HidDevice d) => SafeMaxOutputLen(d) >= 4 && SafeMaxInputLen(d) >= 10);
		if (hidDevice == null)
		{
			return new HardwareReading
			{
				SlotKey = "moondrop_gm01pro",
				Brand = DeviceBrand.Moondrop,
				Category = DeviceCategory.Headset,
				ModelName = "水月雨 GM01 PRO",
				IsConnected = true,
				DonglePresent = true,
				BatteryPercent = null,
				ConnectionType = ConnectionType.Wireless24G,
				Source = "Moondrop USB"
			};
		}
		try
		{
			int outLen = Math.Max(64, SafeMaxOutputLen(hidDevice));
			int inLen = Math.Max(64, SafeMaxInputLen(hidDevice));
			if (!HidSafeOpener.TryOpen(hidDevice, SharedOpenConfig(), out HidStream? hidStream) || hidStream == null)
			{
				return new HardwareReading
				{
					SlotKey = "moondrop_gm01pro",
					Brand = DeviceBrand.Moondrop,
					Category = DeviceCategory.Headset,
					ModelName = "水月雨 GM01 PRO",
					IsConnected = false,
					DonglePresent = true,
					BatteryPercent = null,
					ConnectionType = ConnectionType.Wireless24G,
					Source = "Moondrop HID"
				};
			}
			using (hidStream)
			{
				hidStream.WriteTimeout = 600;
				hidStream.ReadTimeout = 800;
				byte[]? array = SendQuery(hidStream, outLen, inLen, 39, 800);
				int? batteryPercent = null;
				if (array != null && array.Length > 9)
				{
					if (array[8] != 0)
					{
						byte b = array[9];
						if (b >= 1 && b <= 100)
						{
							batteryPercent = array[9];
						}
					}
					if (!batteryPercent.HasValue && array[7] != 0)
					{
						byte b = array[8];
						if (b >= 1 && b <= 100 && array[9] == 0)
						{
							batteryPercent = array[8];
						}
					}
				}
				if (batteryPercent.HasValue)
				{
					return new HardwareReading
					{
						SlotKey = "moondrop_gm01pro",
						Brand = DeviceBrand.Moondrop,
						Category = DeviceCategory.Headset,
						ModelName = "水月雨 GM01 PRO",
						IsConnected = true,
						DonglePresent = true,
						BatteryPercent = batteryPercent,
						IsCharging = false,
						ConnectionType = ConnectionType.Wireless24G,
						Source = "Moondrop HID"
					};
				}
				Thread.Sleep(50);
				bool isConnected = false;
				byte[]? array2 = SendQuery(hidStream, outLen, inLen, 49, 650);
				if (array2 != null && array2.Length > 4)
				{
					isConnected = array2[4] != 0;
				}
				return new HardwareReading
				{
					SlotKey = "moondrop_gm01pro",
					Brand = DeviceBrand.Moondrop,
					Category = DeviceCategory.Headset,
					ModelName = "水月雨 GM01 PRO",
					IsConnected = isConnected,
					DonglePresent = true,
					BatteryPercent = null,
					IsCharging = false,
					ConnectionType = ConnectionType.Wireless24G,
					Source = "Moondrop HID"
				};
			}
		}
		catch
		{
			return new HardwareReading
			{
				SlotKey = "moondrop_gm01pro",
				Brand = DeviceBrand.Moondrop,
				Category = DeviceCategory.Headset,
				ModelName = "水月雨 GM01 PRO",
				IsConnected = false,
				DonglePresent = true,
				BatteryPercent = null,
				ConnectionType = ConnectionType.Wireless24G,
				Source = "Moondrop HID"
			};
		}
	}

	private static byte[]? SendQuery(HidStream stream, int outLen, int inLen, byte cmd, int timeoutMs)
	{
		byte[] array = new byte[outLen];
		array[0] = 75;
		array[1] = 128;
		array[2] = cmd;
		array[3] = 0;
		try
		{
			stream.ReadTimeout = timeoutMs;
			stream.Write(array, 0, array.Length);
			byte[] array2 = new byte[inLen];
			for (int i = 0; i < 4; i++)
			{
				if (stream.Read(array2, 0, array2.Length) >= 5)
				{
					if (array2[0] == 75 && (array2[2] == cmd || array2[1] == cmd))
					{
						return array2;
					}
					if (array2[0] == 75)
					{
						return array2;
					}
				}
			}
		}
		catch (TimeoutException)
		{
		}
		catch
		{
		}
		return null;
	}

	private static void Drain(HidStream stream, int inLen)
	{
		try
		{
			stream.ReadTimeout = 15;
			byte[] array = new byte[inLen];
			for (int i = 0; i < 3; i++)
			{
				if (stream.Read(array, 0, array.Length) <= 0)
				{
					break;
				}
			}
		}
		catch (TimeoutException)
		{
		}
		catch
		{
		}
	}

	private static bool SupportsReportId4B(HidDevice dev)
	{
		ReportDescriptor? reportDescriptor = HidSafeOpener.GetReportDescriptor(dev);
		return reportDescriptor != null && (reportDescriptor.OutputReports.Any((Report r) => r.ReportID == 75) || reportDescriptor.InputReports.Any((Report r) => r.ReportID == 75));
	}

	private static int SafeMaxOutputLen(HidDevice dev) => HidSafeOpener.GetMaxOutputLen(dev);

	private static int SafeMaxInputLen(HidDevice dev) => HidSafeOpener.GetMaxInputLen(dev);
}
