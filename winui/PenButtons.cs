using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Win32;

namespace UkePadHub;

public sealed partial class MainWindow
{
    private static readonly string[] ButtonNames = [..PenActionNames, "发出取笔信号（笔菜单）",
        "自定义组合键", "打开控制台（需后台运行）"];
    private const int MouseAction = 21;
    private static readonly string[] FocusNames = [..ButtonNames, "体感鼠标"];
    private static readonly byte[] Sources = [0x6E, 0x4B, 0x4E];
    private readonly Dictionary<string, TextBox> chords = new();
    private readonly Dictionary<string, NumberBox> timing = new();
    private string driverMessage = "尚未验证驱动配置";
    private bool watchButtons;
    private static readonly (string Name, string Label, int Default, int Min, int Max)[] Times =
        [("DoubleMs","双击间隔 (ms)",300,100,1000), ("HoldMs","长按时间 (ms)",500,200,3000),
         ("DebounceMs","防抖时间 (ms)",30,0,100)];

    private static IEnumerable<(string Key, string Label, int Default, byte Source, byte Trigger)> Bindings()
    {
        for (int i = 0; i < StandardActions.Length; i++)
        {
            var f = StandardActions[i];
            yield return (f.Key, f.Label + "单击", f.Default, Sources[i], 2);
            yield return (f.Key + "Double", f.Label + "双击", i == 0 ? MouseAction : 0, Sources[i], 3);
            yield return (f.Key + "Hold", f.Label + "长按", 0, Sources[i], 4);
        }
    }

    private void AddButtonEditors(RegistryKey? key)
    {
        chords.Clear();
        DriverState.Text = driverMessage;
        Grid group = null!;
        foreach (var f in Bindings())
        {
            if (f.Trigger == 2)
            {
                group = new Grid { ColumnSpacing = 12, RowSpacing = 10 };
                for (int i = 0; i < 3; i++)
                {
                    group.ColumnDefinitions.Add(new ColumnDefinition());
                    group.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                }
                group.SizeChanged += (sender, args) =>
                {
                    var grid = (Grid)sender;
                    bool narrow = args.NewSize.Width < 550;
                    for (int i = 0; i < grid.Children.Count; i++)
                    {
                        var field = (FrameworkElement)grid.Children[i];
                        Grid.SetColumn(field, narrow ? 0 : i);
                        Grid.SetColumnSpan(field, narrow ? 3 : 1);
                        Grid.SetRow(field, narrow ? i : 0);
                    }
                    grid.RowSpacing = narrow ? 10 : 0;
                };
                PenActions.Children.Add(group);
            }
            var names = f.Source == Sources[0] ? FocusNames : ButtonNames;
            var panel = new StackPanel { Spacing = 6 };
            Grid.SetColumn(panel, f.Trigger - 2);
            group.Children.Add(panel);
            var combo = new ComboBox { Header = f.Label, HorizontalAlignment = HorizontalAlignment.Stretch,
                ItemsSource = names, SelectedIndex = Math.Clamp(Get(key, f.Key, f.Default), 0, names.Length - 1) };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(combo, f.Key);
            var chord = new TextBox { PlaceholderText = "例如 Ctrl+Shift+S", MaxLength = 48,
                Text = key?.GetValue(f.Key + "Chord") as string ?? "", Visibility = Show(combo.SelectedIndex == 19) };
            combo.SelectionChanged += (_,_) => chord.Visibility = Show(combo.SelectedIndex == 19);
            penEditors.Add(f.Key, combo); chords.Add(f.Key, chord);
            panel.Children.Add(combo); panel.Children.Add(chord);
        }
        PenActions.Children.Add(new TextBlock { Text = "体感鼠标使用同一焦点键手势进入和退出。书写键为左键，截屏键为右键。启用时关闭窗口会保留后台运行。", TextWrapping = TextWrapping.Wrap, Opacity = 0.75 });
        var reset = new Button { Content = "恢复默认选项（保存后生效）" };
        reset.Click += (_,_) =>
        {
            PenMapping.IsOn = true;
            foreach (var f in Bindings()) penEditors[f.Key].SelectedIndex = f.Default;
        };
        PenActions.Children.Add(reset);
    }

    private void CreateTimingEditors()
    {
        using var key = Registry.CurrentUser.OpenSubKey(PenKey);
        string[] descriptions = ["两次点击之间允许的最长时间", "按住按键达到此时间后触发长按", "忽略同一按键在此时间内的重复按下"];
        for (int i = 0; i < Times.Length; i++)
        {
            var t = Times[i];
            var box = new NumberBox { Header = t.Label, Minimum = t.Min, Maximum = t.Max,
                Value = Math.Clamp(Get(key,t.Name,t.Default),t.Min,t.Max), SmallChange = 10,
                MaxWidth = 300, HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 180,
                SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline };
            var panel = new StackPanel { Spacing = 5 };
            timing.Add(t.Name,box); panel.Children.Add(box);
            panel.Children.Add(new TextBlock { Text = $"{descriptions[i]}（{t.Min}–{t.Max} 毫秒）",
                TextWrapping = TextWrapping.Wrap, Opacity = 0.75 });
            TimingFields.Children.Add(panel);
        }
    }

    private void ResetTiming(object sender, RoutedEventArgs e)
    {
        foreach (var t in Times) timing[t.Name].Value = t.Default;
        Report("已填入默认值","点击“保存计时设置”后生效。",true);
    }

    private void SaveTiming(object sender, RoutedEventArgs e)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(PenKey);
            int[] ms = Times.Select(t =>
            {
                double value = timing[t.Name].Value;
                if (!double.IsFinite(value) || value != Math.Truncate(value) || value < t.Min || value > t.Max)
                    throw new ArgumentException($"请为{t.Label}输入 {t.Min} 到 {t.Max} 之间的整数。");
                return (int)value;
            }).ToArray();
            ApplyButtons(key, false, ms);
            for (int i = 0; i < ms.Length; i++) key.SetValue(Times[i].Name,ms[i]);
            Report("手势计时已保存","已与驱动回读结果核对。",true);
        }
        catch (Exception ex) { Report("无法保存计时设置",ex.Message,false); }
    }

    private void ApplyButtons(RegistryKey? key, bool editing, int[]? savedTiming = null)
    {
        bool enabled = editing ? PenMapping.IsOn : Get(key,"MappingEnabled",1) != 0;
        var rows = Bindings().Select(f => (f.Source, f.Trigger,
            Action: !enabled ? (f.Trigger == 2 ? 17 : 0) :
                editing ? penEditors[f.Key].SelectedIndex : Get(key,f.Key,f.Default),
            Chord: editing ? chords[f.Key].Text : key?.GetValue(f.Key + "Chord") as string ?? "")).ToArray();
        int[] ms = savedTiming ?? Times.Select(t => Math.Clamp(Get(key,t.Name,t.Default),t.Min,t.Max)).ToArray();
        var focus = rows.Where(r => r.Source == Sources[0]).ToArray();
        var mouse = focus.Where(r => r.Action == MouseAction).ToArray();
        bool air = mouse.Length > 0;
        var normal = PenButtonDriver.Build(rows.Where(r => r.Action != MouseAction),ms[0],ms[1],ms[2]);
        var standby = PenButtonDriver.Build(rows,ms[0],ms[1],ms[2]);
        var active = PenButtonDriver.Build(focus.Concat(new (byte,byte,int,string)[] {
            (78,0,22,""), (78,1,23,""), (75,0,24,""), (75,1,25,"") }),ms[0],ms[1],ms[2]);
        mouseGesture = string.Join(" / ",mouse.Select(r => r.Trigger switch
            { 2 => "单击焦点键", 3 => "双击焦点键", _ => "长按焦点键" }));
        if (airGate != null || entering) EndMouse();
        ++generation; // Ignore notifications already in flight from the previous map.
        PenButtonDriver.Apply(standby);
        ordinaryMap = normal; standbyMap = standby; pointerMap = active;
        airEnabled = air;
        watchButtons = air || rows.Any(r => r.Action == 20);
        idleMessage = driverMessage = air ? $"体感鼠标待机 · {mouseGesture}进入" :
            enabled ? "驱动原生映射 · 已回读验证" : "系统原动作 · 已回读验证";
        if (editing)
        {
            foreach (var pair in chords) key!.SetValue(pair.Key + "Chord",pair.Value.Text);
            key!.DeleteValue("AirMouseEnabled", false);
        }
        DriverState.Text = driverMessage;
    }

    private void StartButtons()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(PenKey);
            ApplyButtons(key,false);
        }
        catch (Exception ex) { DriverState.Text = driverMessage = "驱动未应用 · " + ex.Message; }
        _ = ReadButtonEvents();
    }

    private async Task ReadButtonEvents()
    {
        try
        {
            while (!shutdown.IsCancellationRequested)
            {
                await Task.Delay(airEnabled ? 16 : watchButtons ? 100 : 500, shutdown.Token);
                if (!watchButtons) continue;
                try
                {
                    CheckMouseConnection();
                    for (int i = 0; i < 16; i++)
                    {
                        int epoch = generation;
                        int id = await Task.Run(PenButtonDriver.PopEvent);
                        if (id == 0 || shutdown.IsCancellationRequested || epoch != generation) break;
                        await DispatchButton(id);
                    }
                }
                catch (Exception ex)
                {
                    if (shutdown.IsCancellationRequested) return;
                    if (airGate != null) try { EndMouse(); } catch { ReleaseMouse(); }
                    SetMouseStatus("按键事件异常 · " + ex.Message);
                    await Task.Delay(500,shutdown.Token);
                }
            }
        }
        catch (OperationCanceledException) { }
    }
}
