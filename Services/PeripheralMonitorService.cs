using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using HidSharp;
using WirelessGearHub.Models;
using WirelessGearHub.Services.Backends;

namespace WirelessGearHub.Services;

public sealed class PeripheralMonitorService : IDisposable
{
    private sealed record CachedOnlineReading(HardwareReading Reading, int MissedPolls);

    private readonly ConfigStore _configStore;
    private readonly DriverLauncherService _driverLauncher;
    private readonly RogHidBackend _rogBackend = new();
    private readonly RazerHidBackend _razerBackend = new();
    private readonly AtkHidBackend _atkBackend = new();
    private readonly LogitechHidppBackend _logitechBackend = new();
    private readonly GamepadBackend _gamepadBackend = new();
    private readonly CustomProtocolBackend _customBackend;
    private readonly AutoDiscoveryBackend _autoBackend;
    private readonly SonyInzoneBackend _sonyBackend = new();
    private readonly MoondropGm01Backend _moondropBackend = new();
    private readonly BluetoothBatteryBackend _btBackend = new();
    private readonly AudioAndUsageMonitor _usageMonitor = new();

    private readonly SemaphoreSlim _pollGate = new(1, 1);
    private readonly HashSet<string> _lowBatteryNotified = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _fullChargeNotified = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, CachedOnlineReading> _onlineCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _dynamicMissedPolls = new(StringComparer.OrdinalIgnoreCase);
    private readonly BatteryStabilizer _stabilizer = new();

    private static readonly Dictionary<string, AudioEndpointStatus> EmptyAudioMap = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<int> ClaimedAutoVendorIds = new()
    {
        2821, 5426, 14139, 13652, 12815, 13357, 1133, 1356, 1118, 1406, 14295, 1204, 13784
    };

    private Timer? _hardwareTimer;
    private Timer? _fastUsageTimer;
    private Timer? _hotplugDebounceTimer;
    private int _usagePollRunning;
    private DateTime _lastUsageTick = DateTime.UtcNow;
    private int _usageSaveCounter;
    private int _audioSubTick;
    private volatile bool _isUiVisible;
    private bool _disposed;

    public string CustomProtocolsPath => _customBackend.ProtocolsFilePath;
    public int CustomProtocolRuleCount => _customBackend.ActiveRuleCount;
    public CustomProtocolBackend CustomProtocols => _customBackend;

    public ObservableCollection<PeripheralDeviceState> CoreDevices { get; } = new();
    public ObservableCollection<PeripheralDeviceState> AutoDevices { get; } = new();
    public ObservableCollection<PeripheralDeviceState> OnlineDevices { get; } = new();
    public ObservableCollection<PeripheralDeviceState> OfflineDevices { get; } = new();
    public ObservableCollection<PeripheralDeviceState> VisibleAllDevices { get; } = new();
    public ObservableCollection<PeripheralDeviceState> ExtraDevices { get; } = new();
    public ObservableCollection<PeripheralDeviceState> TaskbarDevices { get; } = new();
    public ObservableCollection<PeripheralDeviceState> ManagedAllDevices { get; } = new();

    public IReadOnlyList<PeripheralDeviceState> AllDevices =>
        CoreDevices.Concat(AutoDevices)
            .Where(d => !_configStore.IsSlotHidden(d.SlotKey))
            .ToList();

    public IReadOnlyList<PeripheralDeviceState> ActiveDevices =>
        AllDevices.Where(d => d.IsActivated).ToList();

    public event Action? DevicesUpdated;
    public event Action<PeripheralDeviceState>? LowBatteryAlert;
    public event Action<PeripheralDeviceState>? FullChargeAlert;

    public bool IsUiVisible
    {
        get => _isUiVisible;
        set => _isUiVisible = value;
    }

    public PeripheralMonitorService(ConfigStore configStore, DriverLauncherService driverLauncher)
    {
        _configStore = configStore;
        _driverLauncher = driverLauncher;
        _customBackend = new CustomProtocolBackend(configStore);
        _autoBackend = new AutoDiscoveryBackend(configStore);
        InitializeCoreSlots();
    }

    private void InitializeCoreSlots()
    {
        CoreDevices.Add(CreateCoreSlot("rog_headset", DeviceBrand.ROG, DeviceCategory.Headset, "ROG 无线耳机"));
        CoreDevices.Add(CreateCoreSlot("rog_mouse", DeviceBrand.ROG, DeviceCategory.Mouse, "ROG 无线鼠标"));
        CoreDevices.Add(CreateCoreSlot("rog_keyboard", DeviceBrand.ROG, DeviceCategory.Keyboard, "ROG 无线键盘"));
        CoreDevices.Add(CreateCoreSlot("razer_mouse", DeviceBrand.Razer, DeviceCategory.Mouse, "Razer 无线鼠标"));
        CoreDevices.Add(CreateCoreSlot("razer_keyboard", DeviceBrand.Razer, DeviceCategory.Keyboard, "Razer 无线键盘"));
        CoreDevices.Add(CreateCoreSlot("razer_headset", DeviceBrand.Razer, DeviceCategory.Headset, "Razer 无线耳机"));
        CoreDevices.Add(CreateCoreSlot("atk_mouse", DeviceBrand.ATK, DeviceCategory.Mouse, "ATK 无线鼠标"));
        CoreDevices.Add(CreateCoreSlot("atk_keyboard", DeviceBrand.ATK, DeviceCategory.Keyboard, "ATK 无线键盘"));
        CoreDevices.Add(CreateCoreSlot("atk_headset", DeviceBrand.ATK, DeviceCategory.Headset, "ATK 无线耳机"));
        CoreDevices.Add(CreateCoreSlot("sony_h9ii", DeviceBrand.Sony, DeviceCategory.Headset, "Sony INZONE H9 II"));
        CoreDevices.Add(CreateCoreSlot("moondrop_gm01pro", DeviceBrand.Moondrop, DeviceCategory.Headset, "水月雨 GM01 PRO"));
        RefreshDriverMetadata();
        RebuildVisibleDeviceLists();
    }

    private PeripheralDeviceState CreateCoreSlot(string slotKey, DeviceBrand brand, DeviceCategory category, string displayName)
    {
        return new PeripheralDeviceState
        {
            SlotKey = slotKey,
            IsCoreSlot = true,
            Brand = brand,
            Category = category,
            DisplayName = displayName,
            CustomAlias = _configStore.GetDeviceAlias(slotKey),
            TodayUsageSeconds = _configStore.GetTodaySeconds(slotKey),
            IsActivated = _configStore.IsSlotActivated(slotKey),
            ShowInTaskbar = _configStore.IsSlotShownInTaskbar(slotKey)
        };
    }

    public void RefreshDriverMetadata(bool invalidateCache = false)
    {
        if (invalidateCache) _driverLauncher.InvalidateCache();
        foreach (var dev in CoreDevices.Concat(AutoDevices).Concat(ExtraDevices))
        {
            dev.CustomAlias = _configStore.GetDeviceAlias(dev.SlotKey);
            dev.IsActivated = _configStore.IsSlotActivated(dev.SlotKey);
            dev.ShowInTaskbar = _configStore.IsSlotShownInTaskbar(dev.SlotKey);
            var (name, target) = _driverLauncher.ResolveDriverInfo(dev.SlotKey, dev.Brand, dev.ModelName, dev.BrandLabel);
            dev.DriverName = name;
            dev.DriverTarget = target;
        }
    }

    public void Start()
    {
        int period = Math.Clamp(_configStore.Config.RefreshIntervalSeconds, 3, 120) * 1000;
        _hardwareTimer = new Timer(_ => { _ = PollNowAsync(); }, null, 300, period);

        // P0-1 FIX: Single-shot timer rescheduled after completion + Interlocked guard
        _fastUsageTimer = new Timer(_ => UpdateLiveUsageOnly(), null, 1500, Timeout.Infinite);
        _hotplugDebounceTimer = new Timer(_ => OnHotplugDebounced(), null, Timeout.Infinite, Timeout.Infinite);

        try { DeviceList.Local.Changed += OnHidDeviceListChanged; } catch { }
    }

    private void OnHidDeviceListChanged(object? sender, DeviceListChangedEventArgs e)
    {
        if (!_disposed)
            _hotplugDebounceTimer?.Change(800, Timeout.Infinite);
    }

    private void OnHotplugDebounced()
    {
        if (_disposed) return;
        HidSafeOpener.ClearCaches();
        _autoBackend.ResetCaches();
        _ = PollNowAsync();
    }

    public void UpdateRefreshInterval(int seconds)
    {
        int ms = Math.Clamp(seconds, 3, 120) * 1000;
        _hardwareTimer?.Change(ms, ms);
    }

    public void ResetProbeCaches()
    {
        RunOnUi(() =>
        {
            _onlineCache.Clear();
            _stabilizer.Clear();
            _dynamicMissedPolls.Clear();
        });
        HidSafeOpener.ClearCaches();
        _driverLauncher.InvalidateCache();
        _rogBackend.ResetCaches();
        _razerBackend.ResetCaches();
        _atkBackend.ResetCaches();
        _logitechBackend.ResetCaches();
        _sonyBackend.ResetCaches();
        _gamepadBackend.ResetCaches();
        _autoBackend.ResetCaches();
    }

    public void SetDeviceActivated(string slotKey, bool activated)
    {
        _configStore.SetSlotActivated(slotKey, activated);
        RunOnUi(() =>
        {
            var dev = CoreDevices.Concat(AutoDevices).FirstOrDefault(d => d.SlotKey.Equals(slotKey, StringComparison.OrdinalIgnoreCase));
            if (dev != null) dev.IsActivated = activated;
            RebuildVisibleDeviceLists();
            DevicesUpdated?.Invoke();
        });
    }

    public void SetDeviceShowInTaskbar(string slotKey, bool show)
    {
        _configStore.SetSlotShownInTaskbar(slotKey, show);
        RunOnUi(() =>
        {
            var dev = CoreDevices.Concat(AutoDevices).FirstOrDefault(d => d.SlotKey.Equals(slotKey, StringComparison.OrdinalIgnoreCase));
            if (dev != null) dev.ShowInTaskbar = show;
            RebuildVisibleDeviceLists();
            DevicesUpdated?.Invoke();
        });
    }

    public async Task PollNowAsync()
    {
        if (_disposed || !await _pollGate.WaitAsync(0)) return;
        try
        {
            // P2 FIX: Single shared HID snapshot per poll cycle instead of 8 redundant DeviceList enumerations
            List<HidDevice> hidSnapshot;
            try { hidSnapshot = DeviceList.Local.GetHidDevices().ToList(); }
            catch { hidSnapshot = new List<HidDevice>(); }

            // Pre-filter backends by actually present VendorIDs to avoid spawning ~10 idle ThreadPool tasks every 30s
            var vids = new HashSet<int>();
            bool hasUnclaimedVid = false;
            foreach (var d in hidSnapshot)
            {
                int vid = d.VendorID;
                if (vid > 0)
                {
                    vids.Add(vid);
                    if (!hasUnclaimedVid && !ClaimedAutoVendorIds.Contains(vid))
                        hasUnclaimedVid = true;
                }
            }

            var tasks = new List<Task>(6);

            Task<List<HardwareReading>>? rogTask = vids.Contains(0x0B05)
                ? Task.Run(() => _rogBackend.PollAll(hidSnapshot)) : null;
            if (rogTask != null) tasks.Add(rogTask);

            Task<List<HardwareReading>>? razerTask = (vids.Contains(0x1532) || _razerBackend.HasActiveLogCache)
                ? Task.Run(() => _razerBackend.PollAll(hidSnapshot)) : null;
            if (razerTask != null) tasks.Add(razerTask);

            bool hasAtk = vids.Contains(14139) || vids.Contains(13652) || vids.Contains(12815) || vids.Contains(13357);
            Task<List<HardwareReading>>? atkTask = hasAtk
                ? Task.Run(() => _atkBackend.PollAll(hidSnapshot)) : null;
            if (atkTask != null) tasks.Add(atkTask);

            Task<List<HardwareReading>>? logiTask = vids.Contains(1133)
                ? Task.Run(() => _logitechBackend.PollAll(hidSnapshot)) : null;
            if (logiTask != null) tasks.Add(logiTask);

            Task<List<HardwareReading>>? customTask = _customBackend.ActiveRuleCount > 0
                ? Task.Run(() => _customBackend.PollAll(hidSnapshot)) : null;
            if (customTask != null) tasks.Add(customTask);

            Task<List<HardwareReading>>? autoTask = (_configStore.Config.EnableAutoDiscovery && hasUnclaimedVid)
                ? Task.Run(() => _autoBackend.PollAll(hidSnapshot)) : null;
            if (autoTask != null) tasks.Add(autoTask);

            Task<HardwareReading?>? sonyTask = vids.Contains(1356)
                ? Task.Run(() => _sonyBackend.Poll(hidSnapshot)) : null;
            if (sonyTask != null) tasks.Add(sonyTask);

            Task<HardwareReading?>? moondropTask = vids.Contains(13784)
                ? Task.Run(() => _moondropBackend.Poll(hidSnapshot)) : null;
            if (moondropTask != null) tasks.Add(moondropTask);

            var btTask = Task.Run(() => _btBackend.PollBluetoothDevices());
            tasks.Add(btTask);

            // Event-driven audio cache is <0.05ms — run inline without consuming a ThreadPool worker
            var audioMap = _usageMonitor.PollHeadsetAudioStatus();

            await Task.WhenAll(tasks);

            var btReadings = btTask.Result;
            var (gamepadReadings, consumedBtGamepads) = _gamepadBackend.PollAll(btReadings, hidSnapshot);

            var coreReadings = new List<HardwareReading>();
            if (rogTask != null) coreReadings.AddRange(rogTask.Result);
            if (razerTask != null) coreReadings.AddRange(razerTask.Result);
            if (atkTask != null) coreReadings.AddRange(atkTask.Result);
            if (sonyTask?.Result != null) coreReadings.Add(sonyTask.Result);
            if (moondropTask?.Result != null) coreReadings.Add(moondropTask.Result);
            coreReadings.AddRange(btReadings.Where(r => !consumedBtGamepads.Contains(r.SlotKey)));

            var dynamicReadings = new List<HardwareReading>();
            if (logiTask != null) dynamicReadings.AddRange(logiTask.Result);
            dynamicReadings.AddRange(gamepadReadings);
            if (customTask != null) dynamicReadings.AddRange(customTask.Result);
            if (autoTask != null) dynamicReadings.AddRange(autoTask.Result);

            double idleSec = _usageMonitor.GetSystemInputIdleSeconds();

            ApplyReadingsOnUiThread(coreReadings, dynamicReadings, audioMap, idleSec);
        }
        catch (Exception ex)
        {
            AppLogger.Error("PollNowAsync failed", ex);
        }
        finally
        {
            _pollGate.Release();
        }
    }

    private void UpdateLiveUsageOnly()
    {
        if (_disposed) return;
        if (Interlocked.CompareExchange(ref _usagePollRunning, 1, 0) != 0) return;

        try
        {
            if (_gamepadBackend.PollLiveActivity())
            {
                _ = PollNowAsync();
            }

            // Event-driven audio cache makes this <0.1ms when no headset matched;
            // when a headset IS matched & UI is hidden, only sample peak every 3rd tick (6s).
            _audioSubTick++;
            Dictionary<string, AudioEndpointStatus> audioMap =
                (_usageMonitor.HasMatchedHeadsetEndpoints && (_isUiVisible || _audioSubTick % 3 == 0))
                    ? _usageMonitor.PollHeadsetAudioStatus()
                    : EmptyAudioMap;

            double idleSec = _usageMonitor.GetSystemInputIdleSeconds();
            var now = DateTime.UtcNow;
            int deltaSec = (int)Math.Clamp((now - _lastUsageTick).TotalSeconds, 0.0, 10.0);
            _lastUsageTick = now;

            RunOnUi(() =>
            {
                for (int i = 0; i < CoreDevices.Count; i++)
                {
                    var dev = CoreDevices[i];
                    if (!dev.IsActivated) continue;
                    audioMap.TryGetValue(dev.SlotKey, out var audio);
                    UpdateUsagePresentation(dev, audio, idleSec, deltaSec);
                }
                for (int i = 0; i < AutoDevices.Count; i++)
                {
                    var dev = AutoDevices[i];
                    if (!dev.IsActivated) continue;
                    audioMap.TryGetValue(dev.SlotKey, out var audio);
                    UpdateUsagePresentation(dev, audio, idleSec, deltaSec);
                }
                _usageSaveCounter++;
                if (_usageSaveCounter >= 15)
                {
                    _usageSaveCounter = 0;
                    _configStore.SaveUsageStats();
                }
            });
        }
        catch (Exception ex)
        {
            AppLogger.Error("UpdateLiveUsageOnly failed", ex);
        }
        finally
        {
            Interlocked.Exchange(ref _usagePollRunning, 0);
            if (!_disposed)
            {
                try { _fastUsageTimer?.Change(2000, Timeout.Infinite); } catch { }
            }
        }
    }

    private void ApplyReadingsOnUiThread(
        List<HardwareReading> readings,
        List<HardwareReading> dynamicReadings,
        Dictionary<string, AudioEndpointStatus> audioMap,
        double idleSec)
    {
        RunOnUi(() =>
        {
            var grouped = readings
                .GroupBy(r => r.SlotKey, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(
                    g => g.Key,
                    g => g.OrderByDescending(r => r.IsConnected)
                          .ThenByDescending(r => _stabilizer.IsPinnedSource(g.Key, r.Source))
                          .ThenByDescending(r => r.BatteryPercent.HasValue)
                          .ThenByDescending(r => r.ConnectionType != ConnectionType.Bluetooth)
                          .First(),
                    StringComparer.OrdinalIgnoreCase);

            foreach (var core in CoreDevices)
            {
                grouped.TryGetValue(core.SlotKey, out var reading);
                audioMap.TryGetValue(core.SlotKey, out var audio);

                if (reading != null && reading.IsConnected)
                {
                    _onlineCache[core.SlotKey] = new CachedOnlineReading(reading, 0);
                    ApplyOnlineReading(core, reading);
                }
                else if (reading != null && reading.DonglePresent &&
                         _onlineCache.TryGetValue(core.SlotKey, out var cached) && cached.MissedPolls < 3)
                {
                    _onlineCache[core.SlotKey] = cached with { MissedPolls = cached.MissedPolls + 1 };
                    ApplyOnlineReading(core, cached.Reading);
                }
                else if (reading != null)
                {
                    _onlineCache.Remove(core.SlotKey);
                    core.ModelName = reading.ModelName;
                    core.IsConnected = audio != null && audio.IsAudioPlaying && core.Category == DeviceCategory.Headset;
                    core.DonglePresent = reading.DonglePresent;
                    core.BatteryPercent = reading.BatteryPercent;
                    core.IsCharging = reading.IsCharging;
                    core.ConnectionType = reading.ConnectionType;
                    core.ProtocolSource = reading.Source;
                    core.LastUpdated = DateTime.Now;
                }
                else if (audio != null && audio.IsAudioPlaying && core.Category == DeviceCategory.Headset)
                {
                    core.ModelName = core.DisplayName;
                    core.IsConnected = true;
                    core.DonglePresent = false;
                    core.BatteryPercent = null;
                    core.IsCharging = false;
                    core.ConnectionType = ConnectionType.Wireless24G;
                    core.ProtocolSource = "Windows 音频端点";
                    core.LastUpdated = DateTime.Now;
                }
                else
                {
                    _onlineCache.Remove(core.SlotKey);
                    core.IsConnected = false;
                    core.DonglePresent = false;
                    core.BatteryPercent = null;
                    core.IsCharging = false;
                    core.ConnectionType = ConnectionType.None;
                    core.ProtocolSource = string.Empty;
                }

                UpdateUsagePresentation(core, audio, idleSec, 0);
                CheckBatteryAlerts(core);
            }

            // Extra Bluetooth devices
            var extraReadings = grouped.Values.Where(r => !IsCoreKey(r.SlotKey)).ToList();
            if (!_configStore.Config.ShowExtraDetectedDevices)
            {
                ExtraDevices.Clear();
            }
            else
            {
                var extraKeys = new HashSet<string>(extraReadings.Select(r => r.SlotKey), StringComparer.OrdinalIgnoreCase);
                for (int i = ExtraDevices.Count - 1; i >= 0; i--)
                    if (!extraKeys.Contains(ExtraDevices[i].SlotKey)) ExtraDevices.RemoveAt(i);

                foreach (var r in extraReadings)
                {
                    var existing = ExtraDevices.FirstOrDefault(e => e.SlotKey.Equals(r.SlotKey, StringComparison.OrdinalIgnoreCase));
                    if (existing == null)
                    {
                        var (dn, dt) = _driverLauncher.ResolveDriverInfo(r.SlotKey, r.Brand, r.ModelName);
                        existing = new PeripheralDeviceState
                        {
                            SlotKey = r.SlotKey,
                            IsCoreSlot = false,
                            Brand = r.Brand,
                            Category = r.Category,
                            DisplayName = r.ModelName,
                            CustomAlias = _configStore.GetDeviceAlias(r.SlotKey),
                            DriverName = dn,
                            DriverTarget = dt,
                            IsActivated = _configStore.IsSlotActivated(r.SlotKey),
                            ShowInTaskbar = _configStore.IsSlotShownInTaskbar(r.SlotKey)
                        };
                        ExtraDevices.Add(existing);
                    }
                    existing.ModelName = r.ModelName;
                    existing.IsConnected = r.IsConnected;
                    existing.DonglePresent = r.DonglePresent;
                    existing.BatteryPercent = r.BatteryPercent;
                    existing.IsCharging = r.IsCharging;
                    existing.ConnectionType = r.ConnectionType;
                    existing.ProtocolSource = r.Source;
                    existing.UsageState = r.IsConnected ? DeviceUsageState.ConnectedIdle : DeviceUsageState.Disconnected;
                    existing.UsageDetailText = r.IsConnected ? $"蓝牙已连接 · {r.Source}" : "未连接";
                    existing.LastUpdated = DateTime.Now;
                }
            }

            MergeDynamicDevices(dynamicReadings, audioMap, idleSec);
            RefreshDriverMetadata(invalidateCache: false);
            RebuildVisibleDeviceLists();
            DevicesUpdated?.Invoke();
        });
    }

    private void MergeDynamicDevices(List<HardwareReading> dynamicReadings, Dictionary<string, AudioEndpointStatus> audioMap, double idleSec)
    {
        var map = dynamicReadings
            .GroupBy(r => r.SlotKey, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                g => g.Key,
                g => g.OrderByDescending(r => r.IsConnected).ThenByDescending(r => r.BatteryPercent.HasValue).First(),
                StringComparer.OrdinalIgnoreCase);

        foreach (var reading in map.Values)
        {
            var dev = AutoDevices.FirstOrDefault(d => d.SlotKey.Equals(reading.SlotKey, StringComparison.OrdinalIgnoreCase));
            if (dev == null)
            {
                if (!string.IsNullOrWhiteSpace(reading.ExtraInfo) && !_configStore.Config.CustomDriverTargets.ContainsKey(reading.SlotKey))
                    _configStore.Config.CustomDriverTargets[reading.SlotKey] = reading.ExtraInfo;

                var (dn, dt) = _driverLauncher.ResolveDriverInfo(reading.SlotKey, reading.Brand, reading.ModelName, reading.BrandLabelOverride);
                dev = new PeripheralDeviceState
                {
                    SlotKey = reading.SlotKey,
                    IsCoreSlot = false,
                    Brand = reading.Brand,
                    Category = reading.Category,
                    DisplayName = reading.ModelName,
                    BrandNameOverride = reading.BrandLabelOverride,
                    CustomAlias = _configStore.GetDeviceAlias(reading.SlotKey),
                    DriverName = dn,
                    DriverTarget = dt,
                    TodayUsageSeconds = _configStore.GetTodaySeconds(reading.SlotKey),
                    ProtocolSource = reading.Source,
                    IsActivated = _configStore.IsSlotActivated(reading.SlotKey),
                    ShowInTaskbar = _configStore.IsSlotShownInTaskbar(reading.SlotKey)
                };
                AutoDevices.Add(dev);
            }

            dev.BrandNameOverride = reading.BrandLabelOverride;
            _dynamicMissedPolls[reading.SlotKey] = 0;

            if (reading.IsConnected)
            {
                _onlineCache[reading.SlotKey] = new CachedOnlineReading(reading, 0);
                ApplyOnlineReading(dev, reading);
            }
            else if (_onlineCache.TryGetValue(reading.SlotKey, out var cached) && cached.MissedPolls < 3)
            {
                _onlineCache[reading.SlotKey] = cached with { MissedPolls = cached.MissedPolls + 1 };
                ApplyOnlineReading(dev, cached.Reading);
            }
            else
            {
                _onlineCache.Remove(reading.SlotKey);
                dev.ModelName = reading.ModelName;
                dev.IsConnected = false;
                dev.DonglePresent = reading.DonglePresent;
                dev.BatteryPercent = null;
                dev.IsCharging = false;
                dev.ConnectionType = reading.ConnectionType;
                dev.ProtocolSource = reading.Source;
                dev.LastUpdated = DateTime.Now;
            }

            UpdateUsagePresentation(dev, audioMap.GetValueOrDefault(reading.SlotKey), idleSec, 0);
            CheckBatteryAlerts(dev);
        }

        for (int i = AutoDevices.Count - 1; i >= 0; i--)
        {
            var dev = AutoDevices[i];
            if (!map.ContainsKey(dev.SlotKey))
            {
                if (DeviceSlotKeys.IsGamepadSlot(dev.SlotKey))
                {
                    dev.IsConnected = false;
                    AutoDevices.RemoveAt(i);
                    _dynamicMissedPolls.Remove(dev.SlotKey);
                    _onlineCache.Remove(dev.SlotKey);
                }
                else
                {
                    int missed = _dynamicMissedPolls.GetValueOrDefault(dev.SlotKey) + 1;
                    _dynamicMissedPolls[dev.SlotKey] = missed;
                    if (missed >= 3)
                    {
                        dev.IsConnected = false;
                        AutoDevices.RemoveAt(i);
                        _dynamicMissedPolls.Remove(dev.SlotKey);
                        _onlineCache.Remove(dev.SlotKey);
                    }
                }
            }
        }
    }

    private void UpdateUsagePresentation(PeripheralDeviceState dev, AudioEndpointStatus? audio, double idleSec, int deltaSeconds)
    {
        if (!dev.IsConnected)
        {
            dev.AudioPeakLevel = 0;
            dev.IsDefaultAudio = false;
            dev.UsageState = dev.DonglePresent ? DeviceUsageState.Sleeping : DeviceUsageState.Disconnected;
            dev.UsageDetailText = dev.DonglePresent
                ? $"接收器已插 · 休眠/待机 · 今日 {dev.TodayUsageFormatted}"
                : (dev.TodayUsageSeconds > 0 ? $"未连接 · 今日已用 {dev.TodayUsageFormatted}" : "未连接");
            return;
        }

        if (dev.Category == DeviceCategory.Headset)
        {
            bool playing = audio?.IsAudioPlaying ?? false;
            bool isDef = audio?.IsDefaultPlayback ?? false;
            dev.IsDefaultAudio = isDef;
            dev.AudioPeakLevel = audio?.PeakLevel ?? 0f;
            if (deltaSeconds > 0 && (playing || isDef))
                dev.TodayUsageSeconds = _configStore.AddUsageSeconds(dev.SlotKey, deltaSeconds);

            dev.UsageState = dev.IsCharging ? DeviceUsageState.Charging : (playing ? DeviceUsageState.ActiveInUse : DeviceUsageState.ConnectedIdle);
            if (audio != null && audio.IsPresent)
            {
                string vol = audio.IsMuted ? "已静音" : $"音量 {audio.VolumePercent}%";
                string role = isDef ? "默认音频" : "备用音频";
                dev.UsageDetailText = playing
                    ? $"音频播放中 · {vol} · 今日 {dev.TodayUsageFormatted}"
                    : $"{role} · {vol} · 今日 {dev.TodayUsageFormatted}";
            }
            else
            {
                dev.UsageDetailText = dev.IsCharging
                    ? $"充电中 · 今日 {dev.TodayUsageFormatted}"
                    : $"已连接待机 · 今日 {dev.TodayUsageFormatted}";
            }
            return;
        }

        if (dev.Category == DeviceCategory.Gamepad)
        {
            // P1-1 FIX: Gamepad activity MUST come strictly from controller input, NOT keyboard/mouse idleSec!
            double padIdle = _gamepadBackend.SecondsSinceLastActivity(dev.SlotKey);
            bool padActive = padIdle < 45.0;
            if (deltaSeconds > 0 && padActive)
                dev.TodayUsageSeconds = _configStore.AddUsageSeconds(dev.SlotKey, deltaSeconds);

            if (dev.IsCharging)
            {
                dev.UsageState = DeviceUsageState.Charging;
                dev.UsageDetailText = padActive
                    ? $"边充边玩 · 今日 {dev.TodayUsageFormatted}"
                    : $"底座/充电中 · 今日 {dev.TodayUsageFormatted}";
            }
            else if (padActive)
            {
                dev.UsageState = DeviceUsageState.ActiveInUse;
                dev.UsageDetailText = $"手柄操作中 · 今日 {dev.TodayUsageFormatted}";
            }
            else
            {
                dev.UsageState = DeviceUsageState.ConnectedIdle;
                string idleLabel = padIdle < 36000 && padIdle >= 60 ? $"空闲 {(int)(padIdle / 60)} 分钟" : "已连接待机";
                dev.UsageDetailText = $"{idleLabel} · 今日 {dev.TodayUsageFormatted}";
            }
            return;
        }

        bool inputActive = idleSec < 45.0;
        if (deltaSeconds > 0 && inputActive)
            dev.TodayUsageSeconds = _configStore.AddUsageSeconds(dev.SlotKey, deltaSeconds);

        if (dev.IsCharging)
        {
            dev.UsageState = DeviceUsageState.Charging;
            dev.UsageDetailText = inputActive ? $"边充边用 · 今日 {dev.TodayUsageFormatted}" : $"充电中 · 今日 {dev.TodayUsageFormatted}";
        }
        else if (inputActive)
        {
            dev.UsageState = DeviceUsageState.ActiveInUse;
            dev.UsageDetailText = $"活跃输入中 · 今日 {dev.TodayUsageFormatted}";
        }
        else
        {
            dev.UsageState = DeviceUsageState.ConnectedIdle;
            string idleLabel = idleSec >= 60 ? $"空闲 {(int)(idleSec / 60)} 分钟" : "短时待机";
            dev.UsageDetailText = $"{idleLabel} · 今日 {dev.TodayUsageFormatted}";
        }
    }

    private void CheckBatteryAlerts(PeripheralDeviceState dev)
    {
        if (!dev.IsActivated || !dev.IsConnected || !dev.BatteryPercent.HasValue || _configStore.IsSlotHidden(dev.SlotKey))
            return;

        int pct = dev.BatteryPercent.Value;
        if (_configStore.Config.EnableLowBatteryNotification && !dev.IsCharging)
        {
            int threshold = _configStore.Config.LowBatteryThreshold;
            if (pct <= threshold)
            {
                if (_lowBatteryNotified.Add(dev.SlotKey))
                    LowBatteryAlert?.Invoke(dev);
            }
            else if (pct >= threshold + 8)
            {
                _lowBatteryNotified.Remove(dev.SlotKey);
            }
        }

        if (_configStore.Config.EnableFullChargeNotification)
        {
            if (dev.IsCharging && pct >= 100)
            {
                if (_fullChargeNotified.Add(dev.SlotKey))
                    FullChargeAlert?.Invoke(dev);
            }
            else if (pct <= 92 || !dev.IsCharging)
            {
                _fullChargeNotified.Remove(dev.SlotKey);
            }
        }
    }

    private void ApplyOnlineReading(PeripheralDeviceState dev, HardwareReading reading)
    {
        dev.ModelName = reading.ModelName;
        bool fresh = !dev.IsConnected || !dev.BatteryPercent.HasValue;
        dev.IsConnected = true;
        dev.DonglePresent = reading.DonglePresent;
        dev.BatteryPercent = _stabilizer.Stabilize(dev.SlotKey, reading.BatteryPercent, reading.Source, _configStore.Config.EnableBatterySmoothing, fresh);
        dev.IsCharging = reading.IsCharging;
        dev.ConnectionType = reading.ConnectionType;
        dev.ProtocolSource = reading.Source;
        dev.LastUpdated = DateTime.Now;
    }

    public void RebuildVisibleDeviceLists()
    {
        var allVisible = CoreDevices.Concat(AutoDevices)
            .Where(d => !_configStore.IsSlotHidden(d.SlotKey))
            .ToList();

        // ManagedAllDevices: shown in the "任务栏与设备" manager page (online first, then dongle, then rest)
        var managed = allVisible
            .OrderByDescending(d => d.IsConnected)
            .ThenByDescending(d => d.DonglePresent)
            .ThenByDescending(d => d.IsActivated)
            .ToList();
        SyncCollection(ManagedAllDevices, managed);

        var online = allVisible.Where(d => d.IsActivated && d.IsConnected).ToList();
        SyncCollection(OnlineDevices, online);

        var offline = _configStore.Config.ShowOfflineDevicesInMain
            ? allVisible
                .Where(d => !d.IsConnected || !d.IsActivated)
                .OrderByDescending(d => d.IsActivated)
                .ThenByDescending(d => d.DonglePresent)
                .ThenByDescending(d => d.TodayUsageSeconds > 0)
                .ToList()
            : new List<PeripheralDeviceState>();
        SyncCollection(OfflineDevices, offline);

        SyncCollection(VisibleAllDevices, online.Concat(offline).ToList());

        // TaskbarDevices: strictly governed by in-app per-device activation & taskbar switches!
        bool hideOffline = _configStore.Config.HideOfflineInTaskbarBar;
        var taskbar = allVisible
            .Where(d => d.IsActivated && d.ShowInTaskbar && (!hideOffline || d.IsConnected))
            .OrderByDescending(d => d.IsConnected)
            .ThenBy(d => d.Category)
            .ToList();
        SyncCollection(TaskbarDevices, taskbar);
    }

    private static void SyncCollection(ObservableCollection<PeripheralDeviceState> target, List<PeripheralDeviceState> desired)
    {
        for (int i = target.Count - 1; i >= 0; i--)
            if (!desired.Contains(target[i])) target.RemoveAt(i);

        for (int i = 0; i < desired.Count; i++)
        {
            if (i >= target.Count || target[i] != desired[i])
            {
                int idx = target.IndexOf(desired[i]);
                if (idx >= 0) target.Move(idx, i);
                else target.Insert(i, desired[i]);
            }
        }
    }

    private static bool IsCoreKey(string key) => key is
        "razer_mouse" or "rog_headset" or "atk_headset" or "atk_mouse" or "rog_mouse" or
        "sony_h9ii" or "atk_keyboard" or "rog_keyboard" or "razer_headset" or "razer_keyboard" or "moondrop_gm01pro";

    private static void RunOnUi(Action action)
    {
        var app = Application.Current;
        if (app == null) return;
        if (app.Dispatcher.CheckAccess()) action();
        else app.Dispatcher.BeginInvoke(action);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { DeviceList.Local.Changed -= OnHidDeviceListChanged; } catch { }
        _hotplugDebounceTimer?.Dispose();
        _hardwareTimer?.Dispose();
        _fastUsageTimer?.Dispose();
        _usageMonitor.Dispose();
        _configStore.SaveUsageStats(force: true);
        _pollGate.Dispose();
    }
}
