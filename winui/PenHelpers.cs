using System.ComponentModel;
using System.Diagnostics;

namespace UkePadHub;

/// <summary>Launches only the packaged helpers and reuses existing upstream instances.</summary>
internal sealed class PenHelpers
{
    private const string BridgeMutex = @"Local\UkePenBridgeResident";
    private const string RadioMutex = @"Local\UkePenProRadio";

    private const string PairMutex = @"Local\UkePenAutoPair";
    public static bool PairRunning => IsRunning(PairMutex);

    public static bool BridgeRunning => IsRunning(BridgeMutex);
    public static bool RadioRunning => IsRunning(RadioMutex);

    public static string Start()
    {
        string bridge = StartOne("UkePenBridge.exe", BridgeMutex, "--ble-only", "--no-log");
        string radio = StartOne("UkePenProRadio.exe", RadioMutex);
        string[] pairArgs = Environment.GetEnvironmentVariable("UKE_HUB_TEST_HELPERS") == "1"
            ? ["--require-attach", "--dry-run"] : ["--require-attach"];
        string pair = StartOne("UkePenAutoPair.exe", PairMutex, pairArgs);
        return $"{bridge}；{radio}；{pair}。";
    }

    private static bool IsRunning(string name)
    {
        try
        {
            if (!Mutex.TryOpenExisting(name, out var mutex)) return false;
            mutex.Dispose();
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            // A separately installed elevated instance already owns this session's helper.
            return true;
        }
    }

    private static string StartOne(string name, string mutexName, params string[] arguments)
    {
        string label = name switch { "UkePenBridge.exe" => "笔输入桥接", "UkePenAutoPair.exe" => "自动配对", _ => "触控笔助手" };
        if (IsRunning(mutexName)) return label + "已运行";
        string directory = Path.Combine(AppContext.BaseDirectory, "PenHelpers");
        string executable = Path.Combine(directory, name);
        if (!File.Exists(executable)) return label + "缺少组件";
        var start = new ProcessStartInfo(executable) { WorkingDirectory = directory,
            UseShellExecute = false, CreateNoWindow = true };
        start.Environment["UKE_HUB_PARENT_PID"] = Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture);
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        try
        {
            using var process = Process.Start(start);
            return process is null ? label + "启动失败" : label + "已请求启动";
        }
        catch (Win32Exception error) { return $"{label}启动失败（{error.NativeErrorCode}）"; }
    }
}
