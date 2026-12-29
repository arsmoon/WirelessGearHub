using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Forms;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using HidSharp;
using WirelessGearHub.Models;
using WirelessGearHub.Services;
using WirelessGearHub.Services.Backends;

namespace WirelessGearHub.Views;

public partial class MainWindow : Window
{
    private const int SW_SHOW = 5;

    private readonly ConfigStore _configStore;
    private readonly PeripheralMonitorService _monitor;
    private readonly DriverLauncherService _driverLauncher;
    private readonly TrayIconManager _trayManager;
    private readonly TaskbarDeviceBarWindow _taskbarBar;
    private readonly DispatcherTimer _toastTimer;

    private bool _isInitializingSettings;
    private string? _pendingToastUrl;
    private PeripheralDeviceState? _promptDevice;
    private bool _promptIsDriverMode;

    private HashSet<(int Vid, int Pid)>? _plugSnapshot;
    private List<RawReportSample> _firstSamples = new();
    private List<BatteryByteCandidate> _currentCandidates = new();

    [DllImport("user32.dll")] private static extern bool ShowWindow(nint hWnd, int nCmdShow);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint hWnd);
    [DllImport("user32.dll")] private static extern bool BringWindowToTop(nint hWnd);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hWnd, out uint lpdwProcessId);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();

    public MainWindow(
        ConfigStore configStore,
        PeripheralMonitorService monitor,
        DriverLauncherService driverLauncher,
        TrayIconManager trayManager,
        TaskbarDeviceBarWindow taskbarBar)
    {
        InitializeComponent();
        _configStore = configStore;
        _monitor = monitor;
        _driverLauncher = driverLauncher;
        _trayManager = trayManager;
        _taskbarBar = taskbarBar;

        OnlineDevicesGrid.ItemsSource = _monitor.OnlineDevices;
        OfflineDevicesGrid.ItemsSource = _monitor.OfflineDevices;
        ExtraDevicesGrid.ItemsSource = _monitor.ExtraDevices;
        UsageList.ItemsSource = _monitor.VisibleAllDevices;
        ManagedDevicesList.ItemsSource = _monitor.ManagedAllDevices;
        DashboardShowOfflineCheck.IsChecked = _configStore.Config.ShowOfflineDevicesInMain;

        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4.2) };
        _toastTimer.Tick += (_, _) =>
        {
            _toastTimer.Stop();
            ToastBanner.Visibility = Visibility.Collapsed;
        };

        _monitor.DevicesUpdated += OnDevicesUpdated;
        Title = $"无线外设中心 {AppInfo.Version} - Wireless Gear Hub";
        AppVersionText.Text = AppInfo.Version;
        AboutVersionText.Text = $"{AppInfo.FullName} · Windows 11 Fluent Design 2";

        SourceInitialized += (_, _) => ThemeService.ApplyWindowChrome(this);
        Loaded += (_, _) => ThemeService.ApplyWindowChrome(this);
        IsVisibleChanged += (_, _) => _monitor.IsUiVisible = IsVisible;
        StateChanged += (_, _) =>
        {
            MaxRestoreBtn.Content = WindowState == WindowState.Maximized ? "\uE923" : "\uE922";
        };

        UpdateSummaryMetrics();
        LoadTaskbarSettingsIntoControls();
    }

    public void ShowAndFocus(string? focusSlotKey = null, bool openSettings = false, bool openTaskbarManager = false)
    {
        if (openSettings)
        {
            NavSettings.IsChecked = true;
            LoadSettingsIntoControls();
        }
        else if (openTaskbarManager)
        {
            NavTaskbar.IsChecked = true;
            LoadTaskbarSettingsIntoControls();
        }
        else
        {
            NavDashboard.IsChecked = true;
        }

        foreach (var dev in _monitor.AllDevices)
            dev.IsSelected = !string.IsNullOrWhiteSpace(focusSlotKey) && dev.SlotKey.Equals(focusSlotKey, StringComparison.OrdinalIgnoreCase);

        UpdateSummaryMetrics();
        CenterOnCursorScreen();
        WindowState = WindowState.Normal;
        Visibility = Visibility.Visible;
        Show();
        nint hwnd = new WindowInteropHelper(this).EnsureHandle();
        ThemeService.ApplyWindowChrome(this);
        ShowWindow(hwnd, SW_SHOW);
        ForceForeground(hwnd);
        Activate();
        Focus();
        _ = _monitor.PollNowAsync();
    }

    public void SyncExternalConfigChanges()
    {
        if (!IsVisible) return;
        Dispatcher.BeginInvoke(() =>
        {
            LoadTaskbarSettingsIntoControls();
            LoadSettingsIntoControls();
            UpdateSummaryMetrics();
        });
    }

    private void CenterOnCursorScreen()
    {
        try
        {
            var wa = Screen.FromPoint(System.Windows.Forms.Cursor.Position).WorkingArea;
            var dpi = VisualTreeHelper.GetDpi(this);
            double w = ActualWidth > 0 ? ActualWidth : Width;
            double h = ActualHeight > 0 ? ActualHeight : Height;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = wa.Left / dpi.DpiScaleX + Math.Max(0, (wa.Width / dpi.DpiScaleX - w) / 2.0);
            Top = wa.Top / dpi.DpiScaleY + Math.Max(0, (wa.Height / dpi.DpiScaleY - h) / 2.0);
        }
        catch { WindowStartupLocation = WindowStartupLocation.CenterScreen; }
    }

    private static void ForceForeground(nint hwnd)
    {
        try
        {
            nint fg = GetForegroundWindow();
            uint curTid = GetCurrentThreadId();
            uint fgTid = fg != IntPtr.Zero ? GetWindowThreadProcessId(fg, out _) : 0;
            if (fgTid != 0 && fgTid != curTid)
            {
                AttachThreadInput(curTid, fgTid, true);
                BringWindowToTop(hwnd);
                SetForegroundWindow(hwnd);
                AttachThreadInput(curTid, fgTid, false);
            }
            else
            {
                BringWindowToTop(hwnd);
                SetForegroundWindow(hwnd);
            }
        }
        catch { }
    }

    public void ForceClose()
    {
        Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        _toastTimer.Stop();
        _monitor.IsUiVisible = false;
        _monitor.DevicesUpdated -= OnDevicesUpdated;
        base.OnClosing(e);
    }

    public void ShowToast(string message, string? actionUrl = null, string actionLabel = "前往官网")
    {
        ToastText.Text = message;
        _pendingToastUrl = actionUrl;
        ToastActionBtn.Content = actionLabel;
        ToastActionBtn.Visibility = string.IsNullOrWhiteSpace(actionUrl) ? Visibility.Collapsed : Visibility.Visible;
        ToastBanner.Visibility = Visibility.Visible;
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    private void OnDevicesUpdated()
    {
        // P2 FIX: Skip UI work when hidden in background tray
        if (!IsVisible) return;
        UpdateSummaryMetrics();
    }

    private void UpdateSummaryMetrics()
    {
        var active = _monitor.ActiveDevices;
        int onlineCount = _monitor.OnlineDevices.Count;
        int sleepingCount = active.Count(d => !d.IsConnected && d.DonglePresent);
        int taskbarCount = _monitor.TaskbarDevices.Count;

        KpiOnlineText.Text = $"{onlineCount} 台";
        KpiOnlineSubText.Text = sleepingCount > 0
            ? $"另有 {sleepingCount} 台接收器休眠待机"
            : (onlineCount > 0 ? "设备通信状态正常" : "等待无线外设唤醒连接");

        EmptyDevicesState.Visibility = onlineCount == 0 ? Visibility.Visible : Visibility.Collapsed;
        DashboardShowOfflineCheck.IsChecked = _configStore.Config.ShowOfflineDevicesInMain;

        var withBat = active.Where(d => d.IsConnected && d.HasBatteryValue).ToList();
        if (withBat.Count > 0)
        {
            var lowest = withBat.OrderBy(d => d.BatteryPercent!.Value).First();
            KpiBatteryText.Text = lowest.IsCharging ? $"{lowest.BatteryPercent}% ⚡" : $"{lowest.BatteryPercent}%";
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(lowest.BatteryAccentColor));
            brush.Freeze();
            KpiBatteryText.Foreground = brush;
            KpiBatterySubText.Text = $"{lowest.TitleText} · {lowest.ConnectionBadgeText}";
        }
        else
        {
            KpiBatteryText.Text = "--";
            KpiBatteryText.SetResourceReference(TextBlock.ForegroundProperty, "TextTertiaryBrush");
            KpiBatterySubText.Text = "等待连接支持电量回报的设备";
        }

        KpiTaskbarText.Text = _configStore.Config.EnableTaskbarDeviceBar ? $"{taskbarCount} 台" : "已关闭";
        int totalSec = active.Sum(d => d.TodayUsageSeconds);
        KpiUsageText.Text = $"今日累计使用 {FormatDuration(totalSec)}";

        OfflineDevicesSection.Visibility = _monitor.OfflineDevices.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        OfflineDevicesCountText.Text = $"{_monitor.OfflineDevices.Count} 台";
        ExtraDevicesSection.Visibility = _monitor.ExtraDevices.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        bool autoStart = AutoStartService.IsEnabled();
        SidebarAutoStartText.Text = autoStart ? "开机静默自启：已开启" : "开机静默自启：未开启";
        SidebarAutoStartDot.SetResourceReference(Shape.FillProperty, autoStart ? "SuccessBrush" : "WarningBrush");
        LastSyncText.Text = $"已同步 · {DateTime.Now:HH:mm:ss}";
    }

    private static string FormatDuration(int seconds)
    {
        if (seconds <= 0) return "0 分钟";
        if (seconds < 60) return "< 1 分钟";
        var ts = TimeSpan.FromSeconds(seconds);
        return ts.TotalHours >= 1.0 ? $"{(int)ts.TotalHours} 小时 {ts.Minutes} 分" : $"{ts.Minutes} 分钟";
    }

    private void NavTab_Checked(object sender, RoutedEventArgs e)
    {
        if (DashboardPage == null || TaskbarPage == null || UsagePage == null || SelfAdaptPage == null || SettingsPage == null)
            return;

        DashboardPage.Visibility = Visibility.Collapsed;
        TaskbarPage.Visibility = Visibility.Collapsed;
        UsagePage.Visibility = Visibility.Collapsed;
        SelfAdaptPage.Visibility = Visibility.Collapsed;
        SettingsPage.Visibility = Visibility.Collapsed;

        if (NavDashboard.IsChecked == true)
        {
            DashboardPage.Visibility = Visibility.Visible;
            PageTitleText.Text = "设备总览";
            UpdateSummaryMetrics();
        }
        else if (NavTaskbar.IsChecked == true)
        {
            TaskbarPage.Visibility = Visibility.Visible;
            PageTitleText.Text = "任务栏与设备管理";
            LoadTaskbarSettingsIntoControls();
        }
        else if (NavUsage.IsChecked == true)
        {
            UsagePage.Visibility = Visibility.Visible;
            PageTitleText.Text = "使用统计";
        }
        else if (NavSelfAdapt.IsChecked == true)
        {
            SelfAdaptPage.Visibility = Visibility.Visible;
            PageTitleText.Text = "硬件自适配";
            RefreshSelfAdaptView();
        }
        else if (NavSettings.IsChecked == true)
        {
            SettingsPage.Visibility = Visibility.Visible;
            PageTitleText.Text = "设置与驱动";
            LoadSettingsIntoControls();
        }
    }

    private void GoToTaskbarPage_Click(object sender, RoutedEventArgs e) => NavTaskbar.IsChecked = true;

    private void LoadTaskbarSettingsIntoControls()
    {
        _isInitializingSettings = true;
        try
        {
            TaskbarEnableToggle.IsChecked = _configStore.Config.EnableTaskbarDeviceBar;
            TaskbarCompactToggle.IsChecked = _configStore.Config.TaskbarBarCompactMode;
            TaskbarHideOfflineToggle.IsChecked = _configStore.Config.HideOfflineInTaskbarBar;
            TaskbarFullscreenHideToggle.IsChecked = _configStore.Config.AutoHideBarInFullscreen;
            TaskbarOffsetSlider.Value = Math.Clamp(_configStore.Config.TaskbarBarOffsetPx, 0, 160);
            TaskbarOffsetText.Text = $"{_configStore.Config.TaskbarBarOffsetPx} px";
        }
        finally { _isInitializingSettings = false; }
    }

    private void TaskbarSettingsChanged_Click(object sender, RoutedEventArgs e)
    {
        if (_isInitializingSettings) return;
        _configStore.Config.EnableTaskbarDeviceBar = TaskbarEnableToggle.IsChecked == true;
        _configStore.Config.TaskbarBarCompactMode = TaskbarCompactToggle.IsChecked == true;
        _configStore.Config.HideOfflineInTaskbarBar = TaskbarHideOfflineToggle.IsChecked == true;
        _configStore.Config.HideOfflineTrayIcons = _configStore.Config.HideOfflineInTaskbarBar;
        _configStore.Config.AutoHideBarInFullscreen = TaskbarFullscreenHideToggle.IsChecked == true;
        _configStore.SaveConfig();

        _monitor.RebuildVisibleDeviceLists();
        _trayManager.SyncTaskbarBarChecked(_configStore.Config.EnableTaskbarDeviceBar);
        _taskbarBar.RefreshPresentation();
        UpdateSummaryMetrics();
        ShowToast("已更新任务栏独立设备条设置");
    }

    private void TaskbarOffsetSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isInitializingSettings || TaskbarOffsetText == null) return;
        int px = (int)Math.Round(e.NewValue);
        TaskbarOffsetText.Text = $"{px} px";
        _configStore.Config.TaskbarBarOffsetPx = px;
        _configStore.SaveConfig();
        _taskbarBar.RefreshPresentation();
    }

    private void DeviceRow_ActivatedToggle_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.CheckBox { Tag: PeripheralDeviceState dev } chk)
        {
            bool next = chk.IsChecked == true;
            _monitor.SetDeviceActivated(dev.SlotKey, next);
            _taskbarBar.RefreshPresentation();
            UpdateSummaryMetrics();
            ShowToast(next ? $"已激活「{dev.TitleText}」" : $"已停用「{dev.TitleText}」（已从总览与任务栏移除）");
        }
    }

    private void DeviceRow_TaskbarToggle_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.CheckBox { Tag: PeripheralDeviceState dev } chk)
        {
            bool next = chk.IsChecked == true;
            _monitor.SetDeviceShowInTaskbar(dev.SlotKey, next);
            _taskbarBar.RefreshPresentation();
            UpdateSummaryMetrics();
            ShowToast(next ? $"「{dev.TitleText}」将在任务栏独立显示" : $"已将「{dev.TitleText}」从任务栏隐藏");
        }
    }

    private void LoadSettingsIntoControls()
    {
        _isInitializingSettings = true;
        try
        {
            SelectComboByTag(ThemeModeCombo, _configStore.Config.ThemeMode);
            AutoStartCheckBox.IsChecked = AutoStartService.IsEnabled();
            ShowOfflineMainCheckBox.IsChecked = _configStore.Config.ShowOfflineDevicesInMain;
            LowBatNotifyCheckBox.IsChecked = _configStore.Config.EnableLowBatteryNotification;
            SelectComboByTag(LowBatThresholdCombo, _configStore.Config.LowBatteryThreshold.ToString());
            FullChargeNotifyCheckBox.IsChecked = _configStore.Config.EnableFullChargeNotification;
            ShowExtraCheckBox.IsChecked = _configStore.Config.ShowExtraDetectedDevices;
            AutoDiscoveryCheckBox.IsChecked = _configStore.Config.EnableAutoDiscovery;
            BatterySmoothingCheckBox.IsChecked = _configStore.Config.EnableBatterySmoothing;
            SelectComboByTag(RefreshIntervalCombo, _configStore.Config.RefreshIntervalSeconds.ToString());

            int hidden = _configStore.HiddenSlotCount;
            RestoreHiddenBtn.Content = $"恢复已隐藏的设备 ({hidden})";
            RestoreHiddenBtn.IsEnabled = hidden > 0;

            RogDriverBox.Text = _configStore.Config.CustomDriverTargets.GetValueOrDefault("rog_mouse")
                                ?? _driverLauncher.ResolveDriverInfo("rog_mouse", DeviceBrand.ROG).ResolvedTarget;
            RazerDriverBox.Text = _configStore.Config.CustomDriverTargets.GetValueOrDefault("razer_mouse")
                                  ?? _driverLauncher.ResolveDriverInfo("razer_mouse", DeviceBrand.Razer).ResolvedTarget;
            AtkDriverBox.Text = _configStore.Config.CustomDriverTargets.GetValueOrDefault("atk_mouse")
                                ?? _driverLauncher.ResolveDriverInfo("atk_mouse", DeviceBrand.ATK).ResolvedTarget;
            SonyDriverBox.Text = _configStore.Config.CustomDriverTargets.GetValueOrDefault("sony_h9ii")
                                 ?? _driverLauncher.ResolveDriverInfo("sony_h9ii", DeviceBrand.Sony).ResolvedTarget;
            MoondropDriverBox.Text = _configStore.Config.CustomDriverTargets.GetValueOrDefault("moondrop_gm01pro")
                                     ?? _driverLauncher.ResolveDriverInfo("moondrop_gm01pro", DeviceBrand.Moondrop).ResolvedTarget;
        }
        finally { _isInitializingSettings = false; }
    }

    private static void SelectComboByTag(System.Windows.Controls.ComboBox combo, string tag)
    {
        foreach (ComboBoxItem item in (IEnumerable)combo.Items)
        {
            if (string.Equals(item.Tag?.ToString(), tag, StringComparison.OrdinalIgnoreCase))
            {
                combo.SelectedItem = item;
                return;
            }
        }
        if (combo.Items.Count > 0 && combo.SelectedItem == null) combo.SelectedIndex = 0;
    }

    private void DeviceIconButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: PeripheralDeviceState dev }) LaunchDeviceDriver(dev);
    }

    private void CardMoreButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement fe) return;
        for (DependencyObject? p = VisualTreeHelper.GetParent(fe); p != null; p = VisualTreeHelper.GetParent(p))
        {
            if (p is Border { ContextMenu: not null } b)
            {
                b.ContextMenu.PlacementTarget = fe;
                b.ContextMenu.IsOpen = true;
                break;
            }
        }
    }

    private static PeripheralDeviceState? GetDeviceFromMenuItem(object sender)
    {
        if (sender is MenuItem { Parent: ContextMenu { PlacementTarget: FrameworkElement fe } })
            return fe.Tag as PeripheralDeviceState ?? fe.DataContext as PeripheralDeviceState;
        return null;
    }

    private void CardMenu_LaunchDriver_Click(object sender, RoutedEventArgs e)
    {
        var dev = GetDeviceFromMenuItem(sender);
        if (dev != null) LaunchDeviceDriver(dev);
    }

    private void CardMenu_ToggleTaskbar_Click(object sender, RoutedEventArgs e)
    {
        var dev = GetDeviceFromMenuItem(sender);
        if (dev == null) return;
        bool next = !dev.ShowInTaskbar;
        _monitor.SetDeviceShowInTaskbar(dev.SlotKey, next);
        _taskbarBar.RefreshPresentation();
        UpdateSummaryMetrics();
        ShowToast(next ? $"已将「{dev.TitleText}」加入任务栏显示" : $"已将「{dev.TitleText}」从任务栏隐藏");
    }

    private void CardMenu_ToggleActivated_Click(object sender, RoutedEventArgs e)
    {
        var dev = GetDeviceFromMenuItem(sender);
        if (dev == null) return;
        bool next = !dev.IsActivated;
        _monitor.SetDeviceActivated(dev.SlotKey, next);
        _taskbarBar.RefreshPresentation();
        UpdateSummaryMetrics();
        ShowToast(next ? $"已激活「{dev.TitleText}」" : $"已停用「{dev.TitleText}」");
    }

    private void CardMenu_RenameAlias_Click(object sender, RoutedEventArgs e)
    {
        var dev = GetDeviceFromMenuItem(sender);
        if (dev == null) return;
        _promptDevice = dev;
        _promptIsDriverMode = false;
        PromptTitleText.Text = $"重命名设备：{dev.ModelName}";
        PromptSubtitleText.Text = "输入自定义显示名称（留空则恢复硬件默认型号名）";
        PromptBrowseBtn.Visibility = Visibility.Collapsed;
        PromptInputBox.Text = _configStore.GetDeviceAlias(dev.SlotKey) ?? dev.TitleText;
        InlinePromptOverlay.Visibility = Visibility.Visible;
        PromptInputBox.Focus();
        PromptInputBox.SelectAll();
    }

    private void CardMenu_CustomDriver_Click(object sender, RoutedEventArgs e)
    {
        var dev = GetDeviceFromMenuItem(sender);
        if (dev == null) return;
        _promptDevice = dev;
        _promptIsDriverMode = true;
        PromptTitleText.Text = $"自定义驱动：{dev.TitleText}";
        PromptSubtitleText.Text = "输入驱动程序 .exe 路径或网页驱动 URL（留空恢复自动检测）";
        PromptBrowseBtn.Visibility = Visibility.Visible;
        PromptInputBox.Text = _configStore.Config.CustomDriverTargets.GetValueOrDefault(dev.SlotKey) ?? dev.DriverTarget;
        InlinePromptOverlay.Visibility = Visibility.Visible;
        PromptInputBox.Focus();
        PromptInputBox.SelectAll();
    }

    private void CardMenu_HideDevice_Click(object sender, RoutedEventArgs e)
    {
        var dev = GetDeviceFromMenuItem(sender);
        if (dev == null) return;
        _configStore.HideSlot(dev.SlotKey);
        _monitor.RebuildVisibleDeviceLists();
        _trayManager.UpdateStatus(_monitor.AllDevices);
        _taskbarBar.RefreshPresentation();
        UpdateSummaryMetrics();
        ShowToast($"已隐藏「{dev.TitleText}」，可在「设置与驱动」中恢复");
    }

    private void PromptBrowseBtn_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "选择驱动程序 (.exe / .lnk)",
            Filter = "应用程序 (*.exe;*.lnk)|*.exe;*.lnk|所有文件 (*.*)|*.*"
        };
        if (dlg.ShowDialog(this) == true) PromptInputBox.Text = dlg.FileName;
    }

    private void PromptCancelBtn_Click(object sender, RoutedEventArgs e)
    {
        InlinePromptOverlay.Visibility = Visibility.Collapsed;
        _promptDevice = null;
    }

    private void PromptConfirmBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_promptDevice != null)
        {
            string val = PromptInputBox.Text?.Trim() ?? string.Empty;
            if (_promptIsDriverMode)
            {
                SetCustomOrRemove(_promptDevice.SlotKey, val);
                _configStore.SaveConfig();
                _monitor.RefreshDriverMetadata(invalidateCache: true);
                ShowToast($"已更新「{_promptDevice.TitleText}」的驱动目标");
            }
            else
            {
                _configStore.SetDeviceAlias(_promptDevice.SlotKey, val);
                _promptDevice.CustomAlias = string.IsNullOrWhiteSpace(val) ? null : val;
                _trayManager.UpdateStatus(_monitor.AllDevices);
                ShowToast(string.IsNullOrWhiteSpace(val) ? "已恢复默认设备名称" : $"已重命名为「{val}」");
            }
        }
        InlinePromptOverlay.Visibility = Visibility.Collapsed;
        _promptDevice = null;
    }

    private void TestDriverBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string slotKey })
        {
            SaveDriversFromBoxes(showToast: false);
            var dev = _monitor.AllDevices.FirstOrDefault(d => d.SlotKey == slotKey);
            if (dev != null) LaunchDeviceDriver(dev);
        }
    }

    private void LaunchDeviceDriver(PeripheralDeviceState dev)
    {
        var res = _driverLauncher.LaunchForDevice(dev);
        if (res.Success) ShowToast(res.Message);
        else if (res.NotInstalled) ShowToast(res.Message, res.DownloadUrl, "下载驱动");
        else ShowToast(res.Message);
    }

    private void RefreshBtn_Click(object sender, RoutedEventArgs e)
    {
        ShowToast("正在刷新所有无线外设电量与状态...");
        _ = _monitor.PollNowAsync();
    }

    private void ReprobeBtn_Click(object sender, RoutedEventArgs e)
    {
        _monitor.ResetProbeCaches();
        ShowToast("已清除探测缓存，正在重新扫描全部设备...");
        _ = _monitor.PollNowAsync();
    }

    private void MaxRestore_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void HideToTray_Click(object sender, RoutedEventArgs e) => Close();

    private void ExitApp_Click(object sender, RoutedEventArgs e)
    {
        _taskbarBar.DisposeAndClose();
        System.Windows.Application.Current.Shutdown();
    }

    private void ThemeModeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializingSettings || ThemeModeCombo.SelectedItem is not ComboBoxItem { Tag: string mode } item) return;
        _configStore.Config.ThemeMode = mode;
        _configStore.SaveConfig();
        ThemeService.ApplyMode(mode);
        ShowToast($"已切换主题：{item.Content}");
    }

    private void AutoStartCheckBox_Click(object sender, RoutedEventArgs e)
    {
        if (_isInitializingSettings) return;
        bool on = AutoStartCheckBox.IsChecked == true;
        bool ok = AutoStartService.SetEnabled(on);
        _configStore.Config.AutoStartEnabled = on;
        _configStore.SaveConfig();
        _trayManager.SyncAutoStartChecked(AutoStartService.IsEnabled(forceRefresh: true));
        UpdateSummaryMetrics();
        ShowToast(!ok ? "修改开机自启动失败" : (on ? "已开启开机静默自启动" : "已关闭开机自启动"));
    }

    private void ShowOfflineInMain_Click(object sender, RoutedEventArgs e) =>
        ApplyShowOfflineInMain(DashboardShowOfflineCheck.IsChecked == true);

    private void ShowOfflineMainSettingsCheckBox_Click(object sender, RoutedEventArgs e)
    {
        if (!_isInitializingSettings) ApplyShowOfflineInMain(ShowOfflineMainCheckBox.IsChecked == true);
    }

    private void ApplyShowOfflineInMain(bool show)
    {
        _configStore.Config.ShowOfflineDevicesInMain = show;
        _configStore.SaveConfig();
        DashboardShowOfflineCheck.IsChecked = show;
        ShowOfflineMainCheckBox.IsChecked = show;
        _monitor.RebuildVisibleDeviceLists();
        UpdateSummaryMetrics();
    }

    private void LowBatNotifyCheckBox_Click(object sender, RoutedEventArgs e)
    {
        if (_isInitializingSettings) return;
        _configStore.Config.EnableLowBatteryNotification = LowBatNotifyCheckBox.IsChecked == true;
        _configStore.SaveConfig();
    }

    private void LowBatThresholdCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializingSettings || LowBatThresholdCombo.SelectedItem is not ComboBoxItem { Tag: string s } || !int.TryParse(s, out int val)) return;
        _configStore.Config.LowBatteryThreshold = val;
        _configStore.SaveConfig();
        ShowToast($"低电量提醒阈值已设为 ≤ {val}%");
    }

    private void FullChargeNotifyCheckBox_Click(object sender, RoutedEventArgs e)
    {
        if (_isInitializingSettings) return;
        _configStore.Config.EnableFullChargeNotification = FullChargeNotifyCheckBox.IsChecked == true;
        _configStore.SaveConfig();
    }

    private void ShowExtraCheckBox_Click(object sender, RoutedEventArgs e)
    {
        if (_isInitializingSettings) return;
        _configStore.Config.ShowExtraDetectedDevices = ShowExtraCheckBox.IsChecked == true;
        _configStore.SaveConfig();
        _ = _monitor.PollNowAsync();
    }

    private void AutoDiscoveryCheckBox_Click(object sender, RoutedEventArgs e)
    {
        if (_isInitializingSettings) return;
        _configStore.Config.EnableAutoDiscovery = AutoDiscoveryCheckBox.IsChecked == true;
        _configStore.SaveConfig();
        _ = _monitor.PollNowAsync();
    }

    private void BatterySmoothingCheckBox_Click(object sender, RoutedEventArgs e)
    {
        if (_isInitializingSettings) return;
        _configStore.Config.EnableBatterySmoothing = BatterySmoothingCheckBox.IsChecked == true;
        _configStore.SaveConfig();
    }

    private void RefreshIntervalCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializingSettings || RefreshIntervalCombo.SelectedItem is not ComboBoxItem { Tag: string s } || !int.TryParse(s, out int sec)) return;
        _configStore.Config.RefreshIntervalSeconds = sec;
        _configStore.SaveConfig();
        _monitor.UpdateRefreshInterval(sec);
        ShowToast($"轮询间隔已设为每 {sec} 秒");
    }

    private void RestoreHiddenBtn_Click(object sender, RoutedEventArgs e)
    {
        _configStore.RestoreAllHiddenSlots();
        _monitor.RebuildVisibleDeviceLists();
        _trayManager.UpdateStatus(_monitor.AllDevices);
        _taskbarBar.RefreshPresentation();
        LoadSettingsIntoControls();
        UpdateSummaryMetrics();
        ShowToast("已恢复全部被隐藏的设备槽位");
    }

    private void OpenProtocolsJsonBtn_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo { FileName = "notepad.exe", Arguments = $"\"{_monitor.CustomProtocolsPath}\"", UseShellExecute = true });
        }
        catch (Exception ex) { ShowToast("打开失败：" + ex.Message); }
    }

    private void ExportDiagnosticsBtn_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var sb = new StringBuilder();
            sb.AppendLine($"=== {AppInfo.FullName} 硬件诊断报告 ({DateTime.Now:yyyy-MM-dd HH:mm:ss}) ===");
            sb.AppendLine($"自定义协议规则数: {_monitor.CustomProtocolRuleCount} ({_monitor.CustomProtocolsPath})");
            sb.AppendLine("\n[核心设备槽位]");
            foreach (var d in _monitor.CoreDevices)
                sb.AppendLine($"- {d.SlotKey} | {d.TitleText} | Act={d.IsActivated} | Bar={d.ShowInTaskbar} | Conn={d.IsConnected} | Bat={d.BatteryPercent?.ToString() ?? "null"} | Src={d.ProtocolSource}");
            sb.AppendLine("\n[动态发现设备]");
            foreach (var d in _monitor.AutoDevices)
                sb.AppendLine($"- {d.SlotKey} | {d.TitleText} | Act={d.IsActivated} | Bar={d.ShowInTaskbar} | Conn={d.IsConnected} | Bat={d.BatteryPercent?.ToString() ?? "null"} | Src={d.ProtocolSource}");
            sb.Append(LogitechHidppBackend.DumpDiagnostics());
            sb.Append(GamepadBackend.DumpFlydigiDiagnostics());

            string path = System.IO.Path.Combine(_configStore.AppDataDir, "hid_diagnostics.txt");
            File.WriteAllText(path, sb.ToString());
            Process.Start(new ProcessStartInfo { FileName = "notepad.exe", Arguments = $"\"{path}\"", UseShellExecute = true });
            ShowToast("已生成并打开硬件诊断日志");
        }
        catch (Exception ex) { ShowToast("导出诊断失败：" + ex.Message); }
    }

    private void BrowseDriverBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string tag }) return;
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "选择外设驱动程序 (.exe / .lnk)",
            Filter = "应用程序 (*.exe;*.lnk)|*.exe;*.lnk|所有文件 (*.*)|*.*"
        };
        if (dlg.ShowDialog(this) != true) return;
        switch (tag)
        {
            case "rog_all": RogDriverBox.Text = dlg.FileName; break;
            case "razer_all": RazerDriverBox.Text = dlg.FileName; break;
            case "atk_all": AtkDriverBox.Text = dlg.FileName; break;
            case "sony_h9ii": SonyDriverBox.Text = dlg.FileName; break;
            case "moondrop_gm01pro": MoondropDriverBox.Text = dlg.FileName; break;
        }
    }

    private void SaveDriversBtn_Click(object sender, RoutedEventArgs e) => SaveDriversFromBoxes(showToast: true);

    private void SaveDriversFromBoxes(bool showToast)
    {
        SetCustomOrRemove("rog_headset", RogDriverBox.Text);
        SetCustomOrRemove("rog_mouse", RogDriverBox.Text);
        SetCustomOrRemove("rog_keyboard", RogDriverBox.Text);
        SetCustomOrRemove("razer_headset", RazerDriverBox.Text);
        SetCustomOrRemove("razer_mouse", RazerDriverBox.Text);
        SetCustomOrRemove("razer_keyboard", RazerDriverBox.Text);
        SetCustomOrRemove("atk_mouse", AtkDriverBox.Text);
        SetCustomOrRemove("atk_keyboard", AtkDriverBox.Text);
        SetCustomOrRemove("atk_headset", AtkDriverBox.Text);
        SetCustomOrRemove("sony_h9ii", SonyDriverBox.Text);
        SetCustomOrRemove("moondrop_gm01pro", MoondropDriverBox.Text);
        _configStore.SaveConfig();
        _monitor.RefreshDriverMetadata(invalidateCache: true);
        if (showToast) ShowToast("驱动配置已保存");
    }

    private void ResetDriversBtn_Click(object sender, RoutedEventArgs e)
    {
        _configStore.Config.CustomDriverTargets.Clear();
        _configStore.SaveConfig();
        _monitor.RefreshDriverMetadata(invalidateCache: true);
        LoadSettingsIntoControls();
        ShowToast("已恢复默认驱动自动检测");
    }

    private void SetCustomOrRemove(string slotKey, string text)
    {
        string trimmed = (text ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(trimmed)) _configStore.Config.CustomDriverTargets.Remove(slotKey);
        else _configStore.Config.CustomDriverTargets[slotKey] = trimmed;
    }

    private void ToastActionBtn_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(_pendingToastUrl))
        {
            try { Process.Start(new ProcessStartInfo { FileName = _pendingToastUrl, UseShellExecute = true }); } catch { }
        }
    }

    // ==================== SELF-ADAPT HANDLERS ====================
    private void RefreshSelfAdaptView()
    {
        var list = SelfAdaptProbeService.ScanUsbHidGroups();
        var prev = AdaptDeviceCombo.SelectedItem as HidDeviceGroupInfo;
        AdaptDeviceCombo.ItemsSource = list;
        if (prev != null)
            AdaptDeviceCombo.SelectedItem = list.FirstOrDefault(g => g.Vid == prev.Vid && g.Pid == prev.Pid) ?? list.FirstOrDefault();
        else if (list.Count > 0)
            AdaptDeviceCombo.SelectedIndex = 0;

        AdaptSavedRulesList.ItemsSource = _monitor.CustomProtocols.GetAllRules();
    }

    private void AdaptRefreshDevicesBtn_Click(object sender, RoutedEventArgs e)
    {
        _plugSnapshot = null;
        AdaptPlugLockBtn.Content = "插拔自动锁定";
        RefreshSelfAdaptView();
        ShowToast($"已扫描到 {(AdaptDeviceCombo.ItemsSource as ICollection)?.Count ?? 0} 个 USB HID 设备");
    }

    private void AdaptDeviceCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (AdaptDeviceCombo.SelectedItem is HidDeviceGroupInfo info)
        {
            AdaptSaveNameBox.Text = string.IsNullOrWhiteSpace(info.ProductName)
                ? $"自定义设备 ({info.VidHex}:{info.PidHex})"
                : info.ProductName;
            SelectComboByTag(AdaptSaveCategoryCombo, info.SuggestedCategory);
        }
    }

    private void AdaptPlugLockBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_plugSnapshot == null)
        {
            _plugSnapshot = SelfAdaptProbeService.CaptureHidSnapshot();
            AdaptPlugLockBtn.Content = "已重插，点击锁定";
            AdaptStep1Status.Text = "已记录当前列表！请拔下再重新插上目标接收器，然后点击「已重插，点击锁定」。";
            return;
        }
        var found = SelfAdaptProbeService.FindNewlyPlugged(_plugSnapshot);
        _plugSnapshot = null;
        AdaptPlugLockBtn.Content = "插拔自动锁定";
        RefreshSelfAdaptView();
        if (found.Count > 0)
        {
            var pick = found[0];
            var match = (AdaptDeviceCombo.ItemsSource as List<HidDeviceGroupInfo>)?.FirstOrDefault(g => g.Vid == pick.Vid && g.Pid == pick.Pid);
            if (match != null) AdaptDeviceCombo.SelectedItem = match;
            AdaptStep1Status.Text = $"已自动锁定：{pick.DisplayTitle}";
            ShowToast($"已自动锁定：{pick.DisplayTitle}");
        }
        else
        {
            AdaptStep1Status.Text = "未检测到新增 USB HID 设备，可直接从上方下拉框手动选择。";
        }
    }

    private async void AdaptProbeTemplatesBtn_Click(object sender, RoutedEventArgs e)
    {
        if (AdaptDeviceCombo.SelectedItem is not HidDeviceGroupInfo target)
        {
            ShowToast("请先选择一个 USB 设备");
            return;
        }
        AdaptProbeTemplatesBtn.IsEnabled = false;
        AdaptStep1Status.Text = $"正在试探 {target.DisplayTitle} 的内置协议模板...";
        try
        {
            var hits = await Task.Run(() => SelfAdaptProbeService.ProbeKnownTemplates(target));
            if (hits.Count > 0)
            {
                AdaptTemplateHitsList.ItemsSource = hits;
                AdaptTemplateHitsPanel.Visibility = Visibility.Visible;
                AdaptStep1Status.Text = $"命中 {hits.Count} 条协议模板，核对电量后点击「采用并保存」。";
            }
            else
            {
                AdaptTemplateHitsPanel.Visibility = Visibility.Collapsed;
                AdaptStep1Status.Text = "内置模板未命中，请使用下方「电量数值反推器」。";
            }
        }
        finally { AdaptProbeTemplatesBtn.IsEnabled = true; }
    }

    private void AdaptSaveTemplateHitBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: TemplateProbeHit hit })
        {
            _monitor.CustomProtocols.SaveRule(hit.SuggestedRule);
            AdaptSavedRulesList.ItemsSource = _monitor.CustomProtocols.GetAllRules();
            _ = _monitor.PollNowAsync();
            ShowToast($"已保存规则「{hit.SuggestedRule.Name}」");
        }
    }

    private async void AdaptSampleStep1Btn_Click(object sender, RoutedEventArgs e)
    {
        if (AdaptDeviceCombo.SelectedItem is not HidDeviceGroupInfo target) { ShowToast("请先选择设备"); return; }
        if (!int.TryParse(AdaptTargetPctBox.Text?.Trim(), out int pct) || pct is < 1 or > 100)
        {
            ShowToast("请输入 1~100 的当前电量整数");
            return;
        }
        string reqHex = AdaptRequestHexBox.Text?.Trim() ?? string.Empty;
        AdaptFinderStatus.Text = $"正在采样 {target.DisplayTitle} 的 HID 报文...";
        _firstSamples = await Task.Run(() => SelfAdaptProbeService.SampleRawReports(target.Vid, target.Pid, reqHex));
        _currentCandidates = SelfAdaptProbeService.FindBatteryByteCandidates(_firstSamples, pct);
        if (_currentCandidates.Count > 0)
        {
            AdaptCandidatesList.ItemsSource = _currentCandidates;
            AdaptCandidatesList.SelectedIndex = 0;
            AdaptCandidatesList.Visibility = Visibility.Visible;
            AdaptSaveCandidateGrid.Visibility = Visibility.Visible;
            AdaptRefineStep2Btn.IsEnabled = true;
            AdaptFinderStatus.Text = $"采样到 {_firstSamples.Count} 帧报文，找到 {_currentCandidates.Count} 个候选位置。";
        }
        else
        {
            AdaptCandidatesList.Visibility = Visibility.Collapsed;
            AdaptSaveCandidateGrid.Visibility = Visibility.Collapsed;
            AdaptRefineStep2Btn.IsEnabled = false;
            AdaptFinderStatus.Text = _firstSamples.Count == 0 ? "未读到主动报文，请尝试填写请求十六进制后再采样。" : $"未找到匹配 {pct}% 的字节。";
        }
    }

    private async void AdaptSampleStep2Btn_Click(object sender, RoutedEventArgs e)
    {
        if (AdaptDeviceCombo.SelectedItem is not HidDeviceGroupInfo target || _currentCandidates.Count == 0) return;
        if (!int.TryParse(AdaptTargetPctBox.Text?.Trim(), out int pct2) || pct2 is < 1 or > 100)
        {
            ShowToast("请输入变化后的新电量 (1~100)");
            return;
        }
        string reqHex = AdaptRequestHexBox.Text?.Trim() ?? string.Empty;
        var second = await Task.Run(() => SelfAdaptProbeService.SampleRawReports(target.Vid, target.Pid, reqHex));
        var refined = SelfAdaptProbeService.RefineCandidatesSecondSample(_currentCandidates, _firstSamples, second, pct2);
        if (refined.Count > 0)
        {
            _currentCandidates = refined;
            AdaptCandidatesList.ItemsSource = _currentCandidates;
            AdaptCandidatesList.SelectedIndex = 0;
            AdaptFinderStatus.Text = $"二次对比成功，缩小至 {refined.Count} 个高置信度候选！";
        }
        else
        {
            AdaptFinderStatus.Text = "二次对比无交集，请核对新电量后重试。";
        }
    }

    private void AdaptSaveCandidateBtn_Click(object sender, RoutedEventArgs e)
    {
        if (AdaptDeviceCombo.SelectedItem is not HidDeviceGroupInfo target) return;
        if (AdaptCandidatesList.SelectedItem is not BatteryByteCandidate cand) { ShowToast("请先点选一条候选位置"); return; }
        string cat = (AdaptSaveCategoryCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "Gamepad";
        var rule = SelfAdaptProbeService.BuildRuleFromCandidate(target, cand, AdaptSaveNameBox.Text, cat, null);
        _monitor.CustomProtocols.SaveRule(rule);
        AdaptSavedRulesList.ItemsSource = _monitor.CustomProtocols.GetAllRules();
        _ = _monitor.PollNowAsync();
        ShowToast($"已保存规则「{rule.Name}」");
    }

    private void AdaptToggleRuleChk_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.CheckBox { Tag: CustomProtocolRule rule } chk)
        {
            _monitor.CustomProtocols.SetRuleEnabled(rule.Id, chk.IsChecked == true);
            _ = _monitor.PollNowAsync();
        }
    }

    private void AdaptCopyRuleBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: CustomProtocolRule rule })
        {
            System.Windows.Clipboard.SetText(CustomProtocolBackend.ExportRuleJson(rule));
            ShowToast($"已复制「{rule.Name}」规则 JSON");
        }
    }

    private void AdaptExportRuleBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: CustomProtocolRule rule })
        {
            var dlg = new Microsoft.Win32.SaveFileDialog { Title = "导出规则", FileName = rule.Name + ".json", Filter = "JSON (*.json)|*.json" };
            if (dlg.ShowDialog(this) == true)
            {
                File.WriteAllText(dlg.FileName, CustomProtocolBackend.ExportRuleJson(rule));
                ShowToast($"已导出至 {System.IO.Path.GetFileName(dlg.FileName)}");
            }
        }
    }

    private void AdaptDeleteRuleBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: CustomProtocolRule rule })
        {
            _monitor.CustomProtocols.DeleteRule(rule.Id);
            AdaptSavedRulesList.ItemsSource = _monitor.CustomProtocols.GetAllRules();
            _ = _monitor.PollNowAsync();
            ShowToast($"已删除规则「{rule.Name}」");
        }
    }

    private void AdaptImportFileBtn_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog { Title = "导入规则 (.json)", Filter = "JSON (*.json)|*.json|所有文件 (*.*)|*.*" };
        if (dlg.ShowDialog(this) == true)
        {
            int count = _monitor.CustomProtocols.ImportRulesFromJson(File.ReadAllText(dlg.FileName));
            if (count > 0)
            {
                AdaptSavedRulesList.ItemsSource = _monitor.CustomProtocols.GetAllRules();
                _ = _monitor.PollNowAsync();
                ShowToast($"成功导入 {count} 条规则");
            }
            else ShowToast("未识别到有效规则 JSON");
        }
    }

    private void AdaptImportClipboardBtn_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            int count = _monitor.CustomProtocols.ImportRulesFromJson(System.Windows.Clipboard.GetText());
            if (count > 0)
            {
                AdaptSavedRulesList.ItemsSource = _monitor.CustomProtocols.GetAllRules();
                _ = _monitor.PollNowAsync();
                ShowToast($"已从剪贴板导入 {count} 条规则");
            }
            else ShowToast("剪贴板中没有有效的规则 JSON");
        }
        catch (Exception ex) { ShowToast("读取剪贴板失败：" + ex.Message); }
    }
}
