using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Microsoft.Win32;
using WirelessGearHub.Models;

namespace WirelessGearHub.Services;

public sealed record DriverLaunchResult(bool Success, string Message, bool NotInstalled = false, string? DownloadUrl = null);

public sealed class DriverLauncherService
{
    public const string MoondropWebHubUrl = "https://hub.moondroplab.tech/";
    public const string AtkWebHubUrl = "https://hub.atk.pro/";
    public const string SonyInzoneDownloadUrl = "https://www.sony.com/electronics/support/others-software/inzone-hub/software/00279252";
    public const string AsusArmouryDownloadUrl = "https://rog.asus.com/armoury-crate/";
    public const string RazerSynapseDownloadUrl = "https://www.razer.com/synapse-4";

    private readonly ConfigStore _configStore;

    // P1-3 FIX: Cache auto-detected driver paths (10-min TTL) so UI thread NEVER scans Uninstall registry every 30s.
    private readonly ConcurrentDictionary<string, (string DisplayName, string ResolvedTarget, long CachedAtTick)> _resolveCache = new(StringComparer.OrdinalIgnoreCase);
    private const long CacheTtlMs = 10 * 60 * 1000;

    public DriverLauncherService(ConfigStore configStore)
    {
        _configStore = configStore;
    }

    public void InvalidateCache() => _resolveCache.Clear();

    public (string DisplayName, string ResolvedTarget) ResolveDriverInfo(string slotKey, DeviceBrand brand, string? modelName = null, string? brandLabel = null)
    {
        if (_configStore.Config.CustomDriverTargets.TryGetValue(slotKey, out var custom) && !string.IsNullOrWhiteSpace(custom))
        {
            string trimmed = custom.Trim();
            return (FormatFriendlyDriverName(trimmed, slotKey, brand), trimmed);
        }

        string cacheKey = $"{slotKey}|{brand}|{modelName}|{brandLabel}";
        if (_resolveCache.TryGetValue(cacheKey, out var entry) && Environment.TickCount64 - entry.CachedAtTick < CacheTtlMs)
            return (entry.DisplayName, entry.ResolvedTarget);

        var resolved = ResolveAutoDriverInfo(slotKey, brand, modelName, brandLabel);
        _resolveCache[cacheKey] = (resolved.DisplayName, resolved.ResolvedTarget, Environment.TickCount64);
        return resolved;
    }

    /// <summary>
    /// P1-3 FIX: Properly recognize UWP AppsFolder targets (Armoury Crate -> never shows "B9ECED6F"!),
    /// known EXEs, and safely parse URLs without throwing UriFormatException.
    /// </summary>
    public static string FormatFriendlyDriverName(string target, string slotKey, DeviceBrand brand)
    {
        string upper = target.ToUpperInvariant();
        if (upper.Contains("ARMOURYCRATE")) return "ASUS Armoury Crate";
        if (upper.Contains("RAZERAPPENGINE") || upper.Contains("SYNAPSE")) return "Razer Synapse 雷云";
        if (upper.Contains("INZONEHUB")) return "Sony INZONE Hub";
        if (upper.Contains("FLYDIGISPACESTATION")) return "飞智空间站 (Flydigi)";
        if (upper.Contains("ATK HUB") || upper.Contains("ATK V HUB")) return "ATK HUB";
        if (upper.Contains("LGHUB")) return "Logitech G HUB";
        if (upper.Contains("HUB.MOONDROPLAB.TECH")) return "水月雨 MOONDROP Hub";
        if (upper.Contains("HUB.ATK.PRO")) return "ATK HUB (网页驱动)";

        if (target.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            target.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return Uri.TryCreate(target, UriKind.Absolute, out var uri)
                ? $"网页驱动 ({uri.Host})"
                : "网页驱动";
        }

        if (target.StartsWith("shell:AppsFolder\\", StringComparison.OrdinalIgnoreCase))
        {
            var appId = target["shell:AppsFolder\\".Length..];
            int dot = appId.IndexOf('.');
            int under = appId.IndexOf('_');
            if (dot >= 0 && under > dot)
                return appId[(dot + 1)..under];
            return brand switch
            {
                DeviceBrand.ROG => "ASUS Armoury Crate",
                _ => "Windows 应用"
            };
        }

        try
        {
            var name = Path.GetFileNameWithoutExtension(target);
            if (!string.IsNullOrWhiteSpace(name)) return name;
        }
        catch { }

        return "设备驱动";
    }

    private static (string DisplayName, string ResolvedTarget) ResolveAutoDriverInfo(string slotKey, DeviceBrand brand, string? modelName, string? brandLabel)
    {
        if (DeviceSlotKeys.IsDynamicSlot(slotKey))
            return ResolveExtraDriver(brand, modelName, brandLabel);

        return slotKey switch
        {
            "rog_headset" or "rog_mouse" or "rog_keyboard" => ("ASUS Armoury Crate", FindArmouryCrateTarget() ?? string.Empty),
            "razer_mouse" or "razer_headset" or "razer_keyboard" => ("Razer Synapse 雷云", FindRazerSynapseTarget() ?? string.Empty),
            "atk_headset" or "atk_mouse" or "atk_keyboard" => ResolveAtkDriver(),
            "sony_h9ii" => ("Sony INZONE Hub", FindSonyInzoneHubPath() ?? string.Empty),
            "moondrop_gm01pro" => ("水月雨 MOONDROP Hub", MoondropWebHubUrl),
            _ => ResolveExtraDriver(brand, modelName, brandLabel)
        };
    }

    public DriverLaunchResult LaunchForDevice(PeripheralDeviceState device)
    {
        var (name, target) = ResolveDriverInfo(device.SlotKey, device.Brand, device.ModelName, device.BrandLabel);
        if (string.IsNullOrWhiteSpace(target))
        {
            string? downloadUrl = device.SlotKey switch
            {
                "sony_h9ii" => SonyInzoneDownloadUrl,
                "razer_mouse" or "razer_headset" or "razer_keyboard" => RazerSynapseDownloadUrl,
                "rog_mouse" or "rog_headset" or "rog_keyboard" => AsusArmouryDownloadUrl,
                "atk_mouse" or "atk_headset" or "atk_keyboard" => AtkWebHubUrl,
                "moondrop_gm01pro" => MoondropWebHubUrl,
                _ => null
            };
            return new DriverLaunchResult(false, $"未在本机检测到 {name}。可在设置中手动指定驱动路径，或前往官网下载。", true, downloadUrl);
        }

        bool preferChromium = device.SlotKey is "moondrop_gm01pro" or "atk_mouse" or "atk_keyboard" or "atk_headset";
        return LaunchTarget(target, name, preferChromium);
    }

    public DriverLaunchResult LaunchTarget(string target, string driverName, bool preferChromiumForWeb = false)
    {
        try
        {
            target = target.Trim();
            if (target.StartsWith("shell:AppsFolder\\", StringComparison.OrdinalIgnoreCase))
            {
                Process.Start(new ProcessStartInfo { FileName = "explorer.exe", Arguments = target, UseShellExecute = true });
                return new DriverLaunchResult(true, $"正在启动 {driverName}...");
            }

            if (target.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || target.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                if (preferChromiumForWeb)
                {
                    var browser = FindChromiumBrowser();
                    if (browser != null)
                    {
                        Process.Start(new ProcessStartInfo { FileName = browser, Arguments = $"\"{target}\"", UseShellExecute = true });
                        return new DriverLaunchResult(true, $"已在浏览器中打开 {driverName}");
                    }
                }
                Process.Start(new ProcessStartInfo { FileName = target, UseShellExecute = true });
                return new DriverLaunchResult(true, $"已打开 {driverName}");
            }

            if (File.Exists(target))
            {
                string args = Path.GetFileName(target).Equals("RazerAppEngine.exe", StringComparison.OrdinalIgnoreCase)
                    ? "--url-params=apps=synapse" : string.Empty;
                Process.Start(new ProcessStartInfo
                {
                    FileName = target,
                    Arguments = args,
                    WorkingDirectory = Path.GetDirectoryName(target) ?? string.Empty,
                    UseShellExecute = true
                });
                return new DriverLaunchResult(true, $"正在启动 {driverName}...");
            }

            Process.Start(new ProcessStartInfo { FileName = target, UseShellExecute = true });
            return new DriverLaunchResult(true, $"正在启动 {driverName}...");
        }
        catch (Exception ex)
        {
            return new DriverLaunchResult(false, $"启动 {driverName} 失败：{ex.Message}");
        }
    }

    public static string? FindArmouryCrateTarget()
    {
        try
        {
            string pkgDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Packages");
            if (Directory.Exists(pkgDir))
            {
                var found = Directory.GetDirectories(pkgDir, "B9ECED6F.ArmouryCrate_*").FirstOrDefault();
                if (found != null) return $"shell:AppsFolder\\{Path.GetFileName(found)}!App";
            }
        }
        catch { }

        string winApp = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\WindowsApps\ArmouryCrate.exe");
        if (File.Exists(winApp)) return winApp;

        return FirstExisting(
            @"C:\Program Files (x86)\ASUS\Gear Link\KB\InstallTools\Launcher.exe",
            @"C:\Program Files (x86)\ASUS\Gear Link\MS\InstallTools\Launcher.exe",
            @"C:\Program Files\ASUS\Armoury Crate\ArmouryCrate.exe");
    }

    public static string? FindRazerSynapseTarget() =>
        FirstExisting(
            @"C:\Program Files\Razer\RazerAppEngine\RazerAppEngine.exe",
            @"C:\Program Files (x86)\Razer\Synapse3\WPFUI\Framework\Razer Synapse 3 Host\Razer Synapse 3.exe",
            @"C:\Program Files (x86)\Razer\Razer Services\Razer Central\Razer Central.exe",
            @"D:\Program Files\Razer\RazerAppEngine\RazerAppEngine.exe")
        ?? FindExeFromUninstallRegistry("Razer Synapse", "RazerAppEngine.exe")
        ?? FindExeFromUninstallRegistry("Razer Synapse", "Razer Synapse 3.exe");

    private static (string DisplayName, string ResolvedTarget) ResolveAtkDriver()
    {
        var path = FindAtkHubPath();
        return !string.IsNullOrWhiteSpace(path)
            ? ("ATK HUB", path)
            : ("ATK HUB (网页驱动)", AtkWebHubUrl);
    }

    public static string? FindAtkHubPath()
    {
        string localProgs = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs");
        return FirstExisting(
            @"C:\Program Files\ATK HUB\ATK HUB.exe",
            @"C:\Program Files (x86)\ATK HUB\ATK HUB.exe",
            @"C:\Program Files\ATK V HUB\ATK V HUB.exe",
            @"C:\Program Files (x86)\ATK V HUB\ATK V HUB.exe",
            Path.Combine(localProgs, @"ATK HUB\ATK HUB.exe"),
            Path.Combine(localProgs, @"ATK V HUB\ATK V HUB.exe"),
            @"D:\Program Files\ATK HUB\ATK HUB.exe",
            @"D:\ATK HUB\ATK HUB.exe")
            ?? FindExeFromUninstallRegistry("ATK HUB", "ATK HUB.exe")
            ?? FindExeFromUninstallRegistry("ATK V HUB", "ATK V HUB.exe")
            ?? FindExeFromUninstallRegistry("VGN HUB", "VGN HUB.exe");
    }

    public static string? FindSonyInzoneHubPath() =>
        FirstExisting(
            @"C:\Program Files\Sony\INZONE Hub\INZONEHub.exe",
            @"C:\Program Files (x86)\Sony\INZONE Hub\INZONEHub.exe",
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Sony\INZONE Hub\INZONEHub.exe"),
            @"D:\Program Files\Sony\INZONE Hub\INZONEHub.exe",
            @"D:\Sony\INZONE Hub\INZONEHub.exe")
        ?? FindExeFromUninstallRegistry("INZONE Hub", "INZONEHub.exe");

    private static (string DisplayName, string ResolvedTarget) ResolveExtraDriver(DeviceBrand brand, string? modelName, string? brandLabel)
    {
        string m = (modelName ?? string.Empty).ToUpperInvariant();
        string b = (brandLabel ?? string.Empty).ToUpperInvariant();
        string all = m + " " + b;

        if (all.Contains("FLYDIGI") || all.Contains("VADER") || all.Contains("APEX") || all.Contains("飞智"))
        {
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var exe = FirstExisting(
                @"C:\Program Files (x86)\FlydigiSpaceStation\FlydigiSpaceStation.exe",
                @"C:\Program Files\FlydigiSpaceStation\FlydigiSpaceStation.exe",
                Path.Combine(local, @"FlydigiSpaceStation\FlydigiSpaceStation.exe"));
            return ("飞智空间站 (Flydigi)", exe ?? "https://space_station.flydigi.com/");
        }
        if (all.Contains("DUALSENSE") || all.Contains("DUALSHOCK") || all.Contains("PLAYSTATION"))
        {
            var exe = FirstExisting(
                @"C:\Program Files\Sony\PlayStationAccessories\PlayStationAccessories.exe",
                @"C:\Program Files\PlayStation Accessories\PlayStationAccessories.exe",
                @"C:\Program Files (x86)\Sony\PlayStation Accessories\PlayStationAccessories.exe");
            return ("PlayStation Accessories", exe ?? "https://controller.dl.playstation.net/controller/lang/gb/2100004.html");
        }
        if (all.Contains("XBOX") || all.Contains("XINPUT")) return ("Xbox 配件", "xboxaccessories:");
        if (all.Contains("8BITDO") || all.Contains("八位堂"))
            return ("8BitDo Ultimate Software", FirstExisting(@"C:\Program Files\8BitDo Ultimate Software\8BitDo Ultimate Software.exe") ?? "https://support.8bitdo.com/ultimate-software.html");
        if (all.Contains("MCHOSE"))
            return ("MCHOSE HUB", FirstExisting(@"C:\Program Files\MCHOSE HUB\MCHOSE HUB.exe") ?? string.Empty);
        if (brand == DeviceBrand.Logitech || all.Contains("LOGITECH"))
            return ("Logitech G HUB", FirstExisting(@"C:\Program Files\LGHUB\lghub.exe", @"C:\Program Files\LogiOptionsPlus\logioptionsplus.exe") ?? "https://www.logitechg.com/zh-cn/innovation/g-hub.html");
        if (all.Contains("STEELSERIES"))
            return ("SteelSeries GG", FirstExisting(@"C:\Program Files (x86)\SteelSeries\GG\SteelSeriesGG.exe", @"C:\Program Files\SteelSeries\GG\SteelSeriesGG.exe") ?? "https://steelseries.com/gg");
        if (all.Contains("CORSAIR"))
            return ("Corsair iCUE", FirstExisting(@"C:\Program Files\Corsair\CORSAIR iCUE5 Software\iCUE.exe") ?? "https://www.corsair.com/icue");
        if (all.Contains("NINTENDO") || all.Contains("JOY-CON") || all.Contains("PRO CONTROLLER"))
            return ("Windows 游戏控制器设置", "joy.cpl");

        return brand switch
        {
            DeviceBrand.ROG => ("ASUS Armoury Crate", FindArmouryCrateTarget() ?? string.Empty),
            DeviceBrand.Razer => ("Razer Synapse 雷云", FindRazerSynapseTarget() ?? string.Empty),
            DeviceBrand.ATK => ResolveAtkDriver(),
            DeviceBrand.Sony => ("Sony INZONE Hub", FindSonyInzoneHubPath() ?? string.Empty),
            DeviceBrand.Moondrop => ("水月雨 MOONDROP Hub", MoondropWebHubUrl),
            _ => ("系统蓝牙与设备设置", "ms-settings:bluetooth")
        };
    }

    private static string? FirstExisting(params string[] paths) => paths.FirstOrDefault(File.Exists);

    private static string? FindChromiumBrowser() => FirstExisting(
        @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe",
        @"C:\Program Files\Microsoft\Edge\Application\msedge.exe",
        @"C:\Program Files\Google\Chrome\Application\chrome.exe",
        @"C:\Program Files (x86)\Google\Chrome\Application\chrome.exe",
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Google\Chrome\Application\chrome.exe"));

    private static string? FindExeFromUninstallRegistry(string displayNameKeyword, string exeFileName)
    {
        string[] subPaths =
        {
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
            @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"
        };
        RegistryKey[] roots = { Registry.LocalMachine, Registry.CurrentUser };
        foreach (var root in roots)
        {
            foreach (var sub in subPaths)
            {
                try
                {
                    using var uninstall = root.OpenSubKey(sub);
                    if (uninstall == null) continue;
                    foreach (var name in uninstall.GetSubKeyNames())
                    {
                        using var item = uninstall.OpenSubKey(name);
                        if (item?.GetValue("DisplayName") is not string dn ||
                            !dn.Contains(displayNameKeyword, StringComparison.OrdinalIgnoreCase))
                            continue;

                        if (item.GetValue("InstallLocation") is string loc && !string.IsNullOrWhiteSpace(loc))
                        {
                            var cand = Path.Combine(loc.Trim('"'), exeFileName);
                            if (File.Exists(cand)) return cand;
                        }
                        if (item.GetValue("DisplayIcon") is string icon && !string.IsNullOrWhiteSpace(icon))
                        {
                            var cand = icon.Split(',')[0].Trim('"');
                            if (cand.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(cand))
                                return cand;
                        }
                    }
                }
                catch { }
            }
        }
        return null;
    }
}
