using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace WirelessGearHub.Models;

public sealed class PeripheralDeviceState : INotifyPropertyChanged
{
    private string _displayName = string.Empty;
    private string _modelName = string.Empty;
    private string? _customAlias;
    private bool _isConnected;
    private bool _donglePresent;
    private int? _batteryPercent;
    private bool _isCharging;
    private ConnectionType _connectionType;
    private DeviceUsageState _usageState;
    private string _usageDetailText = "未连接";
    private string _driverName = string.Empty;
    private string _driverTarget = string.Empty;
    private double _audioPeakLevel;
    private bool _isDefaultAudio;
    private int _todayUsageSeconds;
    private string _protocolSource = string.Empty;
    private DateTime _lastUpdated = DateTime.MinValue;
    private bool _isSelected;
    private string? _brandNameOverride;
    private bool _isActivated = true;
    private bool _showInTaskbar = true;

    public string SlotKey { get; init; } = string.Empty;
    public bool IsCoreSlot { get; init; } = true;
    public DeviceBrand Brand { get; init; }
    public DeviceCategory Category { get; init; }

    public bool IsActivated
    {
        get => _isActivated;
        set
        {
            if (SetField(ref _isActivated, value))
            {
                OnPropertyChanged(nameof(CardOpacity));
                OnPropertyChanged(nameof(ActivationBadgeText));
            }
        }
    }

    public bool ShowInTaskbar
    {
        get => _showInTaskbar;
        set => SetField(ref _showInTaskbar, value);
    }

    public string ActivationBadgeText => IsActivated ? "已激活" : "已停用";

    public string? BrandNameOverride
    {
        get => _brandNameOverride;
        set
        {
            if (SetField(ref _brandNameOverride, value))
                OnPropertyChanged(nameof(BrandLabel));
        }
    }

    public bool IsSelected
    {
        get => _isSelected;
        set => SetField(ref _isSelected, value);
    }

    public string DisplayName
    {
        get => _displayName;
        set
        {
            if (SetField(ref _displayName, value))
                OnPropertyChanged(nameof(TitleText));
        }
    }

    public string ModelName
    {
        get => _modelName;
        set
        {
            if (SetField(ref _modelName, value))
            {
                OnPropertyChanged(nameof(TitleText));
                OnPropertyChanged(nameof(DriverTooltip));
            }
        }
    }

    public string? CustomAlias
    {
        get => _customAlias;
        set
        {
            if (SetField(ref _customAlias, value))
            {
                OnPropertyChanged(nameof(TitleText));
                OnPropertyChanged(nameof(DriverTooltip));
            }
        }
    }

    public string TitleText =>
        !string.IsNullOrWhiteSpace(CustomAlias) ? CustomAlias :
        !string.IsNullOrWhiteSpace(ModelName) ? ModelName : DisplayName;

    public bool IsConnected
    {
        get => _isConnected;
        set
        {
            if (SetField(ref _isConnected, value))
            {
                OnPropertyChanged(nameof(CardOpacity));
                OnPropertyChanged(nameof(BatteryDisplayText));
                OnPropertyChanged(nameof(TaskbarBatteryText));
                OnPropertyChanged(nameof(BatteryAccentColor));
                OnPropertyChanged(nameof(ConnectionBadgeText));
                OnPropertyChanged(nameof(StatusDotColor));
                OnPropertyChanged(nameof(UsageStateBadgeText));
                OnPropertyChanged(nameof(ShowAudioMeter));
            }
        }
    }

    public bool DonglePresent
    {
        get => _donglePresent;
        set
        {
            if (SetField(ref _donglePresent, value))
            {
                OnPropertyChanged(nameof(CardOpacity));
                OnPropertyChanged(nameof(BatteryDisplayText));
                OnPropertyChanged(nameof(TaskbarBatteryText));
                OnPropertyChanged(nameof(BatteryAccentColor));
                OnPropertyChanged(nameof(ConnectionBadgeText));
                OnPropertyChanged(nameof(UsageStateBadgeText));
            }
        }
    }

    public int? BatteryPercent
    {
        get => _batteryPercent;
        set
        {
            if (SetField(ref _batteryPercent, value))
            {
                OnPropertyChanged(nameof(BatteryDisplayText));
                OnPropertyChanged(nameof(TaskbarBatteryText));
                OnPropertyChanged(nameof(BatteryBarValue));
                OnPropertyChanged(nameof(BatteryBarWidthRatio));
                OnPropertyChanged(nameof(BatteryAccentColor));
                OnPropertyChanged(nameof(HasBatteryValue));
            }
        }
    }

    public bool HasBatteryValue => BatteryPercent.HasValue && BatteryPercent.Value >= 0;

    public bool IsCharging
    {
        get => _isCharging;
        set
        {
            if (SetField(ref _isCharging, value))
            {
                OnPropertyChanged(nameof(BatteryDisplayText));
                OnPropertyChanged(nameof(TaskbarBatteryText));
                OnPropertyChanged(nameof(BatteryAccentColor));
                OnPropertyChanged(nameof(StatusDotColor));
            }
        }
    }

    public ConnectionType ConnectionType
    {
        get => _connectionType;
        set
        {
            if (SetField(ref _connectionType, value))
                OnPropertyChanged(nameof(ConnectionBadgeText));
        }
    }

    public DeviceUsageState UsageState
    {
        get => _usageState;
        set
        {
            if (SetField(ref _usageState, value))
            {
                OnPropertyChanged(nameof(StatusDotColor));
                OnPropertyChanged(nameof(UsageStateBadgeText));
            }
        }
    }

    public string UsageDetailText
    {
        get => _usageDetailText;
        set => SetField(ref _usageDetailText, value);
    }

    public string DriverName
    {
        get => _driverName;
        set
        {
            if (SetField(ref _driverName, value))
                OnPropertyChanged(nameof(DriverTooltip));
        }
    }

    public string DriverTarget
    {
        get => _driverTarget;
        set => SetField(ref _driverTarget, value);
    }

    public double AudioPeakLevel
    {
        get => _audioPeakLevel;
        set
        {
            if (SetField(ref _audioPeakLevel, value))
                OnPropertyChanged(nameof(ShowAudioMeter));
        }
    }

    public bool ShowAudioMeter => Category == DeviceCategory.Headset && IsConnected && AudioPeakLevel > 0.005;

    public bool IsDefaultAudio
    {
        get => _isDefaultAudio;
        set => SetField(ref _isDefaultAudio, value);
    }

    public int TodayUsageSeconds
    {
        get => _todayUsageSeconds;
        set
        {
            if (SetField(ref _todayUsageSeconds, value))
                OnPropertyChanged(nameof(TodayUsageFormatted));
        }
    }

    public string TodayUsageFormatted
    {
        get
        {
            if (TodayUsageSeconds <= 0) return "0 分钟";
            if (TodayUsageSeconds < 60) return "< 1 分钟";
            var ts = TimeSpan.FromSeconds(TodayUsageSeconds);
            return ts.TotalHours >= 1.0 ? $"{(int)ts.TotalHours} 小时 {ts.Minutes} 分" : $"{ts.Minutes} 分钟";
        }
    }

    public string ProtocolSource
    {
        get => _protocolSource;
        set => SetField(ref _protocolSource, value);
    }

    public DateTime LastUpdated
    {
        get => _lastUpdated;
        set => SetField(ref _lastUpdated, value);
    }

    public double CardOpacity =>
        !IsActivated ? 0.45 :
        IsConnected ? 1.0 :
        DonglePresent ? 0.80 : 0.62;

    public string BrandLabel =>
        !string.IsNullOrWhiteSpace(_brandNameOverride) ? _brandNameOverride :
        Brand switch
        {
            DeviceBrand.ROG => "ROG",
            DeviceBrand.Razer => "RAZER",
            DeviceBrand.ATK => "ATK",
            DeviceBrand.Logitech => "Logitech",
            DeviceBrand.Sony => "SONY",
            DeviceBrand.Moondrop => "水月雨",
            _ => "无线"
        };

    public string CategoryLabel => Category switch
    {
        DeviceCategory.Headset => "无线耳机",
        DeviceCategory.Mouse => "无线鼠标",
        DeviceCategory.Keyboard => "无线键盘",
        DeviceCategory.Gamepad => "无线手柄",
        _ => "无线外设"
    };

    public string DriverTooltip =>
        $"{BrandLabel} · {CategoryLabel}\n{TitleText}\n电量：{BatteryDisplayText} ({ConnectionBadgeText})\n状态：{UsageDetailText}\n左键打开快捷面板 · 右键启动驱动 ({DriverName})";

    public string BatteryDisplayText
    {
        get
        {
            if (!IsConnected && !HasBatteryValue) return DonglePresent ? "休眠" : "--";
            if (!HasBatteryValue) return IsCharging ? "充电中" : "在线";
            return IsCharging ? $"{BatteryPercent}% ⚡" : $"{BatteryPercent}%";
        }
    }

    public string TaskbarBatteryText
    {
        get
        {
            if (!IsConnected && !HasBatteryValue) return DonglePresent ? "休眠" : "--";
            if (!HasBatteryValue) return IsCharging ? "⚡" : "在线";
            return IsCharging ? $"{BatteryPercent}%" : $"{BatteryPercent}%";
        }
    }

    public double BatteryBarValue => HasBatteryValue ? Math.Clamp(BatteryPercent!.Value, 0, 100) : (IsConnected ? 100 : 0);
    public double BatteryBarWidthRatio => BatteryBarValue / 100.0;

    public string BatteryAccentColor
    {
        get
        {
            if (IsCharging && IsConnected) return "#60CDFF";
            if (!HasBatteryValue)
            {
                if (!IsConnected) return DonglePresent ? "#F59E0B" : "#6B7280";
                return "#60CDFF";
            }
            int v = BatteryPercent!.Value;
            if (v < 15) return "#FF6B7A";
            if (v < 30) return "#FF9F43";
            if (v < 60) return "#FCD34D";
            return "#6CCB5F";
        }
    }

    public string ConnectionBadgeText => ConnectionType switch
    {
        ConnectionType.OmniReceiver => "Omni 2.4G",
        ConnectionType.Wireless24G => "2.4G 无线",
        ConnectionType.Bluetooth => "蓝牙",
        ConnectionType.UsbWired => "USB 有线",
        _ => DonglePresent ? "接收器待机" : "未连接"
    };

    public string UsageStateBadgeText => UsageState switch
    {
        DeviceUsageState.ActiveInUse => "使用中",
        DeviceUsageState.Charging => "充电中",
        DeviceUsageState.ConnectedIdle => "已连接",
        DeviceUsageState.Sleeping => "休眠/待机",
        _ => "未连接"
    };

    public string StatusDotColor => UsageState switch
    {
        DeviceUsageState.ActiveInUse => "#6CCB5F",
        DeviceUsageState.Charging => "#60CDFF",
        DeviceUsageState.ConnectedIdle => "#60CDFF",
        DeviceUsageState.Sleeping => "#F59E0B",
        _ => "#6B7280"
    };

    public event PropertyChangedEventHandler? PropertyChanged;

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(name);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? name = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
