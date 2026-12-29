using System;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using WirelessGearHub.Models;
using WirelessGearHub.Services;

namespace WirelessGearHub.Views;

/// <summary>
/// Seamless Windows 11 Taskbar-Embedded Per-Device Strip.
/// Hosted inside Shell_TrayWnd (WS_CHILD) above DesktopWindowContentBridge so clicking the Windows 11
/// overflow chevron (^), Start Menu, or taskbar NEVER hides, buries, or flickers the device icons!
/// </summary>
public partial class TaskbarDeviceBarWindow : Window, INotifyPropertyChanged
{
    private const int GWL_STYLE = -16;
    private const int GWL_EXSTYLE = -20;
    private const int WS_CHILD = 0x40000000;
    private const int WS_POPUP = unchecked((int)0x80000000);
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_NOACTIVATE = 0x08000000;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_SHOWWINDOW = 0x0040;
    private static readonly nint HWND_TOP = IntPtr.Zero;

    private const uint EVENT_OBJECT_LOCATIONCHANGE = 0x800B;
    private const uint WINEVENT_OUTOFCONTEXT = 0x0000;

    private delegate void WinEventDelegate(
        nint hWinEventHook, uint eventType, nint hwnd, int idObject, int idChild, uint dwEventThread, uint dwmsEventTime);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left, Top, Right, Bottom;
        public int Width => Right - Left;
        public int Height => Bottom - Top;
    }

    private enum QUERY_USER_NOTIFICATION_STATE
    {
        QUNS_NOT_PRESENT = 1,
        QUNS_BUSY = 2,
        QUNS_RUNNING_D3D_FULL_SCREEN = 3,
        QUNS_PRESENTATION_MODE = 4,
        QUNS_ACCEPTS_NOTIFICATIONS = 5,
        QUNS_QUIET_TIME = 6,
        QUNS_APP = 7
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint FindWindow(string lpClassName, string? lpWindowName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint FindWindowEx(nint parentHandle, nint childAfter, string? lclassName, string? windowTitle);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(nint hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint hwnd);

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(nint hWnd, int nIndex);

    [DllImport("user32.dll")]
    private static extern int SetWindowLong(nint hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll")]
    private static extern nint SetParent(nint hWndChild, nint hWndNewParent);

    [DllImport("user32.dll")]
    private static extern nint GetParent(nint hWnd);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(nint hWnd, nint hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(nint hWnd);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    private static extern nint SetWinEventHook(
        uint eventMin, uint eventMax, nint hmodWinEventProc, WinEventDelegate lpfnWinEventProc,
        uint idProcess, uint idThread, uint dwFlags);

    [DllImport("user32.dll")]
    private static extern bool UnhookWinEvent(nint hWinEventHook);

    [DllImport("shell32.dll")]
    private static extern int SHQueryUserNotificationState(out QUERY_USER_NOTIFICATION_STATE pquns);

    private readonly ConfigStore _configStore;
    private readonly PeripheralMonitorService _monitor;
    private readonly DispatcherTimer _dockTimer;
    private WinEventDelegate? _winEventDelegate;
    private nint _winEventHook;
    private nint _attachedTrayHwnd;
    private nint _selfHwnd;
    private int _repositionPending;
    private nint _lastTrayHwnd;
    private int _lastLeftRel = int.MinValue;
    private int _lastTopRel = int.MinValue;
    private int _lastWidthPx = -1;
    private int _lastHeightPx = -1;
    private bool _isLightTaskbar;
    private bool _disposed;

    public Brush TaskbarForegroundBrush { get; private set; } = Brushes.White;
    public Brush TaskbarHoverBrush { get; private set; } = new SolidColorBrush(Color.FromArgb(0x1C, 0xFF, 0xFF, 0xFF));
    public Brush TaskbarTrackBrush { get; private set; } = new SolidColorBrush(Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF));
    public Visibility ShowPercentageVisibility => _configStore.Config.TaskbarBarCompactMode ? Visibility.Collapsed : Visibility.Visible;

    public event Action<string?>? DeviceClicked;
    public event Action<string?>? OpenMainRequested;
    public event Action<PeripheralDeviceState>? LaunchDriverRequested;
    public event Action? RefreshRequested;
    public event PropertyChangedEventHandler? PropertyChanged;

    public TaskbarDeviceBarWindow(ConfigStore configStore, PeripheralMonitorService monitor)
    {
        InitializeComponent();
        _configStore = configStore;
        _monitor = monitor;

        DevicesItems.ItemsSource = _monitor.TaskbarDevices;
        _monitor.TaskbarDevices.CollectionChanged += OnDevicesCollectionChanged;
        ThemeService.ThemeChanged += RefreshTaskbarTheme;
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;

        RefreshTaskbarTheme();

        SourceInitialized += (_, _) =>
        {
            AttachToTaskbar();
            RepositionOnTaskbar();
        };
        SizeChanged += (_, _) => RepositionOnTaskbar();

        // Low-frequency fallback watchdog (e.g. if Explorer restarts)
        _dockTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _dockTimer.Tick += (_, _) => SyncVisibilityAndPosition();
        _dockTimer.Start();
    }

    public void RefreshPresentation()
    {
        RefreshTaskbarTheme();
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ShowPercentageVisibility)));
        UpdateLayout();
        SyncVisibilityAndPosition();
    }

    private void OnDevicesCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, SyncVisibilityAndPosition);
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, SyncVisibilityAndPosition);
    }

    private void RefreshTaskbarTheme()
    {
        _isLightTaskbar = ThemeService.SystemPrefersLightTaskbar();
        var fg = new SolidColorBrush(_isLightTaskbar ? Color.FromRgb(0x1B, 0x1E, 0x24) : Color.FromRgb(0xF5, 0xF7, 0xFA));
        var hv = new SolidColorBrush(_isLightTaskbar ? Color.FromArgb(0x14, 0x00, 0x00, 0x00) : Color.FromArgb(0x1E, 0xFF, 0xFF, 0xFF));
        var tr = new SolidColorBrush(_isLightTaskbar ? Color.FromArgb(0x30, 0x00, 0x00, 0x00) : Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF));
        fg.Freeze();
        hv.Freeze();
        tr.Freeze();

        TaskbarForegroundBrush = fg;
        TaskbarHoverBrush = hv;
        TaskbarTrackBrush = tr;

        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(TaskbarForegroundBrush)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(TaskbarHoverBrush)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(TaskbarTrackBrush)));
    }

    private void AttachToTaskbar()
    {
        nint hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        _selfHwnd = hwnd;

        nint trayHwnd = FindWindow("Shell_TrayWnd", null);
        if (trayHwnd == IntPtr.Zero) return;

        if (_attachedTrayHwnd == trayHwnd && GetParent(hwnd) == trayHwnd)
            return;

        // Convert to WS_CHILD + WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE hosted directly inside Shell_TrayWnd.
        // This binds our window permanently to Shell_TrayWnd's Z-order band so clicking ^ (overflow),
        // Start Menu, or the taskbar NEVER hides or buries our icons!
        int style = GetWindowLong(hwnd, GWL_STYLE);
        style = (style & ~WS_POPUP) | WS_CHILD;
        SetWindowLong(hwnd, GWL_STYLE, style);

        int exStyle = GetWindowLong(hwnd, GWL_EXSTYLE);
        SetWindowLong(hwnd, GWL_EXSTYLE, exStyle | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE);

        SetParent(hwnd, trayHwnd);
        _attachedTrayHwnd = trayHwnd;
        _lastTrayHwnd = IntPtr.Zero;

        HookTrayLocationChanges(trayHwnd);
    }

    private void HookTrayLocationChanges(nint trayHwnd)
    {
        if (_winEventHook != IntPtr.Zero)
        {
            UnhookWinEvent(_winEventHook);
            _winEventHook = IntPtr.Zero;
        }
        try
        {
            uint tid = GetWindowThreadProcessId(trayHwnd, out uint pid);
            if (pid == 0) return;
            _winEventDelegate = (_, _, evHwnd, idObj, _, _, _) =>
            {
                if (_disposed || idObj != 0 || evHwnd == _selfHwnd) return;
                // Only react when TrayNotifyWnd or Shell_TrayWnd itself resizes/moves; coalesce bursts
                if ((evHwnd == trayHwnd || GetParent(evHwnd) == trayHwnd) &&
                    Interlocked.CompareExchange(ref _repositionPending, 1, 0) == 0)
                {
                    Dispatcher.BeginInvoke(DispatcherPriority.Background, RepositionOnTaskbar);
                }
            };
            _winEventHook = SetWinEventHook(
                EVENT_OBJECT_LOCATIONCHANGE, EVENT_OBJECT_LOCATIONCHANGE,
                IntPtr.Zero, _winEventDelegate, pid, tid, WINEVENT_OUTOFCONTEXT);
        }
        catch { }
    }

    public void SyncVisibilityAndPosition()
    {
        if (_disposed) return;

        bool shouldShow = _configStore.Config.EnableTaskbarDeviceBar && _monitor.TaskbarDevices.Count > 0;
        if (shouldShow && _configStore.Config.AutoHideBarInFullscreen && IsFullscreenActive())
            shouldShow = false;

        if (!shouldShow)
        {
            if (IsVisible) Hide();
            return;
        }

        if (!IsVisible)
        {
            Show();
        }
        AttachToTaskbar();
        RepositionOnTaskbar();
    }

    private void RepositionOnTaskbar()
    {
        Interlocked.Exchange(ref _repositionPending, 0);
        if (_disposed || !IsVisible) return;
        try
        {
            nint trayHwnd = FindWindow("Shell_TrayWnd", null);
            if (trayHwnd == IntPtr.Zero || !IsWindowVisible(trayHwnd))
            {
                Hide();
                return;
            }
            if (!GetWindowRect(trayHwnd, out RECT trayRect) || trayRect.Width <= 0 || trayRect.Height <= 0)
                return;

            if (_attachedTrayHwnd != trayHwnd)
                AttachToTaskbar();

            nint notifyHwnd = FindWindowEx(trayHwnd, IntPtr.Zero, "TrayNotifyWnd", null);
            RECT notifyRect = trayRect;
            bool hasNotify = notifyHwnd != IntPtr.Zero && GetWindowRect(notifyHwnd, out notifyRect) && notifyRect.Width > 0;

            nint rebarHwnd = FindWindowEx(trayHwnd, IntPtr.Zero, "ReBarWindow32", null);
            RECT rebarRect = default;
            bool hasRebar = rebarHwnd != IntPtr.Zero && GetWindowRect(rebarHwnd, out rebarRect) && rebarRect.Width > 0;

            uint dpi = GetDpiForWindow(trayHwnd);
            double scale = dpi > 0 ? dpi / 96.0 : 1.0;

            double desiredWidthDip = ActualWidth > 10 ? ActualWidth : 100;
            double desiredHeightDip = ActualHeight > 10 ? ActualHeight : 40;
            int widthPx = (int)Math.Ceiling(desiredWidthDip * scale);
            int heightPx = (int)Math.Ceiling(desiredHeightDip * scale);
            int offsetPx = (int)Math.Round(Math.Clamp(_configStore.Config.TaskbarBarOffsetPx, 0, 300) * scale);

            // Coordinates relative to Shell_TrayWnd (since we are WS_CHILD of Shell_TrayWnd!)
            int notifyLeftRel = hasNotify ? (notifyRect.Left - trayRect.Left) : (trayRect.Width - (int)(200 * scale));
            int leftRel = notifyLeftRel - offsetPx - widthPx;

            if (hasRebar)
            {
                int rebarRightRel = rebarRect.Right - trayRect.Left;
                if (leftRel < rebarRightRel + (int)(6 * scale))
                    leftRel = rebarRightRel + (int)(6 * scale);
            }

            int topRel = Math.Max(0, (trayRect.Height - heightPx) / 2);

            if (_lastTrayHwnd == trayHwnd && _lastLeftRel == leftRel && _lastTopRel == topRel &&
                _lastWidthPx == widthPx && _lastHeightPx == heightPx)
            {
                return;
            }

            nint hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
            {
                _selfHwnd = hwnd;
                // HWND_TOP keeps us above DesktopWindowContentBridge inside Shell_TrayWnd!
                SetWindowPos(hwnd, HWND_TOP, leftRel, topRel, 0, 0, SWP_NOSIZE | SWP_NOACTIVATE | SWP_SHOWWINDOW);
                _lastTrayHwnd = trayHwnd;
                _lastLeftRel = leftRel;
                _lastTopRel = topRel;
                _lastWidthPx = widthPx;
                _lastHeightPx = heightPx;
            }
        }
        catch { }
    }

    private static bool IsFullscreenActive()
    {
        try
        {
            if (SHQueryUserNotificationState(out var state) == 0)
            {
                if (state is QUERY_USER_NOTIFICATION_STATE.QUNS_BUSY
                    or QUERY_USER_NOTIFICATION_STATE.QUNS_RUNNING_D3D_FULL_SCREEN
                    or QUERY_USER_NOTIFICATION_STATE.QUNS_PRESENTATION_MODE)
                    return true;
            }
        }
        catch { }
        return false;
    }

    private void DeviceTile_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { Tag: PeripheralDeviceState dev })
        {
            if (e.ClickCount >= 2) OpenMainRequested?.Invoke(dev.SlotKey);
            else DeviceClicked?.Invoke(dev.SlotKey);
        }
    }

    private void DeviceTile_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is Border { ContextMenu: not null } border)
        {
            border.ContextMenu.PlacementTarget = border;
            border.ContextMenu.IsOpen = true;
            e.Handled = true;
        }
    }

    private static PeripheralDeviceState? GetDeviceFromMenu(object sender)
    {
        if (sender is MenuItem { Parent: ContextMenu { PlacementTarget: FrameworkElement fe } })
            return fe.Tag as PeripheralDeviceState ?? fe.DataContext as PeripheralDeviceState;
        return null;
    }

    private void TileMenu_OpenFlyout_Click(object sender, RoutedEventArgs e) =>
        DeviceClicked?.Invoke(GetDeviceFromMenu(sender)?.SlotKey);

    private void TileMenu_OpenMain_Click(object sender, RoutedEventArgs e) =>
        OpenMainRequested?.Invoke(GetDeviceFromMenu(sender)?.SlotKey);

    private void TileMenu_LaunchDriver_Click(object sender, RoutedEventArgs e)
    {
        var dev = GetDeviceFromMenu(sender);
        if (dev != null) LaunchDriverRequested?.Invoke(dev);
    }

    private void TileMenu_HideFromTaskbar_Click(object sender, RoutedEventArgs e)
    {
        var dev = GetDeviceFromMenu(sender);
        if (dev != null) _monitor.SetDeviceShowInTaskbar(dev.SlotKey, false);
    }

    private void TileMenu_Deactivate_Click(object sender, RoutedEventArgs e)
    {
        var dev = GetDeviceFromMenu(sender);
        if (dev != null) _monitor.SetDeviceActivated(dev.SlotKey, false);
    }

    private void TileMenu_Refresh_Click(object sender, RoutedEventArgs e) =>
        RefreshRequested?.Invoke();

    public void DisposeAndClose()
    {
        _disposed = true;
        _dockTimer.Stop();
        if (_winEventHook != IntPtr.Zero)
        {
            UnhookWinEvent(_winEventHook);
            _winEventHook = IntPtr.Zero;
        }
        _monitor.TaskbarDevices.CollectionChanged -= OnDevicesCollectionChanged;
        ThemeService.ThemeChanged -= RefreshTaskbarTheme;
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        Close();
    }
}
