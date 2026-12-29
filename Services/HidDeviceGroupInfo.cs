namespace WirelessGearHub.Services;

public sealed record HidDeviceGroupInfo(int Vid, int Pid, string ProductName, int CollectionCount, int MaxOutLen, int MaxInLen, int MaxFeatLen, string SuggestedCategory)
{
	public string VidHex => $"0x{Vid:X4}";

	public string PidHex => $"0x{Pid:X4}";

	public string DisplayTitle
	{
		get
		{
			if (string.IsNullOrWhiteSpace(ProductName))
			{
				return $"USB 设备 ({VidHex}:{PidHex}) · {CollectionCount} 个接口";
			}
			return $"{ProductName} ({VidHex}:{PidHex}) · {CollectionCount} 个接口";
		}
	}
}
