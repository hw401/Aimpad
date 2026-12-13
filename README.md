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

- 左摇杆以**自由移动为主，接近控件边缘时磁吸捕获**：按光标到控件矩形最近边缘点的欧氏距离判断（而非中心点），默认触发距离 80 逻辑像素（随所在显示器 DPI 缩放）、半角 30°。目标排序采用**正前方射线与窄走廊命中优先**，射线落空时再于方向锥内按横向偏航加权评分（前向距离 + 2.5 × 横向偏移）回退，避免推正方向时被斜侧更近的控件抢吸；吸附过程采用平滑缓动滑行（70–180 ms）而非瞬间跳转，并在吸附滑行期间于光标周围叠加半透明黑色穿透圆圈（随瞬时速度放大，低速收敛到最小半径），同时支持滑行中反向立即取消、松开再推快速衔接以及点击前自动落位。
- **嵌套控件处理**：缓存过滤自动抑制已包含可交互子控件的巨型容器（`Pane` / `Group` / `Document` 或超大容器，空容器仍保留）并合并面积重叠 ≥ 85% 的父子套壳；共边或内边距容差（16 逻辑像素）内优先吸附内层小控件；大控件采用进入边安全内缩落点，若父控件中心被子控件覆盖则自动避让。
- 扫描范围固定为**前台窗口、Windows 桌面图标区、主/副显示器任务栏**，不再按鼠标所在窗口扩展到其他后台应用，也不遍历 UIA 桌面根节点。当前获得焦点的开始菜单、搜索、任务视图等 Shell 界面，以及前台窗口的焦点弹出层，作为当前活动界面纳入范围。
- 以交互能力为主要过滤依据：支持按钮、链接、编辑框、组合框、菜单项、滑块、复选框、列表项和树节点等；Pane / Group / Document 若具有调用、选择、切换、展开、数值或可聚焦文本交互能力，也可参与吸附。普通不可操作容器和顶层 Window 不作为吸附目标。屏幕外、禁用及中心被其他顶层窗口遮挡的目标仍会被过滤。
- 没有名称或 `ControlType` 的节点使用 `Undefined` 名称回退；未知类型先作为可交互候选，仍检查可见性、启用状态、尺寸及遮挡，避免空引用异常中断扫描。
- App 扫描、桌面/任务栏扫描、App 的焦点查询及变化事件订阅分别使用三个独立的 `MagicJoystick.UiaHost.exe`。主程序的两个后台调度线程通过 JSON 管道分别接收结果；App 时间片完成后立即可用，不等待桌面或任务栏。按区域分配 40 ms / 最多 180 步的协作时间片，保存遍历栈并继续未扫描的分支；每批立即合入缓存，仍有待办时最多等 20 ms 再继续。
- **重试以节点操作为单位：首次失败后重试一次，再失败就跳过该操作并继续遍历，不放弃整个 App。** 读取属性、枚举子节点和枚举兄弟节点分别计数，读取属性失败不会阻止扫描该节点的子节点。普通异常在原进程内重试；单次操作超过 3 秒没有进展或执行器崩溃时，回收本程序的扫描进程，至少间隔 200 ms 后重建并继续。每次节点调用各自计时，有持续进展的扫描不受总计 3 秒限制。
- 重建执行器后，从根重新恢复导航，按当前扫描周期内的 UIA RuntimeId 匹配已读取节点与失败次数，复用已有结果、跳过已连续失败两次的操作。最终快照清理恢复期间已删除的目标。超时期间保留同一窗口已获得的控件；切换前台立即取消旧 App 等待并丢弃旧回复，不把旧窗口结果用于新窗口。程序退出时三个执行器一同退出。
- **完整扫描返回 0 个控件作为本次结果发布，不再据此重启执行器或放弃 App。** 后续结构、属性、焦点或输入事件可启动下一轮；当前轮次失败节点不会在每个时间片重新获得重试次数。下一轮真实刷新可重新尝试这些节点。无法读取根节点、初始化或注册事件等基础设施失败也有界重试，之后等待新事件，不永久屏蔽整个 App。
- 焦点发现不再依赖扫描待办或某个 App 的失败状态。焦点/输入等 App 刷新事件会独立请求 UIA 当前焦点，即使前台 HWND 未变或上一轮没有控件；扫描节点卡死也不会回收焦点订阅所在的进程。
- 若 UIA 连续两次无法枚举第一个子节点，该子分支无法继续；若连续两次无法枚举下一兄弟，无法得知该层后续兄弟，只能回到上层继续。状态和诊断报告记录跳过节点/分支数量，不将不可达分支伪报为已读取。
- 失败日志位于 `%LOCALAPPDATA%\MagicJoystick\scan-failures.jsonl`，记录窗口句柄、区域、节点操作标识、尝试次数、是否跳过、故障类型、请求/最后报告的 UIA 阶段及已收到的控件数，不记录控件名称或页面内容。日志达到 256 KiB 时轮换一次；日志写入失败不会阻止扫描。
- 每个区域单独维护缓存，**所有区域均不按更新时间过期**。App 缓存仅在前台上下文匹配时参与吸附，前台切换后立即排除旧应用缓存。桌面和任务栏仅在程序启动及应用窗口打开/关闭时刷新，不受焦点切换、Task View、点击、滚动或定时扫描影响。
- **应用窗口、系统菜单或任务栏获得前台焦点时，禁用桌面图标吸附，任务栏吸附继续保留**。回到桌面后直接恢复使用桌面图标缓存，不必重扫；禁用期间不删除桌面缓存。
- 桌面和任务栏扫描时保留被其他窗口覆盖的控件，使用候选时再检查当前遮挡；避免启动时桌面被遮挡、后续回到桌面却没有缓存。按此刷新策略，单纯移动图标、改变任务栏布局等操作不会单独触发重扫，需等待下一次应用窗口打开/关闭。
- **双缓冲缓存与局部定向扫描**：窗口首次扫描按 40 ms 时间片即时发布以降低冷启动延迟；之后任何刷新在扫描完成前均持续沿用上一轮完整缓存（无 200 ms 过期断档），扫描完成后原子切换。原生 UIA 事件通过 `IUIAutomationCacheRequest` 预缓存 `RuntimeId` 与属性快照（零跨进程回调调用）：单节点名称/禁用/离屏/位置变化与 `ChildRemoved` 直接零遍历原地修补缓存；容器结构增删、展开折叠、滚动等变化仅定向重扫受影响子树并局部合并，节点缺失或整窗变化时自动退回双缓冲全量扫描。高频无关状态属性（`Value`、`RangeValue`、`HasKeyboardFocus`、`ToggleState`、`IsSelected`）不再触发整窗重扫。
- App 扫描额外监听调用、菜单打开和窗口打开事件。手柄点击、滚动、Task View 操作以及前台 HWND 改变也仅请求 App/活动界面刷新；由这些事件请求在隔离进程中查询当前焦点界面。重复事件按至少 80 ms 的刷新间隔合并，不在事件回调里遍历控件树。
- 通过原生 WinEvent 监听应用顶层窗口首次显示和销毁，启动时仅建立已有 HWND 的基线，不读取其他后台窗口的 UIA 控件树。已有窗口恢复显示、Task View 和开始/搜索等系统界面不计作软件启动；应用窗口打开/关闭后再延迟约 500 ms 复查一次，等待任务栏按钮更新。
- App 和桌面/任务栏均没有周期性兜底重扫，扫描仅由初始化、控件事件、焦点/前台变化、输入及显式刷新等对应事件触发，失败时执行上述有限重试。订阅和解绑在扫描进程的 MTA 主线程上完成，原生生命周期监听使用独立消息循环。超时回收的是本程序的 UIA 客户端，无法保证修复目标软件内部的无障碍提供者；失败后仍可自由移动光标。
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
# 可选：指定版本号（默认读取 Directory.Build.props 中的 <Version>，当前为 0.5）
.\build.ps1 -Version 0.5
# 可选：启动后自动检查三个页面、原生 API / UIA / 双向绑定，不注入鼠标或键盘输入
.\build.ps1 -SmokeTest
```

发布文件：`artifacts\MagicJoystick-v<版本号>\MagicJoystick.exe`，打包文件：`artifacts\MagicJoystick-v<版本号>-win-x64.zip`。Windows App SDK 采用 self-contained 部署；.NET 采用依赖 Desktop Runtime 的部署。启动验证 JSON 和三页截图放在 `artifacts\validation`。

核心测试是不依赖第三方包的可执行测试程序，通过退出码报告失败：

```powershell
dotnet run --project tests/MagicJoystick.Tests -c Release
```

项目结构：`src/MagicJoystick.Core` 为几何选择、手势、输入状态机、节点重试策略及设置绑定适配器，`src/MagicJoystick.Scanning` 为共享的 UIA 扫描、协议、事件订阅、窗口生命周期监听与进程隔离客户端，`src/MagicJoystick.App` 为 WinUI 3、Raw Input、XInput 与 SendInput，`src/MagicJoystick.UiaHost` 为可回收的 UIA 扫描/焦点执行器，`tests/MagicJoystick.Tests` 为不产生系统输入的测试。

重试与进程回收验证：`dotnet run --project tools/MagicJoystick.Diagnostics -c Release -- --verify-retry artifacts/diagnostics/node-retry.json`。真实子进程和 IPC 使用与生产相同的节点遍历/重试引擎，注入未知类型、异常、不返回、崩溃和恢复期间结构变化，检查每节点两次上限、后续节点继续、独立焦点发现、窗口切换、Shell 隔离和退出清理。测试提供者不代表微信等第三方软件的实机验收。

扫描线程隔离验证：`dotnet run --project tools/MagicJoystick.Diagnostics -c Release -- --verify-isolation artifacts/diagnostics/scanner-isolation.json`。测试主动阻塞桌面扫描，确认 App 仍能发布完整结果，再确认焦点/Task View 刷新请求不重扫桌面/任务栏；不注入输入。启动测试还会创建、关闭一个自身的测试窗口，验证真实窗口生命周期触发刷新。

缓存策略验证：`dotnet run --project tools/MagicJoystick.Diagnostics -c Release -- --verify-cache-policy artifacts/diagnostics/cache-policy.json`。使用生产快照查询路径检查很久未更新的 App 缓存仍有效、应用窗口有焦点时不返回桌面候选、桌面焦点恢复及任务栏始终可用。

生命周期监听参考：[SetWinEventHook 与注册线程消息循环](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-setwineventhook)。

界面迁移参考：[Windows App SDK 稳定通道](https://learn.microsoft.com/en-us/windows/apps/windows-app-sdk/release-channels)、[self-contained 部署](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/self-contained-deploy/deploy-self-contained-apps)。

实现参考：[Microsoft XInput 文档](https://learn.microsoft.com/en-us/windows/win32/xinput/getting-started-with-xinput)、[UIA 线程说明](https://learn.microsoft.com/en-us/dotnet/framework/ui-automation/ui-automation-threading-issues)、[Raw Input](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-getrawinputdata)、[SendInput / UIPI](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-sendinput)、[DualSense USB 与蓝牙报告说明](https://github.com/nondebug/dualsense)、[Linux PlayStation HID 驱动的报告定义](https://github.com/torvalds/linux/blob/master/drivers/hid/hid-playstation.c)。本项目按协议布局独立实现，不包含 Linux 驱动源码。
