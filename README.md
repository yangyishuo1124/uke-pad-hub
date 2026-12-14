# UkePadHub

小米平板 7（`uke`，SM7675）运行 Windows 11 ARM64 时使用的 WinUI 3 控制台。基于 [uke-woa-tools](https://github.com/MuxYang/uke-woa-tools) 的控制台重构，并使用 [uke-woa-repository](https://github.com/MuxYang/uke-woa-repository) 的设备驱动与用户态手写笔组件。

## 功能

- 电池状态、充电模式和上限，以及电池驱动报告的 USB PD、PPS、Quick Charge 等协议。
- 区分焦点触控笔（M80p）和焦点触控笔 Pro（P81c），显示蓝牙连接、电量和磁吸状态。
- 手写笔自动配对、按键和手势映射。M80p 的焦点键可发送 Windows 取笔信号，实际菜单行为由系统决定。
- 实体键盘快捷键、只读设备诊断和红外测试。

## M80p 驱动原生映射

需要支持映射协议 v1 的 uke_pen 1.0.0.16 和已绑定的 uke_pen_hidfix。新版没有用户态按键拦截或旧驱动回退。
启动时读取当前用户设置，下发整张映射表并回读。笔驱动保存最后写入的设备级配置，多用户共享。
选择“焦点触控笔”可以编辑单击、双击、长按和计时。只有配置双击时单击才等待双击窗口。
“无动作”不输出，“保留系统原动作”由控制台生成原生快捷键。关闭映射时三个单击恢复系统原动作。
自定义组合键支持 Ctrl、Alt、Shift、Win 与一个字母、数字、F1–F24 或常用导航键，例如 Ctrl+Shift+S。
动作和 HID 转换在 winui/PenButtonDriver.cs，界面与事件接收在 winui/PenButtons.cs。
键盘和媒体报告由驱动发送，打开控制台动作需要控制台进程在运行。蓝牙采集仍依赖已安装的笔组件。
首次使用请先更新驱动，再启动新版控制台。按键过滤器绑定修复只用于蓝牙设备绑定，不能升级主驱动。

## 构建和运行

需要 Windows、Python 3.11+、.NET 8 SDK、Visual Studio 的 MSVC ARM64 交叉编译工具和 Windows SDK 10.0.26100.0 或更高版本。

```powershell
python build.py --arch arm64
```

可通过 `UKE_MSVC_DIR`、`UKE_SDK_DIR` 和 `UKE_DOTNET` 指定本机工具链位置。生成后，运行 `out/arm64/integrated/UkePadHub.exe`，并保留同目录的运行库。笔输入、蓝牙通信和自动配对由 UkeHardware.dll 在控制台进程内运行。

设备功能依赖上游已经安装的对应驱动。普通版笔键映射依赖笔驱动收到蓝牙笔键报告，因此需要为实际的 M80p 实例绑定上游笔 HID 过滤器。磁吸和充电数据的可用性取决于所装驱动提供的遥测。

### M80p 按键映射修复

在「设备状态」页底部查看过滤器状态。如果只有一支 M80p 在线、当前使用 Windows 通用蓝牙 HID 驱动且本机已有 UKE 过滤器包，点击「修复 M80p 按键映射」并确认 UAC。切换时笔会短暂断开，按提示重新连接或重启后测试按键。

修复仅使用本机 DriverStore 中已安装的 uke_pen_hidfix 包，不下载驱动、不更改签名策略。Pro 型号不参与切换。

## 来源与许可

- 控制台源自 [uke-woa-tools @ c6399a9](https://github.com/MuxYang/uke-woa-tools/tree/c6399a9)，保留 UKE WoA Contributors 的 MIT 版权声明和许可全文。详见 [LICENSE](LICENSE)。
- `src/driver/` 的笔驱动接口头文件，以及 `src/pen-helpers/` 中桥接、无线电助手和自动配对组件的上游代码来自 [uke-woa-repository @ 7051f4a](https://github.com/MuxYang/uke-woa-repository/tree/7051f4a6b0376fd01fc9b2f9d90ec65c7d826060/drivers/uke-pen)。保留原文件的 SPDX 声明和 [uke-woa-repository 贡献者的 MIT 许可](LICENSES/uke-woa-repository-MIT.txt)。
- 笔协议头文件还引用了 [NativeFocusPenPro @ b946ec0](https://github.com/Allenwdk/NativeFocusPenPro/tree/b946ec01745f4888020339f2137a634339b9443f)。保留源文件中的引用及其原始 [BSD-2-Clause-Patent 声明](LICENSES/NativeFocusPenPro-BSD-2-Clause-Patent.txt)。
- 构建时通过 NuGet 获取 .NET 和 Windows App SDK 组件，相关依赖各自适用其许可。

感谢 MuxYang 和 UKE WoA 贡献者维护设备驱动及工具。

### M80p 体感鼠标

需要 uke_pen 1.0.0.16 和 uke_pen_hidfix 1.0.0.10。手写笔页直接列出三个按键的单击、双击、长按。
在焦点键动作中选择“体感鼠标”并保存。默认双击焦点键进入或退出，单击仍发送取笔信号。
鼠标模式下，书写键对应左键，截屏键对应右键。退出后恢复原动作。
要停用体感鼠标，将相应手势改为“无动作”或其他功能并保存。
默认关闭窗口隐藏到托盘，重复启动或点击托盘恢复，右键托盘“完全退出”释放服务。

### 高级

手写笔页底部的“高级 · 手势计时”单独管理双击间隔、长按时间和防抖时间。
按键动作和计时设置分别保存。仅设置了双击动作的按键需要等待双击间隔结束后执行单击。


### 1.1.0 运行与验收

完整解压后从固定位置运行 UkePadHub.exe。首次正常运行创建桌面快捷方式；软件设置中可重新创建、开关登录静默自启（当前用户 Run，--silent）、配置关闭行为与分类提醒。升级前从托盘彻底退出，保留整个目录结构，不要单独复制 exe。要移除自启，先关闭设置中的开关。

电池充满提示需要有效的 PMIC 已充容量、满充容量、在线且停止充电的状态和稳定读数，限充或无法确认则不提醒。磁吸异常只采信驱动提供的霍尔组合和地址有效信号。静态设备清单从本机 Windows CIM/PnP 读取，在设备状态页周期刷新。协商上限不能作为实测功率。

- 自动回归：dotnet run --project tests/Hub.Tests.csproj。独立随机测试注册表键，不覆盖用户映射。
- 上机：删除单条、最后一条、清空后新增分别验证隐藏再开、退出重启、注销登录；检查删除项不触发，保留项每次只触发一次。
- 上机：M80p 普通挥笔不动光标，双击进入/退出、书写左键、截图右键、归位释放；检查 Pro 轻捏/滑动、自动配对和红外。
- 上机：正确/错误吸附、取笔、插电、充满逐项测试；验证前后台、书写时焦点、系统动画关闭、浅色深色、100/125/150/200% 缩放、横竖屏、托盘恢复。
