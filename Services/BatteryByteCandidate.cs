namespace WirelessGearHub.Services;

public sealed record BatteryByteCandidate(string CollectionHint, string Mode, byte ReportId, int Offset, string MaskHex, int Shift, int MaxScale, int InterpretedPercent, int RawValue, int? SuggestedChargingOffset = null, string? RequestHex = null)
{
	public string DisplaySummary => $"[{Mode}] ID=0x{ReportId:X2} 偏移[{Offset}] (Mask={MaskHex}, /{MaxScale}) → {InterpretedPercent}%" + (SuggestedChargingOffset.HasValue ? $" · 推测充电位:[{SuggestedChargingOffset}]" : "") + "  (" + CollectionHint + ")";
}
