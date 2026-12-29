using System;
using System.IO;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Forms;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using WirelessGearHub.Models;
using WirelessGearHub.Services;
using WirelessGearHub.Views;

namespace WirelessGearHub;

public partial class App : System.Windows.Application
{
    private const string SingleInstanceMutexName = "Local\\WirelessGearHub_SingleInstance_Mutex";
    private const string ShowMainWindowEventName = "Local\\WirelessGearHub_ShowMain_Event";

    private Mutex? _singleInstanceMutex;
    private EventWaitHandle? _showMainEvent;
    private EventWaitHandle? _gracefulExitEvent;
    private RegisteredWaitHandle? _showMainWaitHandle;
    private RegisteredWaitHandle? _gracefulExitWaitHandle;
    private DispatcherTimer? _flyoutIdleTimer;

    private ConfigStore? _configStore;
    private DriverLauncherService? _driverLauncher;
    private PeripheralMonitorService? _monitor;
    private TrayIconManager? _trayManager;
    private TaskbarDeviceBarWindow? _taskbarBar;
    private TrayFlyoutWindow? _trayFlyout;
    private MainWindow? _mainWindow;

    protected override async void OnStartup(StartupEventArgs e)
    {
        // Switch WPF to pure software rendering BEFORE creating any windows so we never load
        // ~165 MB of NVIDIA Direct3D shader compiler / driver DLLs just to draw a tiny 2D tray strip.
        // Win11 rounded corners, Mica, and Acrylic are still composited natively by dwm.exe!
        RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;

        base.OnStartup(e);

        DispatcherUnhandledException += (_, exArgs) =>
        {
            AppLogger.Error("DispatcherUnhandledException", exArgs.Exception);
            exArgs.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, exArgs) =>
        {
            AppLogger.Error($"UnhandledException: {exArgs.ExceptionObject}");
        };

        // Clean up stale .NET single-file temp extraction directories from older versions in background
        _ = Task.Run(InstallerEngine.CleanupOldTempExtractions);

        bool isSilent = e.Args.Any(a => a.Equals("--silent", StringComparison.OrdinalIgnoreCase));
        bool isProbe = e.Args.Any(a => a.Equals("--probe", StringComparison.OrdinalIgnoreCase));
        bool isInstall = e.Args.Any(a =>
            a.Equals("--install", StringComparison.OrdinalIgnoreCase) ||
            a.Equals("--update", StringComparison.OrdinalIgnoreCase) ||
            a.Equals("--upgrade", StringComparison.OrdinalIgnoreCase));
        bool isUninstall = e.Args.Any(a => a.Equals("--uninstall", StringComparison.OrdinalIgnoreCase));

        ThemeService.Initialize();

        string exeName = Path.GetFileName(Environment.ProcessPath ?? string.Empty);
        if (!isUninstall && !isProbe && !isSilent &&
            (exeName.Contains("Setup", StringComparison.OrdinalIgnoreCase) ||
             exeName.Contains("Update", StringComparison.OrdinalIgnoreCase) ||
             exeName.Contains("Upgrade", StringComparison.OrdinalIgnoreCase) ||
             exeName.Contains("安装", StringComparison.OrdinalIgnoreCase) ||
             exeName.Contains("更新", StringComparison.OrdinalIgnoreCase)))
        {
            isInstall = true;
        }

        if (isUninstall)
        {
            if (System.Windows.MessageBox.Show(
                "确定要卸载「无线外设中心 (Wireless Gear Hub)」吗？\n这将移除开机自启动、快捷方式和程序文件。",
                "卸载无线外设中心", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
            {
                var (ok, msg) = InstallerEngine.Uninstall();
                System.Windows.MessageBox.Show(msg, "卸载完成", MessageBoxButton.OK, ok ? MessageBoxImage.Information : MessageBoxImage.Error);
            }
            Shutdown(0);
            return;
        }

        if (isInstall)
        {
            var wiz = new InstallerWindow();
            wiz.Closed += (_, _) => Shutdown(0);
            wiz.Show();
            return;
        }

        if (isProbe)
        {
            await RunHardwareProbeAsync(e.Args);
            Shutdown(0);
            return;
        }

        _singleInstanceMutex = new Mutex(true, SingleInstanceMutexName, out bool createdNew);
        if (!createdNew)
        {
            if (!isSilent)
            {
                try
                {
                    using var ev = EventWaitHandle.OpenExisting(ShowMainWindowEventName);
                    ev.Set();
                }
                catch { }
            }
            Shutdown(0);
            return;
        }

        _configStore = new ConfigStore();
        ThemeService.Initialize(_configStore.Config.ThemeMode);

        if (!File.Exists(_configStore.ConfigPath))
        {
            AutoStartService.SetEnabled(_configStore.Config.AutoStartEnabled);
            _configStore.SaveConfig();
        }
        else if (_configStore.Config.AutoStartEnabled)
        {
            AutoStartService.SetEnabled(true);
        }

        _driverLauncher = new DriverLauncherService(_configStore);
        _monitor = new PeripheralMonitorService(_configStore, _driverLauncher);
        _trayManager = new TrayIconManager(AutoStartService.IsEnabled(forceRefresh: true), _configStore.Config.EnableTaskbarDeviceBar);
        _taskbarBar = new TaskbarDeviceBarWindow(_configStore, _monitor);

        WireEvents();
        StartIpcListener();
        _monitor.Start();
        _taskbarBar.SyncVisibilityAndPosition();

        if (!isSilent)
        {
            ShowMainWindow();
        }
        else
        {
            // Trim JIT / XAML startup allocations once the first hardware poll finishes
            MemoryOptimizer.ScheduleTrim(4000);
        }
    }

    private MainWindow EnsureMainWindow()
    {
        if (_mainWindow == null)
        {
            _mainWindow = new MainWindow(_configStore!, _monitor!, _driverLauncher!, _trayManager!, _taskbarBar!);
            _mainWindow.Closed += (_, _) =>
            {
                _mainWindow = null;
                MainWindow = null;
                MemoryOptimizer.ScheduleTrim(1000);
            };
            MainWindow = _mainWindow;
        }
        return _mainWindow;
    }

    private TrayFlyoutWindow EnsureTrayFlyout()
    {
        if (_trayFlyout == null)
        {
            _trayFlyout = new TrayFlyoutWindow(_configStore!, _monitor!, _driverLauncher!);
            _trayFlyout.OpenMainRequested += slotKey => ShowMainWindow(slotKey);
            _trayFlyout.OpenSettingsRequested += () => ShowMainWindow(null, openSettings: true);
            _trayFlyout.TaskbarBarToggled += SetTaskbarBarEnabled;
            _trayFlyout.RefreshRequested += () => { _ = _monitor!.PollNowAsync(); };
            _trayFlyout.Closed += (_, _) => _trayFlyout = null;

            if (_flyoutIdleTimer == null)
            {
                _flyoutIdleTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
                _flyoutIdleTimer.Tick += (_, _) =>
                {
                    if (_trayFlyout != null && !_trayFlyout.IsVisible &&
                        (DateTime.UtcNow - _trayFlyout.LastHiddenUtc).TotalSeconds >= 90)
                    {
                        var old = _trayFlyout;
                        _trayFlyout = null;
                        old.Close();
                        _flyoutIdleTimer.Stop();
                        MemoryOptimizer.ScheduleTrim(800);
                    }
                };
            }
            _flyoutIdleTimer.Start();
        }
        return _trayFlyout;
    }

    private void ShowMainWindow(string? focusSlotKey = null, bool openSettings = false, bool openTaskbarManager = false)
    {
        Dispatcher.BeginInvoke(() =>
        {
            var win = EnsureMainWindow();
            win.ShowAndFocus(focusSlotKey, openSettings, openTaskbarManager);
        });
    }

    private void WireEvents()
    {
        _trayManager!.FlyoutToggleRequested += () =>
            Dispatcher.BeginInvoke(() => EnsureTrayFlyout().ToggleOrShow());

        _trayManager.OpenMainWindowRequested += slotKey =>
            ShowMainWindow(slotKey);

        _trayManager.OpenSettingsRequested += () =>
            ShowMainWindow(null, openSettings: true);

        _trayManager.RefreshRequested += () => { _ = _monitor!.PollNowAsync(); };

        _trayManager.ReprobeRequested += () =>
        {
            _monitor!.ResetProbeCaches();
            _ = _monitor.PollNowAsync();
        };

        _trayManager.TaskbarBarToggled += SetTaskbarBarEnabled;

        _trayManager.AutoStartToggled += enabled =>
        {
            AutoStartService.SetEnabled(enabled);
            _configStore!.Config.AutoStartEnabled = enabled;
            _configStore.SaveConfig();
            _trayManager.SyncAutoStartChecked(AutoStartService.IsEnabled(forceRefresh: true));
            _mainWindow?.SyncExternalConfigChanges();
        };

        _trayManager.ExitRequested += GracefulShutdown;

        _taskbarBar!.DeviceClicked += slotKey =>
            Dispatcher.BeginInvoke(() => EnsureTrayFlyout().ToggleOrShow(slotKey));

        _taskbarBar.OpenMainRequested += slotKey =>
            ShowMainWindow(slotKey);

        _taskbarBar.LaunchDriverRequested += dev =>
        {
            var res = _driverLauncher!.LaunchForDevice(dev);
            if (!res.Success)
                _trayManager.ShowBalloon("驱动启动提示", res.Message, ToolTipIcon.Warning);
        };

        _taskbarBar.RefreshRequested += () => { _ = _monitor!.PollNowAsync(); };

        _monitor!.DevicesUpdated += () =>
        {
            var all = _monitor.AllDevices;
            _trayManager.UpdateStatus(all);
            _taskbarBar.SyncVisibilityAndPosition();
            if (_trayFlyout is { IsVisible: true }) _trayFlyout.RefreshContent();
        };

        _monitor.LowBatteryAlert += dev =>
            _trayManager.ShowBalloon("无线外设低电量提醒", $"{dev.TitleText} 电量仅剩 {dev.BatteryPercent}%，请及时充电。", ToolTipIcon.Warning);

        _monitor.FullChargeAlert += dev =>
            _trayManager.ShowBalloon("无线外设已充满电", $"{dev.TitleText} 电量已达 100%，可拔掉充电线。");

        ThemeService.ThemeChanged += () =>
            Dispatcher.BeginInvoke(() => _trayManager.UpdateStatus(_monitor.AllDevices));
    }

    private void SetTaskbarBarEnabled(bool enabled)
    {
        _configStore!.Config.EnableTaskbarDeviceBar = enabled;
        _configStore.SaveConfig();
        _trayManager!.SyncTaskbarBarChecked(enabled);
        _taskbarBar!.RefreshPresentation();
        if (_trayFlyout is { IsVisible: true }) _trayFlyout.RefreshContent();
        _mainWindow?.SyncExternalConfigChanges();
    }

    private void GracefulShutdown()
    {
        Dispatcher.BeginInvoke(() =>
        {
            _flyoutIdleTimer?.Stop();
            _mainWindow?.ForceClose();
            _taskbarBar?.DisposeAndClose();
            _trayFlyout?.Close();
            Shutdown(0);
        });
    }

    private void StartIpcListener()
    {
        _showMainEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowMainWindowEventName);
        _gracefulExitEvent = new EventWaitHandle(false, EventResetMode.AutoReset, InstallerEngine.GracefulExitEventName);

        // Zero-dedicated-thread wait registration (replaces permanent blocking Task.Run thread)
        _showMainWaitHandle = ThreadPool.RegisterWaitForSingleObject(
            _showMainEvent,
            static (state, timedOut) =>
            {
                if (!timedOut && state is App app)
                    app.ShowMainWindow();
            },
            this,
            Timeout.Infinite,
            executeOnlyOnce: false);

        _gracefulExitWaitHandle = ThreadPool.RegisterWaitForSingleObject(
            _gracefulExitEvent,
            static (state, timedOut) =>
            {
                if (!timedOut && state is App app)
                    app.GracefulShutdown();
            },
            this,
            Timeout.Infinite,
            executeOnlyOnce: true);
    }

    private static async Task RunHardwareProbeAsync(string[] args)
    {
        var cfg = new ConfigStore();
        var launcher = new DriverLauncherService(cfg);
        using var mon = new PeripheralMonitorService(cfg, launcher);
        await mon.PollNowAsync();
        await Task.Delay(80);

        string json = JsonSerializer.Serialize(new
        {
            Version = AppInfo.Version,
            Timestamp = DateTime.Now.ToString("O"),
            AutoStartEnabled = AutoStartService.IsEnabled(forceRefresh: true),
            CoreDevices = mon.CoreDevices.Select(d => new
            {
                d.SlotKey,
                d.TitleText,
                Brand = d.BrandLabel,
                Category = d.CategoryLabel,
                d.IsActivated,
                d.ShowInTaskbar,
                d.IsConnected,
                d.DonglePresent,
                d.BatteryPercent,
                d.IsCharging,
                Connection = d.ConnectionBadgeText,
                UsageState = d.UsageStateBadgeText,
                d.UsageDetailText,
                d.ProtocolSource,
                d.DriverName,
                d.DriverTarget
            }),
            AutoDevices = mon.AutoDevices.Select(d => new
            {
                d.SlotKey,
                d.TitleText,
                Brand = d.BrandLabel,
                Category = d.CategoryLabel,
                d.IsActivated,
                d.ShowInTaskbar,
                d.IsConnected,
                d.BatteryPercent,
                d.IsCharging,
                Connection = d.ConnectionBadgeText,
                d.ProtocolSource,
                d.DriverName,
                d.DriverTarget
            })
        }, new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        });

        string? outPath = null;
        for (int i = 0; i < args.Length - 1; i++)
            if (args[i].Equals("--out", StringComparison.OrdinalIgnoreCase)) outPath = args[i + 1];

        try { File.WriteAllText(outPath ?? Path.Combine(cfg.AppDataDir, "probe_report.json"), json); }
        catch { }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _flyoutIdleTimer?.Stop();
        ThemeService.Shutdown();
        _showMainWaitHandle?.Unregister(null);
        _gracefulExitWaitHandle?.Unregister(null);
        MemoryOptimizer.Dispose();
        _monitor?.Dispose();
        _trayManager?.Dispose();
        _showMainEvent?.Dispose();
        _gracefulExitEvent?.Dispose();
        _singleInstanceMutex?.Dispose();
        base.OnExit(e);
    }
}
