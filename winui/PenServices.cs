using System.Runtime.InteropServices;

namespace UkePadHub;

internal static class PenServices
{
    [DllImport("UkeHardware.dll")] private static extern int HubRunBridge();
    [DllImport("UkeHardware.dll")] private static extern int HubRunRadio();
    [DllImport("UkeHardware.dll")] private static extern int HubRunPairing(int dryRun);
    [DllImport("UkeHardware.dll")] private static extern void HubStopBridge();
    [DllImport("UkeHardware.dll")] private static extern void HubStopRadio();
    [DllImport("UkeHardware.dll")] internal static extern void HubRetryPair();

    private static readonly object Gate = new();
    private static Task<int>? bridge, radio, pair;
    private static bool closing;
    internal static bool BridgeRunning => bridge is { IsCompleted: false };
    internal static bool RadioRunning => radio is { IsCompleted: false };
    internal static bool PairRunning => pair is { IsCompleted: false };

    private static Task<int> Launch(Func<int> run) =>
        Task.Factory.StartNew(run, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

    internal static string Start()
    {
        lock (Gate)
        {
            if (closing) return "正在退出";
            if (!BridgeRunning) bridge = Launch(HubRunBridge);
            if (!RadioRunning) radio = Launch(HubRunRadio);
            if (!PairRunning)
            {
                int dryRun = Environment.GetEnvironmentVariable("UKE_HUB_TEST_HELPERS") == "1" ? 1 : 0;
                pair = Launch(() => HubRunPairing(dryRun));
            }
            return "已请求启动内置笔服务";
        }
    }

    internal static void Stop()
    {
        lock (Gate)
        {
            closing = true;
            if (BridgeRunning) HubStopBridge();
            if (RadioRunning) HubStopRadio();
            if (PairRunning && EventWaitHandle.TryOpenExisting(@"Local\UkeHubPairStop", out var stop))
            {
                using (stop) stop.Set();
            }
        }
    }
}
