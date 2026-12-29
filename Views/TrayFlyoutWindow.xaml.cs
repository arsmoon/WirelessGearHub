using System;
using System.Linq;
using System.Windows;
using System.Windows.Forms;
using System.Windows.Interop;
using System.Windows.Media;
using WirelessGearHub.Models;
using WirelessGearHub.Services;

namespace WirelessGearHub.Views;

public partial class TrayFlyoutWindow : Window
{
    private readonly ConfigStore _configStore;
    private readonly PeripheralMonitorService _monitor;
    private readonly DriverLauncherService _driverLauncher;
    private DateTime _lastDeactivatedUtc = DateTime.MinValue;
    public DateTime LastHiddenUtc { get; private set; } = DateTime.UtcNow;

    public event Action<string?>? OpenMainRequested;
    public event Action? OpenSettingsRequested;
    public event Action<bool>? TaskbarBarToggled;
    public event Action? RefreshRequested;

    public TrayFlyoutWindow(ConfigStore configStore, PeripheralMonitorService monitor, DriverLauncherService driverLauncher)
    {
        InitializeComponent();
        _configStore = configStore;
        _monitor = monitor;
        _driverLauncher = driverLauncher;

        FlyoutDevicesList.ItemsSource = _monitor.OnlineDevices;
        SourceInitialized += (_, _) => ThemeService.ApplyWindowChrome(this, ThemeService.DWMSBT_TRANSIENTWINDOW);
        Deactivated += (_, _) =>
        {
            _lastDeactivatedUtc = DateTime.UtcNow;
            LastHiddenUtc = _lastDeactivatedUtc;
            Hide();
        };
        IsVisibleChanged += (_, _) =>
        {
            if (!IsVisible) LastHiddenUtc = DateTime.UtcNow;
        };
    }

    public void ToggleOrShow(string? focusSlotKey = null)
    {
        if (IsVisible)
        {
            Hide();
            return;
        }
        // Prevent immediately reopening when the user clicked the tray icon to dismiss it
        if ((DateTime.UtcNow - _lastDeactivatedUtc).TotalMilliseconds < 220)
            return;

        RefreshContent();
        PositionNearTaskbar();
        Show();
        ThemeService.ApplyWindowChrome(this, ThemeService.DWMSBT_TRANSIENTWINDOW);
        Activate();
    }

    public void RefreshContent()
    {
        int online = _monitor.OnlineDevices.Count;
        int taskbarCount = _monitor.TaskbarDevices.Count;
        FlyoutSubtitle.Text = online > 0
            ? $"{online} 台设备在线 · {taskbarCount} 台在任务栏显示"
            : "暂无在线无线外设";
        EmptyHint.Visibility = online == 0 ? Visibility.Visible : Visibility.Collapsed;
        FlyoutTaskbarBarToggle.IsChecked = _configStore.Config.EnableTaskbarDeviceBar;
    }

    private void PositionNearTaskbar()
    {
        UpdateLayout();
        var screen = Screen.FromPoint(System.Windows.Forms.Cursor.Position);
        var wa = screen.WorkingArea;
        double scaleX = 1.0, scaleY = 1.0;
        var src = PresentationSource.FromVisual(this);
        if (src?.CompositionTarget != null)
        {
            scaleX = src.CompositionTarget.TransformToDevice.M11;
            scaleY = src.CompositionTarget.TransformToDevice.M22;
        }
        else
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            scaleX = dpi.DpiScaleX;
            scaleY = dpi.DpiScaleY;
        }

        double estHeight = ActualHeight > 40 ? ActualHeight : Math.Min(460, 145 + Math.Max(1, _monitor.OnlineDevices.Count) * 86);
        Left = wa.Right / scaleX - Width - 12;
        Top = wa.Bottom / scaleY - estHeight - 12;
    }

    private void Refresh_Click(object sender, RoutedEventArgs e)
    {
        RefreshRequested?.Invoke();
        FlyoutSubtitle.Text = "正在刷新设备电量...";
    }

    private void OpenSettings_Click(object sender, RoutedEventArgs e)
    {
        Hide();
        OpenSettingsRequested?.Invoke();
    }

    private void OpenMain_Click(object sender, RoutedEventArgs e)
    {
        Hide();
        OpenMainRequested?.Invoke(null);
    }

    private void FlyoutTaskbarBarToggle_Click(object sender, RoutedEventArgs e)
    {
        bool enabled = FlyoutTaskbarBarToggle.IsChecked == true;
        TaskbarBarToggled?.Invoke(enabled);
    }

    private void LaunchDriver_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: PeripheralDeviceState dev })
        {
            _driverLauncher.LaunchForDevice(dev);
            Hide();
        }
    }
}
