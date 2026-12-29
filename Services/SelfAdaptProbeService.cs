using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using HidSharp;
using HidSharp.Reports;
using WirelessGearHub.Services.Backends;

namespace WirelessGearHub.Services;

public static class SelfAdaptProbeService
{
	public static List<HidDeviceGroupInfo> ScanUsbHidGroups()
	{
		List<HidDeviceGroupInfo> list = new List<HidDeviceGroupInfo>();
		try
		{
			foreach (IGrouping<(int, int), HidDevice> item in from d in (from d in DeviceList.Local.GetHidDevices()
					where d.VendorID > 0
					select d).ToList()
				group d by (VendorID: d.VendorID, ProductID: d.ProductID))
			{
				string text = "";
				int num = 0;
				int num2 = 0;
				int num3 = 0;
				foreach (HidDevice item2 in item)
				{
					if (string.IsNullOrWhiteSpace(text))
					{
						string productName = HidSafeOpener.GetProductName(item2);
						if (!string.IsNullOrWhiteSpace(productName))
						{
							text = productName.Trim();
						}
					}
					num = Math.Max(num, HidSafeOpener.GetMaxOutputLen(item2));
					num2 = Math.Max(num2, HidSafeOpener.GetMaxInputLen(item2));
					num3 = Math.Max(num3, HidSafeOpener.GetMaxFeatureLen(item2));
				}
				string text2 = text.ToUpperInvariant();
				if (!text2.Contains("VHF") && !text2.Contains("VIRTUAL") && !text2.Contains("ROOT") && (num >= 2 || num2 >= 2 || num3 >= 2))
				{
					string suggestedCategory = GuessCategoryString(text);
					list.Add(new HidDeviceGroupInfo(item.Key.Item1, item.Key.Item2, text, item.Count(), num, num2, num3, suggestedCategory));
				}
			}
		}
		catch
		{
		}
		return list.OrderBy((HidDeviceGroupInfo x) => string.IsNullOrWhiteSpace(x.ProductName) ? 1 : 0).ThenBy<HidDeviceGroupInfo, string>((HidDeviceGroupInfo x) => x.ProductName, StringComparer.OrdinalIgnoreCase).ToList();
	}

	public static HashSet<(int Vid, int Pid)> CaptureHidSnapshot()
	{
		return (from g in ScanUsbHidGroups()
			select (Vid: g.Vid, Pid: g.Pid)).ToHashSet();
	}

	public static List<HidDeviceGroupInfo> FindNewlyPlugged(HashSet<(int Vid, int Pid)> beforeSnapshot)
	{
		HashSet<(int Vid, int Pid)> beforeSnapshot2 = beforeSnapshot;
		return (from g in ScanUsbHidGroups()
			where !beforeSnapshot2.Contains((g.Vid, g.Pid))
			select g).ToList();
	}

	public static List<TemplateProbeHit> ProbeKnownTemplates(HidDeviceGroupInfo target)
	{
		HidDeviceGroupInfo target2 = target;
		List<TemplateProbeHit> list = new List<TemplateProbeHit>();
		List<HidDevice> list2 = DeviceList.Local.GetHidDevices(target2.Vid, target2.Pid).ToList();
		if (list2.Count == 0)
		{
			return list;
		}
		OpenConfiguration openConfiguration = new OpenConfiguration();
		openConfiguration.SetOption(OpenOption.Exclusive, false);
		openConfiguration.SetOption(OpenOption.Interruptible, true);
		string displayName = (string.IsNullOrWhiteSpace(target2.ProductName) ? $"自定义外设 ({target2.VidHex}:{target2.PidHex})" : target2.ProductName);
		List<(string, Func<string, CustomProtocolRule>)> list3 = new List<(string, Func<string, CustomProtocolRule>)>
		{
			("CompX / Nordic 17B 通用协议", (string hint) => new CustomProtocolRule
			{
				Name = displayName,
				Brand = InferShortBrand(displayName),
				Category = target2.SuggestedCategory,
				Vid = target2.VidHex,
				Pid = target2.PidHex,
				CollectionHint = hint,
				Mode = "output",
				RequestHex = "08 04 00 00 00 00 00 00 00 00 00 00 00 00 00 00 49",
				PacketLength = 17,
				ExpectOffset = 1,
				ExpectHex = "0x04",
				BatteryOffset = 6,
				BatteryMax = 100,
				ChargingOffset = 7
			}),
			("Evision / 常见无线键盘 32B 协议", (string hint) => new CustomProtocolRule
			{
				Name = displayName,
				Brand = InferShortBrand(displayName),
				Category = "Keyboard",
				Vid = target2.VidHex,
				Pid = target2.PidHex,
				CollectionHint = hint,
				Mode = "output",
				RequestHex = "04 01 00 1A 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00",
				PacketLength = 32,
				ExpectOffset = 3,
				ExpectHex = "0x1A",
				BatteryOffset = 8,
				BatteryMax = 100,
				ChargingOffset = 9
			}),
			("PlayStation DualSense USB/BT 格式", (string hint) => new CustomProtocolRule
			{
				Name = displayName,
				Brand = InferShortBrand(displayName),
				Category = "Gamepad",
				Vid = target2.VidHex,
				Pid = target2.PidHex,
				CollectionHint = hint,
				Mode = "input",
				ReportIdHex = "0x01",
				BatteryOffset = 53,
				BatteryMaskHex = "0x0F",
				BatteryMax = 10,
				ChargingOffset = 53,
				ChargingMaskHex = "0x10"
			}),
			("PlayStation DualShock 4 USB 格式", (string hint) => new CustomProtocolRule
			{
				Name = displayName,
				Brand = InferShortBrand(displayName),
				Category = "Gamepad",
				Vid = target2.VidHex,
				Pid = target2.PidHex,
				CollectionHint = hint,
				Mode = "input",
				ReportIdHex = "0x01",
				BatteryOffset = 30,
				BatteryMaskHex = "0x0F",
				BatteryMax = 10,
				ChargingOffset = 30,
				ChargingMaskHex = "0x10"
			}),
			("Nintendo Switch Pro / Joy-Con 格式", (string hint) => new CustomProtocolRule
			{
				Name = displayName,
				Brand = InferShortBrand(displayName),
				Category = "Gamepad",
				Vid = target2.VidHex,
				Pid = target2.PidHex,
				CollectionHint = hint,
				Mode = "input",
				ReportIdHex = "0x30",
				BatteryOffset = 2,
				BatteryMaskHex = "0xE0",
				BatteryShift = 5,
				BatteryMax = 4,
				ChargingOffset = 2,
				ChargingMaskHex = "0x10"
			}),
			("飞智 Flydigi V2 (5A A5 01) 协议", (string hint) => new CustomProtocolRule
			{
				Name = displayName,
				Brand = "飞智",
				Category = "Gamepad",
				Vid = target2.VidHex,
				Pid = target2.PidHex,
				CollectionHint = hint,
				Mode = "output",
				RequestHex = "03 5A A5 01 02 03",
				PacketLength = 32,
				ExpectOffset = 2,
				ExpectHex = "0xA5",
				BatteryOffset = 12,
				BatteryMaskHex = "0x0F",
				BatteryMax = 10,
				ChargingOffset = 12,
				ChargingMaskHex = "0x30",
				DriverTarget = "https://space_station.flydigi.com/"
			})
		};
		HashSet<string> hashSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		foreach (HidDevice item in list2)
		{
			string text = ExtractCollectionHint(item.DevicePath);
			TryProbeStandardHidFeature(item, target2, displayName, text, openConfiguration, list, hashSet);
			foreach (var (text2, func) in list3)
			{
				if (!hashSet.Contains(text2))
				{
					CustomProtocolRule customProtocolRule = func(text);
					byte[] reqBytes = CustomProtocolRule.ParseHexBytes(customProtocolRule.RequestHex);
					(int, bool)? tuple2 = CustomProtocolBackend.ExecuteRuleOnDevice(item, customProtocolRule, reqBytes, openConfiguration);
					if (tuple2.HasValue)
					{
						hashSet.Add(text2);
						list.Add(new TemplateProbeHit(text2, tuple2.Value.Item1, tuple2.Value.Item2, text, customProtocolRule));
					}
				}
			}
		}
		return list;
	}

	private static void TryProbeStandardHidFeature(HidDevice dev, HidDeviceGroupInfo target, string displayName, string hint, OpenConfiguration cfg, List<TemplateProbeHit> hits, HashSet<string> seen)
	{
		if (seen.Contains("HID 标准电量字段"))
		{
			return;
		}
		try
		{
			ReportDescriptor? reportDescriptor = HidSafeOpener.GetReportDescriptor(dev);
			if (reportDescriptor == null) return;
			foreach (Report report in reportDescriptor.Reports)
			{
				if (report.ReportType != ReportType.Feature)
				{
					continue;
				}
				int num = 0;
				foreach (DataItem dataItem in report.DataItems)
				{
					if (dataItem.Usages.GetAllValues().Any((uint u) => (u >> 16 == 6 && (u & 0xFFFF) == 32) || (u >> 16 == 13 && (u & 0xFFFF) == 59)) && dataItem.ElementBits >= 8)
					{
						int logicalMaximum = dataItem.LogicalMaximum;
						if (logicalMaximum >= 10 && logicalMaximum <= 255)
						{
							int batteryOffset = (reportDescriptor.ReportsUseID ? 1 : 0) + num / 8;
							CustomProtocolRule customProtocolRule = new CustomProtocolRule
							{
								Name = displayName,
								Brand = InferShortBrand(displayName),
								Category = target.SuggestedCategory,
								Vid = target.VidHex,
								Pid = target.PidHex,
								CollectionHint = hint,
								Mode = "get_feature",
								ReportIdHex = (reportDescriptor.ReportsUseID ? $"0x{report.ReportID:X2}" : null),
								BatteryOffset = batteryOffset,
								BatteryMax = dataItem.LogicalMaximum
							};
							(int, bool)? tuple = CustomProtocolBackend.ExecuteRuleOnDevice(dev, customProtocolRule, Array.Empty<byte>(), cfg);
							if (tuple.HasValue)
							{
								seen.Add("HID 标准电量字段");
								hits.Add(new TemplateProbeHit("HID 标准电量字段", tuple.Value.Item1, tuple.Value.Item2, hint, customProtocolRule));
								return;
							}
						}
					}
					num += dataItem.TotalBits;
				}
			}
		}
		catch
		{
		}
	}

	public static List<RawReportSample> SampleRawReports(int vid, int pid, string? customRequestHex = null)
	{
		List<RawReportSample> list = new List<RawReportSample>();
		List<HidDevice> list2 = DeviceList.Local.GetHidDevices(vid, pid).ToList();
		OpenConfiguration openConfiguration = new OpenConfiguration();
		openConfiguration.SetOption(OpenOption.Exclusive, false);
		openConfiguration.SetOption(OpenOption.Interruptible, true);
		byte[] array = CustomProtocolRule.ParseHexBytes(customRequestHex);
		foreach (HidDevice item in list2)
		{
			string collectionHint = ExtractCollectionHint(item.DevicePath);
			int num = HidSafeOpener.GetMaxInputLen(item);
			int num2 = HidSafeOpener.GetMaxFeatureLen(item);
			int num3 = HidSafeOpener.GetMaxOutputLen(item);
			if (array.Length != 0 && (num3 >= array.Length || num2 >= array.Length))
			{
				try
				{
					if (HidSafeOpener.TryOpen(item, openConfiguration, out HidStream? hidStream) && hidStream != null)
					{
						using (hidStream)
						{
							hidStream.ReadTimeout = 200;
							hidStream.WriteTimeout = 200;
							if (num3 >= array.Length && num >= 4)
							{
								byte[] array2 = new byte[num3];
								Array.Copy(array, array2, array.Length);
								hidStream.Write(array2, 0, array2.Length);
								byte[] array3 = new byte[num];
								int num4 = hidStream.Read(array3, 0, array3.Length);
								if (num4 >= 4)
								{
									list.Add(new RawReportSample(collectionHint, "output", array3[0], array3[..num4], customRequestHex));
								}
							}
							else if (num2 >= array.Length)
							{
								byte[] array4 = new byte[num2];
								Array.Copy(array, array4, array.Length);
								hidStream.SetFeature(array4);
								Thread.Sleep(120);
								byte[] array5 = new byte[num2];
								array5[0] = array[0];
								hidStream.GetFeature(array5);
								list.Add(new RawReportSample(collectionHint, "feature", array5[0], array5, customRequestHex));
							}
						}
					}
				}
				catch
				{
				}
			}
			if (num >= 4)
			{
				try
				{
					if (HidSafeOpener.TryOpen(item, openConfiguration, out HidStream? hidStream2) && hidStream2 != null)
					{
						using (hidStream2)
						{
							hidStream2.ReadTimeout = 140;
							byte[] array6 = new byte[num];
							int num5 = hidStream2.Read(array6, 0, array6.Length);
							if (num5 >= 4)
							{
								list.Add(new RawReportSample(collectionHint, "input", array6[0], array6[..num5]));
							}
						}
					}
				}
				catch
				{
				}
			}
			if (num2 < 4)
			{
				continue;
			}
			try
			{
				ReportDescriptor? reportDescriptor = HidSafeOpener.GetReportDescriptor(item);
				if (reportDescriptor != null && HidSafeOpener.TryOpen(item, openConfiguration, out HidStream? hidStream3) && hidStream3 != null)
				{
					using (hidStream3)
					{
						hidStream3.ReadTimeout = 150;
						foreach (Report item2 in reportDescriptor.FeatureReports.Take(6))
						{
							try
							{
								byte[] array7 = new byte[num2];
								array7[0] = item2.ReportID;
								hidStream3.GetFeature(array7);
								list.Add(new RawReportSample(collectionHint, "get_feature", item2.ReportID, array7));
							}
							catch
							{
							}
						}
					}
				}
			}
			catch
			{
			}
		}
		return list;
	}

	public static List<BatteryByteCandidate> FindBatteryByteCandidates(IReadOnlyList<RawReportSample> samples, int targetPercent)
	{
		List<BatteryByteCandidate> list = new List<BatteryByteCandidate>();
		int clamped = Math.Clamp(targetPercent, 1, 100);
		foreach (RawReportSample sample in samples)
		{
			for (int i = 1; i < sample.Data.Length; i++)
			{
				byte b = sample.Data[i];
				if (b >= 1 && b <= 100 && Math.Abs(b - clamped) <= 2)
				{
					list.Add(new BatteryByteCandidate(sample.CollectionHint, sample.Mode, sample.ReportId, i, "0xFF", 0, 100, b, b, null, sample.RequestHex));
				}
				int num = (int)Math.Round((double)(int)b * 100.0 / 255.0);
				if (b > 100 && Math.Abs(num - clamped) <= 2)
				{
					list.Add(new BatteryByteCandidate(sample.CollectionHint, sample.Mode, sample.ReportId, i, "0xFF", 0, 255, num, b, null, sample.RequestHex));
				}
				int num2 = b & 0xF;
				if (num2 >= 1 && num2 <= 10)
				{
					int num3 = num2 * 10;
					if (Math.Abs(num3 - clamped) <= 5 && b != clamped)
					{
						list.Add(new BatteryByteCandidate(sample.CollectionHint, sample.Mode, sample.ReportId, i, "0x0F", 0, 10, num3, num2, null, sample.RequestHex));
					}
				}
			}
		}
		return (from c in list
			orderby Math.Abs(c.InterpretedPercent - clamped), c.MaxScale == 100 descending
			select c).Take(24).ToList();
	}

	public static List<BatteryByteCandidate> RefineCandidatesSecondSample(IReadOnlyList<BatteryByteCandidate> firstCandidates, IReadOnlyList<RawReportSample> firstSamples, IReadOnlyList<RawReportSample> secondSamples, int newTargetPercent)
	{
		List<BatteryByteCandidate> list = new List<BatteryByteCandidate>();
		int clamped = Math.Clamp(newTargetPercent, 1, 100);
		foreach (BatteryByteCandidate cand in firstCandidates)
		{
			RawReportSample rawReportSample = secondSamples.FirstOrDefault((RawReportSample s) => string.Equals(s.CollectionHint, cand.CollectionHint, StringComparison.OrdinalIgnoreCase) && string.Equals(s.Mode, cand.Mode, StringComparison.OrdinalIgnoreCase) && s.ReportId == cand.ReportId && s.Data.Length > cand.Offset);
			if ((object)rawReportSample == null)
			{
				continue;
			}
			int num = CustomProtocolRule.ParseHex(cand.MaskHex);
			int num2 = (rawReportSample.Data[cand.Offset] & num) >> cand.Shift;
			if (num2 <= 0 || num2 > cand.MaxScale)
			{
				continue;
			}
			int num3 = ((cand.MaxScale == 100) ? num2 : ((int)Math.Round((double)num2 * 100.0 / (double)cand.MaxScale)));
			if (Math.Abs(num3 - clamped) > ((cand.MaxScale <= 10) ? 5 : 2))
			{
				continue;
			}
			int? suggestedChargingOffset = null;
			RawReportSample rawReportSample2 = firstSamples.FirstOrDefault((RawReportSample s) => string.Equals(s.CollectionHint, cand.CollectionHint, StringComparison.OrdinalIgnoreCase) && string.Equals(s.Mode, cand.Mode, StringComparison.OrdinalIgnoreCase) && s.ReportId == cand.ReportId);
			if ((object)rawReportSample2 != null)
			{
				int num4 = Math.Min(rawReportSample2.Data.Length, rawReportSample.Data.Length);
				for (int i = 1; i < num4; i++)
				{
					if (i != cand.Offset && rawReportSample2.Data[i] == 0 && rawReportSample.Data[i] == 1)
					{
						suggestedChargingOffset = i;
						break;
					}
				}
			}
			list.Add(cand with
			{
				InterpretedPercent = num3,
				RawValue = num2,
				SuggestedChargingOffset = suggestedChargingOffset
			});
		}
		return list.OrderBy((BatteryByteCandidate c) => Math.Abs(c.InterpretedPercent - clamped)).ToList();
	}

	public static CustomProtocolRule BuildRuleFromCandidate(HidDeviceGroupInfo target, BatteryByteCandidate cand, string customName, string category, string? driverTarget)
	{
		CustomProtocolRule customProtocolRule = new CustomProtocolRule();
		customProtocolRule.Enabled = true;
		customProtocolRule.Name = ((!string.IsNullOrWhiteSpace(customName)) ? customName.Trim() : (string.IsNullOrWhiteSpace(target.ProductName) ? $"自定义设备 ({target.VidHex}:{target.PidHex})" : target.ProductName));
		customProtocolRule.Brand = InferShortBrand(customName + " " + target.ProductName);
		customProtocolRule.Category = category;
		customProtocolRule.Vid = target.VidHex;
		customProtocolRule.Pid = target.PidHex;
		customProtocolRule.CollectionHint = cand.CollectionHint;
		customProtocolRule.Mode = cand.Mode;
		CustomProtocolRule customProtocolRule2 = customProtocolRule;
		string mode = cand.Mode;
		bool flag = ((mode == "input" || mode == "get_feature") ? true : false);
		customProtocolRule2.ReportIdHex = (flag ? $"0x{cand.ReportId:X2}" : null);
		customProtocolRule.RequestHex = cand.RequestHex ?? string.Empty;
		customProtocolRule.BatteryOffset = cand.Offset;
		customProtocolRule.BatteryMaskHex = ((cand.MaskHex == "0xFF") ? null : cand.MaskHex);
		customProtocolRule.BatteryShift = cand.Shift;
		customProtocolRule.BatteryMax = cand.MaxScale;
		customProtocolRule.ChargingOffset = cand.SuggestedChargingOffset.GetValueOrDefault(-1);
		customProtocolRule.DriverTarget = (string.IsNullOrWhiteSpace(driverTarget) ? null : driverTarget.Trim());
		return customProtocolRule;
	}

	private static string ExtractCollectionHint(string devicePath)
	{
		if (string.IsNullOrWhiteSpace(devicePath))
		{
			return "";
		}
		int num = devicePath.IndexOf("mi_", StringComparison.OrdinalIgnoreCase);
		if (num < 0)
		{
			return "";
		}
		int num2 = devicePath.IndexOf('#', num);
		int num3;
		if (num2 <= num)
		{
			num3 = num;
			return devicePath.Substring(num3, Math.Min(devicePath.Length, num + 12) - num3);
		}
		num3 = num;
		return devicePath.Substring(num3, num2 - num3);
	}

	private static string GuessCategoryString(string name)
	{
		string text = (name ?? string.Empty).ToUpperInvariant();
		if (text.Contains("CONTROLLER") || text.Contains("GAMEPAD") || text.Contains("FLYDIGI") || text.Contains("GAMESIR") || text.Contains("8BITDO") || text.Contains("BEITONG") || text.Contains("XBOX") || text.Contains("DUALSENSE") || text.Contains("GULIKIT") || text.Contains("BIGBIG") || name.Contains("手柄"))
		{
			return "Gamepad";
		}
		if (text.Contains("HEADSET") || text.Contains("HEADPHONE") || text.Contains("EARBUD") || text.Contains("AUDIO") || name.Contains("耳机"))
		{
			return "Headset";
		}
		if (text.Contains("KEYBOARD") || text.Contains("KBD") || name.Contains("键盘"))
		{
			return "Keyboard";
		}
		return "Mouse";
	}

	private static string InferShortBrand(string text)
	{
		string text2 = (text ?? string.Empty).ToUpperInvariant();
		if (text2.Contains("FLYDIGI") || text.Contains("飞智"))
		{
			return "飞智";
		}
		if (text2.Contains("GAMESIR") || text.Contains("小鸡"))
		{
			return "盖世小鸡";
		}
		if (text2.Contains("8BITDO") || text.Contains("八位堂"))
		{
			return "8BitDo";
		}
		if (text2.Contains("BEITONG") || text.Contains("北通"))
		{
			return "北通";
		}
		if (text2.Contains("GULIKIT") || text.Contains("谷粒"))
		{
			return "谷粒";
		}
		if (text2.Contains("BIGBIG") || text.Contains("墨将"))
		{
			return "墨将";
		}
		if (text2.Contains("SONY") || text2.Contains("DUALSENSE") || text2.Contains("DUALSHOCK"))
		{
			return "PlayStation";
		}
		if (text2.Contains("NINTENDO") || text2.Contains("SWITCH"))
		{
			return "Nintendo";
		}
		if (text2.Contains("LOGITECH"))
		{
			return "Logitech";
		}
		if (text2.Contains("RAZER"))
		{
			return "Razer";
		}
		if (text2.Contains("ROG") || text2.Contains("ASUS"))
		{
			return "ROG";
		}
		if (text2.Contains("ATK") || text2.Contains("VXE") || text2.Contains("VGN"))
		{
			return "ATK";
		}
		return "自定义";
	}
}
