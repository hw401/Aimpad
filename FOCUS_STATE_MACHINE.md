# 当前焦点发现与扫描恢复

焦点查询和事件注册由独立执行器异步处理。前台扫描可以在焦点查询完成前启动，扫描协调线程负责接收结果并同步范围。桌面和任务栏使用单独的执行器，任务栏另有布局事件与按需探测。

```mermaid
stateDiagram-v2
    direction TB
    state "等待 App 刷新事件 / 检查原生前台 HWND" as waiting
    state "独立执行器查询 UIA 焦点" as focus
    state "同步前台与焦点界面扫描范围" as roots
    state "扫描执行器读取下一个节点操作" as scanning
    state "当前节点操作重试一次" as retry
    state "跳过失败操作并继续遍历" as skip
    state "回收扫描执行器，保留节点检查点" as recover
    state "发布本批缓存" as publish
    state "焦点查询本轮失败，等待新事件" as focusFailed

    [*] --> waiting
    waiting --> scanning: 前台有待办时独立推进
    waiting --> focus: 初始化 / 焦点、输入等事件 / 前台改变
    focus --> roots: 查询成功，即使 HWND 未变
    focus --> focus: 首次查询失败，200ms 后重试一次
    focus --> focusFailed: 再次失败
    focusFailed --> waiting
    roots --> scanning: 新区域或 App 刷新
    scanning --> publish: 本时间片结束
    scanning --> retry: 节点操作首次抛异常
    retry --> scanning: 成功
    retry --> skip: 同操作再次失败
    skip --> scanning: 仍有可达节点
    scanning --> recover: 节点不返回 / 扫描执行器崩溃
    recover --> scanning: 按节点失败次数恢复，达到两次则跳过
    publish --> scanning: 仍有待办，最多等 20ms
    publish --> waiting: 本轮结束，包括 0 个控件
```

扫描期间 App 事件仍会请求独立焦点查询；扫描进程回收不会移除焦点事件订阅。前台改变会取消旧 App 的扫描等待并排除旧缓存。焦点执行器自身异常时仅对本次请求有界重试，新事件仍能再查询。

节点属性失败仍可继续其子节点；子节点/兄弟枚举本身失败时，无法知道不可达的后续节点，只能跳过对应分支并继续上层遍历。
