using System.Reflection;

namespace WirelessGearHub.Services;

public static class AppInfo
{
    public static string RawVersion { get; } = BuildRawVersion();
    public static string Version => "v" + RawVersion;
    public static string FullName => $"无线外设中心 {Version}";

    private static string BuildRawVersion()
    {
        var asm = Assembly.GetExecutingAssembly();
        var info = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(info))
            return info.Split('+')[0];
        var v = asm.GetName().Version;
        return v != null ? $"{v.Major}.{v.Minor}.{v.Build}" : "2.0.0";
    }
}
