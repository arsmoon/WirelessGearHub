namespace WirelessGearHub.Services;

public sealed record RawReportSample(string CollectionHint, string Mode, byte ReportId, byte[] Data, string? RequestHex = null);
