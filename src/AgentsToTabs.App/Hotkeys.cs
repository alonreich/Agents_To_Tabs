using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace AgentsToTabs.App;

public static class Hotkeys
{
    public const int NextNeedsId = 0xA7A1;
    public const uint ModAlt = 0x1, ModWin = 0x8, ModNoRepeat = 0x4000, KeyA = 0x41;
    private const int WmHotkey = 0x0312;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint key);

    public static bool Registered { get; private set; }

    public static void Attach(Window w, Action onNextNeeds)
    {
        var hwnd = new WindowInteropHelper(w).Handle;
        if (hwnd == IntPtr.Zero) return;
        try { Registered = RegisterHotKey(hwnd, NextNeedsId, ModWin | ModAlt | ModNoRepeat, KeyA); }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { Registered = false; }
        HwndSource.FromHwnd(hwnd)?.AddHook((IntPtr _, int msg, IntPtr wParam, IntPtr _, ref bool handled) =>
        {
            if (msg == WmHotkey && wParam.ToInt32() == NextNeedsId) { handled = true; onNextNeeds(); }
            return IntPtr.Zero;
        });
    }
}
