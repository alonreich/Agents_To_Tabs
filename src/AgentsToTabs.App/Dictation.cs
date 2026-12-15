using System.Runtime.InteropServices;

namespace AgentsToTabs.App;

public static class Dictation
{
    [StructLayout(LayoutKind.Sequential)]
    private struct KeybdInput
    {
        public ushort Vk;
        public ushort Scan;
        public uint Flags;
        public uint Time;
        public IntPtr Extra;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput
    {
        public int Dx;
        public int Dy;
        public uint Data;
        public uint Flags;
        public uint Time;
        public IntPtr Extra;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MouseInput Mouse;
        [FieldOffset(0)] public KeybdInput Keyboard;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyInput
    {
        public uint Type;
        public InputUnion U;
    }

    private const uint INPUT_KEYBOARD = 1, KEYEVENTF_KEYUP = 2;
    private const ushort VK_LWIN = 0x5B, VK_H = 0x48;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, KeyInput[] inputs, int size);

    public static bool StartVoiceTyping()
    {
        KeyInput Key(ushort vk, bool up) => new() { Type = INPUT_KEYBOARD, U = new InputUnion { Keyboard = new KeybdInput { Vk = vk, Flags = up ? KEYEVENTF_KEYUP : 0 } } };
        var inputs = new[] { Key(VK_LWIN, false), Key(VK_H, false), Key(VK_H, true), Key(VK_LWIN, true) };
        try { return SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<KeyInput>()) == inputs.Length; }
        catch { return false; }
    }
}
