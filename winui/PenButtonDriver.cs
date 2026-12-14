using Microsoft.Win32.SafeHandles;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.IO;

namespace UkePadHub;

internal static class PenButtonDriver
{
    // Fixed-width UKE_BUTTON_MAP v1. Nothing here relies on the driver's internal state layout.
    internal const int Size = 48 + 32 * 12;
    private const uint SetMap = 0x22A01C, GetMap = 0x226020, Pop = 0x226024;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string path, uint access, uint share, IntPtr sa,
        uint disposition, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle file, uint code, byte[]? input,
        int inputSize, [Out] byte[]? output, int outputSize, out int returned, IntPtr overlapped);

    private static SafeFileHandle Open(bool write)
    {
        var file = CreateFile(@"\\.\UkePen", write ? 0xC0000000u : 0x80000000u, 3, 0, 3, 0, 0);
        if (file.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
        return file;
    }

    private static byte[] Call(SafeFileHandle file, uint code, int size, byte[]? input = null)
    {
        var output = new byte[size];
        if (!DeviceIoControl(file, code, input, input?.Length ?? 0, output, size, out int count, 0))
        {
            int error = Marshal.GetLastWin32Error();
            if (error is 1 or 50) throw new IOException("请安装支持按键映射的 uke_pen 1.0.0.16 或更新版本。");
            throw new Win32Exception(error);
        }
        if (count != size) throw new IOException("驱动返回的配置长度不正确。");
        return output;
    }

    internal static void Apply(byte[] map)
    {
        using var file = Open(true);
        var current = Call(file, GetMap, Size);
        if (BitConverter.ToUInt32(current) != Size || BitConverter.ToUInt32(current, 4) != 1)
            throw new IOException("按键映射协议版本不匹配。");
        if (current.SequenceEqual(map)) return;
        Call(file, SetMap, 0, map);
        if (!Call(file, GetMap, Size).SequenceEqual(map)) throw new IOException("驱动回读与保存的设置不一致。");
    }

    internal static int PopEvent()
    {
        using var file = Open(false);
        return BitConverter.ToInt32(Call(file, Pop, 4));
    }

    internal static byte[] Build(IEnumerable<(byte Source, byte Trigger, int Action, string Chord)> rows,
        int doubleMs, int holdMs, int debounceMs)
    {
        using var stream = new MemoryStream(new byte[Size], true);
        using var w = new BinaryWriter(stream);
        w.Write(Size); w.Write(1); w.Write(0); w.Write(0);
        w.Write(doubleMs); w.Write(holdMs); w.Write(debounceMs);
        stream.Position = 48;
        int count = 0;
        foreach (var row in rows)
        {
            if (row.Action == 0) continue;
            if (++count > 32) throw new InvalidDataException("映射条目超过 32 条。");
            var (kind, mods, usage) = Resolve(row.Source, row.Action, row.Chord);
            w.Write(row.Source); w.Write(row.Trigger); w.Write((byte)kind); w.Write((byte)mods);
            w.Write((ushort)usage); w.Write((ushort)0); w.Write(0);
        }
        stream.Position = 8; w.Write(count);
        return stream.ToArray();
    }

    // Action ids belong to the UI. The driver sees only HID usages or a numeric notification.
    private static (int, int, int) Resolve(byte source, int id, string chord) => id switch
    {
        1 => (1,1,29), 2 => (1,1,28), 3 => (1,10,22), 4 => (1,0,8), 5 => (1,0,5),
        6 => (1,0,48), 7 => (1,0,47), 8 => (1,0,75), 9 => (1,0,78),
        10 => (2,0,233), 11 => (2,0,234), 12 => (2,0,205), 13 => (1,1,46),
        14 => (1,1,45), 15 => (1,2,67), 16 => (1,12,17),
        17 => (1,8,source switch { 110 => 110, 75 => 111, 78 => 109, _ => throw new InvalidDataException() }),
        18 => (1,9,110), 19 => ParseChord(chord), 20 => (3,0,1),
        >= 21 and <= 25 => (3,0,id - 19),
        _ => throw new InvalidDataException("未知的按键动作。")
    };

    private static (int, int, int) ParseChord(string chord)
    {
        int mods = 0, key = 0;
        foreach (var text in chord.ToUpperInvariant().Split('+', StringSplitOptions.TrimEntries))
        {
            int bit = text switch { "CTRL" => 1, "SHIFT" => 2, "ALT" => 4, "WIN" => 8, _ => 0 };
            if (bit != 0 && (mods & bit) == 0) { mods |= bit; continue; }
            if (key != 0) throw new InvalidDataException("每个组合键只能包含一个主键。");
            key = text switch
            {
                "ENTER" => 40, "ESC" => 41, "BACKSPACE" => 42, "TAB" => 43, "SPACE" => 44,
                "DELETE" => 76, "HOME" => 74, "END" => 77, "UP" => 82, "DOWN" => 81,
                "LEFT" => 80, "RIGHT" => 79, "PAGEUP" => 75, "PAGEDOWN" => 78,
                _ when text.Length == 1 && text[0] is >= 'A' and <= 'Z' => text[0] - 'A' + 4,
                _ when text.Length == 1 && char.IsAsciiDigit(text[0]) => text == "0" ? 39 : text[0] - '1' + 30,
                _ when text.StartsWith('F') && int.TryParse(text[1..], out int n) && n is >= 1 and <= 24 =>
                    n <= 12 ? 57 + n : 91 + n,
                _ => throw new InvalidDataException("无法识别快捷键，请使用 Ctrl+Shift+S 这样的格式。")
            };
        }
        if (key == 0) throw new InvalidDataException("组合键缺少主键。");
        return (1, mods, key);
    }
}
