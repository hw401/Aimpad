# MagicJoystick

Windows 手柄桌面导航工具，界面采用 **Windows App SDK 2.5.1 / WinUI 3**。使用 UI Automation 获取可操作控件的屏幕位置，用手柄在控件间移动鼠标；窗口不提供控件树时自动退回自由移动。

## 运行

Windows 10 / Windows 11（x64），安装 **.NET 10 Desktop Runtime（x64）**。解压发布包，保持文件夹内文件完整，运行 `MagicJoystick.exe`。Windows App SDK 运行库随发布包携带，无需另外注册或安装 MSIX。

连接 Xbox 或 DualSense 手柄，先松开摇杆、肩键和扳机。程序自动开始导航，无须安装第三方手柄映射驱动。F8 随时暂停或恢复；如果 F8 已被占用，可使用窗口或托盘菜单。最小化后进入托盘，双击托盘图标恢复，关闭窗口或托盘“退出”结束程序。

## 界面与技术栈

- **概览**：连接状态、当前动作、控件扫描状态、操作说明与暂停按钮。
- **导航设置**：原生 WinUI `Slider`、`ToggleSwitch` 调整导航手感，设置修改即时生效并自动保存。
- **手柄与帮助**：原生 `ComboBox` 选择输入设备，`Expander` 查看连接和兼容性说明。
- 窗口使用 `NavigationView`、`InfoBar`、系统明暗主题、可用时的 Mica 背景，以及 Windows App SDK `AppWindow` 管理尺寸与显示状态。
- C# / .NET 10；`DispatcherQueueTimer` 轮询；通过 HWND 子类处理 Raw Input 和全局快捷键，窗口隐藏后继续接收手柄输入。
- 原有 `%LOCALAPPDATA%\MagicJoystick\settings.json` 格式保持兼容。界面绑定通过 `INotifyPropertyChanged` 更新输入引擎共用的设置对象。
- 窗口及页面不再使用 WPF。底层仍引用 .NET Desktop Framework 中的托管 UI Automation，以及 WinForms 的托盘和显示器 API，因此仍需 Desktop Runtime。

| 输入 | 操作 |
| --- | --- |
| 左摇杆 | 吸附到该方向附近最近的可操作控件中心 |
| 左摇杆持续偏转 | 首次吸附后停留至少 330 ms，随后按设置的间隔继续导航；无目标时自由移动 |
| 右摇杆上下 | 纵向滚动，向上推则页面向上滚动 |
| 右摇杆左右 | 横向滚动，按偏转更大的轴锁定方向 |
| 任一扳机 LT / RT / L2 / R2 短扣后松开 | 鼠标左键单击 |
| 任一扳机持续扣住（默认 480 ms） | 立即触发一次鼠标右键；继续扣住或释放不会追加左键 |
| 任一肩键 LB / RB / L1 / R1 | 发送 Win+Tab，打开或关闭任务视图；按住不会重复 |
| F8 | 全局暂停 / 恢复 |

## 控件导航

- 在左摇杆方向的圆锥范围内，按**光标到控件中心的欧氏距离**选最近目标。默认半角 40°、半径 420 个物理像素。排除当前光标所在的控件。
- 扫描当前前台窗口以及鼠标所在的顶层窗口，每约 280 ms 更新。可扫描按钮、链接、文本框、菜单项、滑块、标签、列表项等暴露交互能力的控件。屏幕外、禁用、被遮挡及被裁剪到中心不可见的控件不参与吸附。
- 鼠标所在窗口也参与扫描，因此可以将光标自由移动到另一个窗口或任务栏，再在其中吸附。不是全桌面所有窗口的全量预扫描。
- 独立 MTA 后台线程调用 UIA，主线程不等待扫描。扫描结果超过 1100 ms 或前台窗口变化时停止使用旧结果，暂时自由移动。单次遍历设置节点数量和协作时间预算；第三方 UIA 的单次调用若卡住不能强制中断，此时继续保留自由移动能力。
- 使用物理像素坐标，支持负坐标、多屏和 Per-Monitor V2 DPI。移动到屏幕边缘时限制在实际显示器内。
- 设置可调整死区、吸附半径、方向容差、移动速度、滚动速度、长扣时长、重复间隔，或直接关闭吸附、反转滚动。
- 配置自动写入 `%LOCALAPPDATA%\MagicJoystick\settings.json`，下次启动恢复；导航启停状态不保存。

## 手柄支持

- **Xbox / XInput**：使用 Windows 内置 `xinput1_4.dll`，轮询四个玩家槽，选编号最小的已连接手柄。USB、蓝牙或无线适配器只要由系统暴露为 XInput 即可。
- **Sony DualSense / DualSense Edge**：通过 Raw Input 后台接收原生 HID 输入，识别 Sony VID `054C`、PID `0CE6` / `0DF2`。实现 USB `0x01` 64 字节、蓝牙紧凑 `0x01` 10 字节（含 78 字节填充形式）以及蓝牙增强 `0x31` 78 字节报告。
- 自动模式优先使用有新输入报告的原生 DualSense，其次 Xbox / XInput；也可以手动选择仅使用其中一类，避免虚拟映射设备干扰。多个原生 DualSense 同时连接时保留当前有报告的设备。
- 断线、切换手柄和恢复导航后必须先松开所有操作输入，防止已按住的扳机产生意外点击。
- Steam Input、DS4Windows、HidHide 等工具可能隐藏物理设备或同时产生鼠标输入。若出现重复输入或检测不到手柄，请关闭这些工具的桌面映射或检查隐藏配置。

## 已知边界

- 自绘画布、部分游戏以及没有开放无障碍控件树的软件无法按控件吸附，仍可自由移动、点击、滚动。浏览器页面的可发现控件取决于浏览器无障碍支持。
- 普通权限进程不能向更高完整性级别的程序注入输入。需要操作管理员窗口时，可按需以管理员身份运行；UAC 安全桌面不支持。点击失败时界面会显示提示。
- 当前实现单击、右键和滚动；没有拖拽、虚拟键盘、文本输入或按游戏自动切换配置。
- 源码实现了上述连接和报告路径，自动化测试覆盖协议解析与手势逻辑；**尚未完成 Xbox / DualSense 实体设备及不同蓝牙驱动的实机验收**。

## 构建和验证

安装 .NET 10 SDK，在 Windows x64 上执行。首次构建需要从 NuGet 下载 Windows App SDK / Windows SDK BuildTools，依赖缓存放在项目 `.packages` 目录：

```powershell
.\build.ps1
# 可选：启动后自动检查三个页面、原生 API / UIA / 双向绑定，不注入鼠标或键盘输入
.\build.ps1 -SmokeTest
```

发布文件：`artifacts\MagicJoystick\MagicJoystick.exe`，打包文件：`artifacts\MagicJoystick-win-x64.zip`。Windows App SDK 采用 self-contained 部署；.NET 采用依赖 Desktop Runtime 的部署。启动验证 JSON 和三页截图放在 `artifacts\validation`。

核心测试是不依赖第三方包的可执行测试程序，通过退出码报告失败：

```powershell
dotnet run --project tests/MagicJoystick.Tests -c Release
```

项目结构：`src/MagicJoystick.Core` 为几何选择、手势、输入状态机及设置绑定适配器，`src/MagicJoystick.App` 为 WinUI 3、UIA、Raw Input、XInput 与 SendInput，`tests/MagicJoystick.Tests` 为不产生系统输入的测试。

界面迁移参考：[Windows App SDK 稳定通道](https://learn.microsoft.com/en-us/windows/apps/windows-app-sdk/release-channels)、[self-contained 部署](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/self-contained-deploy/deploy-self-contained-apps)。

实现参考：[Microsoft XInput 文档](https://learn.microsoft.com/en-us/windows/win32/xinput/getting-started-with-xinput)、[UIA 线程说明](https://learn.microsoft.com/en-us/dotnet/framework/ui-automation/ui-automation-threading-issues)、[Raw Input](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-getrawinputdata)、[SendInput / UIPI](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-sendinput)、[DualSense USB 与蓝牙报告说明](https://github.com/nondebug/dualsense)、[Linux PlayStation HID 驱动的报告定义](https://github.com/torvalds/linux/blob/master/drivers/hid/hid-playstation.c)。本项目按协议布局独立实现，不包含 Linux 驱动源码。
# Magic-Joystick
