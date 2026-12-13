# 最近边缘吸附验证

当前发布目录：`artifacts/MagicJoystick-edge-snap`；ZIP：`artifacts/MagicJoystick-win-x64.zip`。

- 目标排序改为光标到矩形最近边界点的欧氏距离；方向锥和半径也使用该点。正对某侧时取边缘垂足，斜对角时取角点，选中后仍移动到控件中心。
- 光标已在控件内部或边界上时排除；精确等距按方向对齐程度选择，有微小距离差时仍优先实际最近者。仅使用已扫描的矩形，不增加 UIA 查询。
- 核心测试 62/62 通过，包含新增 8 项测试，覆盖四向大控件、中心偏出方向锥、角点最短距离、半径边界、内部/边界排除、等距排序、多屏负坐标及输入引擎中心落点、亚像素排序；原摇杆/扳机/肩键等测试通过。日志：`artifacts/validation/edge-snap-tests.log`。
- Release 发布成功。此次未重复执行 UIA 实机采样和 WinUI 启动自检；修改范围为几何选择逻辑，扫描、订阅及缓存策略保持原实现。

以下为历史验证记录。
# 节点级容错、重试与焦点隔离验证

当前发布目录：`artifacts/MagicJoystick-node-retry`；ZIP：`artifacts/MagicJoystick-win-x64.zip`。以下旧版本记录仅供追溯，其整 App 三次放弃机制已移除。

- 缺失名称和 ControlType 使用 Undefined 回退，未知类型作为交互候选，保留可见性、尺寸、启用和遮挡过滤。
- 每个节点操作首次失败后只重试一次；属性读取失败不阻止子节点和后续兄弟。卡死时回收扫描执行器，通过当前轮次 RuntimeId 检查点恢复；不放弃整个 App。无法枚举的子/兄弟分支会明确计入跳过统计。
- 焦点查询和 App 变化事件订阅拥有独立第三个执行器。扫描卡死、恢复或完整空结果不会移除焦点监听；同一前台 HWND 的新注意力窗口仍可发现。桌面/任务栏刷新策略不变。
- 完整空扫描是有效结果，后续真实事件可再次刷新；不再因 0 个控件反复重启整个 App 扫描。
- Release 解决方案构建、发布成功，0 警告、0 错误；核心测试 54/54，真实 IPC/故障注入检查 18/18，生产缓存策略检查通过。
- 故障注入共用生产 NodeScanSession，覆盖未知类型、暂态/永久异常、卡死、崩溃、树增删后的恢复、导航分支不可达、每次调用独立超时、同 HWND 焦点发现、前台切换、Shell 隔离和进程退出。报告：`artifacts/diagnostics/node-retry.json`。
- 用户打开真实开始菜单后，只读扫描 234 个节点，得到 53 个目标，约 306ms，0 异常。实际发现 1 个名称为空、类型未知、可见且几何有效的节点。报告：`artifacts/diagnostics/start-menu-node-fixed.json`。该探针关闭遮挡过滤用于隔离节点异常，未注入系统输入；不等同于实体手柄导航验收。
- 新发布目录执行 WinUI 启动自检，退出码 0；概览/设置识别 10/16 个控件；Raw Input、界面绑定、窗口恢复及真实应用窗口打开/关闭刷新检查通过。焦点/Task View 请求未刷新 Shell。F8 已被现有进程占用，注册记录 1409；手动快捷键分发检查通过。
- Windows 拒绝测试窗口取得前台，依赖前台的三类事件断言明确跳过。报告和截图：`artifacts/validation/node-smoke-test.json` 等 `node-` 文件。
- 约 14 秒生产扫描采样中焦点订阅正常，三个执行器独立，0 节点失败/传输失败；桌面获得 28 个目标。该次搜索窗口受遮挡得到 0 个目标、任务栏仅暴露 1 个根节点而无目标，不能作为这两个界面的完整识别验收。对同 HWND 关闭遮挡过滤作新旧执行器对照，两者均返回：搜索 2 节点/1 目标、任务栏 1 节点/0 目标，未发现本次节点恢复改动导致的差异。报告：`artifacts/diagnostics/node-real-scanner.json`、`node-old-new-empty-comparison.json`。
- 未实测 Task View 的完整导航，也未复现微信内部原始故障；实体 Xbox/DualSense 验收仍待完成。

以下为历史验证记录。
# 非零控件结果与后续超时验证

最新发布目录：`artifacts/MagicJoystick-partial-cache`；ZIP：`artifacts/MagicJoystick-win-x64.zip`。

- 确认旧版失败处理会无条件清空当前区域已经收到的控件。非零结果也可能因为后续扫描、焦点查询或事件注册请求超时而累计三次失败，旧提示没有区分原因。
- 修改为请求超时/异常退出时保留同一窗口最后收到的非空结果，重试的空时间片不覆盖保留结果；三次失败后停止后续扫描，保留部分吸附能力。后续完整空扫描仍清空结果，不把非零部分结果误报为完整扫描成功。
- 状态显示具体失败类别与“保留部分控件可用”。故障报告区分 Empty / Timeout / HostExited / RemoteError 等类别，并记录请求与最后报告的 UIA 阶段、已收到控件数、遍历进度及尝试次数。
- 故障日志异步写入 `%LOCALAPPDATA%/MagicJoystick/scan-failures.jsonl`，256 KiB 轮换，不记录控件名、窗口标题或页面内容。
- Release 构建/发布成功，0 警告、0 错误；核心测试 52/52、进程/重试故障注入检查 16/16、生产缓存策略检查通过。
- 新增回归覆盖非零部分结果后连续卡死、重试空时间片、后续完整空结果清理，以及结构化故障日志轮换。报告：`artifacts/diagnostics/retry.json`。
- 从本次发布目录执行 WinUI 启动自检，退出码 0；概览/设置识别 10/17 个控件，窗口生命周期刷新验证通过，焦点/Task View 请求未刷新 Shell。三类事件的专用前台断言因 Windows 前台限制明确跳过。报告与截图：`artifacts/validation/partial-smoke-test.json` 等 `partial-` 文件。
- 额外进行约 20 秒生产扫描只读采样，当前前台为 Qt 窗口，持续收到控件、无空结果或超时。该采样不能替代 Explorer 故障复现。报告：`artifacts/diagnostics/nonempty-real-scanner.json`。
- 尚未复现用户当时 Explorer 的故障，不能从控件数量非零直接判断具体卡点；后续故障日志可区分扫描本身、焦点查询或订阅过程。

以下为此前 UIA 超时与有限重试验证记录。

# UIA 超时与有限重试验证

最新发布目录：`artifacts/MagicJoystick-retry`；ZIP：`artifacts/MagicJoystick-win-x64.zip`。

- UIA 调用隔离到 App 与桌面/任务栏各自的扫描进程，超时后回收自己的进程。每个请求默认 3 秒，首次加两次重试，共三次；完整空结果触发相同机制。
- 空时间片不算失败；正常连续返回时间片的扫描可超过 3 秒。切换前台中止旧请求，已放弃目标不被普通变化事件重新启动。
- Release 构建与发布成功，0 警告、0 错误。核心测试 52/52；真实子进程/IPC 故障注入检查 12/12，覆盖卡死、空结果、崩溃、恢复、预算上限、事件风暴、切换窗口、Shell 隔离和退出清理。
- 报告：`artifacts/diagnostics/retry.json`。测试控件由模拟提供者生成，未重现微信内部的原始故障。
- 生产缓存查询策略检查通过：`artifacts/diagnostics/cache-policy.json`。独立进程实际读取桌面 28 个、任务栏 29 个控件：`artifacts/diagnostics/retry-real-scanner.json`。
- 从本次发布目录执行 WinUI 启动自检，退出码 0；概览与设置分别识别 10/17 个控件，Raw Input、绑定、窗口恢复及窗口打开/关闭刷新验证通过。焦点/Task View 请求不刷新桌面/任务栏。
- Windows 未允许测试窗口获得前台焦点，三类事件的专用断言明确记录为跳过；此次采样仍实际收到结构、属性、焦点事件。无鼠标键盘输入注入，尚未完成实体手柄及微信原始场景验收。
- 启动报告与截图：`artifacts/validation/retry-smoke-test.json` 等 `retry-` 文件。

以下为此前事件扫描与焦点缓存验证记录。

# 事件扫描与焦点缓存验证

验证日期：2026-10-17，Windows x64 / .NET SDK 10.0.402。

## 本次行为

- 移除 App 扫描完成约 900ms 后的兜底重扫。新扫描只由初始化、UIA 变化、焦点/前台切换、输入或显式刷新等对应事件启动；按需确认活动窗口范围和事件订阅重试不等于整树重扫。
- 移除 2500ms 更新时间限制。App、桌面和任务栏缓存均不因长时间未更新失效；App 缓存仍须匹配当前前台上下文。
- 普通应用、开始/搜索/Task View 或任务栏拥有前台焦点时，桌面图标不参与吸附，任务栏继续参与。回到 Windows 桌面后直接恢复桌面图标候选。此开关只过滤候选，不删除桌面缓存、不重扫桌面。
- 保留 App 与桌面/任务栏独立 MTA 线程、时间片立即发布、桌面/任务栏仅初始化及应用窗口开关刷新。窗口开关后的约 500ms 复查，以及真实变化后约 200ms 的旧候选过渡保持不变。

## 验证

- Release 解决方案构建成功，0 警告、0 错误；核心测试 **50 / 50 通过**。
- `--verify-cache-policy` 使用生产 ScanSnapshot 查询路径，构造早于查询时间至少十分钟的缓存，全部通过：App 缓存不因年龄失效；有窗口焦点时返回 App+任务栏；回到桌面返回桌面+任务栏；切换应用时排除旧 App；桌面缓存未被删除。
- 报告：`artifacts/diagnostics/cache-policy.json`，`Passed=true`。
- 从最终发布目录执行 `--smoke-test`，退出码 0。真实测试窗口打开、关闭均触发桌面/任务栏刷新，焦点及 Task View 使用的刷新请求不重扫桌面/任务栏；`ScannerLifecycle` 全部为 true。
- 原生 Raw Input、窗口恢复、WinUI Slider/ToggleSwitch/ComboBox 绑定及设置恢复检查通过。测试不注入鼠标键盘输入。
- Windows 拒绝后台测试窗口取得前台焦点，因此依赖前台的旧三类 UIA 事件检查通过 `SkippedReason` 明确记录为跳过，未伪报通过。
- 之前已经通过的线程阻塞隔离报告位于 `artifacts/diagnostics/scanner-isolation.json`，本次保留相同的双线程发布架构。

## 发布

新版目录：`artifacts/MagicJoystick-event-cache`；压缩包：`artifacts/MagicJoystick-win-x64.zip`。使用前退出旧版，避免单实例检查阻止新版运行。

最新启动报告和截图位于 `artifacts/validation`；生产扫描范围和原生桌面焦点分类采样报告位于 `artifacts/diagnostics/event-cache-scanner.json`。

## 验证边界

没有自动打开系统 Task View/开始/搜索或注入手柄操作。按指定策略，未发出 UIA 变化事件的软件不会获得定时兜底重扫；单纯移动桌面图标、修改任务栏布局等仍需等待下次软件窗口打开/关闭才更新。


