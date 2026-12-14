using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;

namespace AgentsToTabs.App;

/// <summary>
/// Colors the native Windows 11 title bar to match the app theme (slate dark / light), with rounded corners.
/// Uses documented DWM window attributes; on older Windows the calls simply fail and the default frame stays.
/// </summary>
public static class WindowTheme
{
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20, DWMWA_WINDOW_CORNER_PREFERENCE = 33, DWMWA_BORDER_COLOR = 34,
        DWMWA_CAPTION_COLOR = 35, DWMWA_TEXT_COLOR = 36, DWMWCP_ROUND = 2;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    /// <summary>Resolves "system" to dark or light from the Windows app-mode setting (read only).</summary>
    public static string Resolve(string? setting)
    {
        if (setting is "dark" or "light" or "contrast") return setting;
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return k?.GetValue("AppsUseLightTheme") is int v && v == 1 ? "light" : "dark";
        }
        catch { return "dark"; }
    }

    public static void Attach(Window w, Func<string?> currentSetting)
    {
        if (new WindowInteropHelper(w).Handle != IntPtr.Zero) Apply(w, Resolve(currentSetting()));
        else w.SourceInitialized += (_, _) => Apply(w, Resolve(currentSetting()));
    }

    public static void Apply(Window w, string theme)
    {
        var (caption, text, border, bg) = theme switch
        {
            "light" => (0xE2E8F0, 0x0F172A, 0xCBD5E1, "#F8FAFC"),
            "contrast" => (0x000000, 0xFFFFFF, 0xFFFFFF, "#000000"),
            _ => (0x1E293B, 0xE2E8F0, 0x334155, "#1E293B"),
        };
        try { w.Background = (Brush)new BrushConverter().ConvertFromString(bg)!; } catch { }
        var hwnd = new WindowInteropHelper(w).Handle;
        if (hwnd == IntPtr.Zero) return;
        Set(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, theme == "light" ? 0 : 1);
        Set(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, DWMWCP_ROUND);
        Set(hwnd, DWMWA_CAPTION_COLOR, ToColorRef(caption));
        Set(hwnd, DWMWA_TEXT_COLOR, ToColorRef(text));
        Set(hwnd, DWMWA_BORDER_COLOR, ToColorRef(border));
    }

    private static void Set(IntPtr hwnd, int attr, int value)
    {
        try { DwmSetWindowAttribute(hwnd, attr, ref value, sizeof(int)); } catch { /* unsupported OS */ }
    }

    /// <summary>0xRRGGBB → COLORREF 0x00BBGGRR.</summary>
    private static int ToColorRef(int rgb) => ((rgb & 0xFF) << 16) | (rgb & 0xFF00) | ((rgb >> 16) & 0xFF);
}
