using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Win32;

namespace UkePadHub;

public sealed partial class MainWindow
{
    private const string UnsupportedDeviceValue = "暂不支持读取";
    private readonly Dictionary<string, TextBlock> deviceFields = new();
    private readonly HashSet<string> deviceLive = new();
    private bool deviceInventoryRunning;
    private long nextDeviceInventory, nextBatteryReport;
    private (int? Remaining, int? Design, int? Full, bool Failed) deviceEnergy;

    private void CreateDevicePanel()
    {
        var panel = new StackPanel { Spacing = 14, Margin = new Thickness(0, 0, 0, 16) };
        AddDeviceSection(panel, "设备概览", "设备名称|设备型号 / 代号|Windows / 架构|UEFI 固件版本|物理内存|物理存储", "系统运行时间");
        AddDeviceSection(panel, "处理器与计算单元", "SoC / 平台 / 制程|CPU 架构 / 核心|GPU|VPU|NPU|DSP", "CPU 频率 / 负载");
        AddDeviceSection(panel, "键盘", "键盘型号与驱动|触控板", "专用键盘连接|键盘背光|快捷键服务");
        AddDeviceSection(panel, "手写笔", "笔驱动", "笔型号|蓝牙连接|磁吸位置|笔电量|笔充电状态|体感鼠标状态");
        AddDeviceSection(panel, "温度", "", "SoC（独立测点）|CPU（最高测点）|GPU（最高测点）|DDR 测点|电池（驱动报告）|PMIC（独立测点）|充电接口|主板 / 其他测点");
        AddDeviceSection(panel, "电池与供电", "", "电池电量|剩余 / 设计 / 满充容量|健康度 / 循环次数|电池电压 / 电流|电池端方向 / 功率|外接电源 / 协议|协议协商档位|实际输入功率");
        AddDeviceSection(panel, "显示与触控", "面板|触控控制器", "分辨率 / 刷新率|面板亮度");
        AddDeviceSection(panel, "外围设备", "Wi-Fi / 网络|蓝牙适配器|USB 控制器|音频 / 扬声器 / 麦克风|摄像头|红外", "");
        AddDeviceSection(panel, "传感器", "加速度计|陀螺仪|环境光|霍尔|磁力计|其他已枚举传感器", "");
        panel.Children.Add(new TextBlock { Text = "以下为原始驱动诊断", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        DiagnosticsRows.Children.Insert(0, panel);
    }

    private void AddDeviceSection(StackPanel parent, string title, string staticFields, string liveFields)
    {
        var group = new StackPanel { Spacing = 8, Padding = new Thickness(14) };
        group.Children.Add(new TextBlock { Text = title, FontSize = 17, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        AddRows(staticFields, false);
        AddRows(liveFields, true);
        var card = new Border { Child = group, CornerRadius = new CornerRadius(12) };
        if (Application.Current.Resources.TryGetValue("CardBackgroundFillColorDefaultBrush", out var fill)
            && fill is Microsoft.UI.Xaml.Media.Brush brush) card.Background = brush;
        parent.Children.Add(card);

        void AddRows(string fields, bool live)
        {
            foreach (var label in fields.Split('|', StringSplitOptions.RemoveEmptyEntries))
            {
                var row = new Grid { ColumnSpacing = 12 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
                row.Children.Add(new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap });
                var value = new TextBlock { Text = "正在读取…", TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
                Grid.SetColumn(value, 1);
                row.Children.Add(value);
                group.Children.Add(row);
                deviceFields.Add(label, value);
                if (live) deviceLive.Add(label);
            }
        }
    }

    private void DeviceSet(string label, string value)
    {
        if (deviceFields.TryGetValue(label, out var field) && field.Text != value) field.Text = value;
    }

    private void SetDevicePanelReadFailed()
    {
        foreach (var field in deviceLive) DeviceSet(field, "读取失败");
        ScheduleDeviceInventory();
    }

    private void RefreshDevicePanel(Snapshot status)
    {
        ScheduleDeviceInventory();
        var uptime = TimeSpan.FromMilliseconds(Math.Max(0, Environment.TickCount64));
        DeviceSet("系统运行时间", $"{(int)uptime.TotalDays} 天 {uptime.Hours:D2}:{uptime.Minutes:D2}:{uptime.Seconds:D2}");

        bool? attached = status.PogoKnown == 0 ? null : (status.Pogo & 1) != 0;
        DeviceSet("专用键盘连接", attached switch { true => "已连接", false => "未连接", _ => UnsupportedDeviceValue });
        DeviceSet("键盘背光", attached == false ? "未连接" : status.KeyboardReady > 0
            ? "键盘接口已就绪，当前档位暂不支持读取" : UnsupportedDeviceValue);
        DeviceSet("快捷键服务", keyboard.Enabled ? "已启用" : "已关闭");

        DeviceSet("笔型号", status.PenKind is 1 or 2 ? Model(status.PenKind) :
            status.PenConnected == 0 ? "未连接" : "型号未知");
        DeviceSet("蓝牙连接", status.PenDriverReady == 0 ? "驱动接口不可用" : status.PenConnected != 0 ? "已连接" : "未连接");
        DeviceSet("磁吸位置", status.DockKnown == 0 ? UnsupportedDeviceValue :
            status.Docked != 0 ? "正确吸附" : status.DockMismatch != 0 ? "位置不正确" : "未吸附");
        int penPercent = status.Docked != 0 && status.DockBattery >= 0 ? status.DockBattery :
            status.PenConnected != 0 ? (status.PenKind == 1 ? focusBattery : status.PenBattery) : -1;
        DeviceSet("笔电量", penPercent is >= 0 and <= 100 ? $"{penPercent}%" :
            status.PenConnected == 0 && status.Docked == 0 ? "未连接" : UnsupportedDeviceValue);
        DeviceSet("笔充电状态", status.DockKnown != 0 && status.Docked == 0 ? "未在充电位" : PenChargeLabel);
        DeviceSet("体感鼠标状态", airGate != null ? "运行中" : airEnabled ? "待机" : "未运行");

        DeviceSet("SoC（独立测点）", UnsupportedDeviceValue);
        DeviceSet("CPU（最高测点）", DeviceTemperature("uke_tsens", "CpuMaxMilliC", status.TemperatureKnown > 0, 1000));
        DeviceSet("GPU（最高测点）", DeviceTemperature("uke_tsens", "GpuMaxMilliC", status.TemperatureKnown > 0, 1000));
        DeviceSet("DDR 测点", DeviceTemperature("uke_tsens", "DdrTempMilliC", status.TemperatureKnown > 0, 1000));
        DeviceSet("电池（驱动报告）", DeviceTemperature("uke_battery", "PmicTempCentiC", status.BatteryMv > 0, 100));
        DeviceSet("PMIC（独立测点）", UnsupportedDeviceValue);
        DeviceSet("充电接口", UnsupportedDeviceValue);
        DeviceSet("主板 / 其他测点", UnsupportedDeviceValue);

        DeviceSet("电池电量", status.Battery is >= 0 and <= 100 ? $"{status.Battery}%" : UnsupportedDeviceValue);
        ReadDeviceEnergy();
        DeviceSet("剩余 / 设计 / 满充容量", deviceEnergy.Failed ? "读取失败" :
            $"剩余 {FormatEnergy(deviceEnergy.Remaining)} · 设计 {FormatEnergy(deviceEnergy.Design)} · 满充 {FormatEnergy(deviceEnergy.Full)}");
        int? health = status.BatteryMv > 0 ? ReadDeviceMetric("uke_battery", "PmicSohPct") : null;
        if ((health is null or <= 0) && deviceEnergy.Full is > 0 && deviceEnergy.Design is > 0)
            health = (int)Math.Round(100d * deviceEnergy.Full.Value / deviceEnergy.Design.Value);
        int? cycles = status.BatteryMv > 0 ? ReadDeviceMetric("uke_battery", "PmicCycles") : null;
        DeviceSet("健康度 / 循环次数", $"健康度 {(health is > 0 and <= 150 ? $"{health} %" : UnsupportedDeviceValue)} · 循环 {(cycles is >= 0 ? $"{cycles} 次" : UnsupportedDeviceValue)}");
        int? mv = status.BatteryMv is > 0 and < 30000 ? status.BatteryMv : null;
        int? ma = mv is not null ? ReadDeviceMetric("uke_battery", "IbatMa") : null;
        int? power = mv is not null ? ReadDeviceMetric("uke_battery", "RateMw") : null;
        DeviceSet("电池电压 / 电流", $"{(mv is int voltage ? $"{voltage / 1000.0:F2} V" : UnsupportedDeviceValue)} · {(ma is int current ? $"{current} mA" : UnsupportedDeviceValue)}");
        DeviceSet("电池端方向 / 功率", power is int mw
            ? $"{(mw > 0 ? "充电" : mw < 0 ? "放电" : "无净充放电")} · {Math.Abs(mw / 1000.0):F1} W" : UnsupportedDeviceValue);
        bool external = status.Charging != 0;
        DeviceSet("外接电源 / 协议", !external ? "未接入" : $"已接入 · {DeviceProtocol(status.ChargeProtocol)}");
        DeviceSet("协议协商档位", !external ? "未接入" :
            status.ChargeProtocol > 0 && status.AdapterMv > 0 && status.AdapterMa > 0
                ? $"{status.AdapterMv / 1000.0:F2} V × {status.AdapterMa / 1000.0:F2} A（上限 {(double)status.AdapterMv * status.AdapterMa / 1_000_000:F1} W）"
                : UnsupportedDeviceValue);
        DeviceSet("实际输入功率", external ? UnsupportedDeviceValue : "未接入");
    }

    private static string DeviceProtocol(int value) => value switch
    {
        1 => "USB SDP", 2 => "USB DCP", 3 => "USB CDP", 5 => "USB Type-C",
        6 => "USB PD", 7 => "USB PD（双角色）", 8 => "USB PD PPS", 0x80 => "Quick Charge 2.0",
        0x81 => "Quick Charge 3.0", 0x82 => "Quick Charge 3+", 0x83 => "USB 浮空端口", _ => UnsupportedDeviceValue
    };

    private static string FormatEnergy(int? mwh) => mwh is >= 0 ? $"{mwh.Value / 1000.0:F2} Wh" : UnsupportedDeviceValue;

    private void ReadDeviceEnergy()
    {
        long now = Environment.TickCount64;
        if (nextBatteryReport > now) return;
        nextBatteryReport = now + 5000;
        try
        {
            var report = Windows.Devices.Power.Battery.AggregateBattery.GetReport();
            deviceEnergy = (report.RemainingCapacityInMilliwattHours, report.DesignCapacityInMilliwattHours,
                report.FullChargeCapacityInMilliwattHours, false);
        }
        catch (Exception) { deviceEnergy = (null, null, null, true); }
    }

    private static int? ReadDeviceMetric(string service, string name)
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{service}\Parameters", false);
            return key?.GetValue(name) is int value ? value : null;
        }
        catch (Exception) { return null; }
    }

    private static string DeviceTemperature(string service, string name, bool available, int divisor)
    {
        int? value = available ? ReadDeviceMetric(service, name) : null;
        return value is int temp && temp != 0 && temp >= -50 * divisor && temp <= 150 * divisor
            ? $"{(double)temp / divisor:F1} °C" : UnsupportedDeviceValue;
    }

    private void ScheduleDeviceInventory()
    {
        long now = Environment.TickCount64;
        if (deviceInventoryRunning || nextDeviceInventory > now) return;
        deviceInventoryRunning = true;
        nextDeviceInventory = now + 30000;
        _ = LoadDeviceInventoryAsync();
    }

    private async Task LoadDeviceInventoryAsync()
    {
        try
        {
            var report = await Task.Run(ReadDeviceInventory);
            if (shutdown.IsCancellationRequested) return;
            foreach (var label in deviceFields.Keys)
            {
                if (report?.TryGetValue(label, out string? val) == true) DeviceSet(label, val);
                else if (!deviceLive.Contains(label) || label is "CPU 频率 / 负载" or "分辨率 / 刷新率" or "面板亮度")
                    DeviceSet(label, report is null ? "读取失败" : UnsupportedDeviceValue);
            }
        }
        finally { deviceInventoryRunning = false; }
    }

    private static Dictionary<string, string>? ReadDeviceInventory()
    {
        try
        {
            const string script = """
                $ErrorActionPreference = 'Stop'
                [Console]::OutputEncoding = [Text.Encoding]::UTF8
                $o = @{}
                $unknown = '暂不支持读取'
                $enumFailed = $false
                try { $p = @(Get-CimInstance Win32_PnPEntity | Where-Object { $_.Present -eq $true }) }
                catch { $p = @(); $enumFailed = $true }
                $drv = @{}
                try { foreach($d in @(Get-CimInstance Win32_PnPSignedDriver)) {
                    if ($d.DeviceID -and $d.DriverVersion) { $drv[$d.DeviceID] = [string]$d.DriverVersion }
                }} catch {}
                function StatusOf($q) {
                    if ($q.ConfigManagerErrorCode -eq 28) { return '缺少驱动' }
                    if ($null -ne $q.ConfigManagerErrorCode -and $q.ConfigManagerErrorCode -ne 0) {
                        return '设备异常（代码 ' + $q.ConfigManagerErrorCode + '）'
                    }
                    if ($null -eq $q.ConfigManagerErrorCode) { return '状态未知' }
                    return '设备正常'
                }
                function Devices([string]$pattern,[string]$class,[string]$fallback) {
                    if ($enumFailed) { return '读取失败' }
                    $items = @($p | Where-Object {
                        (($pattern -and ("$($_.Name) $($_.Service) $($_.Manufacturer)" -match $pattern)) -or
                        ($class -and $_.PNPClass -match $class))
                    } | Sort-Object Name,PNPDeviceID | Select-Object -First 8)
                    if (!$items.Count) { return $fallback }
                    return (($items | ForEach-Object {
                        $v = $drv[$_.PNPDeviceID]
                        if (!$v) { $v = '版本未知' }
                        $n = $_.Name
                        if (!$n) { $n = '型号未知' }
                        "$n · $(StatusOf $_) · 驱动 $v"
                    }) -join [Environment]::NewLine)
                }
                function GetOne([string]$class) {
                    try { Get-CimInstance -ClassName $class | Select-Object -First 1 } catch { $null }
                }
                $cs = GetOne 'Win32_ComputerSystem'
                $os = GetOne 'Win32_OperatingSystem'
                $cpu = GetOne 'Win32_Processor'
                $fw = GetOne 'Win32_BIOS'
                $o['设备名称'] = [Environment]::MachineName
                $model = "$($cs.Manufacturer) $($cs.Model)".Trim()
                $isUke = ($model -match '(?i)\buke\b|Xiaomi Pad 7(?!\s*Pro)') -or
                    (@($p | Where-Object { $_.Service -match '(?i)^uke[_-](battery|tsens)$' }).Count -gt 0 -and "$($cpu.Name)" -match 'SM7675|7\+ Gen 3')
                $o['设备型号 / 代号'] = if($isUke) { "$model · uke" } elseif($model) { "$model · 代号未知" } else { '型号未知' }
                $o['Windows / 架构'] = if ($os) { "$($os.Caption) $($os.Version) · $env:PROCESSOR_ARCHITECTURE" } else { '读取失败' }
                $o['UEFI 固件版本'] = if ($fw.SMBIOSBIOSVersion) { [string]$fw.SMBIOSBIOSVersion } else { $unknown }
                $o['物理内存'] = if ($cs.TotalPhysicalMemory -gt 0) { '{0:F1} GiB' -f ($cs.TotalPhysicalMemory / 1GB) } else { $unknown }
                try {
                    $disk = @(Get-CimInstance Win32_DiskDrive | Where-Object { $_.Size -gt 0 })
                    $o['物理存储'] = if ($disk.Count) { ($disk | Select-Object -First 6 | ForEach-Object { '{0} · {1:F1} GiB' -f $_.Model,($_.Size / 1GB) }) -join [Environment]::NewLine } else { $unknown }
                } catch { $o['物理存储'] = '读取失败' }
                $o['SoC / 平台 / 制程'] = if ($isUke) { 'Snapdragon 7+ Gen 3 · SM7675 · 4 nm（设备平台规格）' }
                    elseif ($cpu.Name) { "$($cpu.Name) · 平台和制程未知" } else { '型号未知' }
                $o['CPU 架构 / 核心'] = if ($cpu.NumberOfCores -gt 0) {
                    "$env:PROCESSOR_ARCHITECTURE · $($cpu.NumberOfCores) 核 / $($cpu.NumberOfLogicalProcessors) 逻辑处理器"
                } else { $unknown }
                if ($cpu) {
                    $freq = if ($cpu.CurrentClockSpeed -gt 0) { "$($cpu.CurrentClockSpeed) MHz（系统报告）" } else { $unknown }
                    $load = if ($null -ne $cpu.LoadPercentage -and $cpu.LoadPercentage -le 100) { "$($cpu.LoadPercentage) %" } else { $unknown }
                    $o['CPU 频率 / 负载'] = "$freq · $load"
                }
                $o['GPU'] = (Devices '' '^Display$' '型号未知') + "；负载：$unknown"
                $o['VPU'] = (Devices '(?i)\bVPU\b|video processing unit|video codec|venus' '' '型号未知') + "；负载：$unknown"
                $o['NPU'] = (Devices '(?i)\bNPU\b|neural processing|hexagon tensor' '^ComputeAccelerator$' '型号未知') + "；负载：$unknown"
                $o['DSP'] = (Devices '(?i)\bDSP\b|\bADSP\b|\bCDSP\b|hexagon' '' '型号未知') + "；负载：$unknown"
                $o['键盘型号与驱动'] = Devices '(?i)uke[-_]kbd' '^Keyboard$' '未枚举到键盘'
                $o['触控板'] = Devices '(?i)touchpad|trackpad|触控板' '' '未枚举到触控板'
                $o['笔驱动'] = Devices '(?i)uke[-_]pen|stylus|digital pen|手写笔|触控笔' '' '未枚举到手写笔驱动'
                $o['面板'] = Devices '' '^Monitor$' '型号未知'
                $vid = Get-CimInstance Win32_VideoController -ErrorAction SilentlyContinue | Where-Object {
                    $_.CurrentHorizontalResolution -gt 0 -and $_.CurrentVerticalResolution -gt 0
                } | Select-Object -First 1
                $o['分辨率 / 刷新率'] = if ($vid) {
                    $hz = if ($vid.CurrentRefreshRate -gt 0) { "$($vid.CurrentRefreshRate) Hz" } else { $unknown }
                    "$($vid.CurrentHorizontalResolution) × $($vid.CurrentVerticalResolution) · $hz"
                } else { $unknown }
                try {
                    $b = Get-CimInstance -Namespace root/wmi -ClassName WmiMonitorBrightness | Where-Object Active | Select-Object -First 1
                    $o['面板亮度'] = if ($b -and $null -ne $b.CurrentBrightness) { "$($b.CurrentBrightness) %" } else { $unknown }
                } catch { $o['面板亮度'] = $unknown }
                $o['触控控制器'] = Devices '(?i)touch screen|touchscreen|touch controller|触摸屏|触控控制器|goodix' '' '未枚举到触控控制器'
                $o['Wi-Fi / 网络'] = Devices '(?i)wi-fi|wifi|wireless lan|802\.11|ethernet|无线局域网' '' '未枚举到网络适配器'
                $o['蓝牙适配器'] = Devices '(?i)Bluetooth (adapter|radio)|蓝牙适配器' '^Bluetooth$' '未枚举到蓝牙设备'
                $o['USB 控制器'] = Devices '(?i)USB.*(host|xhci|controller)|USB.*控制器' '' '未枚举到 USB 控制器'
                $o['音频 / 扬声器 / 麦克风'] = Devices '' '^(MEDIA|AudioEndpoint)$' '未枚举到音频设备'
                $o['摄像头'] = Devices '(?i)camera|摄像头' '^(Camera|Image)$' '未枚举到摄像头'
                $o['红外'] = Devices '(?i)uke[-_]ir|infrared|红外' '' '未枚举到红外设备'
                $o['加速度计'] = Devices '(?i)accelerometer|加速度计' '' '未枚举到加速度计'
                $o['陀螺仪'] = Devices '(?i)gyroscope|陀螺仪' '' '未枚举到陀螺仪'
                $o['环境光'] = Devices '(?i)ambient light|环境光' '' '未枚举到环境光传感器'
                $o['霍尔'] = Devices '(?i)\bhall\b|uke[-_]hall|霍尔' '' '未枚举到霍尔传感器'
                $o['磁力计'] = Devices '(?i)magnetometer|磁力计' '' '未枚举到磁力计'
                $o['其他已枚举传感器'] = Devices '' '^Sensor(s)?$' '未枚举到其他传感器'
                ConvertTo-Json -InputObject $o -Compress
                """;
            string shell = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe");
            var start = new ProcessStartInfo(shell)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
                RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8
            };
            foreach (string arg in new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-EncodedCommand",
                         Convert.ToBase64String(Encoding.Unicode.GetBytes(script)) })
                start.ArgumentList.Add(arg);
            using var process = Process.Start(start);
            if (process is null) return null;
            var stdout = process.StandardOutput.ReadToEndAsync();
            _ = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(25000))
            {
                process.Kill(entireProcessTree: true);
                return null;
            }
            if (process.ExitCode != 0) return null;
            return JsonSerializer.Deserialize<Dictionary<string, string>>(stdout.GetAwaiter().GetResult().Trim());
        }
        catch (Exception) { return null; }
    }
}
