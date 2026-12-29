using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using WirelessGearHub.Models;

namespace WirelessGearHub.Services;

/// <summary>
/// Single unified Windows NotifyIcon manager.
/// Registers ONLY ONE tray icon with Windows Settings ("其他系统托盘图标"),
/// while per-device taskbar visibility &amp; activation are controlled entirely inside the app
/// via TaskbarDeviceBarWindow + TrayFlyoutWindow.
/// </summary>
public sealed class TrayIconManager : IDisposable
{
    private readonly NotifyIcon _notifyIcon;
    private readonly ContextMenuStrip _menu;
    private readonly Font _boldMenuFont;
    private readonly ToolStripMenuItem _taskbarBarToggleItem;
    private readonly ToolStripMenuItem _autoStartItem;
    private Icon? _currentIcon;
    private string _lastSignature = string.Empty;
    private bool _disposed;

    public event Action? FlyoutToggleRequested;
    public event Action<string?>? OpenMainWindowRequested;
    public event Action? RefreshRequested;
    public event Action? ReprobeRequested;
    public event Action? OpenSettingsRequested;
    public event Action<bool>? TaskbarBarToggled;
    public event Action<bool>? AutoStartToggled;
    public event Action? ExitRequested;

    public TrayIconManager(bool autoStartEnabled, bool taskbarBarEnabled)
    {
        _menu = new ContextMenuStrip { ShowImageMargin = false };
        var openItem = new ToolStripMenuItem("打开无线外设中心");
        _boldMenuFont = new Font(openItem.Font, FontStyle.Bold);
        openItem.Font = _boldMenuFont;
        openItem.Click += (_, _) => OpenMainWindowRequested?.Invoke(null);

        var flyoutItem = new ToolStripMenuItem("打开快捷电量浮窗");
        flyoutItem.Click += (_, _) => FlyoutToggleRequested?.Invoke();

        _taskbarBarToggleItem = new ToolStripMenuItem("任务栏独立设备显示条")
        {
            CheckOnClick = true,
            Checked = taskbarBarEnabled
        };
        _taskbarBarToggleItem.Click += (_, _) => TaskbarBarToggled?.Invoke(_taskbarBarToggleItem.Checked);

        var refreshItem = new ToolStripMenuItem("立即刷新电量");
        refreshItem.Click += (_, _) => RefreshRequested?.Invoke();

        var reprobeItem = new ToolStripMenuItem("重新探测设备");
        reprobeItem.Click += (_, _) => ReprobeRequested?.Invoke();

        _autoStartItem = new ToolStripMenuItem("开机静默自启动")
        {
            CheckOnClick = true,
            Checked = autoStartEnabled
        };
        _autoStartItem.Click += (_, _) => AutoStartToggled?.Invoke(_autoStartItem.Checked);

        var settingsItem = new ToolStripMenuItem("任务栏与偏好设置...");
        settingsItem.Click += (_, _) => OpenSettingsRequested?.Invoke();

        var exitItem = new ToolStripMenuItem("退出无线外设中心");
        exitItem.Click += (_, _) => ExitRequested?.Invoke();

        _menu.Items.Add(openItem);
        _menu.Items.Add(flyoutItem);
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(_taskbarBarToggleItem);
        _menu.Items.Add(refreshItem);
        _menu.Items.Add(reprobeItem);
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(_autoStartItem);
        _menu.Items.Add(settingsItem);
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(exitItem);

        bool lightBar = ThemeService.SystemPrefersLightTaskbar();
        _currentIcon = RenderHubTrayIcon(lightBar, null, false, 0);
        _lastSignature = $"init|{lightBar}";

        _notifyIcon = new NotifyIcon
        {
            Icon = _currentIcon,
            Text = "无线外设中心\n点击打开快捷面板 · 双击打开主界面",
            ContextMenuStrip = _menu,
            Visible = true
        };

        _notifyIcon.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
                FlyoutToggleRequested?.Invoke();
        };
        _notifyIcon.MouseDoubleClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
                OpenMainWindowRequested?.Invoke(null);
        };
    }

    public void SyncAutoStartChecked(bool enabled) => _autoStartItem.Checked = enabled;
    public void SyncTaskbarBarChecked(bool enabled) => _taskbarBarToggleItem.Checked = enabled;

    public void UpdateStatus(IReadOnlyList<PeripheralDeviceState> devices)
    {
        if (_disposed) return;

        var activeOnline = devices.Where(d => d.IsActivated && d.IsConnected).ToList();
        var withBat = activeOnline.Where(d => d.HasBatteryValue).ToList();
        int? lowestBat = withBat.Count > 0 ? withBat.Min(d => d.BatteryPercent!.Value) : null;
        bool anyCharging = activeOnline.Any(d => d.IsCharging);
        bool lightBar = ThemeService.SystemPrefersLightTaskbar();

        string sig = $"{lightBar}|{activeOnline.Count}|{(lowestBat.HasValue ? lowestBat.Value / 5 * 5 : -1)}|{anyCharging}";
        if (sig != _lastSignature)
        {
            var nextIcon = RenderHubTrayIcon(lightBar, lowestBat, anyCharging, activeOnline.Count);
            _notifyIcon.Icon = nextIcon;
            _currentIcon?.Dispose();
            _currentIcon = nextIcon;
            _lastSignature = sig;
        }

        string tip = BuildSummaryTooltip(activeOnline);
        if (!string.Equals(_notifyIcon.Text, tip, StringComparison.Ordinal))
            _notifyIcon.Text = tip;
    }

    public void ShowBalloon(string title, string message, ToolTipIcon icon = ToolTipIcon.Info)
    {
        if (_disposed) return;
        try
        {
            _notifyIcon.BalloonTipTitle = title;
            _notifyIcon.BalloonTipText = message;
            _notifyIcon.BalloonTipIcon = icon;
            _notifyIcon.ShowBalloonTip(3500);
        }
        catch { }
    }

    private static string BuildSummaryTooltip(List<PeripheralDeviceState> online)
    {
        if (online.Count == 0)
            return "无线外设中心\n暂无在线设备 · 点击打开快捷面板";

        var sb = new StringBuilder();
        sb.Append($"无线外设中心 ({online.Count} 台在线)");
        foreach (var dev in online.Take(3))
        {
            string bat = dev.HasBatteryValue
                ? (dev.IsCharging ? $"{dev.BatteryPercent}%⚡" : $"{dev.BatteryPercent}%")
                : (dev.IsCharging ? "充电中" : "在线");
            string name = dev.TitleText.Length > 18 ? dev.TitleText[..17] + "…" : dev.TitleText;
            sb.Append($"\n{name}: {bat}");
        }
        string text = sb.ToString();
        return text.Length > 127 ? text[..127] : text;
    }

    private static Icon RenderHubTrayIcon(bool lightTaskbar, int? lowestBattery, bool anyCharging, int onlineCount)
    {
        using var bmp = new Bitmap(32, 32, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.Clear(Color.Transparent);

            Color fg = lightTaskbar
                ? Color.FromArgb(onlineCount > 0 ? 245 : 175, 24, 28, 36)
                : Color.FromArgb(onlineCount > 0 ? 248 : 180, 244, 247, 252);

            // Sleek wireless arcs
            using var pen = new Pen(fg, 2.5f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawArc(pen, 5f, 4f, 22f, 20f, 215f, 110f);
            g.DrawArc(pen, 9.5f, 9.5f, 13f, 12f, 215f, 110f);
            using var dotBrush = new SolidBrush(fg);
            g.FillEllipse(dotBrush, 13.7f, 16.5f, 4.6f, 4.6f);

            // Bottom battery summary bar
            using var trackBrush = new SolidBrush(lightTaskbar ? Color.FromArgb(65, 24, 28, 36) : Color.FromArgb(75, 244, 247, 252));
            FillRoundedRect(g, trackBrush, 4f, 25f, 24f, 4.2f, 2f);

            if (onlineCount > 0)
            {
                int pct = lowestBattery ?? 100;
                float w = Math.Max(4f, 24f * Math.Clamp(pct, 0, 100) / 100f);
                Color barColor = ResolveBarColor(lowestBattery, anyCharging, lightTaskbar);
                using var fillBrush = new SolidBrush(barColor);
                FillRoundedRect(g, fillBrush, 4f, 25f, w, 4.2f, 2f);
            }

            if (anyCharging)
            {
                using var chg = new SolidBrush(Color.FromArgb(255, 56, 189, 248));
                g.FillEllipse(chg, 24f, 2.5f, 5.5f, 5.5f);
            }
        }
        return BitmapToPngIcon(bmp);
    }

    private static Color ResolveBarColor(int? pct, bool charging, bool light)
    {
        if (charging && !pct.HasValue) return Color.FromArgb(255, 56, 189, 248);
        if (!pct.HasValue) return light ? Color.FromArgb(230, 0, 103, 192) : Color.FromArgb(235, 96, 205, 255);
        int v = pct.Value;
        if (v < 15) return light ? Color.FromArgb(255, 196, 43, 28) : Color.FromArgb(255, 255, 107, 122);
        if (v < 30) return light ? Color.FromArgb(255, 217, 119, 6) : Color.FromArgb(255, 255, 159, 67);
        if (v < 60) return light ? Color.FromArgb(255, 180, 130, 0) : Color.FromArgb(255, 252, 211, 77);
        return light ? Color.FromArgb(255, 15, 123, 15) : Color.FromArgb(255, 108, 203, 95);
    }

    private static void FillRoundedRect(Graphics g, Brush brush, float x, float y, float w, float h, float r)
    {
        float d = Math.Min(r * 2f, Math.Min(w, h));
        using var path = new GraphicsPath();
        path.AddArc(x, y, d, d, 180, 90);
        path.AddArc(x + w - d, y, d, d, 270, 90);
        path.AddArc(x + w - d, y + h - d, d, d, 0, 90);
        path.AddArc(x, y + h - d, d, d, 90, 90);
        path.CloseFigure();
        g.FillPath(brush, path);
    }

    private static Icon BitmapToPngIcon(Bitmap bmp)
    {
        using var pngMs = new MemoryStream();
        bmp.Save(pngMs, ImageFormat.Png);
        byte[] png = pngMs.ToArray();
        using var icoMs = new MemoryStream(22 + png.Length);
        using (var bw = new BinaryWriter(icoMs, Encoding.UTF8, leaveOpen: true))
        {
            bw.Write((ushort)0);
            bw.Write((ushort)1);
            bw.Write((ushort)1);
            bw.Write((byte)bmp.Width);
            bw.Write((byte)bmp.Height);
            bw.Write((byte)0);
            bw.Write((byte)0);
            bw.Write((ushort)1);
            bw.Write((ushort)32);
            bw.Write((uint)png.Length);
            bw.Write(22u);
            bw.Write(png);
        }
        icoMs.Position = 0;
        return new Icon(icoMs);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            _notifyIcon.Visible = false;
            _notifyIcon.Dispose();
            _menu.Dispose();
            _boldMenuFont.Dispose();
            _currentIcon?.Dispose();
        }
        catch { }
    }
}
