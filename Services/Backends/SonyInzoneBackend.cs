using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using HidSharp;
using HidSharp.Reports;
using WirelessGearHub.Models;

namespace WirelessGearHub.Services.Backends;

public sealed class SonyInzoneBackend
{
	private const int SonyVendorId = 1356;

	private const byte ReportId = 2;

	private static readonly Dictionary<int, string> InzonePids = new Dictionary<int, string>
	{
		[4008] = "Sony INZONE H9 II",
		[3667] = "Sony INZONE H9",
		[3778] = "Sony INZONE Buds",
		[3775] = "Sony INZONE H5",
		[3968] = "Sony INZONE E9",
		[3969] = "Sony INZONE H6 Air",
		[3581] = "Sony INZONE Headset",
		[3655] = "Sony INZONE Headset",
		[4032] = "Sony INZONE Headset",
		[4033] = "Sony INZONE Headset"
	};

	private ushort _txId = 1;

	private volatile bool _wasOnline;

	public void ResetCaches()
	{
		_wasOnline = false;
	}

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
			IEnumerable<HidDevice> src = allHidSnapshot != null
				? allHidSnapshot.Where(d => d.VendorID == 1356)
				: DeviceList.Local.GetHidDevices(1356);
			list = (from d in src
				where InzonePids.ContainsKey(d.ProductID)
				select d).ToList();
		}
		catch
		{
			return null;
		}
		if (list.Count == 0)
		{
			return null;
		}
		int productID = list[0].ProductID;
		string value;
		string modelName = (InzonePids.TryGetValue(productID, out value) ? value : "Sony INZONE H9 II");
		HidDevice hidDevice = list.FirstOrDefault((HidDevice d) => SafeMaxOutputLen(d) >= 64 && SafeMaxInputLen(d) >= 64 && HasUsagePage(d, 65284u));
		if (hidDevice == null)
		{
			return new HardwareReading
			{
				SlotKey = "sony_h9ii",
				Brand = DeviceBrand.Sony,
				Category = DeviceCategory.Headset,
				ModelName = modelName,
				IsConnected = false,
				DonglePresent = true,
				BatteryPercent = null,
				ConnectionType = ConnectionType.Wireless24G,
				Source = "Sony INZONE USB"
			};
		}
		try
		{
			if (!HidSafeOpener.TryOpen(hidDevice, SharedOpenConfig(), out HidStream? hidStream) || hidStream == null)
			{
				_wasOnline = false;
				return new HardwareReading
				{
					SlotKey = "sony_h9ii",
					Brand = DeviceBrand.Sony,
					Category = DeviceCategory.Headset,
					ModelName = modelName,
					IsConnected = false,
					DonglePresent = true,
					BatteryPercent = null,
					ConnectionType = ConnectionType.Wireless24G,
					Source = "Sony INZONE HID"
				};
			}
			using (hidStream)
			{
				hidStream.WriteTimeout = 600;
				hidStream.ReadTimeout = 800;

				// Fast path when sleeping: probe link status first (250ms) instead of timing out 2x900ms + 500ms.
				if (!_wasOnline)
				{
					bool? quickLink = QueryLinkStatus(hidStream, 250);
					if (quickLink != true)
					{
						return new HardwareReading
						{
							SlotKey = "sony_h9ii",
							Brand = DeviceBrand.Sony,
							Category = DeviceCategory.Headset,
							ModelName = modelName,
							IsConnected = false,
							DonglePresent = true,
							BatteryPercent = null,
							IsCharging = false,
							ConnectionType = ConnectionType.Wireless24G,
							Source = "Sony INZONE HID"
						};
					}
				}

				byte[]? array = null;
				for (int i = 0; i < 2; i++)
				{
					if (array != null)
					{
						break;
					}
					array = QueryHciGet(hidStream, 4, 4, 900);
					if (array == null && i == 0)
					{
						Thread.Sleep(120);
					}
				}
				if (array != null && array.Length >= 2)
				{
					int? num = ParseBatteryPercent(array);
					if (num.HasValue)
					{
						_wasOnline = true;
						return new HardwareReading
						{
							SlotKey = "sony_h9ii",
							Brand = DeviceBrand.Sony,
							Category = DeviceCategory.Headset,
							ModelName = modelName,
							IsConnected = true,
							DonglePresent = true,
							BatteryPercent = num.Value,
							IsCharging = false,
							ConnectionType = ConnectionType.Wireless24G,
							Source = "Sony INZONE HID"
						};
					}
				}
				bool? flag = QueryLinkStatus(hidStream, 250);
				_wasOnline = flag.GetValueOrDefault();
				return new HardwareReading
				{
					SlotKey = "sony_h9ii",
					Brand = DeviceBrand.Sony,
					Category = DeviceCategory.Headset,
					ModelName = modelName,
					IsConnected = _wasOnline,
					DonglePresent = true,
					BatteryPercent = null,
					IsCharging = false,
					ConnectionType = ConnectionType.Wireless24G,
					Source = "Sony INZONE HID"
				};
			}
		}
		catch
		{
			_wasOnline = false;
			return new HardwareReading
			{
				SlotKey = "sony_h9ii",
				Brand = DeviceBrand.Sony,
				Category = DeviceCategory.Headset,
				ModelName = modelName,
				IsConnected = false,
				DonglePresent = true,
				BatteryPercent = null,
				ConnectionType = ConnectionType.Wireless24G,
				Source = "Sony INZONE HID"
			};
		}
	}

	private bool? QueryLinkStatus(HidStream stream, int timeoutMs = 250)
	{
		byte[]? array = QueryHciGet(stream, 2, 1, timeoutMs);
		if (array != null && array.Length >= 1)
		{
			return array[0] != 0;
		}
		return null;
	}

	private byte[]? QueryHciGet(HidStream stream, byte dstAddr, byte eventId, int timeoutMs)
	{
		ushort tid = _txId++;
		if (_txId == 0)
		{
			_txId = 1;
		}
		byte[] array = BuildHciGetPacket(dstAddr, eventId, tid);
		byte[] array2 = new byte[64];
		array2[0] = 2;
		array2[1] = (byte)array.Length;
		Array.Copy(array, 0, array2, 2, array.Length);
		try
		{
			stream.ReadTimeout = timeoutMs;
			stream.Write(array2, 0, array2.Length);
			long num = Environment.TickCount64 + timeoutMs;
			byte[] array3 = new byte[64];
			while (Environment.TickCount64 < num)
			{
				int readTimeout = (int)Math.Max(50L, num - Environment.TickCount64);
				stream.ReadTimeout = readTimeout;
				int num2 = stream.Read(array3, 0, array3.Length);
				if (num2 < 14 || array3[0] != 2)
				{
					continue;
				}
				int num3 = array3[1];
				if (num3 < 12 || 2 + num3 > num2 || array3[2] != 4 || array3[3] != byte.MaxValue || array3[6] != 150 || array3[7] != 195 || array3[9] != eventId)
				{
					continue;
				}
				byte b = array3[10];
				if (b == 16 || b == 32)
				{
					int num4 = array3[4] - 9;
					if (num4 > 0 && 13 + num4 <= num2)
					{
						byte[] array4 = new byte[num4];
						Array.Copy(array3, 13, array4, 0, num4);
						return array4;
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

	private static byte[] BuildHciGetPacket(byte dstAddr, byte eventId, ushort tid)
	{
		byte[] array = new byte[12]
		{
			1,
			0,
			252,
			8,
			150,
			195,
			(byte)((uint)(dstAddr << 4) | 1u),
			eventId,
			1,
			(byte)(tid & 0xFFu),
			(byte)((uint)(tid >> 8) & 0xFFu),
			0
		};
		int num = 0;
		for (int i = 4; i < 11; i++)
		{
			num += array[i];
		}
		array[11] = (byte)((uint)num & 0xFFu);
		return array;
	}

	private static int? ParseBatteryPercent(byte[] param)
	{
		if (param.Length == 2)
		{
			byte b = param[1];
			if (b > 100)
			{
				return null;
			}
			return b;
		}
		if (param.Length >= 6)
		{
			List<int> list = new List<int>();
			if (param[1] <= 100)
			{
				list.Add(param[1]);
			}
			if (param[3] <= 100)
			{
				list.Add(param[3]);
			}
			if (list.Count > 0)
			{
				return list.Min();
			}
		}
		return null;
	}

	private static void Drain(HidStream stream)
	{
		try
		{
			stream.ReadTimeout = 15;
			byte[] array = new byte[64];
			for (int i = 0; i < 4; i++)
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

	private static bool HasUsagePage(HidDevice dev, uint usagePage)
	{
		ReportDescriptor? desc = HidSafeOpener.GetReportDescriptor(dev);
		return desc != null && desc.DeviceItems.Any((DeviceItem item) => item.Usages.GetAllValues().Any((uint u) => u >> 16 == usagePage));
	}

	private static int SafeMaxOutputLen(HidDevice dev) => HidSafeOpener.GetMaxOutputLen(dev);

	private static int SafeMaxInputLen(HidDevice dev) => HidSafeOpener.GetMaxInputLen(dev);
}
