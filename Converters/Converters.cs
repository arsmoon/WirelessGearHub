using System;
using System.Collections.Concurrent;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using WirelessGearHub.Models;

namespace WirelessGearHub.Converters;

public sealed class HexToBrushConverter : IValueConverter
{
    private static readonly ConcurrentDictionary<string, SolidColorBrush> Cache = new(StringComparer.OrdinalIgnoreCase);

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is not string hex || string.IsNullOrWhiteSpace(hex))
            return Brushes.Transparent;

        return Cache.GetOrAdd(hex, static h =>
        {
            try
            {
                var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(h));
                b.Freeze();
                return b;
            }
            catch
            {
                return Brushes.Gray;
            }
        });
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class CategoryToGeometryConverter : IValueConverter
{
    private static readonly Geometry HeadsetGeometry;
    private static readonly Geometry MouseGeometry;
    private static readonly Geometry KeyboardGeometry;
    private static readonly Geometry GamepadGeometry;
    private static readonly Geometry WirelessGeometry;

    static CategoryToGeometryConverter()
    {
        HeadsetGeometry = Geometry.Parse("M12,3A9,9 0 0,0 3,12V19A3,3 0 0,0 6,22H8V14H5V12A7,7 0 0,1 12,5A7,7 0 0,1 19,12V14H16V22H18A3,3 0 0,0 21,19V12A9,9 0 0,0 12,3Z");
        MouseGeometry = Geometry.Parse("M12,2A7,7 0 0,0 5,9V15A7,7 0 0,0 12,22A7,7 0 0,0 19,15V9A7,7 0 0,0 12,2M11,4.07V10H7V9A5,5 0 0,1 11,4.07M13,4.07A5,5 0 0,1 17,9V10H13V4.07M17,15A5,5 0 0,1 12,20A5,5 0 0,1 7,15V12H17V15Z");
        KeyboardGeometry = Geometry.Parse("M4,5A2,2 0 0,0 2,7V17A2,2 0 0,0 4,19H20A2,2 0 0,0 22,17V7A2,2 0 0,0 20,5H4M5,8H7V10H5V8M8,8H10V10H8V8M11,8H13V10H11V8M14,8H16V10H14V8M17,8H19V10H17V8M5,11H7V13H5V11M8,11H10V13H8V11M11,11H13V13H11V11M14,11H16V13H14V11M17,11H19V13H17V11M7,14H17V16H7V14Z");
        GamepadGeometry = Geometry.Parse("M7.97,16L5,19C4.67,19.3 4.23,19.5 3.75,19.5A1.75,1.75 0 0,1 2,17.75V17.5L3,10.12C3.21,7.81 5.14,6 7.5,6H16.5C18.86,6 20.79,7.81 21,10.12L22,17.5V17.75A1.75,1.75 0 0,1 20.25,19.5C19.77,19.5 19.33,19.3 19,19L16.03,16H7.97M7,8V10H5V11H7V13H8V11H10V10H8V8H7M16.5,8A0.75,0.75 0 0,0 15.75,8.75A0.75,0.75 0 0,0 16.5,9.5A0.75,0.75 0 0,0 17.25,8.75A0.75,0.75 0 0,0 16.5,8M14.75,9.75A0.75,0.75 0 0,0 14,10.5A0.75,0.75 0 0,0 14.75,11.25A0.75,0.75 0 0,0 15.5,10.5A0.75,0.75 0 0,0 14.75,9.75M18.25,9.75A0.75,0.75 0 0,0 17.5,10.5A0.75,0.75 0 0,0 18.25,11.25A0.75,0.75 0 0,0 19,10.5A0.75,0.75 0 0,0 18.25,9.75M16.5,11.5A0.75,0.75 0 0,0 15.75,12.25A0.75,0.75 0 0,0 16.5,13A0.75,0.75 0 0,0 17.25,12.25A0.75,0.75 0 0,0 16.5,11.5Z");
        WirelessGeometry = Geometry.Parse("M12,21L15.6,16.2C14.6,15.45 13.35,15 12,15C10.65,15 9.4,15.45 8.4,16.2L12,21M12,3C7.95,3 4.21,4.34 1.2,6.6L3,9C5.5,7.12 8.62,6 12,6C15.38,6 18.5,7.12 21,9L22.8,6.6C19.79,4.34 16.05,3 12,3M12,9C9.3,9 6.81,9.89 4.8,11.4L6.6,13.8C8.1,12.67 9.97,12 12,12C14.03,12 15.9,12.67 17.4,13.8L19.2,11.4C17.19,9.89 14.7,9 12,9Z");
        HeadsetGeometry.Freeze();
        MouseGeometry.Freeze();
        KeyboardGeometry.Freeze();
        GamepadGeometry.Freeze();
        WirelessGeometry.Freeze();
    }

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is DeviceCategory cat ? cat switch
        {
            DeviceCategory.Headset => HeadsetGeometry,
            DeviceCategory.Mouse => MouseGeometry,
            DeviceCategory.Keyboard => KeyboardGeometry,
            DeviceCategory.Gamepad => GamepadGeometry,
            _ => WirelessGeometry
        } : WirelessGeometry;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class BoolToVisibilityConverter : IValueConverter
{
    public bool Invert { get; set; }

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        bool b = value is bool flag && flag;
        if (Invert) b = !b;
        return b ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class PercentToWidthConverter : IValueConverter
{
    public double MaxWidth { get; set; } = 24.0;

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        double max = MaxWidth;
        if (parameter is string s && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var p))
            max = p;
        double pct = value is double d ? d : (value is int i ? i : 0);
        return Math.Max(3.0, Math.Clamp(pct, 0, 100) / 100.0 * max);
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
