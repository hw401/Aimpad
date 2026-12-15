# MagicJoystick 技术说明

[返回项目首页](../README.md) · [繁體中文](../README.zh-TW.md) · [English](../README.en.md) · [日本語](../README.ja.md) · [한국어](../README.ko.md)

## 界面与输入

主程序采用 C#、.NET 10 和 Windows App SDK 2.5.1（WinUI 3）。

- 窗口使用 `NavigationView`、`InfoBar`、系统明暗主题、可用时的 Mica 背景，以及 Windows App SDK `AppWindow` 管理尺寸与显示状态。
- C# / .NET 10，独立的 `InputRuntime` 线程在连接手柄或进行练习时按 8 ms 目标间隔运行，使用 Windows 高分辨率等待计时器，系统不支持时回退到普通等待。未连接时每 120 ms 检查一次，设备变化可立即唤醒。HWND 线程继续接收 Raw Input，通过锁传递 DualSense 状态。WinUI 每 150 ms 更新状态文字，按需接收动画与练习帧。
- `SnapRingOverlay` 为独立的分层穿透无焦点窗口（`WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_TOPMOST | WS_EX_NOACTIVATE`），在深色吸附圆圈外围叠加白色外描边（线宽 `0.55 × strokePx`、透明度 `230`），保证深色或黑色背景下的清晰度。
- `%LOCALAPPDATA%\MagicJoystick\settings.json` 当前为 `SchemaVersion = 2`，保持对旧版配置的兼容迁移。界面通过 `INotifyPropertyChanged` 发布变化，输入线程使用独立的设置副本。保存操作按顺序在后台写入临时文件再替换，退出和显式重启时等待写入完成。
- 窗口及页面不再使用 WPF。底层仍引用 .NET Desktop Framework 中的托管 UI Automation，以及 WinForms 的托盘和显示器 API，因此仍需 Desktop Runtime。

## 键位绑定、统一左键手势与新手练习

- **四槽位键位架构（`ButtonBindings` / `SchemaVersion = 2`）**：五项可绑定操作（`LeftClick`、`RightClick`、`TaskView`、`ToggleSnap`、`ShowWindow`）各自拥有 4 个按键槽位（`SlotCount = 4`）。`ButtonBindingsConverter` 显式保留磁盘上的空槽位（`0`），并在读取旧版标量字段（`Confirm`、`PrimaryTrigger`、`SecondaryTrigger`、`TaskView`、`SecondaryTaskView` 等）时无损迁移为 4 槽位数组，确保用户设定优先于默认值且不存在一案多绑。
- **按键冲突处理**：每个物理按键仅能归属一项操作（`OwnerOf` / `TryAssign`）。在「键位设置」（`MainWindow.Bindings.cs`）中选择已被占用的按键时，先保持原设定生效并弹出「按键冲突」`ContentDialog`，明确展示「所选按键」「原有功能」「新的功能」，由用户选择「保留原有设定」（默认关闭）或「使用新设定」（`replace: true`，自动清空原槽位并转移绑定）。
- **统一左键手势（`TriggerGesture`）**：`InputEngine` 聚合所有绑定到 `LeftClick` 槽位的最大按压值（`bindings.Pressure(BindingAction.LeftClick, state)`，按下阈值 `≥ 0.25`、释放阈值 `≤ 0.12`），统一驱动单个 `TriggerGesture` 状态机。无论使用哪一个已绑定的左键（支持按住期间多键无缝交接），短按松开均触发左键单击；左摇杆回中按住满 `LongPressMs`（默认 480 ms，可调 250–1200 ms）触发一次右键单击且松开不重复左键；长按触发前拨动左摇杆立即进入左键拖动（`MouseButton(false, true)`），松开按键释放。吸附滑行期间按下点击会先调用 `CompleteSnapImmediately()` 落位再注入点击。
- **沙盒五步新手练习（`TutorialSession` / `TutorialView`）**：首次启动时在主窗口内展示五步交互式练习（左摇杆吸附 → 十字键切换 → 轻按左键 → 长按右键 → 按住拖动）。`TutorialSession` 在一维私有沙盒中实现 `IDesktopInput` 并复用真实 `InputEngine`（共享吸附选择、滑行、长按阈值和回中互锁），全程不调用 `SendInput`、不触碰真实文件。支持手柄与键盘（`A/D/F/J/Esc`）练习，可随时跳过或通过「概览 → 默认键位练习」重练。首次启动将开机自启动询问推迟到练习完成或跳过之后；从旧版本升级、缺少 `TutorialCompleted` 字段的配置文件默认视为已完成，避免打断老用户。

## 摇杆惯性

v0.7 将右摇杆满推时的默认滚动速度从 9 提高到 13.5 格/秒，可调范围为 1–36 格/秒。升级时，旧版保存的 9 格/秒按默认值处理，其他速度保持不变。旧版未绑定的独立右键和吸附开关会采用新默认值，已被自定义操作占用的按键不会重复分配。可在键位设置中选择“未绑定”来关闭快捷键。

“导航设置”中的两个开关默认开启，旧配置也会使用这个默认值。可以分别关闭，关闭后对应摇杆直接按偏转量控制速度，松开即停。

- **惯性光标**让左摇杆自由移动时逐渐加速，松开后短暂滑行。吸附接管时清除移动余速，拖动时保持直接控制，方便精确落点。
- **惯性滚动**让右摇杆的纵向和横向滚动平滑加速，松开后逐渐减速。反向拨动或切换滚动轴时立即响应新方向。
- 切换前台窗口时调用 `InputEngine.ForegroundChanged()` 清除剩余惯性、取消未完成的吸附滑行并重置捕获和十字键连发状态；断开手柄同样会重置状态。

## 控件导航

- **左摇杆**默认搜索半角为 25°，触发距离为 80 逻辑像素，随显示器 DPI 缩放。搜索范围内依次优先选择正前方射线命中的控件、横向偏移不超过 6 逻辑像素的控件及其他候选。无目标时自由移动。
- **十字键**支持八方向，默认搜索半角为 15°。优先选择正前方射线命中的控件，其余按偏角由小到大分为三档，默认分界为 5°、10°、15°。没有固定吸附半径，但为避免跳过太多控件，超过最近可见候选边缘距离 3 倍的控件不参与本次选择。无目标时光标不动。
- 两种输入均以光标到控件矩形最近点的距离 d 和偏角 θ 判断搜索范围。正前方按射线命中距离排序，其他同档候选按 `d × (1 + k × sin²θ)` 从小到大排序。摇杆权重为 4，十字键权重为 12。两者共用 70–180 ms 的平滑滑行和白边圆圈动效（`SnapRingOverlay`），滑行中点击会先精确落位。
- 在“导航设置”中可独立调整两种输入的搜索半角，十字键分档按新半角等分。升级到 v0.8.3 时，v0.8.2 的摇杆半角 20° 和更早版本的 30° 按原默认值迁移到 25°，其他值保持不变。此后手动选择的 20° 或 30° 会保留。
- **嵌套控件处理**：缓存过滤自动抑制已包含可交互子控件的巨型容器（`Pane` / `Group` / `Document` 或超大容器，空容器仍保留）并合并面积重叠 ≥ 85% 的父子套壳；共边或内边距容差（16 逻辑像素）内优先吸附内层小控件；大控件采用进入边安全内缩落点，若父控件中心被子控件覆盖则自动避让。

## 扫描范围与目标过滤

- 扫描范围固定为**前台窗口、Windows 桌面图标区、主/副显示器任务栏**，不再按鼠标所在窗口扩展到其他后台应用，也不遍历 UIA 桌面根节点。当前获得焦点的开始菜单、搜索、任务视图等 Shell 界面，以及前台窗口的焦点弹出层，作为当前活动界面纳入范围。
- 以交互能力为主要过滤依据：支持按钮、链接、编辑框、组合框、菜单项、滑块、复选框、列表项和树节点等；Pane / Group / Document 若具有调用、选择、切换、展开、数值或可聚焦文本交互能力，也可参与吸附。普通不可操作容器和顶层 Window 不作为吸附目标。屏幕外、禁用及中心被其他顶层窗口遮挡的目标仍会被过滤。
- 没有名称或 `ControlType` 的节点使用 `Undefined` 名称回退；未知类型先作为可交互候选，仍检查可见性、启用状态、尺寸及遮挡，避免空引用异常中断扫描。

## 应用白名单与权限处理

- **白名单与 Steam 默认过滤（`AppFilterPolicy`）**：支持按进程名、可执行文件路径、手动添加或自动识别的游戏目录过滤，并内置默认开启的 `FilterSteam` 开关（匹配 `steam.exe` 和 `steamwebhelper.exe`），可在「应用白名单」中单独关闭。
- **跳过前景应用 UIA 扫描**：`TargetScanner` 通过 `skipApplication` 回调在前景窗口命中白名单时停止 App 遍历进程和焦点/事件订阅进程、清空当前应用扫描根并跳过焦点查询（状态显示 `App · 白名单已暂停扫描`），同时保持 Shell（桌面与任务栏）扫描正常工作。白名单应用处于前台时禁用控件吸附与手柄唤起控制台（`WindowShortcut`），保留左摇杆自由移动、点击和滚动。
- **任务管理器权限检测与会话级提权（`InputAccess`）**：仅在前台切换至任务管理器（`Taskmgr`）且当前进程未提权时，通过 `OpenProcess` / `OpenProcessToken` / `GetTokenInformation(TokenElevation)` 检查目标权限。若任务管理器权限更高或无法确认，主窗口顶部 `InfoBar` 显示提示并在本次运行中发出一次托盘气泡通知。用户可在「应用设置」点击「以管理员身份重启」或通过托盘右键菜单「以管理员身份重启（仅本次）」以 `runas` + `--restart-admin` 手动触发 UAC 提权重启（绝不在切窗时自动弹窗，也不更改自启动权限）。`App.xaml.cs` 处理高权限实例占用桌面互斥体时的 `UnauthorizedAccessException`，并在 `--restart-admin` 交接期间等待旧进程释放互斥体（最多 10 秒）。手柄无法操作 Windows UAC 安全桌面。

## 进程隔离与节点重试

- App 扫描、桌面/任务栏扫描、App 的焦点查询及变化事件订阅分别使用三个独立的 `MagicJoystick.UiaHost.exe`。主程序的 App 与 Shell 调度线程分别接收结果。焦点查询及 App 订阅异步执行，同一执行器一次只处理一个请求。命令使用 JSON，返回管道对低频消息使用带类型标记的 JSON，对节点进度和最终目标集合使用二进制编码。进入可能阻塞的 UIA 调用前先刷新进度。主程序与 UiaHost 必须一起升级。按区域分配 40 ms / 最多 180 步的协作时间片，保存遍历栈并继续未扫描的分支；每批立即合入缓存，仍有待办时最多等 20 ms 再继续。
- **重试以节点操作为单位：首次失败后重试一次，再失败就跳过该操作并继续遍历，不放弃整个 App。** 读取属性、枚举子节点和枚举兄弟节点分别计数，读取属性失败不会阻止扫描该节点的子节点。普通异常在原进程内重试；单次操作超过 3 秒没有进展或执行器崩溃时，回收本程序的扫描进程，至少间隔 200 ms 后重建并继续。每次节点调用各自计时，有持续进展的扫描不受总计 3 秒限制。
- 重建执行器后，从根重新恢复导航，按当前扫描周期内的 UIA RuntimeId 匹配已读取节点与失败次数，复用已有结果、跳过已连续失败两次的操作。最终快照清理恢复期间已删除的目标。超时期间保留同一窗口已获得的控件；切换前台立即取消旧 App 等待并丢弃旧回复，不把旧窗口结果用于新窗口。程序退出时三个执行器一同退出。
- **完整扫描返回 0 个控件作为本次结果发布，不再据此重启执行器或放弃 App。** 后续结构、属性、焦点或输入事件可启动下一轮；当前轮次失败节点不会在每个时间片重新获得重试次数。下一轮真实刷新可重新尝试这些节点。无法读取根节点、初始化或注册事件等基础设施失败也有界重试，之后等待新事件，不永久屏蔽整个 App。
- 焦点发现不再依赖扫描待办或某个 App 的失败状态。焦点/输入等 App 刷新事件会独立请求 UIA 当前焦点，即使前台 HWND 未变或上一轮没有控件；扫描节点卡死也不会回收焦点订阅所在的进程。
- 若 UIA 连续两次无法枚举第一个子节点，该子分支无法继续；若连续两次无法枚举下一兄弟，无法得知该层后续兄弟，只能回到上层继续。状态和诊断报告记录跳过节点/分支数量，不将不可达分支伪报为已读取。
- 失败日志位于 `%LOCALAPPDATA%\MagicJoystick\scan-failures.jsonl`，记录窗口句柄、区域、节点操作标识、尝试次数、是否跳过、故障类型、请求/最后报告的 UIA 阶段及已收到的控件数，不记录控件名称或页面内容。日志达到 256 KiB 时轮换一次；日志写入失败不会阻止扫描。

## 缓存与刷新

- 每个区域单独维护缓存，**所有区域均不按更新时间过期**。App 缓存仅在前台上下文匹配时参与吸附，前台切换后立即排除旧应用缓存。桌面在启动及应用窗口打开/关闭时刷新。任务栏可独立刷新，单纯切换焦点、点击和滚动不会触发桌面或任务栏重扫。
- **应用窗口、系统菜单或任务栏获得前台焦点时，禁用桌面图标吸附，任务栏吸附继续保留**。回到桌面后直接恢复使用桌面图标缓存，不必重扫；禁用期间不删除桌面缓存。
- 桌面和任务栏扫描时保留被其他窗口覆盖的控件，使用候选时再检查当前遮挡。v0.7.1 起，应用和任务栏共用扫描版本检查。扫描期间若有新布局或增量修补，丢弃过期批次，重新扫描原来的窗口或子树，避免旧结果覆盖新坐标。
- **双缓冲缓存与局部定向扫描**：窗口首次扫描按 40 ms 时间片即时发布以降低冷启动延迟；之后任何刷新在扫描完成前均持续沿用上一轮完整缓存（无 200 ms 过期断档），扫描完成后原子切换。原生 UIA 事件通过 `IUIAutomationCacheRequest` 预缓存 `RuntimeId` 与属性快照（零跨进程回调调用）：单节点名称、禁用、离屏、位置变化与 `ChildRemoved` 可直接更新缓存。同批连续叶节点修改共享私有副本，发布前重新过滤。变更队列达到 2,048 条后额外事件触发整窗校准；容器结构增删、展开折叠、滚动等变化仅定向重扫受影响子树并局部合并，节点缺失或整窗变化时自动退回双缓冲全量扫描。高频无关状态属性（`Value`、`RangeValue`、`HasKeyboardFocus`、`ToggleState`、`IsSelected`）不再触发整窗重扫。
- App 扫描额外监听调用、菜单打开和窗口打开事件。手柄点击、滚动、Task View 操作以及前台 HWND 改变也仅请求 App/活动界面刷新；由这些事件请求在隔离进程中查询当前焦点界面。重复事件按至少 80 ms 的刷新间隔合并。持续滚动时首条立即请求刷新，其后每 240 ms 至多请求一次，停止约 80 ms 后补一次。普通刷新允许当前扫描完成，切换页面、修改白名单和新坐标等实际变更会使过期结果失效。
- 对 1,024 到 32,768 个目标的完整快照，摇杆在半径不超过 512 物理像素时使用 128 像素网格。候选按原顺序去重，再执行距离和遮挡检查。十字键保留全方向搜索。
- 通过 WinEvent 区分应用窗口打开、关闭、隐藏和重显。隐藏到托盘和同一窗口重显仅触发任务栏布局刷新。另监听主副任务栏的结构、位置、可见性以及显示器配置变化。任务栏已失效的坐标在新一轮完整结果发布前暂停参与吸附。
- 任务栏变化后立即异步刷新，随后在约 150、500、750、1000 ms 复查，根据元素标识及边界比较布局。1 秒后连续两次采样一致便停止，变化持续时最多安排至最后一次通知后 3 秒。手柄吸附搜索靠近任务栏且缓存超过 2.5 秒未更新时，额外发起一次后台校验，布局未变时无需继续复查。
- 已知控件被禁用后立即停止参与吸附。为处理 Windows 漏发重新启用通知的情况，约 250 ms 后按原标识复查一次，持续禁用的控件不会触发轮询。
- App 和桌面/任务栏均没有周期性兜底重扫，扫描仅由初始化、控件事件、焦点/前台变化、输入及显式刷新等对应事件触发，失败时执行上述有限重试。订阅和解绑在扫描进程的 MTA 主线程上完成，原生生命周期监听使用独立消息循环。超时回收的是本程序的 UIA 客户端，无法保证修复目标软件内部的无障碍提供者；失败后仍可自由移动光标。
- 使用物理像素坐标，支持负坐标、多屏和 Per-Monitor V2 DPI。移动到屏幕边缘时限制在实际显示器内。
- 设置可调整死区、吸附半径、方向容差、移动速度、滚动速度、长扣时长、重复间隔，或直接关闭吸附、反转滚动。
- 配置自动写入 `%LOCALAPPDATA%\MagicJoystick\settings.json`，下次启动恢复，包括控件吸附开关状态。

## 手柄支持

- **Xbox / XInput**：使用 Windows 内置 `xinput1_4.dll`，轮询四个玩家槽，选编号最小的已连接手柄。USB、蓝牙或无线适配器只要由系统暴露为 XInput 即可。
- **Sony DualSense / DualSense Edge**：通过 Raw Input 后台接收原生 HID 输入，识别 Sony VID `054C`、PID `0CE6` / `0DF2`。实现 USB `0x01` 64 字节、蓝牙紧凑 `0x01` 10 字节（含 78 字节填充形式）以及蓝牙增强 `0x31` 78 字节报告。
- 自动模式优先使用有新输入报告的原生 DualSense，其次 Xbox / XInput；也可以手动选择仅使用其中一类，避免虚拟映射设备干扰。多个原生 DualSense 同时连接时保留当前有报告的设备。
- 手柄重连或切换后必须先松开所有操作输入，防止已按住的扳机产生意外点击。
- Steam Input、DS4Windows、HidHide 等工具可能隐藏物理设备或同时产生鼠标输入。若出现重复输入或检测不到手柄，请关闭这些工具的桌面映射或检查隐藏配置。

## 构建和验证

安装 .NET 10 SDK，在 Windows x64 上执行。首次构建需要从 NuGet 下载 Windows App SDK / Windows SDK BuildTools，依赖缓存放在项目 `.packages` 目录：

```powershell
.\build.ps1
# 可选：指定版本号（默认读取 Directory.Build.props 中的 <Version>，当前为 0.10）
.\build.ps1 -Version 0.10
# 可选：启动后自动检查五个页面、按键冲突对话框、默认键位练习、原生 API / UIA / 双向绑定，不注入鼠标或键盘输入
.\build.ps1 -SmokeTest
```

发布目录为 `artifacts\MagicJoystick-v<版本号>`，压缩包为 `artifacts\MagicJoystick-v<版本号>.zip`，并同步打包五语言说明文档（`README.md`、`README.zh-TW.md`、`README.en.md`、`README.ja.md`、`README.ko.md`）及 `docs\` 目录。新版本同步更新 `Directory.Build.props` 和 `app.manifest` 中的版本号，目录和压缩包均不附加后缀。Windows App SDK 采用 self-contained 部署，.NET 采用依赖 Desktop Runtime 的部署。启动验证 JSON、五页截图及 `smoke-tutorial.png`、`smoke-conflict.png` 等诊断输出会移入 `artifacts\validation`，不打入发布压缩包。

核心测试是不依赖第三方包的可执行测试程序，通过退出码报告失败：

```powershell
dotnet run --project tests/MagicJoystick.Tests -c Release
```

性能基准可在 Release 构建后运行。使用 3,000 个网格控件模拟持续推杆、逐帧反向、附近查询和嵌套过滤，另用 1,200 个控件模拟冷扫描及真实消息帧编解码。每项预热四轮，输出九轮的中位耗时和当前线程每次操作的托管分配量。测试使用固定光标和模拟遮挡判断，不注入输入，不计入真实 UIA 提供者、进程管道等待和系统绘制时间。分配量不代表进程常驻内存。

```powershell
dotnet run --project tools/MagicJoystick.Diagnostics -c Release --no-build -- --benchmark
```

项目结构：`src/MagicJoystick.Core` 为几何选择、统一左键手势、输入状态机、四槽位键位绑定（`ButtonBindings`）、沙盒练习（`TutorialSession`）、过滤策略、节点重试策略及设置绑定适配器，`src/MagicJoystick.Scanning` 为共享的 UIA 扫描、协议、事件订阅、窗口生命周期监听与进程隔离客户端，`src/MagicJoystick.App` 为 WinUI 3、键位冲突弹窗、新手练习视图（`TutorialView`）、白边吸附环（`SnapRingOverlay`）、权限检测（`InputAccess`）、Raw Input、XInput 与 SendInput，`src/MagicJoystick.UiaHost` 为可回收的 UIA 扫描/焦点执行器，`tests/MagicJoystick.Tests` 为不产生系统输入的测试。

### 诊断命令

重试与进程回收验证：`dotnet run --project tools/MagicJoystick.Diagnostics -c Release -- --verify-retry artifacts/diagnostics/node-retry.json`。真实子进程和 IPC 使用与生产相同的节点遍历/重试引擎，注入未知类型、异常、不返回、崩溃和恢复期间结构变化，检查每节点两次上限、后续节点继续、独立焦点发现、窗口切换、白名单暂停 App/Focus 扫描同时保留 Shell、Shell 隔离和退出清理。测试提供者不代表微信等第三方软件的实机验收。

扫描线程隔离验证：`dotnet run --project tools/MagicJoystick.Diagnostics -c Release -- --verify-isolation artifacts/diagnostics/scanner-isolation.json`。测试主动阻塞桌面扫描，确认 App 仍能发布完整结果，再确认焦点/Task View 刷新请求不重扫桌面/任务栏；不注入输入。启动测试还会创建、关闭一个自身的测试窗口，验证真实窗口生命周期触发刷新。

缓存策略验证：`dotnet run --project tools/MagicJoystick.Diagnostics -c Release -- --verify-cache-policy artifacts/diagnostics/cache-policy.json`。使用生产快照查询路径检查很久未更新的 App 缓存仍有效、应用窗口有焦点时不返回桌面候选、桌面焦点恢复及任务栏始终可用。

## 参考资料

生命周期监听参考：[SetWinEventHook 与注册线程消息循环](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-setwineventhook)。

界面迁移参考：[Windows App SDK 稳定通道](https://learn.microsoft.com/en-us/windows/apps/windows-app-sdk/release-channels)、[self-contained 部署](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/self-contained-deploy/deploy-self-contained-apps)。

实现参考：[Microsoft XInput 文档](https://learn.microsoft.com/en-us/windows/win32/xinput/getting-started-with-xinput)、[UIA 线程说明](https://learn.microsoft.com/en-us/dotnet/framework/ui-automation/ui-automation-threading-issues)、[Raw Input](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-getrawinputdata)、[SendInput / UIPI](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-sendinput)、[DualSense USB 与蓝牙报告说明](https://github.com/nondebug/dualsense)、[Linux PlayStation HID 驱动的报告定义](https://github.com/torvalds/linux/blob/master/drivers/hid/hid-playstation.c)。本项目按协议布局独立实现，不包含 Linux 驱动源码。
