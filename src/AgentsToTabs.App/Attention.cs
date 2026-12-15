using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace AgentsToTabs.App;

public static class Attention
{
    [StructLayout(LayoutKind.Sequential)]
    private struct FlashInfo
    {
        public uint Size;
        public IntPtr Hwnd;
        public uint Flags;
        public uint Count;
        public uint Timeout;
    }

    private const uint FLASHW_STOP = 0, FLASHW_ALL = 3, FLASHW_TIMERNOFG = 12;

    [DllImport("user32.dll")]
    private static extern bool FlashWindowEx(ref FlashInfo info);

    public static void Signal(Window w, string kind)
    {
        var hwnd = new WindowInteropHelper(w).Handle;
        if (hwnd == IntPtr.Zero) return;
        if (kind == "needs" && w.IsActive) return;
        var info = new FlashInfo
        {
            Size = (uint)Marshal.SizeOf<FlashInfo>(),
            Hwnd = hwnd,
            Flags = kind == "needs" ? FLASHW_ALL | FLASHW_TIMERNOFG : FLASHW_STOP,
            Count = kind == "needs" ? 5u : 0u,
        };
        try { FlashWindowEx(ref info); } catch { }
    }
}
