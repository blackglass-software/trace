using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Blackglass.Trace;

/// <summary>Light and dark colours, following the Windows app theme.</summary>
internal static class Theme
{
    private static readonly (string Key, string Dark, string Light)[] Colours =
    [
        ("Bg", "#1B1B1D", "#FFFFFF"),
        ("Surface", "#242427", "#F3F3F5"),
        ("Border", "#3A3A3F", "#D6D6DC"),
        ("Text", "#E4E4E7", "#1B1B1F"),
        ("TextDim", "#9A9AA2", "#6A6A73"),
        ("Accent", "#4C9FFF", "#0B62D6"),
        ("InputBg", "#151517", "#FFFFFF"),
        ("RowHover", "#2A2A2F", "#EEF1F6"),
        ("RowSelected", "#1F4A7A", "#CFE3FF"),
        ("RowSelectedInactive", "#35353B", "#E4E4E9"),
        ("ErrorRow", "#4A1F1F", "#FDE3E0"),
        ("WarningRow", "#463A14", "#FFF3C4"),
        ("ScrollThumb", "#56565D", "#B9B9C1"),
        ("ScrollThumbHover", "#74747C", "#93939C"),
        ("InfoIcon", "#4C9FFF", "#2B7DE0"),
        ("WarningIcon", "#E0A91B", "#C98A00"),
        ("ErrorIcon", "#F0625D", "#D3352F"),
        ("TabActive", "#1B1B1D", "#FFFFFF"),
    ];

    public static bool IsDark { get; private set; }

    public static void Apply()
    {
        IsDark = ReadIsDark();
        ResourceDictionary resources = Application.Current.Resources;
        foreach ((string key, string dark, string light) in Colours)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(IsDark ? dark : light));
            brush.Freeze();
            resources[key] = brush;
        }

        foreach (Window window in Application.Current.Windows)
        {
            ApplyTitleBar(window);
        }
    }

    public static void WatchForChanges(Dispatcher dispatcher)
    {
        SystemEvents.UserPreferenceChanged += (_, e) =>
        {
            if (e.Category == UserPreferenceCategory.General)
            {
                dispatcher.BeginInvoke(() =>
                {
                    if (ReadIsDark() != IsDark)
                    {
                        Apply();
                    }
                });
            }
        };
    }

    /// <summary>Makes the window's title bar match the theme.</summary>
    public static void ApplyTitleBar(Window window)
    {
        IntPtr handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero)
        {
            return;
        }

        int value = IsDark ? 1 : 0;
        const int UseImmersiveDarkMode = 20;
        _ = DwmSetWindowAttribute(handle, UseImmersiveDarkMode, ref value, sizeof(int));
    }

    private static bool ReadIsDark()
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int value && value == 0;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or System.IO.IOException)
        {
            return false;
        }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}
