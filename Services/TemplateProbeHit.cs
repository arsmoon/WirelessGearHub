using WirelessGearHub.Services.Backends;

namespace WirelessGearHub.Services;

public sealed record TemplateProbeHit(string TemplateName, int DetectedPercent, bool IsCharging, string CollectionHint, CustomProtocolRule SuggestedRule)
{
	public string Summary => $"{TemplateName} → 读到 {DetectedPercent}%{(IsCharging ? " ⚡充电中" : "")} ({CollectionHint})";
}
