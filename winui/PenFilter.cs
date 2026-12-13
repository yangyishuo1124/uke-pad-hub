using Microsoft.Win32;
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace UkePadHub;

internal static class PenFilter
{
    internal const string Switch = "--repair-m80p-filter";
    private const string Hardware = @"BTHLEDevice\{00001812-0000-1000-8000-00805f9b34fb}_Dev_VID&010022_PID&4d80";
    private const string Service = "uke_pen_hidfix";
    private const string Control = @"SYSTEM\CurrentControlSet\";

    internal sealed record State(string Message, string? Target = null, string? Inf = null, bool Bound = false)
    {
        public bool Repairable => Target != null && Inf != null;
    }

    // Use the installed service's own DriverStore package, never a path supplied by the caller.
    private static string? Package()
    {
        using var service = Registry.LocalMachine.OpenSubKey(Control + @"Services\" + Service);
        const string prefix = @"\SystemRoot\System32\DriverStore\FileRepository\";
        if (service?.GetValue("ImagePath") is not string image ||
            !image.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return null;
        var parts = image[prefix.Length..].Split('\\');
        if (parts.Length != 2 || !parts[0].StartsWith(Service + ".inf_arm64_", StringComparison.OrdinalIgnoreCase) ||
            !parts[1].Equals(Service + ".sys", StringComparison.OrdinalIgnoreCase)) return null;
        var dir = Path.Combine(Environment.SystemDirectory, "DriverStore", "FileRepository", parts[0]);
        var inf = Path.Combine(dir, Service + ".inf");
        return File.Exists(inf) && File.Exists(Path.Combine(dir, parts[1])) ? inf : null;
    }

    internal static State Inspect()
    {
        try
        {
            using var bus = Registry.LocalMachine.OpenSubKey(Control + @"Enum\BTHLEDevice");
            State? result = null;
            foreach (var model in bus?.GetSubKeyNames() ?? Array.Empty<string>())
            {
                if (!model.StartsWith(Hardware.Split('\\')[1] + "_", StringComparison.OrdinalIgnoreCase)) continue;
                using var devices = bus!.OpenSubKey(model);
                foreach (var instance in devices?.GetSubKeyNames() ?? Array.Empty<string>())
                {
                    string id = @"BTHLEDevice\" + model + "\\" + instance;
                    if (CM_Locate_DevNodeW(out uint node, id, 0) != 0) continue;
                    using var device = devices!.OpenSubKey(instance);
                    if (device?.GetValue("HardwareID") is not string[] ids ||
                        !Array.Exists(ids, x => x.Equals(Hardware, StringComparison.OrdinalIgnoreCase))) continue;
                    if (result != null) return new("检测到多支 M80p，请只连接需要修复的一支。");
                    if (CM_Get_DevNode_Status(out uint flags, out uint problem, node, 0) != 0 ||
                        (flags & 8) == 0 || problem != 0)
                        return new($"M80p 设备未正常启动（{problem}），请重新连接。");
                    if (device.GetValue("LowerFilters") is string[] filters &&
                        Array.Exists(filters, x => x.Equals(Service, StringComparison.OrdinalIgnoreCase)))
                    {
                        result = new("M80p 按键过滤器已绑定。", Bound: true);
                        continue;
                    }
                    using var driver = Registry.LocalMachine.OpenSubKey(Control + @"Control\Class\" + device.GetValue("Driver"));
                    string? target = Array.Find(ids, x => x.StartsWith(Hardware + "_REV&", StringComparison.OrdinalIgnoreCase));
                    if (!string.Equals(driver?.GetValue("InfPath") as string, "hidbthle.inf", StringComparison.OrdinalIgnoreCase) ||
                        target == null)
                        return new("M80p 当前驱动不支持自动修复。");
                    var inf = Package();
                    result = inf == null ? new("M80p 缺少本机 UKE 笔过滤器包，请先安装 uke_pen_hidfix。")
                        : new("M80p 正在使用通用驱动，按键映射可能失效。修复需管理员权限，笔会短暂断开。", target, inf);
                }
            }
            return result ?? new("");
        }
        catch (Exception e) { return new("无法检查 M80p 过滤器：" + e.Message); }
    }

    internal static async Task<int> RequestAsync()
    {
        try
        {
            using var child = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, Switch)
                { UseShellExecute = true, Verb = "runas" });
            if (child == null) return 1;
            await child.WaitForExitAsync();
            return child.ExitCode;
        }
        catch (Win32Exception e) { return e.NativeErrorCode; }
    }

    internal static int Install()
    {
        var state = Inspect();
        if (state.Bound) return 0;
        if (!state.Repairable) return 1168;
        // INSTALLFLAG_FORCE is needed because Windows ranks hidbthle.inf first.
        if (!UpdateDriverForPlugAndPlayDevicesW(IntPtr.Zero, state.Target!, state.Inf!, 1, out bool reboot))
            return Marshal.GetLastWin32Error();
        return reboot ? 3010 : 0;
    }

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint CM_Locate_DevNodeW(out uint node, string id, uint flags);
    [DllImport("cfgmgr32.dll")]
    private static extern uint CM_Get_DevNode_Status(out uint status, out uint problem, uint node, uint flags);
    [DllImport("newdev.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool UpdateDriverForPlugAndPlayDevicesW(IntPtr hwnd, string hardwareId,
        string inf, uint flags, out bool reboot);
}
