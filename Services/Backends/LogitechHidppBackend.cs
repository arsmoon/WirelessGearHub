using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using HidSharp;
using HidSharp.Reports;
using WirelessGearHub.Models;

namespace WirelessGearHub.Services.Backends;

public sealed class LogitechHidppBackend
{
	private sealed class HidppNodeCaps
	{
		public bool IsHidpp;

		public bool IsVendorPage;

		public bool SupportsShort;

		public bool SupportsLong;

		public int ShortOutLen;

		public int LongOutLen;

		public int MaxOutLen;

		public int MaxInputLen;

		public int GetOutputLength(byte rid)
		{
			return MaxOutLen;
		}
	}

	public const int LogitechVendorId = 1133;

	private const byte SwId = 10;

	private readonly ConcurrentDictionary<(int Pid, byte DevIndex), (string Name, DeviceCategory Category)> _identityCache = new ConcurrentDictionary<(int, byte), (string, DeviceCategory)>();

	private readonly ConcurrentDictionary<(int Pid, byte DevIndex), DateTime> _lastSeenOnline = new ConcurrentDictionary<(int, byte), DateTime>();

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
		_identityCache.Clear();
		_lastSeenOnline.Clear();
	}

	public List<HardwareReading> PollAll(IReadOnlyList<HidDevice>? allHidSnapshot = null)
	{
		List<HardwareReading> list = new List<HardwareReading>();
		List<HidDevice> list2;
		try
		{
			list2 = allHidSnapshot != null
				? allHidSnapshot.Where(d => d.VendorID == 1133).ToList()
				: DeviceList.Local.GetHidDevices(1133).ToList();
		}
		catch
		{
			return list;
		}
		if (list2.Count == 0)
		{
			return list;
		}
		foreach (IGrouping<int, HidDevice> item in from d in list2
			group d by d.ProductID)
		{
			int key = item.Key;
			List<HidDevice> list3 = item.ToList();
			string fallbackProduct = FirstProductName(list3);
			List<(HidDevice, HidppNodeCaps)> list4 = (from n in list3
				select (Device: n, Info: InspectHidppCaps(n)) into x
				where x.Info.IsHidpp && (x.Info.SupportsLong || x.Info.SupportsShort)
				orderby x.Info.SupportsLong descending, x.Info.IsVendorPage descending
				select x).ToList();
			if (list4.Count == 0)
			{
				continue;
			}
			Dictionary<byte, HardwareReading> dictionary = new Dictionary<byte, HardwareReading>();
			foreach (var (hidDevice, caps) in list4)
			{
				try
				{
					if (!HidSafeOpener.TryOpen(hidDevice, SharedOpenConfig(), out HidStream? hidStream) || hidStream == null)
					{
						continue;
					}
					using (hidStream)
					{
						hidStream.ReadTimeout = 75;
						hidStream.WriteTimeout = 200;
						long num = Environment.TickCount64 + 1600;
						byte[] array = new byte[7] { 255, 1, 2, 3, 4, 5, 6 };
						foreach (byte b in array)
						{
							if (Environment.TickCount64 > num)
							{
								break;
							}
							if (dictionary.ContainsKey(b))
							{
								continue;
							}
							HardwareReading? hardwareReading = QuerySingleDevice(hidStream, caps, key, b, fallbackProduct);
							if (hardwareReading != null)
							{
								dictionary[b] = hardwareReading;
								if (b == byte.MaxValue)
								{
									break;
								}
							}
						}
					}
					if (dictionary.Count > 0)
					{
						break;
					}
				}
				catch
				{
				}
			}
			list.AddRange(dictionary.Values);
		}
		return list;
	}

	private HardwareReading? QuerySingleDevice(HidStream stream, HidppNodeCaps caps, int pid, byte devIndex, string fallbackProduct)
	{
		byte rid = (byte)(caps.SupportsLong ? 17 : 16);
		int outputLength = caps.GetOutputLength(rid);
		int maxInputLen = caps.MaxInputLen;
		if (outputLength < 7 || maxInputLen < 7)
		{
			return null;
		}
		(int, bool, string)? tuple = null;
		byte featureIndex = GetFeatureIndex(stream, rid, outputLength, maxInputLen, devIndex, 4100);
		if (featureIndex != 0)
		{
			(int, bool)? tuple2 = ParseUnifiedBattery1004(Transact(stream, rid, outputLength, maxInputLen, devIndex, featureIndex, 1));
			if (tuple2.HasValue)
			{
				tuple = (tuple2.Value.Item1, tuple2.Value.Item2, "Logitech HID++ 2.0 (1004)");
			}
		}
		if (!tuple.HasValue)
		{
			byte featureIndex2 = GetFeatureIndex(stream, rid, outputLength, maxInputLen, devIndex, 4096);
			if (featureIndex2 != 0)
			{
				(int, bool)? tuple3 = ParseBatteryStatus1000(Transact(stream, rid, outputLength, maxInputLen, devIndex, featureIndex2, 0));
				if (tuple3.HasValue)
				{
					tuple = (tuple3.Value.Item1, tuple3.Value.Item2, "Logitech HID++ 2.0 (1000)");
				}
			}
		}
		if (!tuple.HasValue)
		{
			byte featureIndex3 = GetFeatureIndex(stream, rid, outputLength, maxInputLen, devIndex, 4097);
			if (featureIndex3 != 0)
			{
				(int, bool)? tuple4 = ParseBatteryVoltage1001(Transact(stream, rid, outputLength, maxInputLen, devIndex, featureIndex3, 0));
				if (tuple4.HasValue)
				{
					tuple = (tuple4.Value.Item1, tuple4.Value.Item2, "Logitech HID++ 2.0 (1001)");
				}
			}
		}
		if (!tuple.HasValue && caps.SupportsShort)
		{
			int outputLength2 = caps.GetOutputLength(16);
			if (outputLength2 >= 7)
			{
				(int, bool)? tuple5 = ParseHidpp10Battery07(QueryHidpp10Register(stream, outputLength2, maxInputLen, devIndex, 7));
				if (tuple5.HasValue)
				{
					tuple = (tuple5.Value.Item1, tuple5.Value.Item2, "Logitech HID++ 1.0 (07)");
				}
				else
				{
					(int, bool)? tuple6 = ParseHidpp10Mileage0D(QueryHidpp10Register(stream, outputLength2, maxInputLen, devIndex, 13));
					if (tuple6.HasValue)
					{
						tuple = (tuple6.Value.Item1, tuple6.Value.Item2, "Logitech HID++ 1.0 (0D)");
					}
				}
			}
		}
		if (!tuple.HasValue)
		{
			return null;
		}
		var (modelName, category) = ResolveDeviceIdentity(stream, rid, outputLength, maxInputLen, pid, devIndex, fallbackProduct);
		_lastSeenOnline[(pid, devIndex)] = DateTime.UtcNow;
		string slotKey = $"{"logi:"}{pid:X4}:{devIndex:X2}";
		ConnectionType connectionType = ((devIndex != byte.MaxValue) ? ConnectionType.Wireless24G : ((!fallbackProduct.Contains("USB", StringComparison.OrdinalIgnoreCase) || fallbackProduct.Contains("Receiver", StringComparison.OrdinalIgnoreCase)) ? ConnectionType.Wireless24G : ConnectionType.UsbWired));
		return new HardwareReading
		{
			SlotKey = slotKey,
			Brand = DeviceBrand.Logitech,
			BrandLabelOverride = "Logitech",
			Category = category,
			ModelName = modelName,
			IsConnected = true,
			DonglePresent = true,
			BatteryPercent = tuple.Value.Item1,
			IsCharging = tuple.Value.Item2,
			ConnectionType = connectionType,
			Source = tuple.Value.Item3
		};
	}

	private (string Name, DeviceCategory Category) ResolveDeviceIdentity(HidStream stream, byte rid, int outLen, int inLen, int pid, byte devIndex, string fallbackProduct)
	{
		if (_identityCache.TryGetValue((pid, devIndex), out (string, DeviceCategory) value))
		{
			return value;
		}
		string text = string.Empty;
		DeviceCategory item = DeviceCategory.Mouse;
		try
		{
			byte featureIndex = GetFeatureIndex(stream, rid, outLen, inLen, devIndex, 5);
			if (featureIndex != 0)
			{
				byte[] array = Transact(stream, rid, outLen, inLen, devIndex, featureIndex, 0);
				int num = ((array != null && array.Length > 4) ? Math.Min(48, (int)array[4]) : 0);
				if (num > 0)
				{
					List<byte> list = new List<byte>(num);
					int num2 = ((rid == 17) ? 16 : 3);
					for (int i = 0; i < num; i += num2)
					{
						byte[] array2 = Transact(stream, rid, outLen, inLen, devIndex, featureIndex, 1, new byte[1] { (byte)i });
						if (array2 == null || array2.Length <= 4)
						{
							break;
						}
						int num3 = Math.Min(num - i, array2.Length - 4);
						for (int j = 0; j < num3; j++)
						{
							byte b = array2[4 + j];
							if (b == 0)
							{
								break;
							}
							list.Add(b);
						}
					}
					if (list.Count > 0)
					{
						text = Encoding.UTF8.GetString(list.ToArray()).Trim();
					}
				}
				byte[] array3 = Transact(stream, rid, outLen, inLen, devIndex, featureIndex, 2);
				if (array3 != null && array3.Length > 4)
				{
					item = MapHidppDeviceType(array3[4]);
				}
			}
		}
		catch
		{
		}
		if (string.IsNullOrWhiteSpace(text))
		{
			text = ((!string.IsNullOrWhiteSpace(fallbackProduct) && !fallbackProduct.Equals("USB Receiver", StringComparison.OrdinalIgnoreCase)) ? fallbackProduct : ((devIndex == byte.MaxValue) ? $"Logitech 无线设备 ({pid:X4})" : $"Logitech 无线设备 #{devIndex}"));
		}
		else if (!text.StartsWith("Logitech", StringComparison.OrdinalIgnoreCase) && !text.StartsWith("Logi ", StringComparison.OrdinalIgnoreCase))
		{
			text = "Logitech " + text;
		}
		string text2 = text.ToUpperInvariant();
		if (text2.Contains("KEYBOARD") || text2.Contains("G915") || text2.Contains("G913") || text2.Contains("G715") || text2.Contains("MX KEYS") || text2.Contains("MX MECHANICAL") || text2.Contains("PRO X TKL") || text2.Contains("K380"))
		{
			item = DeviceCategory.Keyboard;
		}
		else if (text2.Contains("HEADSET") || text2.Contains("PRO X 2") || text2.Contains("G733") || text2.Contains("G535") || text2.Contains("G435") || text2.Contains("A50"))
		{
			item = DeviceCategory.Headset;
		}
		(string, DeviceCategory) tuple = (text, item);
		_identityCache[(pid, devIndex)] = tuple;
		return tuple;
	}

	public static (int Percent, bool Charging)? ParseUnifiedBattery1004(byte[]? resp)
	{
		if (resp == null || resp.Length < 7)
		{
			return null;
		}
		int num = resp[4];
		if (num == 0)
		{
			byte b = resp[5];
			if ((b & 8u) != 0)
			{
				num = 100;
			}
			else if ((b & 4u) != 0)
			{
				num = 70;
			}
			else if ((b & 2u) != 0)
			{
				num = 25;
			}
			else if (((uint)b & (true ? 1u : 0u)) != 0)
			{
				num = 5;
			}
		}
		if ((num < 1 || num > 100) ? true : false)
		{
			return null;
		}
		int num2 = resp[6];
		bool flag = (uint)(num2 - 1) <= 3u;
		bool item = flag;
		return (num, item);
	}

	public static (int Percent, bool Charging)? ParseBatteryStatus1000(byte[]? resp)
	{
		if (resp == null || resp.Length < 7)
		{
			return null;
		}
		int num = resp[4];
		if ((num < 1 || num > 100) ? true : false)
		{
			return null;
		}
		int num2 = resp[6];
		bool flag = (uint)(num2 - 1) <= 3u;
		bool item = flag;
		return (num, item);
	}

	public static (int Percent, bool Charging)? ParseBatteryVoltage1001(byte[]? resp)
	{
		if (resp == null || resp.Length < 7)
		{
			return null;
		}
		int num = (resp[4] << 8) | resp[5];
		if ((num < 2500 || num > 4600) ? true : false)
		{
			return null;
		}
		int item = VoltageToPercent(num);
		byte b = resp[6];
		bool flag = (b & 0x80) != 0;
		if (!flag)
		{
			int num2 = b & 7;
			bool flag2 = (uint)(num2 - 1) <= 2u;
			flag = flag2;
		}
		bool item2 = flag;
		return (item, item2);
	}

	public static int VoltageToPercent(int millivolts)
	{
		ReadOnlySpan<(int, int)> readOnlySpan = stackalloc(int, int)[13]
		{
			(4186, 100),
			(4120, 95),
			(4060, 88),
			(3995, 80),
			(3930, 70),
			(3870, 60),
			(3820, 50),
			(3780, 40),
			(3745, 30),
			(3705, 20),
			(3660, 10),
			(3580, 5),
			(3480, 1)
		};
		if (millivolts >= readOnlySpan[0].Item1)
		{
			return 100;
		}
		if (millivolts <= readOnlySpan[readOnlySpan.Length - 1].Item1)
		{
			return 1;
		}
		for (int i = 0; i < readOnlySpan.Length - 1; i++)
		{
			(int, int) tuple = readOnlySpan[i];
			(int, int) tuple2 = readOnlySpan[i + 1];
			if (millivolts <= tuple.Item1 && millivolts >= tuple2.Item1)
			{
				double num = (double)(millivolts - tuple2.Item1) / (double)(tuple.Item1 - tuple2.Item1);
				return Math.Clamp((int)Math.Round((double)tuple2.Item2 + num * (double)(tuple.Item2 - tuple2.Item2)), 1, 100);
			}
		}
		return 1;
	}

	public static (int Percent, bool Charging)? ParseHidpp10Battery07(byte[]? resp)
	{
		if (resp == null || resp.Length < 6)
		{
			return null;
		}
		if (resp[2] != 129 || resp[3] != 7)
		{
			return null;
		}
		int num = resp[4] switch
		{
			1 => 5, 
			2 => 15, 
			3 => 25, 
			4 => 45, 
			5 => 65, 
			6 => 85, 
			7 => 100, 
			_ => 0, 
		};
		if (num == 0)
		{
			return null;
		}
		byte b = resp[5];
		bool flag = (((uint)(b - 32) <= 2u || (uint)(b - 36) <= 2u) ? true : false);
		bool item = flag;
		return (num, item);
	}

	public static (int Percent, bool Charging)? ParseHidpp10Mileage0D(byte[]? resp)
	{
		if (resp == null || resp.Length < 7)
		{
			return null;
		}
		if (resp[2] != 129 || resp[3] != 13)
		{
			return null;
		}
		int num = resp[4];
		if ((num < 1 || num > 100) ? true : false)
		{
			return null;
		}
		bool item = (resp[6] & 0x40u) != 0 || (resp[6] & 0xC0) != 0;
		return (num, item);
	}

	public static DeviceCategory MapHidppDeviceType(byte typeCode)
	{
		return typeCode switch
		{
			0 => DeviceCategory.Keyboard, 
			1 => DeviceCategory.Other, 
			2 => DeviceCategory.Keyboard, 
			3 => DeviceCategory.Mouse, 
			4 => DeviceCategory.Mouse, 
			5 => DeviceCategory.Mouse, 
			6 => DeviceCategory.Other, 
			7 => DeviceCategory.Other, 
			8 => DeviceCategory.Headset, 
			9 => DeviceCategory.Mouse, 
			_ => DeviceCategory.Mouse, 
		};
	}

	private static byte GetFeatureIndex(HidStream stream, byte rid, int outLen, int inLen, byte devIndex, ushort featureId)
	{
		byte[] array = Transact(stream, rid, outLen, inLen, devIndex, 0, 0, new byte[2]
		{
			(byte)(featureId >> 8),
			(byte)(featureId & 0xFFu)
		});
		if (array == null || array.Length <= 4)
		{
			return 0;
		}
		return array[4];
	}

	private static byte[]? Transact(HidStream stream, byte rid, int outLen, int inLen, byte devIndex, byte featureIndex, byte function, byte[]? parameters = null)
	{
		try
		{
			byte[] array = new byte[outLen];
			array[0] = rid;
			array[1] = devIndex;
			array[2] = featureIndex;
			array[3] = (byte)((uint)(function << 4) | 0xAu);
			if (parameters != null)
			{
				Array.Copy(parameters, 0, array, 4, Math.Min(parameters.Length, Math.Max(0, outLen - 4)));
			}
			stream.Write(array, 0, array.Length);
			byte[] array2 = new byte[inLen];
			for (int i = 0; i < 5; i++)
			{
				int num;
				try
				{
					num = stream.Read(array2, 0, array2.Length);
				}
				catch (TimeoutException)
				{
					return null;
				}
				if (num >= 7 && (array2[0] == 16 || array2[0] == 17) && array2[1] == devIndex)
				{
					if (array2[2] == 143 || array2[2] == byte.MaxValue)
					{
						return null;
					}
					if (array2[2] == featureIndex && ((array2[3] >> 4) & 0xF) == function && (array2[3] & 0xF) == 10)
					{
						return array2;
					}
				}
			}
		}
		catch
		{
		}
		return null;
	}

	private static byte[]? QueryHidpp10Register(HidStream stream, int outLen, int inLen, byte devIndex, byte register)
	{
		try
		{
			byte[] array = new byte[outLen];
			array[0] = 16;
			array[1] = devIndex;
			array[2] = 129;
			array[3] = register;
			stream.Write(array, 0, array.Length);
			byte[] array2 = new byte[inLen];
			for (int i = 0; i < 4; i++)
			{
				int num;
				try
				{
					num = stream.Read(array2, 0, array2.Length);
				}
				catch (TimeoutException)
				{
					return null;
				}
				if (num >= 7 && (array2[0] == 16 || array2[0] == 17) && array2[1] == devIndex)
				{
					if (array2[2] == 143)
					{
						return null;
					}
					if (array2[2] == 129 && array2[3] == register)
					{
						return array2;
					}
				}
			}
		}
		catch
		{
		}
		return null;
	}

	private static HidppNodeCaps InspectHidppCaps(HidDevice dev)
	{
		HidppNodeCaps hidppNodeCaps = new HidppNodeCaps();
		try
		{
			hidppNodeCaps.MaxOutLen = HidSafeOpener.GetMaxOutputLen(dev);
			hidppNodeCaps.MaxInputLen = HidSafeOpener.GetMaxInputLen(dev);
			ReportDescriptor? reportDescriptor = HidSafeOpener.GetReportDescriptor(dev);
			if (reportDescriptor == null) return hidppNodeCaps;
			foreach (Report outputReport in reportDescriptor.OutputReports)
			{
				if (outputReport.ReportID == 16)
				{
					hidppNodeCaps.SupportsShort = true;
					hidppNodeCaps.ShortOutLen = outputReport.Length;
					hidppNodeCaps.IsHidpp = true;
				}
				if (outputReport.ReportID == 17)
				{
					hidppNodeCaps.SupportsLong = true;
					hidppNodeCaps.LongOutLen = outputReport.Length;
					hidppNodeCaps.IsHidpp = true;
				}
			}
			foreach (DeviceItem deviceItem in reportDescriptor.DeviceItems)
			{
				using IEnumerator<uint> enumerator3 = deviceItem.Usages.GetAllValues().GetEnumerator();
				while (enumerator3.MoveNext())
				{
					bool flag;
					switch (enumerator3.Current >> 16)
					{
					case 65280u:
					case 65347u:
					case 65351u:
					case 65468u:
						flag = true;
						break;
					default:
						flag = false;
						break;
					}
					if (flag)
					{
						hidppNodeCaps.IsVendorPage = true;
					}
				}
			}
			if (hidppNodeCaps.IsVendorPage && !hidppNodeCaps.IsHidpp && hidppNodeCaps.MaxOutLen >= 7 && hidppNodeCaps.MaxInputLen >= 7)
			{
				hidppNodeCaps.IsHidpp = true;
				hidppNodeCaps.SupportsShort = hidppNodeCaps.MaxOutLen >= 7;
				hidppNodeCaps.SupportsLong = hidppNodeCaps.MaxOutLen >= 20;
			}
		}
		catch
		{
		}
		return hidppNodeCaps;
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

	public static string DumpDiagnostics()
	{
		StringBuilder stringBuilder = new StringBuilder();
		try
		{
			List<HidDevice> list = DeviceList.Local.GetHidDevices(1133).ToList();
			StringBuilder stringBuilder2 = stringBuilder;
			StringBuilder stringBuilder3 = stringBuilder2;
			StringBuilder.AppendInterpolatedStringHandler handler = new StringBuilder.AppendInterpolatedStringHandler(26, 1, stringBuilder2);
			handler.AppendLiteral("\n[罗技 HID++ 诊断] 共 ");
			handler.AppendFormatted(list.Count);
			handler.AppendLiteral(" 个 HID 节点");
			stringBuilder3.AppendLine(ref handler);
			if (list.Count == 0)
			{
				stringBuilder.AppendLine("  未发现 VID 0x046D 设备");
				return stringBuilder.ToString();
			}
			foreach (HidDevice item in list)
			{
				HidppNodeCaps hidppNodeCaps = InspectHidppCaps(item);
				string value = "";
				try
				{
					value = item.GetProductName() ?? "";
				}
				catch
				{
				}
				stringBuilder2 = stringBuilder;
				StringBuilder stringBuilder4 = stringBuilder2;
				handler = new StringBuilder.AppendInterpolatedStringHandler(40, 7, stringBuilder2);
				handler.AppendLiteral("  PID=0x");
				handler.AppendFormatted(item.ProductID, "X4");
				handler.AppendLiteral(" '");
				handler.AppendFormatted(value);
				handler.AppendLiteral("' Out=");
				handler.AppendFormatted(hidppNodeCaps.MaxOutLen);
				handler.AppendLiteral(" In=");
				handler.AppendFormatted(hidppNodeCaps.MaxInputLen);
				handler.AppendLiteral(" HID++=");
				handler.AppendFormatted(hidppNodeCaps.IsHidpp);
				handler.AppendLiteral(" Short=");
				handler.AppendFormatted(hidppNodeCaps.SupportsShort);
				handler.AppendLiteral(" Long=");
				handler.AppendFormatted(hidppNodeCaps.SupportsLong);
				stringBuilder4.AppendLine(ref handler);
				stringBuilder2 = stringBuilder;
				StringBuilder stringBuilder5 = stringBuilder2;
				handler = new StringBuilder.AppendInterpolatedStringHandler(4, 1, stringBuilder2);
				handler.AppendLiteral("    ");
				handler.AppendFormatted(item.DevicePath);
				stringBuilder5.AppendLine(ref handler);
				if (!hidppNodeCaps.IsHidpp || hidppNodeCaps.MaxOutLen < 7 || hidppNodeCaps.MaxInputLen < 7)
				{
					continue;
				}
				try
				{
					using HidStream hidStream = item.Open(SharedOpenConfig());
					hidStream.ReadTimeout = 100;
					hidStream.WriteTimeout = 200;
					byte rid = (byte)(hidppNodeCaps.SupportsLong ? 17 : 16);
					byte[] array = new byte[7] { 255, 1, 2, 3, 4, 5, 6 };
					foreach (byte b in array)
					{
						byte featureIndex = GetFeatureIndex(hidStream, rid, hidppNodeCaps.MaxOutLen, hidppNodeCaps.MaxInputLen, b, 4100);
						byte featureIndex2 = GetFeatureIndex(hidStream, rid, hidppNodeCaps.MaxOutLen, hidppNodeCaps.MaxInputLen, b, 4096);
						byte featureIndex3 = GetFeatureIndex(hidStream, rid, hidppNodeCaps.MaxOutLen, hidppNodeCaps.MaxInputLen, b, 4097);
						if (featureIndex != 0 || featureIndex2 != 0 || featureIndex3 != 0)
						{
							stringBuilder2 = stringBuilder;
							StringBuilder stringBuilder6 = stringBuilder2;
							handler = new StringBuilder.AppendInterpolatedStringHandler(27, 4, stringBuilder2);
							handler.AppendLiteral("    idx=");
							handler.AppendFormatted(b, "X2");
							handler.AppendLiteral(": 1004=");
							handler.AppendFormatted(featureIndex);
							handler.AppendLiteral(" 1000=");
							handler.AppendFormatted(featureIndex2);
							handler.AppendLiteral(" 1001=");
							handler.AppendFormatted(featureIndex3);
							stringBuilder6.AppendLine(ref handler);
							if (featureIndex != 0)
							{
								byte[] array2 = Transact(hidStream, rid, hidppNodeCaps.MaxOutLen, hidppNodeCaps.MaxInputLen, b, featureIndex, 1);
								stringBuilder2 = stringBuilder;
								StringBuilder stringBuilder7 = stringBuilder2;
								handler = new StringBuilder.AppendInterpolatedStringHandler(18, 1, stringBuilder2);
								handler.AppendLiteral("      1004(fn=1): ");
								handler.AppendFormatted((array2 == null) ? "null" : BitConverter.ToString(array2, 0, Math.Min(12, array2.Length)));
								stringBuilder7.AppendLine(ref handler);
							}
							if (featureIndex2 != 0)
							{
								byte[] array3 = Transact(hidStream, rid, hidppNodeCaps.MaxOutLen, hidppNodeCaps.MaxInputLen, b, featureIndex2, 0);
								stringBuilder2 = stringBuilder;
								StringBuilder stringBuilder8 = stringBuilder2;
								handler = new StringBuilder.AppendInterpolatedStringHandler(18, 1, stringBuilder2);
								handler.AppendLiteral("      1000(fn=0): ");
								handler.AppendFormatted((array3 == null) ? "null" : BitConverter.ToString(array3, 0, Math.Min(12, array3.Length)));
								stringBuilder8.AppendLine(ref handler);
							}
							if (featureIndex3 != 0)
							{
								byte[] array4 = Transact(hidStream, rid, hidppNodeCaps.MaxOutLen, hidppNodeCaps.MaxInputLen, b, featureIndex3, 0);
								stringBuilder2 = stringBuilder;
								StringBuilder stringBuilder9 = stringBuilder2;
								handler = new StringBuilder.AppendInterpolatedStringHandler(18, 1, stringBuilder2);
								handler.AppendLiteral("      1001(fn=0): ");
								handler.AppendFormatted((array4 == null) ? "null" : BitConverter.ToString(array4, 0, Math.Min(12, array4.Length)));
								stringBuilder9.AppendLine(ref handler);
							}
						}
					}
				}
				catch (Exception ex)
				{
					stringBuilder2 = stringBuilder;
					StringBuilder stringBuilder10 = stringBuilder2;
					handler = new StringBuilder.AppendInterpolatedStringHandler(15, 2, stringBuilder2);
					handler.AppendLiteral("    打开/查询失败: ");
					handler.AppendFormatted(ex.GetType().Name);
					handler.AppendLiteral(": ");
					handler.AppendFormatted(ex.Message);
					stringBuilder10.AppendLine(ref handler);
				}
			}
		}
		catch (Exception ex2)
		{
			StringBuilder stringBuilder2 = stringBuilder;
			StringBuilder stringBuilder11 = stringBuilder2;
			StringBuilder.AppendInterpolatedStringHandler handler = new StringBuilder.AppendInterpolatedStringHandler(10, 1, stringBuilder2);
			handler.AppendLiteral("  罗技诊断异常: ");
			handler.AppendFormatted(ex2.Message);
			stringBuilder11.AppendLine(ref handler);
		}
		return stringBuilder.ToString();
	}
}
