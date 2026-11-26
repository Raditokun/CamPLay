using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace Camplay;

// Raw input receives button edges in the background without consuming them.
internal sealed class ArtworkInput(HwndSource source, Action<ArtworkButton, bool, ShortcutModifiers> input) : IDisposable
{
    private const int WmInput = 0x00FF;
    private const uint InputData = 0x10000003;
    private const uint InputSink = 0x00000100;
    private const uint Remove = 0x00000001;
    private static readonly uint HeaderSize = (uint)Marshal.SizeOf<RawHeader>();
    private static readonly uint PacketSize = (uint)Marshal.SizeOf<RawPacket>();
    private static readonly (ushort Flag, int Code)[] MouseButtons = [(1, 1), (4, 2), (16, 4), (64, 5), (256, 6)];
    private bool listening;

    public bool SetListening(bool enabled)
    {
        if (listening == enabled) return true;
        var flags = enabled ? InputSink : Remove;
        var target = enabled ? source.Handle : IntPtr.Zero;
        RawDevice[] devices = [new(1, 6, flags, target), new(1, 2, flags, target)];
        if (!RegisterRawInputDevices(devices, (uint)devices.Length, (uint)Marshal.SizeOf<RawDevice>())) return false;
        if (enabled) source.AddHook(ReadInput);
        else source.RemoveHook(ReadInput);
        listening = enabled;
        return true;
    }

    public static ShortcutModifiers Modifiers()
    {
        static bool Down(int code) => GetAsyncKeyState(code) < 0;
        var result = ShortcutModifiers.None;
        if (Down(0x10)) result |= ShortcutModifiers.Shift;
        if (Down(0x11)) result |= ShortcutModifiers.Control;
        if (Down(0x12)) result |= ShortcutModifiers.Alt;
        if (Down(0x5B) || Down(0x5C)) result |= ShortcutModifiers.Windows;
        return result;
    }

    private IntPtr ReadInput(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message != WmInput) return IntPtr.Zero;
        var size = PacketSize;
        var read = GetRawInputData(lParam, InputData, out var packet, ref size, HeaderSize);
        if (read == uint.MaxValue || read < HeaderSize) return IntPtr.Zero;

        if (packet.Header.Type == 1 && read >= HeaderSize + 16)
        {
            var key = packet.Body.Keyboard;
            if (key.VirtualKey is > 0 and < 0xFF && !ArtworkRule.IsModifierKey(key.VirtualKey))
                input(new(false, key.VirtualKey), (key.Flags & 1) == 0, Modifiers());
        }
        else if (packet.Header.Type == 0 && read >= HeaderSize + 24)
        {
            var flags = packet.Body.MouseButtonFlags;
            foreach (var (down, code) in MouseButtons)
            {
                if ((flags & down) != 0) input(new(true, code), true, ShortcutModifiers.None);
                if ((flags & (down << 1)) != 0) input(new(true, code), false, ShortcutModifiers.None);
            }
        }
        return IntPtr.Zero;
    }

    public void Dispose() => SetListening(false);

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct RawDevice(ushort page, ushort usage, uint flags, IntPtr target)
    {
        private readonly ushort usagePage = page;
        private readonly ushort usageId = usage;
        private readonly uint registrationFlags = flags;
        private readonly IntPtr window = target;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawHeader
    {
        public uint Type;
        public uint Size;
        public IntPtr Device;
        public IntPtr Parameter;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawKeyboard
    {
        public ushort ScanCode;
        public ushort Flags;
        public ushort Reserved;
        public ushort VirtualKey;
        public uint Message;
        public uint Extra;
    }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct RawBody
    {
        [FieldOffset(0)] public RawKeyboard Keyboard;
        [FieldOffset(4)] public ushort MouseButtonFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawPacket
    {
        public RawHeader Header;
        public RawBody Body;
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterRawInputDevices([In] RawDevice[] devices, uint count, uint size);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern uint GetRawInputData(IntPtr input, uint command, out RawPacket packet, ref uint size, uint headerSize);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern short GetAsyncKeyState(int key);
}
