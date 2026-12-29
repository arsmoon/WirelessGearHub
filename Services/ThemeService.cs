using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;

namespace WirelessGearHub.Services;

public static class ThemeService
{
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWA_SYSTEMBACKDROP_TYPE = 38;
    private const int DWMWCP_ROUND = 2;
    public const int DWMSBT_MAINWINDOW = 2;      // Mica
    public const int DWMSBT_TRANSIENTWINDOW = 3; // Acrylic
    public const int DWMSBT_TABBEDWINDOW = 4;    // Mica Alt

    private static bool _listening;

    public static string CurrentMode { get; private set; } = "System";
    public static bool IsLightTheme { get; private set; }
    public static bool IsLightTaskbar { get; private set; }

    public static event Action? ThemeChanged;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint hwnd, int attribute, ref int value, int size);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetColorizationColor(out uint pcrColorization, out bool pfOpaqueBlend);

    public static bool SystemPrefersLightApps()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            if (key?.GetValue("AppsUseLightTheme") is int v) return v == 1;
        }
        catch { }
        return false;
    }

    public static bool SystemPrefersLightTaskbar()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            if (key?.GetValue("SystemUsesLightTheme") is int v) return v == 1;
        }
        catch { }
        return false;
    }

    public static void Initialize(string? mode = "System")
    {
        IsLightTaskbar = SystemPrefersLightTaskbar();
        ApplyMode(string.IsNullOrWhiteSpace(mode) ? "System" : mode);
        if (!_listening)
        {
            _listening = true;
            try { SystemEvents.UserPreferenceChanged += OnSystemPreferenceChanged; } catch { }
        }
    }

    public static void Shutdown()
    {
        if (!_listening) return;
        _listening = false;
        try { SystemEvents.UserPreferenceChanged -= OnSystemPreferenceChanged; } catch { }
    }

    public static void ApplyMode(string mode)
    {
        CurrentMode = mode is "Light" or "Dark" ? mode : "System";
        bool light = CurrentMode == "Light" || (CurrentMode != "Dark" && SystemPrefersLightApps());
        Apply(light);
    }

    public static void Apply(bool light)
    {
        IsLightTheme = light;
        IsLightTaskbar = SystemPrefersLightTaskbar();
        var app = Application.Current;
        if (app == null) return;

        void DoApply()
        {
            var merged = app.Resources.MergedDictionaries;
            for (int i = merged.Count - 1; i >= 0; i--)
            {
                var src = merged[i].Source?.OriginalString;
                if (src != null && (src.Contains("Win11Light", StringComparison.OrdinalIgnoreCase) ||
                                    src.Contains("Win11Dark", StringComparison.OrdinalIgnoreCase)))
                {
                    merged.RemoveAt(i);
                }
            }

            merged.Insert(0, new ResourceDictionary
            {
                Source = new Uri(light ? "Themes/Win11Light.xaml" : "Themes/Win11Dark.xaml", UriKind.Relative)
            });

            ApplySystemAccentBrushes(app, light);

            foreach (Window w in app.Windows)
            {
                if (w.Tag as string != "NoBackdrop")
                    ApplyWindowChrome(w);
            }
            ThemeChanged?.Invoke();
        }

        if (app.Dispatcher.CheckAccess()) DoApply();
        else app.Dispatcher.BeginInvoke(DoApply);
    }

    private static void ApplySystemAccentBrushes(Application app, bool light)
    {
        try
        {
            Color baseAccent = light ? Color.FromRgb(0x00, 0x67, 0xC0) : Color.FromRgb(0x60, 0xCD, 0xFF);
            if (DwmGetColorizationColor(out uint argb, out _) == 0)
            {
                byte r = (byte)((argb >> 16) & 0xFF);
                byte g = (byte)((argb >> 8) & 0xFF);
                byte b = (byte)(argb & 0xFF);
                int maxC = Math.Max(r, Math.Max(g, b));
                int minC = Math.Min(r, Math.Min(g, b));
                int chroma = maxC - minC;
                // If Windows accent color is neutral gray / very low saturation, keep crisp Win11 Fluent Blue
                if (chroma >= 32)
                {
                    double lum = (0.299 * r + 0.587 * g + 0.114 * b) / 255.0;
                    if (!light && lum < 0.52)
                    {
                        r = (byte)Math.Min(255, r + (255 - r) * 0.45);
                        g = (byte)Math.Min(255, g + (255 - g) * 0.45);
                        b = (byte)Math.Min(255, b + (255 - b) * 0.45);
                    }
                    else if (light && lum > 0.62)
                    {
                        r = (byte)(r * 0.72);
                        g = (byte)(g * 0.72);
                        b = (byte)(b * 0.72);
                    }
                    baseAccent = Color.FromRgb(r, g, b);
                }
            }

            var accentBrush = new SolidColorBrush(baseAccent);
            accentBrush.Freeze();
            var accentHover = new SolidColorBrush(Color.FromArgb(0xE0, baseAccent.R, baseAccent.G, baseAccent.B));
            accentHover.Freeze();
            var accentSubtle = new SolidColorBrush(Color.FromArgb(light ? (byte)0x18 : (byte)0x26, baseAccent.R, baseAccent.G, baseAccent.B));
            accentSubtle.Freeze();

            app.Resources["AccentBrush"] = accentBrush;
            app.Resources["AccentHoverBrush"] = accentHover;
            app.Resources["AccentSubtleBrush"] = accentSubtle;
            app.Resources["AccentColor"] = baseAccent;
        }
        catch { }
    }

    public static void ApplyWindowChrome(Window window, int backdropType = DWMSBT_MAINWINDOW)
    {
        try
        {
            nint hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return;

            int dark = IsLightTheme ? 0 : 1;
            DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));

            int corner = DWMWCP_ROUND;
            DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref corner, sizeof(int));

            int backdrop = backdropType;
            DwmSetWindowAttribute(hwnd, DWMWA_SYSTEMBACKDROP_TYPE, ref backdrop, sizeof(int));
        }
        catch { }
    }

    private static void OnSystemPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category != UserPreferenceCategory.General && e.Category != UserPreferenceCategory.Color)
            return;

        bool lightApps = SystemPrefersLightApps();
        bool lightBar = SystemPrefersLightTaskbar();
        bool targetLight = CurrentMode == "Light" || (CurrentMode != "Dark" && lightApps);

        if (targetLight != IsLightTheme || lightBar != IsLightTaskbar)
        {
            Apply(targetLight);
        }
        else
        {
            // Accent color may have changed
            var app = Application.Current;
            app?.Dispatcher.BeginInvoke(() =>
            {
                ApplySystemAccentBrushes(app, IsLightTheme);
                ThemeChanged?.Invoke();
            });
        }
    }
}
