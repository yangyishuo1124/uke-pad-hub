using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.Win32;
using Windows.Graphics;
using Microsoft.UI.Windowing;
using System.Runtime.InteropServices;
using Windows.System;

namespace UkePadHub;

public sealed partial class MainWindow : Window
{
    private readonly CancellationTokenSource shutdown = new();
    private readonly KeyboardService keyboard = new();
    private readonly Dictionary<string, ComboBox> penEditors = new();
    private Snapshot data;
    private string activePage = "battery";
    private int displayedPen;
    private bool initialized;
    private bool loadedPolicy;
    private bool applyingCharge;
    private long nextFocusBattery;
    private bool readingFocusBattery;
    private readonly bool enablePenServices;
    private long nextHelperStatus;
    private bool bridgeRunning;
    private bool radioRunning;
    private bool pairRunning;
    private int focusBattery = -1;
    private readonly Dictionary<string, TextBlock> diagnosticValues = new();

    public MainWindow(bool enableKeyboard, bool enablePenServices)
    {
        this.enablePenServices = enablePenServices;
        InitializeComponent();
        SystemBackdrop = new MicaBackdrop();
        var scale = Math.Max(1.0, GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this)) / 96.0);
        var workArea = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest).WorkArea;
        int width = Math.Min((int)Math.Round(1050 * scale), workArea.Width);
        int height = Math.Min((int)Math.Round(760 * scale), workArea.Height);
        AppWindow.MoveAndResize(new RectInt32(workArea.X + (workArea.Width - width) / 2,
            workArea.Y + (workArea.Height - height) / 2, width, height));
        CreateDiagnosticRows();
        LoadAlerts();
        InitializeShell(enableKeyboard);
        CreateDevicePanel();
        KeyboardEnabled.IsOn = keyboard.Enabled;
        ShowRules();
        LoadPenSettings();
        CreateTimingEditors();
        if (enablePenServices) StartButtons();
        Navigation.SelectedItem = BatteryItem;
        initialized = true;
        if (enableKeyboard) keyboard.Start();
        AppWindow.Closing += (_, args) =>
        {
            if (!quitRequested && TrayReady && BackgroundMode.IsOn)
            {
                args.Cancel = true;
                AppWindow.Hide();
            }
        };
        Closed += (_, _) =>
        {
            shutdown.Cancel();
            if (enablePenServices && airEnabled)
                try { EndMouse(true); } catch (Exception e) { System.Diagnostics.Debug.WriteLine(e); }
            keyboard.Dispose();
            tray?.Dispose();
            PenServices.Stop();
            alertWindow?.Close();
        };
        _ = PollAsync();
    }

    internal async Task VerifyPages(Action<string> log)
    {
        foreach (var item in Navigation.MenuItems.Concat(Navigation.FooterMenuItems).OfType<NavigationViewItem>())
        {
            Navigation.SelectedItem = item;
            await Task.Delay(300);
            if (!Equals(activePage, item.Tag)) throw new InvalidOperationException("Navigation: " + item.Tag);
            if (activePage=="pen")
            {
                PenProfile.SelectedIndex=1;
                if (penEditors.Count!=9 || timing.Count!=3) throw new InvalidOperationException("pen mapping");
                PenProfile.SelectedIndex=2;
                if (penEditors.Count!=4) throw new InvalidOperationException("Pro mapping");
            }
            log("Opened " + activePage);
        }
        Notify("UkePadHub","通知预览");
        await Task.Delay(3600);
        if (alertWindow?.AppWindow.IsVisible == true) throw new InvalidOperationException("popup still visible");
        log("Notification closed");
    }

    private bool quitRequested;

    internal void ShowConsole()
    {
        if (shutdown.IsCancellationRequested) return;
        AppWindow.Show();
        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } p)
            p.Restore();
        Activate();
    }

    private async Task PollAsync()
    {
        var token = shutdown.Token;
        try
        {
            while (!token.IsCancellationRequested)
            {
                var next = await Task.Run(Hardware.Read, token);
                if (token.IsCancellationRequested) break;
                if (data.PenKind != next.PenKind || next.PenConnected == 0)
                {
                    focusBattery = -1;
                    nextFocusBattery = 0;
                }
                data = next;
                long now = Environment.TickCount64;
                if (now >= nextHelperStatus)
                {
                    bool startHelpers = enablePenServices && (data.PenDriverReady != 0 || data.Docked != 0);
                    (bridgeRunning, radioRunning, pairRunning) = await Task.Run(() =>
                    {
                        if (startHelpers && (!PenServices.BridgeRunning || !PenServices.RadioRunning || !PenServices.PairRunning))
                            PenServices.Start();
                        return (PenServices.BridgeRunning, PenServices.RadioRunning, PenServices.PairRunning);
                    }, token);
                    if (token.IsCancellationRequested) break;
                    nextHelperStatus = now + 3000;
                }
                if (data.PenConnected != 0 && data.PenKind == 1 && data.Docked == 0 &&
                    !readingFocusBattery && Environment.TickCount64 >= nextFocusBattery)
                    _ = ReadFocusBatteryAsync();
                if (activePage == "diagnostics" && !repairingFilter && now >= nextFilterCheck)
                {
                    var filter = await Task.Run(PenFilter.Inspect, token);
                    if (token.IsCancellationRequested) break;
                    if (!repairingFilter) ShowFilter(filter);
                    nextFilterCheck = now + 5000;
                }
                RenderStatus();
                await Task.Delay(VisibleInterval(), token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception e) { if (!token.IsCancellationRequested) { SetDevicePanelReadFailed(); Report("无法读取设备状态", e.Message, false); await Task.Delay(2000); if (!token.IsCancellationRequested) _ = PollAsync(); } }
    }

    private int VisibleInterval() => !AppWindow.IsVisible ? 1000 : AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter
        { State: Microsoft.UI.Windowing.OverlappedPresenterState.Minimized } ? 3000 : activePage == "pen" ? 350 : 850;

    private async Task ReadFocusBatteryAsync()
    {
        readingFocusBattery = true;
        try
        {
            int value = await Task.Run(Hardware.ReadFocusBattery);
            if (data.PenConnected != 0 && data.PenKind == 1) focusBattery = value;
        }
        catch (Exception) { focusBattery = -1; }
        finally
        {
            nextFocusBattery = Environment.TickCount64 + (focusBattery >= 0 ? 30000 : 15000);
            readingFocusBattery = false;
        }
    }

    private void Navigate(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.SelectedItem is not NavigationViewItem { Tag: string tag } item) return;
        activePage = tag;
        PageTitle.Text = item.Content?.ToString() ?? "";
        AlertsPage.Visibility = Show(tag == "alerts");
        BatteryPage.Visibility = Show(tag == "battery");
        PenPage.Visibility = Show(tag == "pen");
        KeyboardPage.Visibility = Show(tag == "keyboard");
        DiagnosticsPage.Visibility = Show(tag == "diagnostics");
        IrPage.Visibility = Show(tag == "ir");
        AboutPage.Visibility = Show(tag == "about");
        Feedback.IsOpen = false;
        PageScroll.ChangeView(null, 0, null, true);
    }

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint window);

    private bool repairingFilter;
    private long nextFilterCheck;

    private void ShowFilter(PenFilter.State state)
    {
        FilterHint.Text = state.Message;
        FilterHint.Visibility = Show(state.Message.Length > 0);
        RepairFilter.Visibility = Show(state.Repairable);
    }

    private async void RepairFilterClicked(object sender, RoutedEventArgs e)
    {
        if (repairingFilter) return;
        repairingFilter = true;
        RepairFilter.IsEnabled = false;
        try
        {
            int code = await PenFilter.RequestAsync();
            var state = await Task.Run(PenFilter.Inspect);
            if (shutdown.IsCancellationRequested) return;
            ShowFilter(state);
            string message = code switch
            {
                1223 => "已取消管理员授权。",
                3010 => "Windows 要求重启，请重启后再测试笔键。",
                0 when state.Bound => "过滤器已绑定，请取下笔测试按键。",
                0 => "暂未确认绑定，请重新连接笔后查看状态。",
                _ => $"无法切换驱动（0x{code:X8}）。请确认设备已连接且驱动包可用。"
            };
            Report("M80p 按键映射", message, code == 0 && state.Bound);
            nextHelperStatus = 0;
        }
        catch (Exception error)
        {
            if (!shutdown.IsCancellationRequested) Report("修复失败", error.Message, false);
        }
        finally
        {
            repairingFilter = false;
            if (!shutdown.IsCancellationRequested) RepairFilter.IsEnabled = true;
        }
    }

    private async void StartPenServicesClicked(object sender, RoutedEventArgs e)
    {
        StartPenServices.IsEnabled = false;
        try
        {
            string result = await Task.Run(PenServices.Start);
            if (shutdown.IsCancellationRequested) return;
            nextHelperStatus = 0;
            Report("笔服务", result, !result.Contains("失败") && !result.Contains("缺少"));
        }
        finally { StartPenServices.IsEnabled = true; }
    }

    private async void OpenBluetoothSettings(object sender, RoutedEventArgs e) =>
        await Launcher.LaunchUriAsync(new Uri("ms-settings:bluetooth"));

    private static Visibility Show(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;
    private static string State(int state, string yes, string no) => state < 0 ? "未知" : state == 0 ? no : yes;
    private static string Model(int model) => model switch { 1 => "焦点触控笔", 2 => "焦点触控笔 Pro", _ => "型号未识别" };
    private string Dock => data.DockKnown == 0 ? "磁吸状态未知" : data.Docked != 0 ? "已磁吸" : "未磁吸";

    private void RenderStatus()
    {
        if (data.Battery is >= 0 and <= 100)
        {
            BatteryPercent.Text = $"{data.Battery}%";
            BatteryBar.Value = data.Battery;
            BatteryBar.Visibility = Visibility.Visible;
        }
        else
        {
            BatteryPercent.Text = "未知";
            BatteryBar.Visibility = Visibility.Collapsed;
        }
        string charge = data.Paused != 0 ? "达到充电上限，已暂停充电" : data.Charging != 0 ? "已接入电源" : "电池供电";
        int? rate = ReadDeviceMetric("uke_battery","RateMw");
        int? temp = ReadDeviceMetric("uke_battery","PmicTempCentiC");
        int? current = ReadDeviceMetric("uke_battery","IbatMa");
        int? health = ReadDeviceMetric("uke_battery","PmicSohPct");
        int? cycles = ReadDeviceMetric("uke_battery","PmicCycles");
        string watts = rate is int mw ? $"{Math.Abs(mw / 1000.0):F1} W（电池端）" : "电池功率未知";
        BatterySummary.Text = data.BatteryMv > 0
            ? $"{charge} · {watts}\n{data.BatteryMv / 1000.0:F2} V · {(current.HasValue ? $"{current} mA" : "电流未知")} · {(temp.HasValue ? $"{temp / 100.0:F1} °C" : "温度未知")}\n健康度 {(health is >0 ? $"{health}%" : "未知")} · 循环 {(cycles is >=0 ? $"{cycles} 次" : "未知")}"
            : charge;
        string protocol = data.ChargeProtocol switch
        {
            -1 => "未接入电源",
            1 => "USB SDP",
            2 => "USB DCP",
            3 => "USB CDP",
            5 => "USB Type-C",
            6 => "USB PD",
            7 => "USB PD（双角色端口）",
            8 => "USB PD PPS",
            0x80 => "Quick Charge 2.0",
            0x81 => "Quick Charge 3.0",
            0x82 => "Quick Charge 3+（HVDCP 3.5）",
            0x83 => "USB 浮空端口",
            _ => "未识别"
        };
        ChargeProtocol.Text = "充电协议 · " + protocol;
        UpdateAlerts(protocol);
        if (!loadedPolicy && data.PolicyKnown != 0)
        {
            ChargeSpeed.SelectedIndex = Math.Clamp(data.Speed, 0, 2);
            ChargeCap.SelectedIndex = data.Cap switch { 80 => 1, 90 => 2, _ => 0 };
            loadedPolicy = true;
        }
        ApplyCharge.IsEnabled = data.PolicyKnown != 0 && !applyingCharge;
        PenName.Text = data.PenConnected == 0 ? "未检测到蓝牙手写笔" : Model(data.PenKind);
        PenStatus.Text = $"{(data.PenConnected != 0 ? "驱动已收到蓝牙连接" : "驱动未收到蓝牙连接")} · {Dock}";
        int percent = data.Docked != 0 && data.DockBattery >= 0 ? data.DockBattery :
                      data.PenConnected != 0 ? (data.PenKind == 1 ? focusBattery : data.PenBattery) : -1;
        PenPower.Text = percent is >= 0 and <= 100 ? $"电量 {percent}%" : "电量未知";
        PenBar.Visibility = Show(percent is >= 0 and <= 100);
        if (PenBar.Visibility == Visibility.Visible) PenBar.Value = percent;
        FindPen.Visibility = Show(data.PenConnected != 0 && data.PenKind == 2 && data.PenRadioRunning != 0);
        PenHelperHint.Text = data.PenDriverReady == 0 ? "笔驱动接口不可用。请检查 uke-pen 驱动。" :
            $"笔输入桥接：{(bridgeRunning ? "已运行" : "未运行")}　触控笔服务：{(radioRunning ? "已运行" : "未运行")}　自动配对：{(pairRunning ? "已运行" : "未运行")}";
        StartPenServices.Visibility = Show(enablePenServices && data.PenDriverReady != 0 && (!bridgeRunning || !radioRunning || !pairRunning));
        BluetoothSettings.Visibility = Show(data.PenConnected == 0);
        UpdatePenProfile();
        if (activePage == "diagnostics")
        {
            RefreshDevicePanel(data);
            Diagnostic("Pogo 键盘", data.PogoKnown == 0 ? "未知" : State(data.Pogo & 1, "已连接", "未连接"));
            Diagnostic("键盘初始化", State(data.KeyboardReady, "已初始化", "未初始化"));
            Diagnostic("键盘认证", State(data.KeyboardAuth, "已认证", "未认证"));
            Diagnostic("GPIO 100", State(data.TabletHall, "已触发", "未触发"));
            Diagnostic("实体按键屏蔽", State(data.KeyboardSuppressed, "已屏蔽", "未屏蔽"));
            Diagnostic("手写笔", data.PenConnected != 0 ? $"{Model(data.PenKind)} · {Dock}" : Dock);
        }
    }

    private void CreateDiagnosticRows()
    {
        foreach (string label in new[] { "Pogo 键盘", "键盘初始化", "键盘认证", "GPIO 100", "实体按键屏蔽", "手写笔" })
        {
            var row = new StackPanel { Spacing = 3 };
            row.Children.Add(new TextBlock { Text = label, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
            var value = new TextBlock { Text = "正在读取…", TextWrapping = TextWrapping.Wrap };
            row.Children.Add(value);
            diagnosticValues.Add(label, value);
            DiagnosticsRows.Children.Add(row);
        }
    }

    private void Diagnostic(string label, string value) => diagnosticValues[label].Text = value;
    private void Report(string title, string message, bool ok)
    {
        Feedback.Title = title;
        Feedback.Message = message;
        Feedback.Severity = ok ? InfoBarSeverity.Success : InfoBarSeverity.Warning;
        Feedback.IsOpen = true;
    }

    private async void SaveCharge(object sender, RoutedEventArgs e)
    {
        int speed = ChargeSpeed.SelectedIndex;
        int cap = ChargeCap.SelectedIndex switch { 1 => 80, 2 => 90, _ => 0 };
        applyingCharge = true;
        ApplyCharge.IsEnabled = false;
        bool ok = await Task.Run(() => Hardware.ApplyCharge(speed, cap));
        applyingCharge = false;
        ApplyCharge.IsEnabled = data.PolicyKnown != 0 && !applyingCharge;
        Report(ok ? "已应用充电设置" : "无法应用充电设置", ok ? "" : "请检查电池驱动是否支持此操作。", ok);
    }

    private async void SendIr(object sender, RoutedEventArgs e)
    {
        IrTest.IsEnabled = false;
        bool ok = await Task.Run(Hardware.SendIr);
        IrTest.IsEnabled = true;
        Report(ok ? "已发射 NEC 测试码" : "发射失败", ok ? "" : "请检查红外驱动是否可用。", ok);
    }

    private const string PenKey = @"Software\XiaomiPad7WoA\PenSettings";
    private static readonly string[] PenActionNames = [
        "无动作", "撤销", "重做", "区域截屏", "橡皮擦", "画笔", "增大笔刷", "减小笔刷",
        "上一页", "下一页", "提高音量", "降低音量", "播放／暂停", "放大", "缩小", "上下文菜单", "快速笔记", "保留系统原动作"
    ];
    private static readonly (string Key, string Label, int Default)[] StandardActions =
        [("ActM80pFocus", "焦点键", 18), ("ActM80pShot", "截屏键", 3), ("ActM80pWrite", "书写键", 16)];
    private static readonly (string Key, string Label, int Default)[] ProActions =
        [("ActProSqueeze", "轻捏动作", 1), ("ActProDoubleTap", "双击动作", 4),
         ("ActProSlideUp", "上滑动作", 6), ("ActProSlideDown", "下滑动作", 7)];

    private static int Get(RegistryKey? key, string name, int fallback) =>
        key?.GetValue(name) is int value ? value : fallback;

    private void LoadPenSettings()
    {
        using var key = Registry.CurrentUser.OpenSubKey(PenKey);
        PenMapping.IsOn = Get(key, "MappingEnabled", 1) != 0;
        SqueezeEnabled.IsOn = Get(key, "SqueezeEnable", 1) != 0;
        SqueezeLevel.Value = Math.Clamp(Get(key, "SqueezeLevel", 2), 0, 4);
        HapticLevel.Value = Math.Clamp(Get(key, "HapticLevel", 3), 0, 5);
        WritingTexture.SelectedIndex = Math.Clamp(Get(key, "WriteTexture", 0), 0, 4);
        DoubleTap.IsOn = Get(key, "DoubleTapEnable", 1) != 0;
        Slide.IsOn = Get(key, "SlideEnable", 1) != 0;
    }

    private void PenProfileChanged(object sender, SelectionChangedEventArgs e)
    {
        if (initialized) UpdatePenProfile();
    }

    private void UpdatePenProfile()
    {
        int model = PenProfile.SelectedIndex == 0 ? (data.PenConnected != 0 ? data.PenKind : 0) : PenProfile.SelectedIndex;
        if (model is not (1 or 2)) model = 0;
        PenSettings.Visibility = Show(model != 0);
        ProSettings.Visibility = Show(model == 2);
        PenProfileHint.Text = model == 0 ? "连接手写笔或手动选择型号。" :
            data.PenConnected != 0 && model == data.PenKind ? "正在编辑已连接手写笔的设置。" : "可先保存设置，连接对应型号后应用。";
        DriverState.Visibility = Show(model == 1);
        if (displayedPen == model) return;
        displayedPen = model;
        PenActions.Children.Clear();
        penEditors.Clear();
        if (model == 0) return;
        using var key = Registry.CurrentUser.OpenSubKey(PenKey);
        PenMapping.IsOn = Get(key, model == 1 ? "MappingEnabled" : "ProMappingEnabled", 1) != 0;
        if (model == 1) { AddButtonEditors(key); return; }
        foreach (var field in ProActions)
        {
            string[] actions = PenActionNames;
            var combo = new ComboBox { Header = field.Label, ItemsSource = actions, MinWidth = 180,
                SelectedIndex = Math.Clamp(Get(key, field.Key, field.Default), 0, actions.Length - 1) };
            penEditors.Add(field.Key, combo);
            PenActions.Children.Add(combo);
        }
    }

    private void SavePen(object sender, RoutedEventArgs e)
    {
        using var key = Registry.CurrentUser.CreateSubKey(PenKey);
        try { if (displayedPen == 1) ApplyButtons(key, true); }
        catch (Exception ex)
        {
            DriverState.Text = driverMessage = "未应用 · " + ex.Message;
            Report("无法保存手写笔设置", ex.Message, false);
            return;
        }
        key.SetValue(displayedPen == 1 ? "MappingEnabled" : "ProMappingEnabled", PenMapping.IsOn ? 1 : 0);
        if (displayedPen == 2)
        {
            key.SetValue("SqueezeEnable", SqueezeEnabled.IsOn ? 1 : 0);
            key.SetValue("SqueezeLevel", (int)SqueezeLevel.Value);
            key.SetValue("HapticLevel", (int)HapticLevel.Value);
            key.SetValue("WriteTexture", WritingTexture.SelectedIndex);
            key.SetValue("DoubleTapEnable", DoubleTap.IsOn ? 1 : 0);
            key.SetValue("SlideEnable", Slide.IsOn ? 1 : 0);
        }
        foreach (var field in penEditors) key.SetValue(field.Key, field.Value.SelectedIndex);
        bool notified = Signal(@"Local\UkePenMapperSettingsChanged");
        notified |= Signal(@"Local\UkePenSettingsChanged");
        Report("已保存手写笔设置", displayedPen == 1 ? driverMessage : notified ? "已通知手写笔助手。" : "手写笔助手未运行，设置会在下次启动时读取。", true);
    }

    private void FindPenClicked(object sender, RoutedEventArgs e)
    {
        bool sent = data.PenKind == 2 && data.PenConnected != 0 && Signal(@"Local\UkePenFindTrigger");
        Report(sent ? "已请求触控笔振动" : "无法发送请求", sent ? "" : "请确认 Pro 已连接，且手写笔服务正在运行。", sent);
    }

    private static bool Signal(string name)
    {
        try
        {
            using var signal = EventWaitHandle.OpenExisting(name);
            return signal.Set();
        }
        catch (WaitHandleCannotBeOpenedException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    private void ShowRules()
    {
        RuleList.ItemsSource = keyboard.Rules.Select(rule =>
            $"{KeyboardService.DescribeTrigger(rule.Trigger)}   →   {KeyboardService.DescribeAction(rule)}{(rule.Enabled ? "" : "（已停用）")}").ToArray();
    }

    private void KeyboardToggled(object sender, RoutedEventArgs e)
    {
        if (initialized) keyboard.SetEnabled(KeyboardEnabled.IsOn);
    }

    private async void AddRule(object sender, RoutedEventArgs e)
    {
        uint trigger = 0, target = 0;
        var source = new Button { Content = "点击并按下触发键" };
        var destination = new Button { Content = "点击并按下目标键" };
        var action = new ComboBox { Header = "执行动作", ItemsSource = KeyboardService.Actions, SelectedIndex = 0 };
        source.KeyDown += (_, key) =>
        {
            uint captured = KeyboardService.Capture(key.Key);
            if (captured == 0) return;
            trigger = captured;
            source.Content = KeyboardService.DescribeTrigger(trigger);
            key.Handled = true;
        };
        destination.KeyDown += (_, key) =>
        {
            if (KeyboardService.Capture(key.Key) == 0) return;
            target = (uint)key.Key;
            destination.Content = KeyboardService.DescribeTrigger(target);
            key.Handled = true;
        };
        action.SelectionChanged += (_, _) => destination.Visibility = Show(action.SelectedIndex == 0);
        var fields = new StackPanel { Spacing = 12 };
        fields.Children.Add(new TextBlock { Text = "选中录入按钮后按键。触发键可包含修饰键。", TextWrapping = TextWrapping.Wrap });
        fields.Children.Add(source);
        fields.Children.Add(action);
        fields.Children.Add(destination);
        var dialog = new ContentDialog { Title = "添加快捷键", Content = fields, PrimaryButtonText = "添加",
            CloseButtonText = "取消", XamlRoot = Root.XamlRoot };
        dialog.PrimaryButtonClick += (_, args) =>
        {
            if (trigger == 0 || (action.SelectedIndex == 0 && target == 0))
            {
                args.Cancel = true;
                return;
            }
            keyboard.Add(new KeyboardRule(trigger, action.SelectedIndex, target, true));
        };
        keyboard.Editing = true;
        try { await dialog.ShowAsync(); }
        finally { keyboard.Editing = false; }
        ShowRules();
    }

    private void ToggleRule(object sender, RoutedEventArgs e)
    {
        if (RuleList.SelectedIndex is int index && index >= 0) { keyboard.Toggle(index); ShowRules(); }
    }

    private void DeleteRule(object sender, RoutedEventArgs e)
    {
        if (RuleList.SelectedIndex is int index && index >= 0) { keyboard.Delete(index); ShowRules(); }
    }
}
