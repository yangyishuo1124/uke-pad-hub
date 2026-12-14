using System.Runtime.InteropServices;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using Windows.System;

namespace UkePadHub;

internal record KeyboardRule(uint Trigger, int Action, uint Target, bool Enabled);

internal sealed class KeyboardService : IDisposable
{
    private readonly string Settings;
    private const uint Ctrl = 1u << 16, Alt = 1u << 17, Shift = 1u << 18, Win = 1u << 19;
    public static readonly string[] Actions = ["映射到按键", "区域截屏", "任务视图", "显示桌面", "静音", "播放／暂停",
        "下一曲", "上一曲", "调亮键盘背光", "调暗键盘背光"];
    public List<KeyboardRule> Rules { get; } = [];
    public bool Enabled { get; private set; } = true;
    public bool Editing { get; set; }
    private readonly Hook callback;
    private nint hook;
    private SafeFileHandle? keyboard;
    private readonly uint[] held = new uint[256];
    private readonly bool[] consumed = new bool[256];

    public KeyboardService(string settings = @"Software\UkePadHub")
    {
        Settings = settings;
        callback = OnKeyboard;
        using var key = Registry.CurrentUser.OpenSubKey(Settings);
        Enabled = key?.GetValue("RemapEnabled") is not 0;
        int count = key?.GetValue("RuleCount") is int n ? Math.Clamp(n, 0, 1024) : 0;
        for (int i = 0; i < count; i++)
        {
            if (key?.GetValue($"Rule{i}") is not byte[] { Length: 16 } bytes) continue;
            int action = BitConverter.ToInt32(bytes, 4);
            if (action < 0 || action >= Actions.Length) continue;
            Rules.Add(new(BitConverter.ToUInt32(bytes, 0), action, BitConverter.ToUInt32(bytes, 8),
                          BitConverter.ToUInt32(bytes, 12) != 0));
        }
        if (key?.GetValue("RuleCount") is null && key?.GetValue("KbdBlDefaultsSeeded") is not 1)
        {
            foreach (var rule in new[] { new KeyboardRule(Win | Ctrl | 0x26, 8, 0, true), new KeyboardRule(Win | Ctrl | 0x28, 9, 0, true) })
                if (!Rules.Any(existing => existing.Trigger == rule.Trigger)) Rules.Add(rule);
        }
    }

    public void Start()
    {
        if (hook == 0) hook = SetWindowsHookEx(13, callback, GetModuleHandle(null), 0);
        RefreshBacklight();
    }
    public void SetEnabled(bool enabled) { Enabled = enabled; Save(); RefreshBacklight(); }
    public void Add(KeyboardRule rule)
    {
        int existing = Rules.FindIndex(item => item.Trigger == rule.Trigger);
        if (existing < 0) Rules.Add(rule); else Rules[existing] = rule;
        Save();
        RefreshBacklight();
    }
    public void Toggle(int index) { Rules[index] = Rules[index] with { Enabled = !Rules[index].Enabled }; Save(); RefreshBacklight(); }
    public void Delete(int index) { Rules.RemoveAt(index); Save(); RefreshBacklight(); }
    private void Save()
    {
        using var key = Registry.CurrentUser.CreateSubKey(Settings);
        key.SetValue("RemapEnabled", Enabled ? 1 : 0);
        key.SetValue("KbdBlDefaultsSeeded", 1);
        int oldCount = Math.Clamp(key.GetValue("RuleCount") as int? ?? 0, 0, 1024);
        for (int i = 0; i < Rules.Count; i++)
        {
            var rule = Rules[i];
            var bytes = new byte[16];
            uint[] values = [rule.Trigger, (uint)rule.Action, rule.Target, rule.Enabled ? 1u : 0u];
            Buffer.BlockCopy(values, 0, bytes, 0, bytes.Length);
            key.SetValue($"Rule{i}", bytes);
        }
        key.SetValue("RuleCount", Rules.Count);
        for (int i = Rules.Count; i < oldCount; ++i) key.DeleteValue($"Rule{i}", false);
        key.Flush();
    }

    public void RefreshBacklight()
    {
        if (!Enabled || hook == 0 || !Rules.Any(r => r.Enabled && r.Action is 8 or 9))
        {
            ReleaseBacklight();
            return;
        }
        if (keyboard is not null) return;
        var handle = Hardware.OpenKeyboard();
        if (!handle.IsInvalid && Hardware.ClaimBacklight(handle, true)) keyboard = handle;
        else handle.Dispose();
    }
    private void ReleaseBacklight()
    {
        if (keyboard is null) return;
        Hardware.ClaimBacklight(keyboard, false);
        keyboard.Dispose();
        keyboard = null;
    }

    public static uint Capture(VirtualKey key)
    {
        uint vk = (uint)key;
        return vk is 0 or 0x10 or 0x11 or 0x12 or 0x5b or 0x5c or (>= 0xa0 and <= 0xa5)
            ? 0 : vk | Modifiers();
    }
    private static uint Modifiers() => (Down(0x11) ? Ctrl : 0) | (Down(0x12) ? Alt : 0) |
        (Down(0x10) ? Shift : 0) | (Down(0x5b) || Down(0x5c) ? Win : 0);
    private static bool Down(int code) => GetAsyncKeyState(code) < 0;
    public static string DescribeTrigger(uint code)
    {
        var parts = new List<string>();
        if ((code & Win) != 0) parts.Add("Win");
        if ((code & Ctrl) != 0) parts.Add("Ctrl");
        if ((code & Alt) != 0) parts.Add("Alt");
        if ((code & Shift) != 0) parts.Add("Shift");
        parts.Add(((VirtualKey)(code & 0xffff)).ToString());
        return string.Join(" + ", parts);
    }
    public static string DescribeAction(KeyboardRule rule) =>
        rule.Action == 0 ? DescribeTrigger(rule.Target) : Actions[rule.Action];

    private nint OnKeyboard(int code, nint message, nint data)
    {
        if (code < 0) return CallNextHookEx(hook, code, message, data);
        uint vk = (uint)Marshal.ReadInt32(data);
        int flags = Marshal.ReadInt32(data, 8);
        if (vk >= held.Length || (flags & 0x10) != 0) return CallNextHookEx(hook, code, message, data);
        bool up = message == 0x101 || message == 0x105;
        if (up && consumed[vk])
        {
            if (held[vk] != 0) Emit(held[vk], true);
            consumed[vk] = false;
            held[vk] = 0;
            return 1;
        }
        if (up || Editing || !Enabled) return CallNextHookEx(hook, code, message, data);
        if (consumed[vk])
        {
            // Ignore auto-repeat.
            return 1;
        }
        uint combo = vk | Modifiers();
        var rule = Rules.Find(r => r.Enabled && r.Trigger == combo) ?? Rules.Find(r => r.Enabled && r.Trigger == vk);
        if (rule is null) return CallNextHookEx(hook, code, message, data);
        if (rule.Action is 8 or 9 && keyboard is null) return CallNextHookEx(hook, code, message, data);
        consumed[vk] = true;
        if (rule.Action == 0)
        {
            held[vk] = rule.Target;
            Emit(rule.Target, false);
        }
        else if (rule.Action is 8 or 9)
        {
            var handle = keyboard!;
            uint action = (uint)rule.Action;
            _ = Task.Run(() => { try { Hardware.StepBacklight(handle, action == 8); } catch (ObjectDisposedException) { } });
        }
        else
        {
            uint[] keys = rule.Action switch
            {
                1 => [0x5b, 0x10, 0x53], 2 => [0x5b, 9], 3 => [0x5b, 0x44], 4 => [0xad],
                5 => [0xb3], 6 => [0xb0], 7 => [0xb1], _ => []
            };
            var injected = keys.Where(key => !Down((int)key)).ToArray();
            foreach (uint key in injected) Emit(key, false);
            foreach (uint key in injected.Reverse()) Emit(key, true);
        }
        return 1;
    }

    private static void Emit(uint vk, bool up)
    {
        uint extended = vk is >= 0x21 and <= 0x2e or >= 0x5b and <= 0x5d or 0x6f or 0xa3 or 0xa5 ? 1u : 0u;
        keybd_event((byte)vk, 0, extended | (up ? 2u : 0u), 0);
    }

    public void Dispose()
    {
        if (hook != 0) UnhookWindowsHookEx(hook);
        hook = 0;
        foreach (uint vk in held) if (vk != 0) Emit(vk, true);
        ReleaseBacklight();
    }

    private delegate nint Hook(int code, nint message, nint data);
    [DllImport("user32.dll", SetLastError = true)] private static extern nint SetWindowsHookEx(int kind, Hook callback, nint module, uint thread);
    [DllImport("user32.dll")] private static extern nint CallNextHookEx(nint hook, int code, nint message, nint data);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(nint hook);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern void keybd_event(byte key, byte scan, uint flags, nuint extra);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern nint GetModuleHandle(string? module);
}
