using Microsoft.UI.Xaml;

namespace UkePadHub;

public partial class App : Application
{
    private MainWindow? window;
    private Mutex? instance;
    private readonly EventWaitHandle showRequest = new(false, EventResetMode.AutoReset,
        @"Local\UkePadHubShowV1");
    private RegisteredWaitHandle? showListener;
    private readonly string? startupLog = Environment.GetEnvironmentVariable("UKE_HUB_STARTUP_LOG");

    public App()
    {
        try { InitializeComponent(); }
        catch (Exception error) { Log(error.ToString()); throw; }
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        try
        {
            if (Environment.GetCommandLineArgs() is [_, PenFilter.Switch])
            {
                Environment.Exit(PenFilter.Install());
                return;
            }
            instance = new Mutex(true, startupLog is null ? @"Local\UkePad7HubSingleton" : @"Local\UkePadHubWinUIValidation", out bool first);
            bool silent = Environment.GetCommandLineArgs().Contains("--silent");
            if (!first)
            {
                if (!silent && startupLog is null) showRequest.Set();
                instance.Dispose();
                Exit();
                return;
            }
            window = new MainWindow(enableKeyboard: startupLog is null,
                enablePenServices: startupLog is null || Environment.GetEnvironmentVariable("UKE_HUB_TEST_HELPERS") == "1");
            if (startupLog is null)
            {
                var dispatcher = window.DispatcherQueue;
                showListener = ThreadPool.RegisterWaitForSingleObject(showRequest,
                    (_, _) => dispatcher.TryEnqueue(window.ShowConsole), null, Timeout.Infinite, false);
            }
            window.Closed += (_, _) =>
            {
                showListener?.Unregister(null);
                showRequest.Dispose();
                instance.ReleaseMutex();
                instance.Dispose();
            };
            if (!silent || !window.TrayReady) window.Activate();
            Log("Activated WinUI window.");
            if (startupLog != null && Environment.GetCommandLineArgs().Contains("--smoke"))
                _ = SmokeAsync(window);
        }
        catch (Exception error)
        {
            Log(error.ToString());
            throw;
        }
    }

    private async Task SmokeAsync(MainWindow hub)
    {
        try { await hub.VerifyPages(Log); Log("PASS"); }
        catch (Exception ex) { Log(ex.ToString()); }
        finally { hub.Close(); }
    }

    private void Log(string message)
    {
        if (startupLog is not null) File.AppendAllText(startupLog, message + Environment.NewLine);
    }
}
