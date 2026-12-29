using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using HidSharp;
using Microsoft.Win32.SafeHandles;
using WirelessGearHub.Models;

namespace WirelessGearHub.Services.Backends;

public sealed class CustomProtocolBackend
{
	private const uint GENERIC_READ = 2147483648u;

	private const uint GENERIC_WRITE = 1073741824u;

	private const uint FILE_SHARE_READ = 1u;

	private const uint FILE_SHARE_WRITE = 2u;

	private const uint OPEN_EXISTING = 3u;

	private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
	{
		WriteIndented = true,
		ReadCommentHandling = JsonCommentHandling.Skip,
		AllowTrailingCommas = true,
		PropertyNameCaseInsensitive = true
	};

	private readonly object _lock = new object();

	private readonly string _protocolsFilePath;

	private DateTime _lastLoadedWriteUtc = DateTime.MinValue;

	private List<CustomProtocolRule> _rules = new List<CustomProtocolRule>();

	public string ProtocolsFilePath => _protocolsFilePath;

	public int ActiveRuleCount
	{
		get
		{
			lock (_lock)
			{
				return _rules.Count((CustomProtocolRule r) => r.Enabled && r.ParsedVid > 0);
			}
		}
	}

	[DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
	private static extern SafeFileHandle CreateFileW(string lpFileName, uint dwDesiredAccess, uint dwShareMode, nint lpSecurityAttributes, uint dwCreationDisposition, uint dwFlagsAndAttributes, nint hTemplateFile);

	[DllImport("hid.dll", SetLastError = true)]
	private static extern bool HidD_SetOutputReport(SafeFileHandle hidDeviceObject, byte[] lpReportBuffer, uint reportBufferLength);

	[DllImport("hid.dll", SetLastError = true)]
	private static extern bool HidD_SetFeature(SafeFileHandle hidDeviceObject, byte[] lpReportBuffer, uint reportBufferLength);

	public CustomProtocolBackend(ConfigStore configStore)
	{
		_protocolsFilePath = Path.Combine(configStore.AppDataDir, "protocols.json");
		EnsureTemplateExists();
		ReloadIfChanged();
	}

	public void EnsureTemplateExists()
	{
		try
		{
			if (!File.Exists(_protocolsFilePath))
			{
				CustomProtocolsFile value = new CustomProtocolsFile
				{
					Rules = new List<CustomProtocolRule>
					{
						new CustomProtocolRule
						{
							Id = "sample-compx",
							Enabled = false,
							Name = "示例：自定义无线鼠标 (Compx 17B)",
							Brand = "Custom",
							Category = "Mouse",
							Vid = "0x260D",
							Pid = "*",
							Mode = "output",
							RequestHex = "08 04 00 00 00 00 00 00 00 00 00 00 00 00 00 00 49",
							PacketLength = 17,
							ExpectOffset = 1,
							ExpectHex = "0x04",
							BatteryOffset = 6,
							BatteryMax = 100,
							ChargingOffset = 7,
							DriverTarget = ""
						}
					}
				};
				File.WriteAllText(_protocolsFilePath, JsonSerializer.Serialize(value, JsonOptions));
			}
		}
		catch
		{
		}
	}

	public void ReloadIfChanged()
	{
		lock (_lock)
		{
			try
			{
				if (!File.Exists(_protocolsFilePath))
				{
					return;
				}
				DateTime lastWriteTimeUtc = File.GetLastWriteTimeUtc(_protocolsFilePath);
				if (lastWriteTimeUtc == _lastLoadedWriteUtc)
				{
					return;
				}
				_rules = JsonSerializer.Deserialize<CustomProtocolsFile>(File.ReadAllText(_protocolsFilePath), JsonOptions)?.Rules ?? new List<CustomProtocolRule>();
				foreach (CustomProtocolRule rule in _rules)
				{
					if (string.IsNullOrWhiteSpace(rule.Id))
					{
						rule.Id = Guid.NewGuid().ToString("N").Substring(0, 10);
					}
				}
				_lastLoadedWriteUtc = lastWriteTimeUtc;
			}
			catch
			{
			}
		}
	}

	public List<CustomProtocolRule> GetAllRules()
	{
		ReloadIfChanged();
		lock (_lock)
		{
			return _rules.ToList();
		}
	}

	public void SaveRule(CustomProtocolRule rule)
	{
		CustomProtocolRule rule2 = rule;
		lock (_lock)
		{
			if (string.IsNullOrWhiteSpace(rule2.Id))
			{
				rule2.Id = Guid.NewGuid().ToString("N").Substring(0, 10);
			}
			int num = _rules.FindIndex((CustomProtocolRule r) => string.Equals(r.Id, rule2.Id, StringComparison.OrdinalIgnoreCase));
			if (num >= 0)
			{
				_rules[num] = rule2;
			}
			else
			{
				_rules.Insert(0, rule2);
			}
			PersistLocked();
		}
	}

	public void DeleteRule(string ruleId)
	{
		string ruleId2 = ruleId;
		lock (_lock)
		{
			_rules.RemoveAll((CustomProtocolRule r) => string.Equals(r.Id, ruleId2, StringComparison.OrdinalIgnoreCase));
			PersistLocked();
		}
	}

	public void SetRuleEnabled(string ruleId, bool enabled)
	{
		string ruleId2 = ruleId;
		lock (_lock)
		{
			CustomProtocolRule customProtocolRule = _rules.FirstOrDefault((CustomProtocolRule x) => string.Equals(x.Id, ruleId2, StringComparison.OrdinalIgnoreCase));
			if (customProtocolRule != null)
			{
				customProtocolRule.Enabled = enabled;
				PersistLocked();
			}
		}
	}

	public static string ExportRuleJson(CustomProtocolRule rule)
	{
		return JsonSerializer.Serialize(rule, JsonOptions);
	}

	public int ImportRulesFromJson(string json)
	{
		List<CustomProtocolRule> list = ParseRulesJson(json);
		if (list.Count == 0)
		{
			return 0;
		}
		lock (_lock)
		{
			foreach (CustomProtocolRule r in list)
			{
				if (string.IsNullOrWhiteSpace(r.Id))
				{
					r.Id = Guid.NewGuid().ToString("N").Substring(0, 10);
				}
				r.Enabled = true;
				int num = _rules.FindIndex((CustomProtocolRule x) => string.Equals(x.Id, r.Id, StringComparison.OrdinalIgnoreCase) || (x.ParsedVid == r.ParsedVid && x.ParsedPid == r.ParsedPid && string.Equals(x.Name, r.Name, StringComparison.OrdinalIgnoreCase)));
				if (num >= 0)
				{
					_rules[num] = r;
				}
				else
				{
					_rules.Insert(0, r);
				}
			}
			PersistLocked();
		}
		return list.Count;
	}

	public static List<CustomProtocolRule> ParseRulesJson(string json)
	{
		List<CustomProtocolRule> list = new List<CustomProtocolRule>();
		if (string.IsNullOrWhiteSpace(json))
		{
			return list;
		}
		string text = json.Trim();
		try
		{
			if (text.StartsWith('['))
			{
				List<CustomProtocolRule> list2 = JsonSerializer.Deserialize<List<CustomProtocolRule>>(text, JsonOptions);
				if (list2 != null)
				{
					list.AddRange(list2.Where((CustomProtocolRule r) => r.ParsedVid > 0));
				}
				return list;
			}
			using JsonDocument jsonDocument = JsonDocument.Parse(text, new JsonDocumentOptions
			{
				CommentHandling = JsonCommentHandling.Skip,
				AllowTrailingCommas = true
			});
			if (jsonDocument.RootElement.TryGetProperty("Rules", out var value) || jsonDocument.RootElement.TryGetProperty("rules", out value))
			{
				CustomProtocolsFile customProtocolsFile = JsonSerializer.Deserialize<CustomProtocolsFile>(text, JsonOptions);
				if (customProtocolsFile?.Rules != null)
				{
					list.AddRange(customProtocolsFile.Rules.Where((CustomProtocolRule r) => r.ParsedVid > 0));
				}
			}
			else
			{
				CustomProtocolRule customProtocolRule = JsonSerializer.Deserialize<CustomProtocolRule>(text, JsonOptions);
				if (customProtocolRule != null && customProtocolRule.ParsedVid > 0)
				{
					list.Add(customProtocolRule);
				}
			}
		}
		catch
		{
		}
		return list;
	}

	private void PersistLocked()
	{
		try
		{
			CustomProtocolsFile value = new CustomProtocolsFile
			{
				Rules = _rules
			};
			File.WriteAllText(_protocolsFilePath, JsonSerializer.Serialize(value, JsonOptions));
			_lastLoadedWriteUtc = File.GetLastWriteTimeUtc(_protocolsFilePath);
		}
		catch
		{
		}
	}

	public List<HardwareReading> PollAll(IReadOnlyList<HidDevice>? allHidSnapshot = null)
	{
		ReloadIfChanged();
		List<CustomProtocolRule> list;
		lock (_lock)
		{
			list = _rules.Where((CustomProtocolRule r) => r.Enabled && r.ParsedVid > 0).ToList();
		}
		List<HardwareReading> list2 = new List<HardwareReading>();
		if (list.Count == 0)
		{
			return list2;
		}
		OpenConfiguration openConfiguration = new OpenConfiguration();
		openConfiguration.SetOption(OpenOption.Exclusive, false);
		openConfiguration.SetOption(OpenOption.Interruptible, true);
		foreach (CustomProtocolRule rule in list)
		{
			int num;
			byte[] array;
			if (!rule.Mode.Equals("input", StringComparison.OrdinalIgnoreCase))
			{
				num = (rule.Mode.Equals("get_feature", StringComparison.OrdinalIgnoreCase) ? 1 : 0);
				if (num == 0)
				{
					array = CustomProtocolRule.ParseHexBytes(rule.RequestHex);
					goto IL_00fd;
				}
			}
			else
			{
				num = 1;
			}
			array = Array.Empty<byte>();
			goto IL_00fd;
			IL_00fd:
			byte[] array2 = array;
			if (num == 0 && array2.Length == 0)
			{
				continue;
			}
			List<HidDevice> list3;
			try
			{
				if (allHidSnapshot != null)
				{
					list3 = allHidSnapshot.Where(d => d.VendorID == rule.ParsedVid && (!rule.ParsedPid.HasValue || d.ProductID == rule.ParsedPid.Value)).ToList();
				}
				else
				{
					list3 = (rule.ParsedPid.HasValue ? DeviceList.Local.GetHidDevices(rule.ParsedVid, rule.ParsedPid.Value).ToList() : DeviceList.Local.GetHidDevices(rule.ParsedVid).ToList());
				}
			}
			catch
			{
				continue;
			}
			if (list3.Count == 0)
			{
				continue;
			}
			foreach (IGrouping<int, HidDevice> item in from d in list3
				group d by d.ProductID)
			{
				List<HidDevice> list4 = item.OrderByDescending((HidDevice d) => !string.IsNullOrWhiteSpace(rule.CollectionHint) && d.DevicePath.Contains(rule.CollectionHint, StringComparison.OrdinalIgnoreCase)).ToList();
				(int, bool)? tuple = null;
				foreach (HidDevice item2 in list4)
				{
					tuple = ExecuteRuleOnDevice(item2, rule, array2, openConfiguration);
					if (tuple.HasValue)
					{
						break;
					}
				}
				if (tuple.HasValue)
				{
					DeviceCategory result;
					DeviceCategory category = (Enum.TryParse<DeviceCategory>(rule.Category, ignoreCase: true, out result) ? result : DeviceCategory.Gamepad);
					string slotKey = $"{"custom:"}{rule.ParsedVid:X4}:{item.Key:X4}";
					list2.Add(new HardwareReading
					{
						SlotKey = slotKey,
						Brand = DeviceBrand.Other,
						BrandLabelOverride = (string.IsNullOrWhiteSpace(rule.Brand) ? "自定义" : rule.Brand.Trim()),
						Category = category,
						ModelName = (string.IsNullOrWhiteSpace(rule.Name) ? $"自定义设备 ({rule.ParsedVid:X4}:{item.Key:X4})" : rule.Name.Trim()),
						IsConnected = true,
						DonglePresent = true,
						BatteryPercent = tuple.Value.Item1,
						IsCharging = tuple.Value.Item2,
						ConnectionType = ConnectionType.Wireless24G,
						Source = "自适配规则 (" + rule.Mode + ")",
						ExtraInfo = rule.DriverTarget
					});
				}
			}
		}
		return list2;
	}

	public static (int Percent, bool Charging)? ParseRuleResponse(byte[] response, CustomProtocolRule rule)
	{
		if (response == null || response.Length <= rule.BatteryOffset || rule.BatteryOffset < 0)
		{
			return null;
		}
		if (rule.ParsedReportId.HasValue && response[0] != rule.ParsedReportId.Value)
		{
			return null;
		}
		if (rule.ExpectOffset >= 0 && !string.IsNullOrWhiteSpace(rule.ExpectHex))
		{
			if (rule.ExpectOffset >= response.Length)
			{
				return null;
			}
			int num = CustomProtocolRule.ParseHex(rule.ExpectHex);
			if (response[rule.ExpectOffset] != num)
			{
				return null;
			}
		}
		byte num2 = response[rule.BatteryOffset];
		int num3 = (string.IsNullOrWhiteSpace(rule.BatteryMaskHex) ? 255 : CustomProtocolRule.ParseHex(rule.BatteryMaskHex));
		int num4 = (num2 & num3) >> Math.Clamp(rule.BatteryShift, 0, 7);
		int num5 = ((rule.BatteryMax > 0) ? rule.BatteryMax : 100);
		if (num4 <= 0 || num4 > num5)
		{
			return null;
		}
		int item = ((num5 == 100) ? num4 : Math.Clamp((int)Math.Round((double)num4 * 100.0 / (double)num5), 1, 100));
		bool item2 = false;
		if (rule.ChargingOffset >= 0 && rule.ChargingOffset < response.Length)
		{
			int num6 = (string.IsNullOrWhiteSpace(rule.ChargingMaskHex) ? 255 : CustomProtocolRule.ParseHex(rule.ChargingMaskHex));
			item2 = (response[rule.ChargingOffset] & num6) != 0;
		}
		return (item, item2);
	}

	public static (int Percent, bool Charging)? ExecuteRuleOnDevice(HidDevice dev, CustomProtocolRule rule, byte[] reqBytes, OpenConfiguration cfg)
	{
		try
		{
			string text = (rule.Mode ?? "output").ToLowerInvariant();
			bool flag = ((text == "feature" || text == "get_feature") ? true : false);
			int num = (flag ? SafeMaxFeatureLen(dev) : SafeMaxInputLen(dev));
			if (num <= rule.BatteryOffset)
			{
				return null;
			}
			if (!HidSafeOpener.TryOpen(dev, cfg, out HidStream? hidStream) || hidStream == null)
			{
				return null;
			}
			using (hidStream)
			{
				hidStream.ReadTimeout = 180;
				hidStream.WriteTimeout = 250;
				int num2;
				switch (text)
				{
				case "get_feature":
				{
					byte[] array2 = new byte[num];
					if (rule.ParsedReportId.HasValue)
					{
						array2[0] = rule.ParsedReportId.Value;
					}
					hidStream.GetFeature(array2);
					return ParseRuleResponse(array2, rule);
				}
				case "input":
				{
					byte[] array = new byte[num];
					for (int i = 0; i < 4; i++)
					{
						if (hidStream.Read(array, 0, array.Length) > rule.BatteryOffset)
						{
							(int, bool)? result = ParseRuleResponse(array, rule);
							if (result.HasValue)
							{
								return result;
							}
						}
					}
					return null;
				}
				default:
					num2 = SafeMaxOutputLen(dev);
					break;
				case "feature":
					num2 = SafeMaxFeatureLen(dev);
					break;
				}
				int num3 = num2;
				if (num3 < reqBytes.Length)
				{
					return null;
				}
				byte[] array3 = new byte[(rule.PacketLength > 0) ? Math.Max(rule.PacketLength, num3) : num3];
				Array.Copy(reqBytes, array3, Math.Min(reqBytes.Length, array3.Length));
				if (text == "feature")
				{
					hidStream.SetFeature(array3);
					Thread.Sleep(140);
					byte[] array4 = new byte[num];
					array4[0] = reqBytes[0];
					hidStream.GetFeature(array4);
					return ParseRuleResponse(array4, rule);
				}
				if (!TryWin32Send(dev.DevicePath, reqBytes))
				{
					hidStream.Write(array3, 0, array3.Length);
				}
				byte[] array5 = new byte[num];
				for (int j = 0; j < 8; j++)
				{
					if (hidStream.Read(array5, 0, array5.Length) > rule.BatteryOffset)
					{
						(int, bool)? result2 = ParseRuleResponse(array5, rule);
						if (result2.HasValue)
						{
							return result2;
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

	private static bool TryWin32Send(string devicePath, byte[] report)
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

	private static int SafeMaxOutputLen(HidDevice dev) => HidSafeOpener.GetMaxOutputLen(dev);

	private static int SafeMaxInputLen(HidDevice dev) => HidSafeOpener.GetMaxInputLen(dev);

	private static int SafeMaxFeatureLen(HidDevice dev) => HidSafeOpener.GetMaxFeatureLen(dev);
}
