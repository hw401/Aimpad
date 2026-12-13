# 开始菜单与 Task View 在加入重试后的退化分析

以下为修复前的历史诊断。后续已实现 Undefined 容错、节点级重试和独立焦点执行器，当前行为见 README.md 与 VALIDATION.md；本文件保留故障分析依据。

开始菜单已经实际捕获 `NullReferenceException`，请求在 9 ms 内返回，因此这一次不是 UIA 请求超过 3 秒。另有焦点发现与扫描放弃状态耦合的问题，会扩大系统界面初始化时的短暂空结果。

## 开始菜单的直接证据

- 捕获对象为句柄 `0x102C4`，当前类名 `Windows.UI.Core.CoreWindow`，所属进程 `StartMenuExperienceHost`。历史句柄和进程对应关系只能作为线索，HWND 可能被复用。
- 用户打开菜单后，对该窗口执行隔离扫描：initialize、focus、begin 均正常返回；第一次 advance 在约 9 ms 内返回 `NullReferenceException: Object reference not set to an instance of an object.`，最后阶段为 GetUpdatedCache。
- 原始协议报告：`artifacts/diagnostics/start-menu-open-rpc.json`。阶段名覆盖整个节点读取过程，不足以证明异常发生在 GetUpdatedCache API 内部；目前没有取得这次可见态异常的完整源码堆栈。
- 后续对菜单树只读检查发现一个 `ControlType == null` 且名称为空的节点。该节点通过生产交互过滤，启用状态为 true。采样时菜单已经关闭，节点是 offscreen、无有效几何，所以当时没有再次执行到名称回退。
- 本机托管 UIA 的 `ControlType.LookupById(50039)`、`LookupById(50040)` 均返回 null；不能由此断定现场未知节点就是这两个 ID 中的一个。
- 类型与状态报告：`artifacts/diagnostics/start-menu-exception-stack.json`。

生产 `ScanSession.Read` 在名称为空时直接执行 `type.ProgrammaticName.Replace(...)`，没有对 type 判空。这是一个确定的空引用缺陷；现场类型检查与已捕获的异常高度吻合，但确切异常行仍需可见态堆栈最终确认。

托管类型映射参考：[微软 ControlType 实现](https://github.com/dotnet/wpf/blob/main/src/Microsoft.DotNet.Wpf/src/UIAutomation/UIAutomationTypes/System/Windows/Automation/ControlType.cs)。本机 null 行为由上述探针实测，不依赖对某个 Windows 控件类型的猜测。

## 为什么旧版可能还能继续，新版却重复失败

1. 生产 `IncrementalTreeWalk.Step` 先把节点标记为 Visited，再调用属性读取。
2. 旧版调度器外层捕获异常后保留 ScanSession。下一时间片仍使用原栈，因此可能跳过刚才读取失败的节点，继续其子节点或其他节点。这是意外恢复，并不代表旧版没有空引用缺陷。
3. 新版 helper 将异常转换为 Error 回复。`UiaHostClient` 又将任何 Error 回复包装成 `UiaNoResponseException`，即使请求已经返回。
4. 调度器将其计为 NoResponse，结束执行器、清除遍历栈，下次重新从根节点扫描。
5. 若问题节点位于前部，就可能三次都在相同位置中断，始终没有发布可用时间片。Explorer 若在较后位置遇到同类异常，就会出现“已经有一百多个控件，但仍失败”的表现。

使用生产遍历器及同一未判空的名称表达式进行了明确标记的模型验证：保留 Session 的路径在一次异常后得到 2 个正常节点并完成；每次重新开始的路径得到 0 个节点、连续失败 3 次。报告：`artifacts/diagnostics/attention-traversal-model.json`。这是机制验证，不是对旧发布程序的现场自动化验收。

## Task View 与系统界面的发现路径

另一个确定的控制流问题在 TargetScanner：

- 有 App 根区域时，UIA focus 查询只在 Budget.Running、即准备开始/重建扫描时执行。
- 区域一旦 Abandoned，Focus/Input 等普通事件不再将它标为 Dirty，后续也到不了 focus 查询。
- Fail 无论是 Empty 还是超时，都会执行 host.Stop；连已经正常返回空树的执行器也被结束。全局 UIA focus 订阅和根订阅随之消失。
- 因此当前台 HWND 没变，而 UIA 焦点转入一个新的系统界面时，旧区域的失败可能阻止发现新区域。不能只依靠被结束的进程接收新焦点事件来恢复。
- 重试改造还移除了旧版对焦点界面的过渡期确认和后续按需查询，初始化阶段扫到空壳后恢复的机会减少。

日志中句柄 `0x3105E` 当前对应 explorer 的 `XamlExplorerHostIslandWindow`，三次完整空结果都只遍历了 1 个节点，三条记录跨度约 0.87 秒。这更符合“仅获得壳节点/界面树尚未暴露”，没有证据证明这三次是超时。当前该窗口隐藏，探针同样只有 1 个节点；尚未完成 Task View 可见状态的树采样，不能把这个窗口的历史记录视为已验证的 Task View 最终树。

搜索窗口 `0x102DC` 当前属于 SearchHost，日志多次是完整扫描 2 个节点后返回空。开始菜单对应日志则主要为 RemoteError。不能把这些场景统一归因于控件类型过滤或统一归因于 3 秒超时。

日志汇总：`artifacts/diagnostics/attention-failure-summary.json`；原生窗口与前台只读检查：`artifacts/diagnostics/attention-analysis-live.json`；Explorer XAML 窗口探针：`artifacts/diagnostics/taskview-exception-stack.json`。

## 建议修改顺序

1. 修正未知/空 ControlType 的名称回退，并让单节点读取失败只影响该节点、继续遍历和记录诊断。
2. 区分“收到可恢复的节点异常回复”和“请求无返回/执行器退出”。前者不应无条件销毁健康执行器并从根开始。
3. 将当前活动 Shell 界面的发现从旧 App 的扫描预算中独立出来；保持三次上限，但不要让旧目标的放弃状态封锁新目标的发现。
4. 对系统界面打开后的树就绪过程保留有界确认机会。新的界面/上下文使用新预算，同一失败目标仍受原有上限约束。

这些修正可以保持桌面/任务栏仅在初始化和应用窗口开关时刷新；开始菜单、搜索和 Task View 仍属于 App/当前活动界面的刷新范围。
