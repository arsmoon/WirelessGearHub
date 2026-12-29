using System;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using Microsoft.Win32;

namespace WirelessGearHub.Services;

public sealed record ExistingInstallInfo(bool IsInstalled, string InstallDir, string InstalledVersion, bool AutoStartEnabled);
public sealed record InstallOptions(string InstallDir, bool EnableAutoStart, bool CreateDesktopShortcut, bool CreateStartMenuShortcut, bool LaunchAfterInstall, bool IsUpgrade);
public sealed record InstallOutcome(bool Success, string Message, string? InstalledExePath = null);

public static class InstallerEngine
{
    public const string AppDisplayName = "无线外设中心 (Wireless Gear Hub)";
    public const string GracefulExitEventName = "Local\\WirelessGearHub_GracefulExit_Event";
    private const string UninstallRegPath = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\WirelessGearHub";
    private const string RunRegPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValueName = "WirelessGearHub";
    private const string ShortcutFileName = "无线外设中心 (Wireless Gear Hub).lnk";

    public static string AppVersion => AppInfo.RawVersion;
    public static string DefaultInstallDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Programs", "WirelessGearHub");

    public static void CleanupOldTempExtractions()
    {
        try
        {
            string tempNetRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Temp\.net\WirelessGearHub");
            if (!Directory.Exists(tempNetRoot)) return;

            var activeDirs = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                using var proc = Process.GetCurrentProcess();
                foreach (ProcessModule mod in proc.Modules)
                {
                    var d = Path.GetDirectoryName(mod.FileName);
                    if (!string.IsNullOrWhiteSpace(d)) activeDirs.Add(d.TrimEnd('\\'));
                }
            }
            catch { return; } // If we can't inspect active modules, never delete

            if (activeDirs.Count == 0) return;

            foreach (var dir in Directory.GetDirectories(tempNetRoot))
            {
                string norm = dir.TrimEnd('\\');
                if (activeDirs.Contains(norm)) continue;
                try { Directory.Delete(dir, recursive: true); } catch { }
            }
        }
        catch { }
    }

    public static ExistingInstallInfo DetectExistingInstall()
    {
        bool autoStart = AutoStartService.IsEnabled(forceRefresh: true);
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(UninstallRegPath, writable: false);
            if (key != null)
            {
                string? dir = key.GetValue("InstallLocation") as string;
                string? ver = key.GetValue("DisplayVersion") as string;
                if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
                    return new ExistingInstallInfo(true, dir.Trim(), string.IsNullOrWhiteSpace(ver) ? "旧版本" : ver.Trim(), autoStart);
            }
        }
        catch { }

        try
        {
            using var run = Registry.CurrentUser.OpenSubKey(RunRegPath, writable: false);
            if (run?.GetValue(RunValueName) is string cmd && !string.IsNullOrWhiteSpace(cmd))
            {
                var m = Regex.Match(cmd, "\"([^\"]+WirelessGearHub[^\"]*)\"", RegexOptions.IgnoreCase);
                var dir = Path.GetDirectoryName(m.Success ? m.Groups[1].Value : cmd.Split(' ')[0].Trim('"'));
                if (!string.IsNullOrWhiteSpace(dir) && File.Exists(Path.Combine(dir, "WirelessGearHub.exe")))
                    return new ExistingInstallInfo(true, dir, GetFileVersionOrFallback(Path.Combine(dir, "WirelessGearHub.exe")), autoStart);
            }
        }
        catch { }

        var defExe = Path.Combine(DefaultInstallDir, "WirelessGearHub.exe");
        if (File.Exists(defExe))
            return new ExistingInstallInfo(true, DefaultInstallDir, GetFileVersionOrFallback(defExe), autoStart);

        return new ExistingInstallInfo(false, DefaultInstallDir, string.Empty, true);
    }

    public static InstallOutcome Install(InstallOptions options, Action<string>? progress = null)
    {
        try
        {
            string srcExe = Environment.ProcessPath ?? string.Empty;
            if (string.IsNullOrWhiteSpace(srcExe) || !File.Exists(srcExe))
                return new InstallOutcome(false, "无法定位当前安装包可执行文件路径。");

            string targetDir = options.InstallDir.Trim();
            if (string.IsNullOrWhiteSpace(targetDir))
                return new InstallOutcome(false, "安装目录不能为空。");

            Directory.CreateDirectory(targetDir);
            string dstExe = Path.Combine(targetDir, "WirelessGearHub.exe");
            string dstIco = Path.Combine(targetDir, "app.ico");

            progress?.Invoke("正在优雅关闭旧版本后台进程...");
            StopRunningInstances(exceptCurrentProcess: true);

            progress?.Invoke(options.IsUpgrade
                ? $"正在原地更新至 v{AppVersion}（完整保留全部配置与今日使用统计）..."
                : $"正在安装主程序 v{AppVersion}...");

            if (!string.Equals(Path.GetFullPath(srcExe), Path.GetFullPath(dstExe), StringComparison.OrdinalIgnoreCase))
                CopyFileWithRetry(srcExe, dstExe, 10, 300);

            ExtractAppIcon(dstIco);
            progress?.Invoke("正在更新快捷方式与系统集成...");

            if (options.CreateStartMenuShortcut)
            {
                string startMenu = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Microsoft\Windows\Start Menu\Programs");
                Directory.CreateDirectory(startMenu);
                CreateShortcut(Path.Combine(startMenu, ShortcutFileName), dstExe, string.Empty, targetDir,
                    File.Exists(dstIco) ? dstIco + ",0" : dstExe + ",0", "无线外设中心 - Windows 11 无线外设电量监控");
            }
            if (options.CreateDesktopShortcut)
            {
                CreateShortcut(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), ShortcutFileName),
                    dstExe, string.Empty, targetDir, File.Exists(dstIco) ? dstIco + ",0" : dstExe + ",0",
                    "无线外设中心 - Windows 11 无线外设电量监控");
            }

            using (var run = Registry.CurrentUser.CreateSubKey(RunRegPath, writable: true))
            {
                if (options.EnableAutoStart) run?.SetValue(RunValueName, $"\"{dstExe}\" --silent", RegistryValueKind.String);
                else run?.DeleteValue(RunValueName, throwOnMissingValue: false);
            }

            RegisterUninstallEntry(targetDir, dstExe, dstIco);

            if (options.LaunchAfterInstall)
            {
                progress?.Invoke("正在启动新版本无线外设中心...");
                Process.Start(new ProcessStartInfo { FileName = dstExe, WorkingDirectory = targetDir, UseShellExecute = true });
            }

            string verb = options.IsUpgrade ? $"已成功更新至 v{AppVersion}" : $"已成功安装 v{AppVersion}";
            return new InstallOutcome(true, $"{verb}（原有配置与今日使用统计已保留）！\n安装位置：{targetDir}", dstExe);
        }
        catch (Exception ex)
        {
            return new InstallOutcome(false, "操作过程中出现错误：" + ex.Message);
        }
    }

    public static (bool Success, string Message) Uninstall(string? installDirOverride = null)
    {
        try
        {
            string? dir = installDirOverride;
            if (string.IsNullOrWhiteSpace(dir))
            {
                using var key = Registry.CurrentUser.OpenSubKey(UninstallRegPath, writable: false);
                dir = key?.GetValue("InstallLocation") as string;
            }
            dir ??= AppContext.BaseDirectory;

            StopRunningInstances(exceptCurrentProcess: true);
            Thread.Sleep(350);

            try { using var run = Registry.CurrentUser.OpenSubKey(RunRegPath, true); run?.DeleteValue(RunValueName, false); } catch { }
            try { Registry.CurrentUser.DeleteSubKeyTree(UninstallRegPath, false); } catch { }

            TryDeleteFile(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Microsoft\Windows\Start Menu\Programs", ShortcutFileName));
            TryDeleteFile(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), ShortcutFileName));

            if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
            {
                string full = Path.GetFullPath(dir).TrimEnd('\\');
                if (Path.GetFileName(full).Contains("WirelessGearHub", StringComparison.OrdinalIgnoreCase))
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = "cmd.exe",
                        Arguments = $"/c ping 127.0.0.1 -n 3 > nul & rd /s /q \"{full}\"",
                        CreateNoWindow = true,
                        UseShellExecute = false,
                        WindowStyle = ProcessWindowStyle.Hidden
                    });
                }
            }
            return (true, "无线外设中心已从当前电脑完整卸载。");
        }
        catch (Exception ex)
        {
            return (false, "卸载失败：" + ex.Message);
        }
    }

    private static void StopRunningInstances(bool exceptCurrentProcess)
    {
        // Signal graceful shutdown first so usage_stats.json flushes cleanly
        try
        {
            if (EventWaitHandle.TryOpenExisting(GracefulExitEventName, out var exitEv))
            {
                using (exitEv) exitEv.Set();
                Thread.Sleep(600);
            }
        }
        catch { }

        int curPid = Environment.ProcessId;
        foreach (var proc in Process.GetProcessesByName("WirelessGearHub"))
        {
            using (proc)
            {
                try
                {
                    if (!exceptCurrentProcess || proc.Id != curPid)
                    {
                        if (!proc.HasExited)
                        {
                            proc.Kill();
                            proc.WaitForExit(2000);
                        }
                    }
                }
                catch { }
            }
        }
    }

    private static void CopyFileWithRetry(string src, string dst, int maxRetries, int delayMs)
    {
        Exception? last = null;
        for (int i = 0; i < maxRetries; i++)
        {
            try { File.Copy(src, dst, overwrite: true); return; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { last = ex; Thread.Sleep(delayMs); }
        }
        throw last ?? new IOException("无法写入目标文件：" + dst);
    }

    private static string GetFileVersionOrFallback(string exePath)
    {
        try
        {
            var info = FileVersionInfo.GetVersionInfo(exePath);
            if (!string.IsNullOrWhiteSpace(info.ProductVersion)) return info.ProductVersion.Split('+')[0];
            if (!string.IsNullOrWhiteSpace(info.FileVersion)) return info.FileVersion;
        }
        catch { }
        return "旧版本";
    }

    private static void RegisterUninstallEntry(string installDir, string targetExe, string targetIco)
    {
        try
        {
            long kb = 0;
            try { kb = new FileInfo(targetExe).Length / 1024; } catch { }
            using var key = Registry.CurrentUser.CreateSubKey(UninstallRegPath, true);
            if (key == null) return;
            key.SetValue("DisplayName", AppDisplayName, RegistryValueKind.String);
            key.SetValue("DisplayVersion", AppVersion, RegistryValueKind.String);
            key.SetValue("Publisher", "Wireless Gear Hub", RegistryValueKind.String);
            key.SetValue("InstallLocation", installDir, RegistryValueKind.String);
            key.SetValue("DisplayIcon", File.Exists(targetIco) ? targetIco : targetExe, RegistryValueKind.String);
            key.SetValue("UninstallString", $"\"{targetExe}\" --uninstall", RegistryValueKind.String);
            key.SetValue("EstimatedSize", (int)Math.Min(int.MaxValue, Math.Max(1024L, kb)), RegistryValueKind.DWord);
            key.SetValue("NoModify", 1, RegistryValueKind.DWord);
            key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        }
        catch { }
    }

    private static void ExtractAppIcon(string targetIcoPath)
    {
        try
        {
            var res = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/app.ico", UriKind.Absolute));
            if (res?.Stream == null) return;
            using var s = res.Stream;
            using var fs = File.Create(targetIcoPath);
            s.CopyTo(fs);
        }
        catch { }
    }

    private static void CreateShortcut(string shortcutPath, string targetPath, string arguments, string workingDir, string iconPath, string description)
    {
        try
        {
            var t = Type.GetTypeFromProgID("WScript.Shell");
            if (t == null) return;
            dynamic? shell = Activator.CreateInstance(t);
            if (shell == null) return;
            dynamic sc = shell.CreateShortcut(shortcutPath);
            sc.TargetPath = targetPath;
            sc.Arguments = arguments;
            sc.WorkingDirectory = workingDir;
            sc.IconLocation = iconPath;
            sc.Description = description;
            sc.Save();
        }
        catch { }
    }

    private static void TryDeleteFile(string path) { try { if (File.Exists(path)) File.Delete(path); } catch { } }
}
