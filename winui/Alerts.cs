using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Win32;
using Windows.Graphics;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using System.Runtime.InteropServices;

namespace UkePadHub;

public sealed partial class MainWindow
{
    private const string AlertKey = @"Software\XiaomiPad7WoA\Alerts";
    private Window? alertWindow;
    private int alertGeneration;
    private readonly StableSignal<int> dockSignal = new(600);
    private readonly StableSignal<bool> powerSignal = new(700), fullSignal = new(3500);
    private readonly StableSignal<int> protocolSignal = new(600);
    private TextBlock? liveDetail;
    private string liveKind = "";
    private int penLevel = -1;
    private string lastPenName = "手写笔";
    private const string BatteryPath = @"SYSTEM\CurrentControlSet\Services\uke_battery\Parameters";
    private string PenChargeLabel { get; set; } = "充电状态未知";
    [DllImport("user32.dll",EntryPoint="GetWindowLongPtrW")] private static extern nint GetStyle(nint hwnd,int index);
    [DllImport("user32.dll",EntryPoint="SetWindowLongPtrW")] private static extern nint SetStyle(nint hwnd,int index,nint bits);
    private void LoadAlerts()
    {
        using var key = Registry.CurrentUser.OpenSubKey(AlertKey);
        AlertsEnabled.IsOn = Get(key, "Enabled", 1) != 0;
        PenAlerts.IsOn = Get(key, "Pen", 1) != 0;
        PowerAlerts.IsOn = Get(key, "Power", 1) != 0;
        BackgroundMode.IsOn = Get(key, "HideToTray", 1) != 0;
    }

    private void AlertChanged(object sender, RoutedEventArgs args)
    {
        if (!initialized) return;
        using var key = Registry.CurrentUser.CreateSubKey(AlertKey);
        key.SetValue("Enabled", AlertsEnabled.IsOn ? 1 : 0);
        key.SetValue("Pen", PenAlerts.IsOn ? 1 : 0);
        key.SetValue("Power", PowerAlerts.IsOn ? 1 : 0);
        key.SetValue("HideToTray", BackgroundMode.IsOn ? 1 : 0);
    }

    private void PreviewAlert(object sender, RoutedEventArgs args) => Notify("提醒预览", "手写笔和充电提醒将在这里显示");

    private async void Notify(string title, string detail, string kind = "preview")
    {
        if (shutdown.IsCancellationRequested) return;
        int ticket = ++alertGeneration;
        liveKind = kind;
        if (alertWindow == null)
        {
            alertWindow = new Window { Title = "UkePadHub", SystemBackdrop = new DesktopAcrylicBackdrop() };
            alertWindow.Closed += (_, _) => { alertWindow = null; liveDetail = null; };
            var app = alertWindow.AppWindow;
            app.IsShownInSwitchers = false;
            var presenter = OverlappedPresenter.Create();
            presenter.SetBorderAndTitleBar(false, false);
            presenter.IsResizable = false;
            presenter.IsAlwaysOnTop = true;
            app.SetPresenter(presenter);
            var h=WinRT.Interop.WindowNative.GetWindowHandle(alertWindow);
            SetStyle(h,-20,GetStyle(h,-20) | (nint)0x08000080); // NOACTIVATE | TOOLWINDOW
        }
        var words = new StackPanel { Spacing=4, VerticalAlignment=VerticalAlignment.Center };
        words.Children.Add(new TextBlock { Text=title, FontSize=17,TextWrapping=TextWrapping.Wrap });
        liveDetail = new TextBlock { Text=detail, TextWrapping=TextWrapping.Wrap,Opacity=.83 };
        words.Children.Add(liveDetail);
        var icon = new FontIcon { Glyph=kind switch { "power"=>"\uE945","full"=>"\uE83F","error"=>"\uE7BA",_=>"\uE70F" },FontSize=28 };
        if (kind=="error") icon.Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255,219,150,30));
        var grid = new Grid { ColumnSpacing=16 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width=GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        Grid.SetColumn(words,1);
        grid.Children.Add(icon); grid.Children.Add(words);
        var shift=new TranslateTransform();
        var card=new Border { Child=grid,Padding=new Thickness(18,8,18,8),CornerRadius=new CornerRadius(16),RenderTransform=shift };
        alertWindow.Content=card;
        var area=DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest).WorkArea;
        double scale=GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this))/96.0;
        int width=Math.Min(area.Width,(int)(430*scale));
        alertWindow.AppWindow.MoveAndResize(new RectInt32(area.X+(area.Width-width)/2,area.Y+(int)(18*scale),width,(int)(108*scale)));
        bool motion=new Windows.UI.ViewManagement.UISettings().AnimationsEnabled;
        void Animate(DependencyObject target,string property,double from,double to,int ms)
        {
            var sb=new Storyboard();
            var a=new DoubleAnimation { From=from,To=to,Duration=new Duration(TimeSpan.FromMilliseconds(ms)),
                EasingFunction=new CubicEase { EasingMode=EasingMode.EaseOut }, EnableDependentAnimation=true };
            Storyboard.SetTarget(a,target); Storyboard.SetTargetProperty(a,property);
            sb.Children.Add(a); sb.Begin();
        }
        if (motion) card.Opacity=0;
        alertWindow.AppWindow.Show(false);
        if (motion) {
            Animate(card,"Opacity",0,1,210);
            Animate(shift,"Y",-12,0,240);
            if (kind is "error" or "dock" or "remove") Animate(shift,"X",kind=="remove"?-10:10,0,260);
        }
        await Task.Delay(3000);
        if (ticket!=alertGeneration || alertWindow==null) return;
        if (motion) { Animate(card,"Opacity",1,0,190); await Task.Delay(205); }
        if (ticket==alertGeneration) { alertWindow?.AppWindow.Hide(); liveDetail=null; liveKind=""; }
    }

    private async void RetryPair(object sender, RoutedEventArgs args)
    {
        RetryButton.IsEnabled = false;
        try
        {
            if (PenServices.PairRunning) PenServices.HubRetryPair();
            if (shutdown.IsCancellationRequested) return;
            var result = await Task.Run(PenServices.Start);
            if (!shutdown.IsCancellationRequested) Report("手写笔配对", result, !result.Contains("失败"));
        }
        finally { if (!shutdown.IsCancellationRequested) RetryButton.IsEnabled = true; }
    }

    private void UpdateAlerts(string protocol)
    {
        long now = Environment.TickCount64;
        bool online=data.Charging!=0;
        string input=online && data.AdapterMv>0 && data.AdapterMa>0 ?
            $"适配器报告 {data.AdapterMv/1000.0:F2} V × {data.AdapterMa/1000.0:F2} A（非实测输入）" : "";
        AdapterInfo.Text=input;
        bool showPower=AlertsEnabled.IsOn && PowerAlerts.IsOn;
        bool showPen=AlertsEnabled.IsOn && PenAlerts.IsOn;
        if (powerSignal.Changed(online,now) && online && showPower) Notify("已接入外部电源","正在确认充电协议…","power");
        protocolSignal.Changed(online ? data.ChargeProtocol : -1,now);
        if (liveKind=="power" && liveDetail!=null && online && protocolSignal.Value==data.ChargeProtocol)
            liveDetail.Text=protocol+(input.Length>0?" · "+input:"");
        bool? full=null;
        PenChargeLabel="充电状态未知";
        try
        {
            using var bat=Registry.LocalMachine.OpenSubKey(BatteryPath);
            using var dock=bat?.OpenSubKey("PenDockLive");
            if (data.DockKnown!=0 && data.Docked!=0 && (dock??bat)?.GetValue("PenTxState") is int tx && tx>0 &&
                (dock??bat)?.GetValue("PenCharging") is int ch && ch is 0 or 1)
                PenChargeLabel=ch==1?"正在充电":"未充电";
            // Do not infer full from rounded SOC, a charge cap, or the adapter rating.
            if (!online || data.Paused!=0 || data.Cap is >0 and <100) full=false;
            else if (bat?.GetValue("PmicGlinkOk") is 1 && bat.GetValue("PmicFullMah") is int capacity && capacity>0 &&
                bat.GetValue("PmicChargeMah") is int remaining && remaining>0 && bat.GetValue("PowerState") is int state)
                full=remaining>=capacity && (state & 7)==1 && data.Battery==100;
        }
        catch (System.Security.SecurityException) { }
        catch (UnauthorizedAccessException) { }
        catch (IOException) { }
        if (fullSignal.Changed(full,now) && full==true && showPower) Notify("电池已充满","已接入外部电源","full");
        if (data.PenKind is 1 or 2) lastPenName=Model(data.PenKind);
        int level=data.Docked!=0 ? data.DockBattery : data.PenConnected!=0 ? (data.PenKind==1?focusBattery:data.PenBattery) : -1;
        if (level is >=0 and <=100) penLevel=level;
        int? dockState=data.DockKnown==0?null:data.DockMismatch!=0?2:data.Docked;
        if (dockSignal.Changed(dockState,now) && showPen)
        {
            string percent=penLevel>=0?$"电量 {penLevel}%":"电量暂不可读";
            if (dockState==2) Notify("请调整手写笔位置","请重新对准磁吸区域","error");
            else if (dockState==1) Notify(lastPenName+"已吸附",(level>=0?percent:"电量暂不可读")+" · "+PenChargeLabel,"dock");
            else Notify(lastPenName+"已取下",percent,"remove");
        }
        if (liveKind=="dock" && liveDetail!=null && dockState==1)
            liveDetail.Text=(level>=0?$"电量 {level}%":"电量暂不可读")+" · "+PenChargeLabel;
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
