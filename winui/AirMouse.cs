using Microsoft.UI.Xaml;
using System.Runtime.InteropServices;

namespace UkePadHub;

public sealed partial class MainWindow
{
    // The radio helper owns FE11. The UI owns this short-lived mouse permission.
    private readonly EventWaitHandle airWanted = new(false, EventResetMode.ManualReset, @"Local\UkeAirWantedV1");
    private readonly EventWaitHandle airChanged = new(false, EventResetMode.AutoReset, @"Local\UkeAirChangedV1");
    private readonly EventWaitHandle airReady = new(false, EventResetMode.ManualReset, @"Local\UkeAirReadyV1");
    private EventWaitHandle? airGate;
    private byte[]? standbyMap, ordinaryMap, pointerMap;
    private bool airEnabled, entering;
    private int generation;
    private uint pressed;
    private long pressedAt;
    private string mouseGesture = "";
    private string idleMessage = "";

    [StructLayout(LayoutKind.Explicit, Size = 40)]
    private struct MouseReport
    {
        [FieldOffset(0)] public uint Type;
        [FieldOffset(20)] public uint Flags;
    }

    [DllImport("user32.dll",SetLastError=true)]
    private static extern uint SendInput(uint count, MouseReport[] input, int size);

    private void MouseButton(uint bit, bool down)
    {
        if (((pressed & bit) != 0) == down) return;
        if (SendInput(1,[new MouseReport { Flags = down ? bit : bit << 1 }],40) != 1)
            throw new InvalidOperationException("当前窗口未接受鼠标输入。");
        if (down) { pressed |= bit; pressedAt = Environment.TickCount64; }
        else pressed &= ~bit;
    }

    private void ReleaseMouse()
    {
        foreach (uint bit in new uint[] { 2, 8 })
            try { MouseButton(bit,false); } catch (Exception e) { DriverState.Text = e.Message; }
    }

    private void SetMouseStatus(string text) => DriverState.Text = driverMessage = text;

    private void EndMouse(bool closing = false)
    {
        ++generation;
        entering = false;
        airWanted.Reset();
        airChanged.Set();
        airGate?.Dispose();
        airGate = null;
        ReleaseMouse();
        var target = closing ? ordinaryMap : standbyMap;
        if (target != null) PenButtonDriver.Apply(target);
        SetMouseStatus(idleMessage);
    }

    private async Task ToggleMouse()
    {
        if (!airEnabled || pointerMap == null) return;
        if (airGate != null) { EndMouse(); return; }
        int request = ++generation;
        entering = true;
        SetMouseStatus("正在开启体感鼠标…");
        try
        {
            airWanted.Set();
            airChanged.Set();
            bool ok = await Task.Run(() => airReady.WaitOne(3500));
            if (request != generation || shutdown.IsCancellationRequested) return;
            if (!ok || !airWanted.WaitOne(0)) throw new InvalidOperationException("请确认 M80p 已连接并且笔助手正在运行。");
            PenButtonDriver.Apply(pointerMap);
            airGate = new EventWaitHandle(true,EventResetMode.ManualReset,@"Global\UkeM80pAirStreamV1");
            SetMouseStatus($"体感鼠标已开启 · 书写键左键，截屏键右键，{mouseGesture}退出");
        }
        catch
        {
            EndMouse();
            throw;
        }
        finally { if (request == generation) entering = false; }
    }

    private void CheckMouseConnection()
    {
        if (airGate == null) return;
        if (!airReady.WaitOne(0) || !airWanted.WaitOne(0) ||
            (data.DockKnown != 0 && data.Docked != 0) ||
            (data.PenConnected != 0 && data.PenKind != 1))
            EndMouse();
        if (pressed != 0 && Environment.TickCount64 - pressedAt > 15000) ReleaseMouse();
    }

    private async Task DispatchButton(int id)
    {
        if (id == 1) ShowConsole();
        else if (id == 2) await ToggleMouse();
        else if (airGate != null && id is >= 3 and <= 6)
            MouseButton(id < 5 ? 2u : 8u, id is 3 or 5);
    }
}
