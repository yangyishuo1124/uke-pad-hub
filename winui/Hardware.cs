using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace UkePadHub;

[StructLayout(LayoutKind.Sequential)]
internal struct Snapshot
{
    public int Battery, BatteryMv, BatteryMa, BatteryTemp, BatteryHealth, Cycles;
    public int Charging, WattsTenths, PolicyKnown, Speed, Cap, Paused;
    public int PenKind, PenConnected, PenBattery, DockKnown, Docked, DockBattery;
    public int PogoKnown, Pogo, KeyboardReady, KeyboardAuth, TabletHall, KeyboardSuppressed;
    public int TemperatureKnown, Cpu, Gpu, Ddr, PenRadioRunning, PenDriverReady;
    public int ChargeProtocol, AdapterMv, AdapterMa, DockMismatch, RateMw;
}

internal static class Hardware
{
    [DllImport("UkeHardware.dll")]
    private static extern void HubRead(out Snapshot snapshot);
    [DllImport("UkeHardware.dll", EntryPoint = "HubReadFocusBattery")]
    internal static extern int ReadFocusBattery();

    internal static Snapshot Read() { HubRead(out var snapshot); return snapshot; }
    internal static bool ApplyCharge(int speed, int cap) =>
        Send(@"\\.\UkeBattery", Control(0x22, 0x803), Words(1, speed, cap, 0));
    internal static bool SendIr() =>
        Send(@"\\.\UkeIr", Control(0x22, 0x821), Words(0x0c00, 38000, 33));
    private static uint Control(uint device, uint function) => (device << 16) | (function << 2);
    private static byte[] Words(params int[] values)
    {
        var bytes = new byte[values.Length * sizeof(int)];
        Buffer.BlockCopy(values, 0, bytes, 0, bytes.Length);
        return bytes;
    }
    private static bool Send(string path, uint code, byte[] bytes)
    {
        using var handle = Open(path);
        return !handle.IsInvalid && DeviceIoControl(handle, code, bytes, (uint)bytes.Length, 0, 0, out _, 0);
    }
    internal static SafeFileHandle OpenKeyboard() => Open(@"\\.\UkeKbd");
    internal static bool ClaimBacklight(SafeFileHandle handle, bool claim) =>
        DeviceIoControl(handle, Control(0x8011, 0x801), Words(claim ? 1 : 0), 4, 0, 0, out _, 0);
    internal static bool StepBacklight(SafeFileHandle handle, bool increase) =>
        DeviceIoControl(handle, Control(0x8011, 0x802), Words(increase ? 1 : 2), 4, 0, 0, out _, 0);
    private static SafeFileHandle Open(string name) => CreateFile(name, 0xc0000000, 3, 0, 3, 0, 0);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string name, uint access, uint share, nint security, uint creation, uint flags, nint template);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(SafeFileHandle handle, uint code, byte[] input, uint inputSize,
        nint output, uint outputSize, out uint count, nint overlapped);
}
