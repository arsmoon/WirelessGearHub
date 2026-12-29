using System.Collections.Generic;

namespace WirelessGearHub.Services.Backends;

public sealed class CustomProtocolsFile
{
	public string Comment { get; set; } = "在此管理自定义无线外设 HID 电量协议规则（支持界面自适配向导自动生成与一键导入/导出，无需重编译）。";


	public List<CustomProtocolRule> Rules { get; set; } = new List<CustomProtocolRule>();

}
