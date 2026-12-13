# App 控件归零且不恢复排查

用户现象：只有 App 为 0；切到其他窗口再切回仍不恢复；当时打开过微信，具体页面与操作不确定。

## 结论范围

已确认生产代码存在把异常或过渡结果发布为空缓存的路径，诊断模型已复现。尚未复现用户当时的实际故障，不能将模型结果当作实际根因。切换窗口会请求重新发现扫描根并重建扫描；若仍不恢复，应优先检查工作线程是否推进，以及新扫描是否持续得到空树或被全部过滤。

本轮仅新增诊断工具与本记录，未改变生产扫描策略、控件过滤、缓存或刷新机制。

## 1. 导航失败与正常空子树混为一谈

`ScanSession.Navigate` 捕获 ElementNotAvailableException、COMException 等异常后增加 Errors 并返回 null。`IncrementalTreeWalk.Step` 把 null 视为当前分支没有后续节点；可能很快变成 Complete=true。TargetScanner 只按 Complete 决定结束会话、清除旧候选，并不要求 Errors=0。

因此 UIA 临时不可用可能形成“读取失败 → 遍历结束 → 空结果覆盖旧缓存”。若后续没有事件，则不会重扫；但单凭这一点不足以解释真实前台句柄切换后仍无法恢复。

## 2. 旧候选仍有 200ms 过渡期

2500ms 更新时间过期已移除，但新扫描开始时，旧候选只保留到 now+200ms。未完成的新扫描如果还没读出任何目标、随后卡在 UIA 调用中，旧候选到期后数量会变成 0，即使扫描尚未完成。完整的空结果则会立即结束这段保留。

## 3. App 工作线程可能阻塞

App 线程串行执行焦点查询、焦点树向上查找、事件注册/解绑、FromHandle、GetUpdatedCache 和树导航。单次 UIA 调用没有可强制中断的超时，40ms 协作时间片只能在调用返回后检查时间。

若线程卡在其中，切换窗口只能排入刷新请求，不能保证执行到新扫描；桌面/任务栏由另一线程维护，因而可保持正常。这条路径符合用户现象，但当前版本没有工作阶段/心跳日志，尚无实际阻塞证据。

## 4. 已有零结果采样与微信线索

`artifacts/diagnostics/event-cache-scanner.json` 和此前启动验证报告中，前台句柄 0x60D32 出现过 Visited=8、RejectedType=4、RejectedVisibility=4、Errors=0、Complete=true、TargetCount=0。

当前只读检查发现该句柄属于 Weixin 进程的 Qt51514QWindowIcon 窗口。当前微信所有被枚举到的顶层窗口均不可见，因此本次没有访问其 UIA 树，也没有显示或激活窗口。窗口句柄可以复用，当前归属不能替代故障时的进程映射；这一关联作为线索保留，不能认定微信的可见性实现错误。

RejectedVisibility 合并了屏幕外、禁用、空矩形、无效坐标及尺寸过小等原因，旧日志不能进一步区分。中心点被其他顶层窗口遮挡也会形成无异常的零结果，需查看 RejectedHit。

## 确定性模型验证

命令：`dotnet run --project tools/MagicJoystick.Diagnostics -c Release -- --investigate-zero artifacts/diagnostics/zero-target-model.json`。

模型调用生产 IncrementalTreeWalk 和 RootScanSnapshot.Candidates；不调用真实 UIA 提供者，不读用户界面、不注入输入。

- 未完成扫描的旧候选在 200ms 过渡期内为 1，到期后为 0。
- 将导航失败按当前适配器语义转换为 null：Errors=1、Complete=true、候选为 0。
- 所有目标中心被过滤：Errors=0、Complete=true、候选为 0。
- 临时空树之后节点出现：旧遍历仍保持完成，但重新创建遍历可以发现节点。这说明健康的重新扫描应能恢复单纯的临时空树。

构建 0 警告、0 错误；模型运行退出码 0，`Reproduced=true`。模型不是用户软件故障的端到端复现。

微信只读元数据检查：`--probe-process Weixin artifacts/diagnostics/weixin-window-probe.json`。只枚举指定进程的 HWND 元数据，对可见且未最小化的窗口最多读取三棵 UIA 类型/几何树；不读取名称、文本或聊天内容。每个 UIA 线程最多观察 5 秒，阻塞时退出辅助进程。本次微信窗口均隐藏，未执行 UIA 读取。

## 下一步定位与修复重点

- 每轮增加开始/结束、窗口句柄与进程、工作阶段、最后推进时间、导航/属性错误分项及归零前后候选数量的记录。
- 将失败、不完整、成功且为空三种结果分开。失败结果不应直接当作健康空缓存提交。
- 对之前非空、突然归零的异常执行有限次数确认/重连；保留当前事件刷新和永久缓存策略。
- 如果 UIA 调用确实阻塞，采用可被回收的扫描辅助进程处理超时。单纯追加刷新请求不能解除一个未返回的调用。

参考：Microsoft 明确提示不能假定提供者会发出所有 UIA 事件：https://learn.microsoft.com/en-us/windows/win32/winauto/uiauto-eventsforclients 。
