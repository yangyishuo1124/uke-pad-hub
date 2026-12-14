using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Win32;

namespace UkePadHub;

public sealed partial class MainWindow
{
    private static readonly string[] ButtonNames = [..PenActionNames, "发出取笔信号（笔菜单）",
        "自定义组合键", "打开控制台（需后台运行）"];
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
            yield return (f.Key, f.Label + " · 单击", f.Default, Sources[i], 2);
            yield return (f.Key + "Double", "双击", 0, Sources[i], 3);
            yield return (f.Key + "Hold", "长按", 0, Sources[i], 4);
        }
    }

    private void AddButtonEditors(RegistryKey? key)
    {
        chords.Clear(); timing.Clear();
        AirToggle.IsOn = Get(key,"AirMouseEnabled",0) != 0;
        DriverState.Text = driverMessage;
        StackPanel? extra = null;
        foreach (var f in Bindings())
        {
            if (f.Trigger == 2) extra = new StackPanel { Spacing = 8 };
            var panel = f.Trigger == 2 ? PenActions : extra!;
            var combo = new ComboBox { Header = f.Label, MinWidth = 245, ItemsSource = ButtonNames,
                SelectedIndex = Math.Clamp(Get(key, f.Key, f.Default), 0, ButtonNames.Length - 1) };
            var chord = new TextBox { PlaceholderText = "例如 Ctrl+Shift+S", MaxLength = 48,
                Text = key?.GetValue(f.Key + "Chord") as string ?? "", Visibility = Show(combo.SelectedIndex == 19) };
            combo.SelectionChanged += (_,_) => chord.Visibility = Show(combo.SelectedIndex == 19);
            penEditors.Add(f.Key, combo); chords.Add(f.Key, chord);
            panel.Children.Add(combo); panel.Children.Add(chord);
            if (f.Trigger == 4) PenActions.Children.Add(new Expander { Header = "双击和长按", Content = extra,
                IsExpanded = combo.SelectedIndex != 0 || penEditors[f.Key[..^4] + "Double"].SelectedIndex != 0 });
        }
        var times = new StackPanel { Spacing = 8 };
        foreach (var t in Times)
        {
            var box = new NumberBox { Header = t.Label, Minimum = t.Min, Maximum = t.Max,
                Value = Math.Clamp(Get(key,t.Name,t.Default), t.Min,t.Max), SmallChange = 10,
                SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact };
            timing.Add(t.Name,box); times.Children.Add(box);
        }
        PenActions.Children.Add(new Expander { Header = "手势计时", Content = times });
        var reset = new Button { Content = "恢复默认选项（保存后生效）" };
        reset.Click += (_,_) =>
        {
            PenMapping.IsOn = true;
            AirToggle.IsOn = false;
            foreach (var f in Bindings()) penEditors[f.Key].SelectedIndex = f.Default;
            foreach (var t in Times) timing[t.Name].Value = t.Default;
        };
        PenActions.Children.Add(reset);
    }

    private void ApplyButtons(RegistryKey? key, bool editing)
    {
        bool enabled = editing ? PenMapping.IsOn : Get(key,"MappingEnabled",1) != 0;
        var rows = Bindings().Select(f => (f.Source, f.Trigger,
            Action: !enabled ? (f.Trigger == 2 ? 17 : 0) :
                editing ? penEditors[f.Key].SelectedIndex : Get(key,f.Key,f.Default),
            Chord: editing ? chords[f.Key].Text : key?.GetValue(f.Key + "Chord") as string ?? "")).ToArray();
        int[] ms = Times.Select(t => editing ? checked((int)timing[t.Name].Value) :
            Math.Clamp(Get(key,t.Name,t.Default),t.Min,t.Max)).ToArray();
        bool air = editing ? AirToggle.IsOn : Get(key,"AirMouseEnabled",0) != 0;
        var normal = PenButtonDriver.Build(rows, ms[0], ms[1], ms[2]);
        var standby = air ? PenButtonDriver.Build(rows.Where(r => r.Source != 110)
            .Prepend(((byte)110,(byte)2,21,"")),ms[0],ms[1],ms[2]) : normal;
        var active = PenButtonDriver.Build([(110,2,21,""), (78,0,22,""), (78,1,23,""),
            (75,0,24,""), (75,1,25,"")],ms[0],ms[1],ms[2]);
        if (airGate != null || entering) EndMouse();
        PenButtonDriver.Apply(standby);
        ordinaryMap = normal; standbyMap = standby; pointerMap = active;
        airEnabled = air;
        watchButtons = air || rows.Any(r => r.Action == 20);
        idleMessage = driverMessage = air ? "体感鼠标待机 · 单击焦点键进入" :
            enabled ? "驱动原生映射 · 已回读验证" : "系统原动作 · 已回读验证";
        if (editing) key!.SetValue("AirMouseEnabled",air ? 1 : 0);
        if (editing)
        {
            foreach (var pair in chords) key!.SetValue(pair.Key + "Chord",pair.Value.Text);
            for (int i=0;i<ms.Length;i++) key!.SetValue(Times[i].Name,ms[i]);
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
