# UkePadHub

小米平板 7（`uke`，SM7675）运行 Windows 11 ARM64 时使用的 WinUI 3 控制台。基于 [uke-woa-tools](https://github.com/MuxYang/uke-woa-tools) 的控制台重构，并使用 [uke-woa-repository](https://github.com/MuxYang/uke-woa-repository) 的设备驱动与用户态手写笔组件。

## 功能

- 电池状态、充电模式和上限，以及电池驱动报告的 USB PD、PPS、Quick Charge 等协议。
- 区分焦点触控笔（M80p）和焦点触控笔 Pro（P81c），显示蓝牙连接、电量和磁吸状态。
- 手写笔自动配对、按键和手势映射。M80p 的焦点键可调用 Windows 原生的底部笔快捷菜单。
- 实体键盘快捷键、只读设备诊断和红外测试。

## 构建和运行

需要 Windows、Python 3.11+、.NET 8 SDK、Visual Studio 的 MSVC ARM64 交叉编译工具和 Windows SDK 10.0.26100.0 或更高版本。

```powershell
python build.py --arch arm64
```

可通过 `UKE_MSVC_DIR`、`UKE_SDK_DIR` 和 `UKE_DOTNET` 指定本机工具链位置。生成后，运行 `out/arm64/hub/UkePadHub.exe`，并保留同目录的运行库和 `PenHelpers` 文件夹。

设备功能依赖上游已经安装的对应驱动。普通版笔键映射依赖笔驱动收到蓝牙笔键报告，因此需要为实际的 M80p 实例绑定上游笔 HID 过滤器。磁吸和充电数据的可用性取决于所装驱动提供的遥测。

### M80p 按键映射修复

在「手写笔」页查看过滤器状态。如果只有一支 M80p 在线、当前使用 Windows 通用蓝牙 HID 驱动且本机已有 UKE 过滤器包，点击「修复 M80p 按键映射」并确认 UAC。切换时笔会短暂断开，按提示重新连接或重启后测试按键。

修复仅使用本机 DriverStore 中已安装的 uke_pen_hidfix 包，不下载驱动、不更改签名策略。Pro 型号不参与切换。

## 来源与许可

- 控制台源自 [uke-woa-tools @ c6399a9](https://github.com/MuxYang/uke-woa-tools/tree/c6399a9)，保留 UKE WoA Contributors 的 MIT 版权声明和许可全文。详见 [LICENSE](LICENSE)。
- `src/driver/` 的笔驱动接口头文件，以及 `src/pen-helpers/` 中桥接、无线电助手和自动配对组件的上游代码来自 [uke-woa-repository @ 7051f4a](https://github.com/MuxYang/uke-woa-repository/tree/7051f4a6b0376fd01fc9b2f9d90ec65c7d826060/drivers/uke-pen)。保留原文件的 SPDX 声明和 [uke-woa-repository 贡献者的 MIT 许可](LICENSES/uke-woa-repository-MIT.txt)。
- 笔协议头文件还引用了 [NativeFocusPenPro @ b946ec0](https://github.com/Allenwdk/NativeFocusPenPro/tree/b946ec01745f4888020339f2137a634339b9443f)。保留源文件中的引用及其原始 [BSD-2-Clause-Patent 声明](LICENSES/NativeFocusPenPro-BSD-2-Clause-Patent.txt)。
- 构建时通过 NuGet 获取 .NET 和 Windows App SDK 组件，相关依赖各自适用其许可。

感谢 MuxYang 和 UKE WoA 贡献者维护设备驱动及工具。
