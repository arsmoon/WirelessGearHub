using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json.Serialization;

namespace WirelessGearHub.Services.Backends;

public sealed class CustomProtocolRule
{
	public string Id { get; set; } = Guid.NewGuid().ToString("N").Substring(0, 10);


	public bool Enabled { get; set; } = true;


	public string Name { get; set; } = string.Empty;


	public string Brand { get; set; } = "自定义";


	public string Category { get; set; } = "Gamepad";


	public string Vid { get; set; } = string.Empty;


	public string Pid { get; set; } = "*";


	public string? CollectionHint { get; set; }

	public string Mode { get; set; } = "output";


	public string? ReportIdHex { get; set; }

	public string RequestHex { get; set; } = string.Empty;


	public int PacketLength { get; set; }

	public int ExpectOffset { get; set; } = -1;


	public string? ExpectHex { get; set; }

	public int BatteryOffset { get; set; } = 6;


	public string? BatteryMaskHex { get; set; }

	public int BatteryShift { get; set; }

	public int BatteryMax { get; set; } = 100;


	public int ChargingOffset { get; set; } = -1;


	public string? ChargingMaskHex { get; set; }

	public string? DriverTarget { get; set; }

	[JsonIgnore]
	public int ParsedVid => ParseHex(Vid);

	[JsonIgnore]
	public int? ParsedPid
	{
		get
		{
			if (!string.IsNullOrWhiteSpace(Pid) && !(Pid.Trim() == "*"))
			{
				return ParseHex(Pid);
			}
			return null;
		}
	}

	[JsonIgnore]
	public byte? ParsedReportId
	{
		get
		{
			if (!string.IsNullOrWhiteSpace(ReportIdHex))
			{
				return (byte)((uint)ParseHex(ReportIdHex) & 0xFFu);
			}
			return null;
		}
	}

	[JsonIgnore]
	public string SummaryLine => $"[{Brand} · {Category}] VID:{Vid} PID:{Pid} · 模式:{Mode} · 电量偏移:[{BatteryOffset}]/{BatteryMax}" + ((ChargingOffset >= 0) ? $" · 充电:[{ChargingOffset}]" : "");

	public static int ParseHex(string? hex)
	{
		if (string.IsNullOrWhiteSpace(hex))
		{
			return 0;
		}
		string text = hex.Trim();
		if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
		{
			string text2 = text;
			text = text2.Substring(2, text2.Length - 2);
		}
		if (!int.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var result))
		{
			return 0;
		}
		return result;
	}

	public static byte[] ParseHexBytes(string? hexString)
	{
		if (string.IsNullOrWhiteSpace(hexString))
		{
			return Array.Empty<byte>();
		}
		string[] array = hexString.Split(new char[6] { ' ', '-', ',', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
		List<byte> list = new List<byte>(array.Length);
		string[] array2 = array;
		foreach (string text in array2)
		{
			string s;
			if (!text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
			{
				s = text;
			}
			else
			{
				string text2 = text;
				s = text2.Substring(2, text2.Length - 2);
			}
			if (byte.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var result))
			{
				list.Add(result);
			}
		}
		return list.ToArray();
	}
}
