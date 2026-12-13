using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Win32;
using Windows.Graphics;

namespace UkePadHub;

public sealed partial class MainWindow
{
    private const string AlertKey = @"Software\XiaomiPad7WoA\Alerts";
    private Window? alertWindow;
    private int alertGeneration;
    private int? lastDock, lastPower;
    private long mismatchSince, powerSince;
    private int pendingPower = int.MinValue;
    private bool warnedMismatch;
    private void LoadAlerts()
    {
        using var key = Registry.CurrentUser.OpenSubKey(AlertKey);
        AlertsEnabled.IsOn = Get(key, "Enabled", 1) != 0;
        PenAlerts.IsOn = Get(key, "Pen", 1) != 0;
        PowerAlerts.IsOn = Get(key, "Power", 1) != 0;
        BackgroundMode.IsOn = Get(key, "Background", 0) != 0;
    }

    private void AlertChanged(object sender, RoutedEventArgs args)
    {
        if (!initialized) return;
        using var key = Registry.CurrentUser.CreateSubKey(AlertKey);
        key.SetValue("Enabled", AlertsEnabled.IsOn ? 1 : 0);
        key.SetValue("Pen", PenAlerts.IsOn ? 1 : 0);
        key.SetValue("Power", PowerAlerts.IsOn ? 1 : 0);
        key.SetValue("Background", BackgroundMode.IsOn ? 1 : 0);
    }

    private void PreviewAlert(object sender, RoutedEventArgs args) => Notify("提醒预览", "手写笔和充电提醒将在这里显示");

    private async void Notify(string title, string detail)
    {
        int ticket = ++alertGeneration;
        if (alertWindow == null)
        {
            alertWindow = new Window { Title = "小米平板 7 提醒", SystemBackdrop = new Microsoft.UI.Xaml.Media.MicaBackdrop() };
            alertWindow.Closed += (_, _) => alertWindow = null;
            var app = alertWindow.AppWindow;
            app.IsShownInSwitchers = false;
            var presenter = OverlappedPresenter.Create();
            presenter.SetBorderAndTitleBar(false, false);
            presenter.IsResizable = false;
            presenter.IsAlwaysOnTop = true;
            app.SetPresenter(presenter);
        }
        var panel = new StackPanel { Padding = new Thickness(18, 12, 18, 12), Spacing = 4 };
        panel.Children.Add(new TextBlock { Text = title, FontSize = 18 });
        panel.Children.Add(new TextBlock { Text = detail, TextWrapping = TextWrapping.Wrap });
        alertWindow.Content = panel;
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest).WorkArea;
        double scale = GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this)) / 96.0;
        int width = Math.Min(area.Width, (int)(370 * scale));
        int height = (int)(106 * scale);
        alertWindow.AppWindow.MoveAndResize(new RectInt32(area.X + area.Width - width - 12,
            area.Y + area.Height - height - 12, width, height));
        alertWindow.AppWindow.Show(false);
        await Task.Delay(3600);
        if (ticket == alertGeneration) alertWindow?.AppWindow.Hide();
    }

    private async void RetryPair(object sender, RoutedEventArgs args)
    {
        RetryButton.IsEnabled = false;
        try
        {
            if (EventWaitHandle.TryOpenExisting(@"Local\UkeHubPairRetry", out var retry))
            {
                using (retry) retry.Set();
                for (int i = 0; i < 40 && PenHelpers.PairRunning; i++) await Task.Delay(150);
            }
            if (shutdown.IsCancellationRequested) return;
            var result = await Task.Run(PenHelpers.Start);
            if (!shutdown.IsCancellationRequested) Report("手写笔配对", result, !result.Contains("失败"));
        }
        finally { if (!shutdown.IsCancellationRequested) RetryButton.IsEnabled = true; }
    }

    private void UpdateAlerts(string protocol)
    {
        long now = Environment.TickCount64;
        string input = data.AdapterMv > 0 && data.AdapterMa > 0
            ? $"适配器 {data.AdapterMv / 1000.0:F2} V × {data.AdapterMa / 1000.0:F2} A ≈ {(double)data.AdapterMv * data.AdapterMa / 1000000:F1} W"
            : "适配器功率未知";
        AdapterInfo.Text = data.Charging != 0 ? input : "";
        if (lastPower == null) lastPower = data.ChargeProtocol;
        if (pendingPower != data.ChargeProtocol)
        {
            pendingPower = data.ChargeProtocol;
            powerSince = now;
        }
        if (lastPower != pendingPower && now - powerSince >= 1500)
        {
            lastPower = pendingPower;
            if (AlertsEnabled.IsOn && PowerAlerts.IsOn)
                Notify(data.Charging != 0 ? protocol : "已断开电源", data.Charging != 0 ? input : BatteryPercent.Text);
        }
        if (data.DockKnown != 0 && data.DockMismatch == 0)
        {
            if (lastDock.HasValue && lastDock != data.Docked && AlertsEnabled.IsOn && PenAlerts.IsOn)
                Notify(data.Docked != 0 ? "手写笔已吸附" : "手写笔已取下",
                    data.DockBattery >= 0 ? $"电量 {data.DockBattery}%" : "小米平板 7");
            lastDock = data.Docked;
        }
        if (data.DockMismatch == 0) { mismatchSince = 0; warnedMismatch = false; }
        else if (mismatchSince == 0) mismatchSince = now;
        else if (!warnedMismatch && now - mismatchSince >= 2500)
        {
            warnedMismatch = true;
            if (AlertsEnabled.IsOn && PenAlerts.IsOn) Notify("请检查手写笔位置", "吸附信号异常，请重新对准磁吸区域");
        }
        using var pairing = Registry.CurrentUser.OpenSubKey(@"Software\XiaomiPad7WoA\PenStatus");
        string progress = Get(pairing, "PairProgress", 0) switch
        {
            1 => "等待识别吸附笔的蓝牙地址",
            2 => "正在请求蓝牙配对",
            3 => "配对失败，请重新吸附后重试",
            4 => "蓝牙已配对，等待 HID 设备就绪",
            5 => "未检测到笔的 HID 接口，请检查蓝牙连接",
            6 => "已检测到笔的 HID 接口，等待驱动连接",
            _ => "等待蓝牙配对及 HID 设备就绪"
        };
        PairState.Text = data.PenConnected != 0 ? "手写笔已连接" :
            data.DockMismatch != 0 ? "请调整手写笔位置" :
            data.Docked == 0 ? "首次配对请吸附手写笔" :
            pairRunning ? progress : "配对助手尚未就绪";
        using var status = Registry.CurrentUser.OpenSubKey(@"Software\XiaomiPad7WoA\PenStatus");
        ButtonStatus.Text = "等待手写笔按键";
        if (status?.GetValue("ButtonEvent") is byte[] sample && sample.Length == 24 && radioRunning)
        {
            int code = BitConverter.ToInt32(sample, 8);
            int error = BitConverter.ToInt32(sample, 16);
            string state = sample[12] == 1 ? "按下" : "释放";
            string result = error == 0 ? "驱动已接收" : $"提交失败，错误 {error}";
            ButtonStatus.Text = $"最近按键 0x{code:X2} · {state} · {result} · 事件 {BitConverter.ToUInt32(sample, 0)}";
        }
    }
}
