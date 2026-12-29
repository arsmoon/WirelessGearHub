using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace WirelessGearHub.Models;

public sealed class ConfigStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private readonly object _lock = new();
    private bool _usageDirty;

    public string AppDataDir { get; }
    public string ConfigPath { get; }
    public string UsageStatsPath { get; }
    public AppConfig Config { get; private set; }
    public DailyUsageRecord UsageStats { get; private set; }

    public int HiddenSlotCount
    {
        get { lock (_lock) return Config.HiddenDeviceSlots.Count; }
    }

    public ConfigStore(string? customAppDataDir = null)
    {
        AppDataDir = string.IsNullOrWhiteSpace(customAppDataDir)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WirelessGearHub")
            : customAppDataDir;
        Directory.CreateDirectory(AppDataDir);
        ConfigPath = Path.Combine(AppDataDir, "config.json");
        UsageStatsPath = Path.Combine(AppDataDir, "usage_stats.json");
        Config = LoadConfig();
        UsageStats = LoadUsageStats();
    }

    private AppConfig LoadConfig()
    {
        try
        {
            if (File.Exists(ConfigPath))
            {
                var cfg = JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(ConfigPath), JsonOptions);
                if (cfg != null)
                {
                    cfg.CustomDriverTargets ??= new Dictionary<string, string>();
                    cfg.KnownAutoSlots ??= new List<string>();
                    cfg.HiddenDeviceSlots ??= new List<string>();
                    cfg.DeactivatedDeviceSlots ??= new List<string>();
                    cfg.TaskbarExcludedSlots ??= new List<string>();
                    cfg.DeviceAliases ??= new Dictionary<string, string>();
                    if (string.IsNullOrWhiteSpace(cfg.ThemeMode))
                        cfg.ThemeMode = "System";

                    if (cfg.ConfigSchemaVersion < 5)
                    {
                        cfg.HideOfflineInTaskbarBar = cfg.HideOfflineTrayIcons;
                        cfg.EnableTaskbarDeviceBar = true;
                        cfg.AutoHideBarInFullscreen = true;
                        cfg.TaskbarBarOffsetPx = Math.Clamp(cfg.TaskbarBarOffsetPx, 0, 200);
                        cfg.ConfigSchemaVersion = 5;
                        AtomicWriteFile(ConfigPath, JsonSerializer.Serialize(cfg, JsonOptions));
                    }
                    return cfg;
                }
            }
        }
        catch
        {
        }

        return new AppConfig { ConfigSchemaVersion = 5 };
    }

    public void SaveConfig()
    {
        lock (_lock)
        {
            AtomicWriteFile(ConfigPath, JsonSerializer.Serialize(Config, JsonOptions));
        }
    }

    public bool IsKnownAutoSlot(string slotKey)
    {
        lock (_lock) return Config.KnownAutoSlots.Contains(slotKey, StringComparer.OrdinalIgnoreCase);
    }

    public void AddKnownAutoSlot(string slotKey)
    {
        lock (_lock)
        {
            if (Config.KnownAutoSlots.Contains(slotKey, StringComparer.OrdinalIgnoreCase)) return;
            Config.KnownAutoSlots.Add(slotKey);
            AtomicWriteFile(ConfigPath, JsonSerializer.Serialize(Config, JsonOptions));
        }
    }

    public bool IsSlotHidden(string slotKey)
    {
        lock (_lock) return Config.HiddenDeviceSlots.Contains(slotKey, StringComparer.OrdinalIgnoreCase);
    }

    public void HideSlot(string slotKey)
    {
        lock (_lock)
        {
            if (!Config.HiddenDeviceSlots.Contains(slotKey, StringComparer.OrdinalIgnoreCase))
            {
                Config.HiddenDeviceSlots.Add(slotKey);
                AtomicWriteFile(ConfigPath, JsonSerializer.Serialize(Config, JsonOptions));
            }
        }
    }

    public void RestoreAllHiddenSlots()
    {
        lock (_lock)
        {
            Config.HiddenDeviceSlots.Clear();
            AtomicWriteFile(ConfigPath, JsonSerializer.Serialize(Config, JsonOptions));
        }
    }

    public bool IsSlotActivated(string slotKey)
    {
        lock (_lock) return !Config.DeactivatedDeviceSlots.Contains(slotKey, StringComparer.OrdinalIgnoreCase);
    }

    public void SetSlotActivated(string slotKey, bool activated)
    {
        lock (_lock)
        {
            Config.DeactivatedDeviceSlots.RemoveAll(s => s.Equals(slotKey, StringComparison.OrdinalIgnoreCase));
            if (!activated)
            {
                Config.DeactivatedDeviceSlots.Add(slotKey);
            }
            AtomicWriteFile(ConfigPath, JsonSerializer.Serialize(Config, JsonOptions));
        }
    }

    public bool IsSlotShownInTaskbar(string slotKey)
    {
        lock (_lock) return !Config.TaskbarExcludedSlots.Contains(slotKey, StringComparer.OrdinalIgnoreCase);
    }

    public void SetSlotShownInTaskbar(string slotKey, bool show)
    {
        lock (_lock)
        {
            Config.TaskbarExcludedSlots.RemoveAll(s => s.Equals(slotKey, StringComparison.OrdinalIgnoreCase));
            if (!show)
            {
                Config.TaskbarExcludedSlots.Add(slotKey);
            }
            AtomicWriteFile(ConfigPath, JsonSerializer.Serialize(Config, JsonOptions));
        }
    }

    public string? GetDeviceAlias(string slotKey)
    {
        lock (_lock)
        {
            return Config.DeviceAliases.TryGetValue(slotKey, out var value) && !string.IsNullOrWhiteSpace(value)
                ? value
                : null;
        }
    }

    public void SetDeviceAlias(string slotKey, string? alias)
    {
        lock (_lock)
        {
            var trimmed = (alias ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(trimmed))
                Config.DeviceAliases.Remove(slotKey);
            else
                Config.DeviceAliases[slotKey] = trimmed;
            AtomicWriteFile(ConfigPath, JsonSerializer.Serialize(Config, JsonOptions));
        }
    }

    private DailyUsageRecord LoadUsageStats()
    {
        var today = DateTime.Today.ToString("yyyy-MM-dd");
        try
        {
            if (File.Exists(UsageStatsPath))
            {
                var record = JsonSerializer.Deserialize<DailyUsageRecord>(File.ReadAllText(UsageStatsPath), JsonOptions);
                if (record != null && record.DateKey == today)
                {
                    record.SecondsBySlot ??= new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                    return record;
                }
            }
        }
        catch
        {
        }
        return new DailyUsageRecord { DateKey = today };
    }

    public int AddUsageSeconds(string slotKey, int deltaSeconds)
    {
        if (deltaSeconds <= 0) return GetTodaySeconds(slotKey);
        lock (_lock)
        {
            var today = DateTime.Today.ToString("yyyy-MM-dd");
            if (UsageStats.DateKey != today)
            {
                UsageStats = new DailyUsageRecord { DateKey = today };
            }
            UsageStats.SecondsBySlot.TryGetValue(slotKey, out var current);
            int next = current + deltaSeconds;
            UsageStats.SecondsBySlot[slotKey] = next;
            _usageDirty = true;
            return next;
        }
    }

    public int GetTodaySeconds(string slotKey)
    {
        lock (_lock)
        {
            var today = DateTime.Today.ToString("yyyy-MM-dd");
            if (UsageStats.DateKey != today) return 0;
            return UsageStats.SecondsBySlot.GetValueOrDefault(slotKey, 0);
        }
    }

    public void SaveUsageStats(bool force = false)
    {
        lock (_lock)
        {
            if (!force && !_usageDirty) return;
            _usageDirty = false;
            AtomicWriteFile(UsageStatsPath, JsonSerializer.Serialize(UsageStats, JsonOptions));
        }
    }

    private static void AtomicWriteFile(string targetPath, string content)
    {
        try
        {
            var tempPath = targetPath + ".tmp";
            File.WriteAllText(tempPath, content);
            File.Move(tempPath, targetPath, overwrite: true);
        }
        catch
        {
            try { File.WriteAllText(targetPath, content); } catch { }
        }
    }
}
