using System.Globalization;
using System.Text.Json;
using Aimpad.Core;

L.SetLanguage(L.ZhCn);

var tests = new (string Name, Action Run)[]
{
    ("交互教程用默认输入并隔离桌面", TutorialTests.Run),
    ("键鼠接管仅响应按下、移动、滚动，忽略空包和 Aimpad 输出", () =>
    {
        var key = new byte[16];
        True(DesktopActivity.IsInput(1, key));
        key[2] = 3;
        True(!DesktopActivity.IsInput(1, key));
        key[2] = 2;
        True(DesktopActivity.IsInput(1, key));
        BitConverter.TryWriteBytes(key.AsSpan(12), DesktopActivity.OutputTag);
        True(!DesktopActivity.IsInput(1, key));
        var mouse = new byte[24];
        True(!DesktopActivity.IsInput(0, mouse));
        foreach (var flag in new[] { 1, 4, 16, 64, 256, 1024, 2048 })
        {
            BitConverter.TryWriteBytes(mouse.AsSpan(4), flag);
            True(DesktopActivity.IsInput(0, mouse));
        }
        BitConverter.TryWriteBytes(mouse.AsSpan(4), 0x2AA);
        True(!DesktopActivity.IsInput(0, mouse));
        mouse[12] = 2;
        True(DesktopActivity.IsInput(0, mouse));
        mouse[12] = 0;
        mouse[16] = 1;
        True(DesktopActivity.IsInput(0, mouse));
        BitConverter.TryWriteBytes(mouse.AsSpan(20), DesktopActivity.OutputTag);
        True(!DesktopActivity.IsInput(0, mouse));
        True(!DesktopActivity.IsInput(2, mouse) && !DesktopActivity.IsInput(0, key) && !DesktopActivity.IsInput(1, []));
    }),
    ("键鼠接管后静止、死区漂移和轻碰扳机不唤醒，每类手柄输入均可恢复", () =>
    {
        var handoff = new InputHandoff();
        foreach (var input in new[] { State(lx: -.36), State(ry: .36), State(lt: .25), State(rt: .25),
            State(lb: true), State(rb: true), State(buttons: GamepadButtons.South), State(buttons: GamepadButtons.Start),
            State(buttons: GamepadButtons.RightStickPress), new ControllerState { DPad = new(1, 0) } })
        {
            handoff.Poll(default, .35, true, false);
            for (int i = 0; i < 500; i++)
                handoff.Poll(State(lx: .35, ry: -.3, lt: .2, rt: .24), .35, false, false);
            True(handoff.DesktopActive);
            Equal(input, handoff.Poll(input, .35, false, false));
            True(!handoff.DesktopActive);
        }
    }),
    ("键鼠接管时保持的摇杆、按键和扳机不会误唤醒，也不随新按键重放", () =>
    {
        var handoff = new InputHandoff();
        var held = State(lx: 1, ry: 1, lt: .4, rt: .8, lb: true, buttons: GamepadButtons.South) with { DPad = new(-1, 0) };
        handoff.Poll(held, .22, true, false);
        handoff.Poll(held with { LeftTrigger = .15 }, .22, false, false);
        Equal(default(ControllerState), handoff.Poll(held, .22, false, false));
        True(handoff.DesktopActive);
        var fresh = held with { Buttons = held.Buttons | GamepadButtons.North };
        Equal(State(buttons: GamepadButtons.North), handoff.Poll(fresh, .22, false, false));
        True(!handoff.DesktopActive);
        Equal(default(ControllerState), handoff.Poll(held, .22, false, false));
        handoff.Poll(default, .22, false, false);
        Equal(held, handoff.Poll(held, .22, false, false));
    }),
    ("接管后逐个松开斜向十字键不会唤醒，新增的方向可以单独生效", () =>
    {
        var handoff = new InputHandoff();
        var diagonal = new ControllerState { DPad = new(1, -1) };
        var right = new ControllerState { DPad = new(1, 0) };
        handoff.Poll(diagonal, .22, true, false);
        Equal(default(ControllerState), handoff.Poll(right, .22, false, false));
        True(handoff.DesktopActive);
        Equal(new Vec(0, -1), handoff.Poll(diagonal, .22, false, false).DPad);
        True(!handoff.DesktopActive);
        Equal(default(ControllerState), handoff.Poll(right, .22, false, false));
        Equal(new Vec(-1, 0), handoff.Poll(new() { DPad = new(-1, 0) }, .22, false, false).DPad);
    }),
    ("连续键鼠活动不会重置尚未松开的扳机", () =>
    {
        var handoff = new InputHandoff();
        handoff.Poll(State(lt: 1), .22, true, false);
        handoff.Poll(State(lt: .18), .22, true, false);
        Equal(default(ControllerState), handoff.Poll(State(lt: .3), .22, false, false));
        True(handoff.DesktopActive);
        handoff.Poll(State(lt: .12), .22, false, false);
        True(State(lt: .12).IsNeutral(.22));
        Equal(State(lt: 1), handoff.Poll(State(lt: 1), .22, false, false));
    }),
    ("键鼠接管后连接手柄或仅松开旧按键不恢复，重新按下才恢复", () =>
    {
        var handoff = new InputHandoff();
        var press = State(buttons: GamepadButtons.West);
        handoff.Poll(default, .22, true, false);
        handoff.Poll(press, .22, false, true);
        handoff.Poll(press, .22, false, false);
        handoff.Poll(default, .22, false, false);
        True(handoff.DesktopActive);
        Equal(press, handoff.Poll(press, .22, false, false));
        True(!handoff.DesktopActive);
    }),
    ("扫描和轮盘共用矩形有效性检查，排除无穷大和溢出边界", () =>
    {
        True(ScanPolicy.IsValidBounds(new(-2000, -300, 4, 4)));
        True(!ScanPolicy.IsValidBounds(new(0, 0, 3, 4)));
        True(!ScanPolicy.IsValidBounds(new(0, double.NegativeInfinity, 40, 4)));
        True(!new Box(double.MaxValue, 0, double.MaxValue, 100).IsValid);
        True(!new Box(0, 0, 100, double.NaN).IsValid);
    }),
    ("轮盘优先显示在文本框右上角并自动避让屏幕边缘和文本框", () =>
    {
        var work = new Box(0, 0, 1920, 1040);
        const double w = 232, h = 290, gap = 16, margin = 16;
        // Normal textbox with room on top-right.
        Equal(new Vec(916, 194), WheelVisual.Place(work, w, h, new Box(600, 500, 300, 36), gap, margin));
        // Wide bottom-right chat box: clamps X inside screen, stays above without overlapping.
        Equal(new Vec(1672, 594), WheelVisual.Place(work, w, h, new Box(400, 900, 1460, 80), gap, margin));
        // Top address bar with room on right: clamps Y inside screen, stays to the right.
        Equal(new Vec(1416, 16), WheelVisual.Place(work, w, h, new Box(200, 50, 1200, 36), gap, margin));
        // Top-right search box: right and above would overlap, flips to the left.
        Equal(new Vec(1352, 16), WheelVisual.Place(work, w, h, new Box(1600, 80, 280, 32), gap, margin));
        // Full-width top address bar: flips below the right side.
        Equal(new Vec(1672, 102), WheelVisual.Place(work, w, h, new Box(50, 50, 1820, 36), gap, margin));
        // Maximized editor: anchors inside the top-right corner with gap.
        Equal(new Vec(1656, 76), WheelVisual.Place(work, w, h, new Box(0, 60, 1920, 980), gap, margin));
        // Missing, invalid, or off-screen bounds fall back to right-center.
        var fallback = new Vec(1672, 375);
        Equal(fallback, WheelVisual.Place(work, w, h, null, gap, margin));
        Equal(fallback, WheelVisual.Place(work, w, h, new Box(10, 10, 0, 20), gap, margin));
        Equal(fallback, WheelVisual.Place(work, w, h, new Box(double.NaN, 10, 100, 20), gap, margin));
        Equal(fallback, WheelVisual.Place(work, w, h, new Box(-500, 100, 200, 30), gap, margin));
        // Secondary monitor with negative coordinates.
        var leftWork = new Box(-1920, -200, 1920, 1080);
        Equal(new Vec(-884, 144), WheelVisual.Place(leftWork, w, h, new Box(-1200, 450, 300, 36), gap, margin));
        // Tiny working area narrower than wheel + 2*margin centers without throwing.
        Equal(new Vec(10, 15), WheelVisual.Place(new Box(0, 0, 252, 320), w, h, new Box(0, 0, 252, 320), gap, margin));
    }),
    ("轮盘全部字母只在按下右摇杆时提交，回正不输入", () =>
    {
        var settings = new Settings { WheelEnabled = true, WheelTutorialCompleted = true, DeadZone = .35 };
        var keys = new List<TextKey>();
        var wheel = new TextWheel(keys.Add);
        void Tick(ControllerState state = default) => wheel.Route("editor", state, settings);
        Tick();
        Tick(new() { Right = new(0, -.35) });
        Tick();
        Equal(0, keys.Count);
        for (var page = 0; page < 5; page++)
        {
            Equal(page, wheel.Visual.Page);
            for (var i = 0; i < 6; i++)
            {
                var a = i * Math.Tau / 6;
                Tick(new() { Right = new(0, 1) });
                Tick(new() { Right = new(.36 * Math.Sin(a), -.36 * Math.Cos(a)) });
                Equal(i, wheel.Visual.Sector);
                Equal(page * 6 + i, keys.Count);
                Tick(new() { Right = new(.34, 0) });
                Equal(page * 6 + i, keys.Count);
                var press = new ControllerState { Right = new(.9 * Math.Sin(a), -.9 * Math.Cos(a)), Buttons = GamepadButtons.RightStickPress };
                Tick(press); Tick(press);
                Tick(press with { Buttons = default });
                Tick();
                Equal(page * 6 + i + 1, keys.Count);
            }
            Tick(new() { Buttons = GamepadButtons.RightShoulder });
            Tick(new() { Buttons = GamepadButtons.RightShoulder });
            Tick();
        }
        Equal(0, wheel.Visual.Page);
        Tick(new() { Buttons = GamepadButtons.LeftShoulder });
        Equal(4, wheel.Visual.Page);
        Equal("ABCDEFGHIJKLMNOPQRSTUVWXYZ", new string(keys.Take(26).Select(k => (char)k).ToArray()));
        True(keys.Skip(26).SequenceEqual([TextKey.Space, TextKey.Comma, TextKey.Period, TextKey.Slash]));
    }),
    ("输入时左摇杆及十字键每次移动一格，扳机切换候选，三角和 L3 不触发桌面操作", () =>
    {
        var keys = new List<TextKey>();
        var wheel = new TextWheel(keys.Add);
        var settings = new Settings { WheelEnabled = true, WheelTutorialCompleted = true };
        var (desktop, engine) = Engine(settings);
        var clock = 0;
        void Tick(ControllerState state = default) => engine.Tick(wheel.Route("editor", state, settings), [], clock += 10, .01);
        engine.SwitchInputMode();
        Tick(State(lx: 1));
        True(desktop.Cursor == default);
        Tick();
        foreach (var dir in new Vec[] { new(0, -1), new(0, 1), new(-1, 0), new(1, 0) })
        {
            for (int i = 0; i < 50; i++) Tick(new() { Left = dir });
            Tick();
            for (int i = 0; i < 50; i++) Tick(new() { DPad = dir, Left = new(1, 0) });
            Tick();
        }
        Tick(State(lt: 1)); Tick(State(lt: .18)); Tick(State(lt: .3)); Tick();
        Tick(State(rt: 1)); Tick();
        Tick(State(buttons: GamepadButtons.South)); Tick();
        Tick(State(buttons: GamepadButtons.West)); Tick();
        Tick(State(lb: true)); Tick();
        Tick(State(buttons: GamepadButtons.North)); Tick(State(buttons: GamepadButtons.North)); Tick();
        Tick(State(lx: .7, buttons: GamepadButtons.LeftStickPress)); Tick(State(buttons: GamepadButtons.LeftStickPress)); Tick();
        True(keys.SequenceEqual([TextKey.Up, TextKey.Up, TextKey.Down, TextKey.Down, TextKey.Left, TextKey.Left,
            TextKey.Right, TextKey.Right, TextKey.Up, TextKey.Down, TextKey.Space, TextKey.Backspace,
            TextKey.Shift, TextKey.CapsLock]));
        True(settings.SnapEnabled && desktop.Cursor == default && desktop.Clicks.Count == 0 && desktop.TaskViews == 0 && desktop.Vertical == 0);
    }),
    ("R3 必须有选中项，连续按可重复输入，按住跨页不连发", () =>
    {
        var keys = new List<TextKey>();
        var wheel = new TextWheel(keys.Add);
        var settings = new Settings { WheelEnabled = true, WheelTutorialCompleted = true };
        var aim = State(ry: -1);
        var press = aim with { Buttons = GamepadButtons.RightStickPress };
        void Tick(ControllerState state = default) => wheel.Route("editor", state, settings);
        Tick(); Tick(State(buttons: GamepadButtons.RightStickPress)); Tick(press); Tick();
        True(keys.Count == 0);
        Tick(aim); Tick(press); Tick(aim); Tick(press);
        Tick(press with { Buttons = press.Buttons | GamepadButtons.RightShoulder }); Tick(aim); Tick(press); Tick();
        True(keys.SequenceEqual([(TextKey)'A', (TextKey)'A', (TextKey)'G']));
    }),
    ("候选窗临时抢焦点不重置翻页，确认原编辑框后才发送，超时或换框丢弃", () =>
    {
        var keys = new List<TextKey>();
        var wheel = new TextWheel(keys.Add);
        var settings = new Settings { WheelEnabled = true, WheelTutorialCompleted = true };
        void Tick(double t, string? id, ControllerState input = default) => wheel.Route(id, input, settings, t);
        Tick(0, "a"); Tick(10, "a", State(rb: true)); Tick(20, "a");
        Tick(40, null, State(rt: 1)); Tick(70, null);
        True(wheel.Visual.Active && wheel.Visual.Page == 1 && keys.Count == 0);
        Tick(125, "a"); Tick(140, "a");
        True(keys.SequenceEqual([TextKey.Down]) && wheel.Visual.Page == 1);
        Tick(170, null, State(buttons: GamepadButtons.South)); Tick(210, "b");
        True(wheel.Visual.Page == 0 && keys.Count == 1);
        Tick(230, null, State(buttons: GamepadButtons.West)); Tick(530, null);
        True(!wheel.Visual.Active);
        Tick(560, "b"); Tick(590, null, State(lt: 1)); Tick(990, "b");
        True(keys.Count == 1);
    }),
    ("首次教程不输入，切换编辑框、退出、重连取消未提交的字母", () =>
    {
        var keys = new List<TextKey>();
        var wheel = new TextWheel(keys.Add);
        var settings = new Settings { WheelEnabled = true };
        var aim = new ControllerState { Right = new(0, -1) };
        var accept = State(buttons: GamepadButtons.South);
        var close = State(buttons: GamepadButtons.East);
        ControllerState Tick(ControllerState input = default, string? id = "a") => wheel.Route(id, input, settings);
        Tick(accept); Tick(); Tick(aim);
        True(wheel.Visual.Tutorial && wheel.Visual.Sector == 0);
        Tick(aim with { Buttons = GamepadButtons.RightStickPress });
        Tick();
        Tick(accept); Tick(accept); Tick();
        True(!wheel.Visual.Tutorial && wheel.TutorialCompleted);
        Tick(aim); Tick(default, "b"); Tick(aim, "b"); Tick(default, null);
        Tick(); Tick(aim); wheel.Reset(); Tick(aim); Tick();
        True(!wheel.Visual.Tutorial);
        Tick(aim); Tick(close);
        True(Tick(close).Buttons == GamepadButtons.None && !wheel.Visual.Active);
        Tick(); True(Tick(accept) == accept); Tick();
        wheel.ReopenAfterClick(); Tick();
        True(wheel.Visual.Active && keys.Count == 0);
    }),
    ("文字输入轮盘默认关闭，关闭后不激活且关闭时等待按键回中再透传", () =>
    {
        var defaults = new Settings();
        True(!defaults.WheelEnabled);
        True(!Settings.FromJson("""{"SchemaVersion":5}""").WheelEnabled);
        var model = new SettingsViewModel(defaults);
        True(!model.WheelEnabled);
        string? changed = null;
        model.SettingChanged += p => changed = p;
        model.WheelEnabled = true;
        True(defaults.WheelEnabled && changed == nameof(SettingsViewModel.WheelEnabled));
        True(Settings.FromJson(JsonSerializer.Serialize(defaults)).WheelEnabled);
        model.WheelEnabled = false;
        True(!defaults.WheelEnabled);

        var keys = new List<TextKey>();
        var wheel = new TextWheel(keys.Add);
        var press = State(buttons: GamepadButtons.South);
        Equal(press, wheel.Route("editor", press, defaults));
        True(!wheel.Visual.Active && keys.Count == 0);
        wheel.ReopenAfterClick();
        Equal(press, wheel.Route("editor", press, defaults));
        True(!wheel.Visual.Active && keys.Count == 0);

        defaults.WheelEnabled = true;
        wheel.Route("editor", default, defaults);
        True(wheel.Visual.Active && wheel.Visual.Tutorial);
        wheel.Route("editor", press, defaults);
        True(wheel.Visual.Active && !wheel.Visual.Tutorial && wheel.TutorialCompleted);
        // Disable while South is still held: close immediately and suppress until neutral.
        defaults.WheelEnabled = false;
        Equal(default(ControllerState), wheel.Route("editor", press, defaults));
        True(!wheel.Visual.Active && wheel.TutorialCompleted && keys.Count == 0);
        Equal(default(ControllerState), wheel.Route("editor", press, defaults));
        Equal(default(ControllerState), wheel.Route("editor", default, defaults));
        Equal(press, wheel.Route("editor", press, defaults));
    }),
    ("旧默认右键迁移为返回，保留自定义和解绑", () =>
    {
        var stock = Settings.FromJson("""{"Bindings":{"RightClick":[2,0,0,0]}}""");
        Equal(BindingAction.NavigateBack, stock.Bindings.OwnerOf(GamepadButton.East));
        var custom = Settings.FromJson("""{"Bindings":{"RightClick":[2,3,0,0]}}""");
        Equal(BindingAction.RightClick, custom.Bindings.OwnerOf(GamepadButton.East));
        var empty = Settings.FromJson("""{"Bindings":{"RightClick":[0,0,0,0]}}""");
        True(empty.Bindings.OwnerOf(GamepadButton.East) is null);
        stock.Bindings.TryAssign(BindingAction.RightClick, 0, GamepadButton.East, true);
        True(!Settings.FromJson("""{"SchemaVersion":4,"WheelTutorialCompleted":true}""").WheelTutorialCompleted);
        stock.WheelTutorialCompleted = true;
        var saved = Settings.FromJson(JsonSerializer.Serialize(stock));
        True(saved.WheelTutorialCompleted && saved.Bindings.OwnerOf(GamepadButton.East) == BindingAction.RightClick);
    }),
    ("分段遍历 3000 个兄弟节点全部完成且不重复", () =>
    {
        var root = new TestNode(-1); for (var i = 0; i < 3000; i++) root.Add(new(i));
        var walk = new IncrementalTreeWalk<TestNode>(root); var seen = new HashSet<int>(); var slices = 0;
        while (!walk.Complete && slices++ < 1000)
            for (var step = 0; step < 17 && !walk.Complete; step++) walk.Step(node => True(seen.Add(node.Id)), node => node.Children.FirstOrDefault(), NextNode);
        True(walk.Complete); Equal(3001, seen.Count); Equal(3001, walk.Visited); True(slices > 1); True(seen.Contains(2999));
    }),
    ("宽树不会先枚举全部兄弟节点", () =>
    {
        var root = new TestNode(-1); for (var i = 0; i < 3000; i++) root.Add(new(i));
        var walk = new IncrementalTreeWalk<TestNode>(root); var navigationCalls = 0;
        for (var step = 0; step < 3; step++) walk.Step(_ => { }, node => { navigationCalls++; return node.Children.FirstOrDefault(); }, NextNode);
        Equal(1, navigationCalls); Equal(2, walk.Visited); True(!walk.Complete);
    }),
    ("深树分段遍历无需递归且能完成", () =>
    {
        var root = new TestNode(0); var current = root;
        for (var i = 1; i <= 1500; i++) { var child = new TestNode(i); current.Add(child); current = child; }
        var walk = new IncrementalTreeWalk<TestNode>(root);
        while (walk.Step(_ => { }, node => node.Children.FirstOrDefault(), NextNode)) { }
        Equal(1501, walk.Visited); True(walk.Complete);
    }),
    ("属性读取失败后仍可继续进入子树", () =>
    {
        var root = new TestNode(0); root.Add(new(1)); var walk = new IncrementalTreeWalk<TestNode>(root); var seen = new List<int>();
        try { walk.Step(_ => throw new InvalidOperationException(), node => node.Children.FirstOrDefault(), NextNode); } catch (InvalidOperationException) { }
        while (walk.Step(node => seen.Add(node.Id), node => node.Children.FirstOrDefault(), NextNode)) { }
        Equal(1, seen.Single());
    }),
    ("事件合并保留结构和属性原因", () =>
    {
        var gate = new ScanRefreshGate();
        Parallel.For(0, 200, i => gate.Signal(i % 2 == 0 ? ScanRefreshReason.Structure : ScanRefreshReason.Property));
        Equal(ScanRefreshReason.Structure | ScanRefreshReason.Property, gate.Consume(0)); Equal(ScanRefreshReason.None, gate.Consume(1));
    }),
    ("持续事件不会使刷新无限延期", () =>
    {
        var gate = new ScanRefreshGate(); gate.Signal(ScanRefreshReason.Startup); gate.Consume(0); var batches = 0;
        for (var now = 1; now <= 250; now++) { gate.Signal(ScanRefreshReason.Property); if (gate.Consume(now) != ScanRefreshReason.None) batches++; }
        Equal(3, batches); Equal(ScanRefreshReason.Property, gate.Consume(320));
    }),
    ("有交互模式的 Pane Group Document 不再按类型排除", () =>
    {
        True(ScanPolicy.IsActionable(false, true, true, false, false, false));
        True(ScanPolicy.IsActionable(false, true, false, true, false, false));
        True(!ScanPolicy.IsActionable(false, true, false, false, true, false));
        True(!ScanPolicy.IsActionable(true, false, true, true, true, true));
        True(ScanPolicy.IsActionable(false, false, false, false, false, true));
    }),
    ("切换前台后旧应用缓存被排除任务栏保留", () =>
    {
        True(!ScanPolicy.IsUsable(ScanScope.Desktop, 1, 2, false)); True(ScanPolicy.IsUsable(ScanScope.Taskbar, 1, 2, false));
        True(!ScanPolicy.IsUsable(ScanScope.Foreground, 1, 2, false)); True(!ScanPolicy.IsUsable(ScanScope.Attention, 1, 2, false));
        True(ScanPolicy.IsUsable(ScanScope.Foreground, 2, 2, false));
    }),
    ("合并间隔内收到的最后一次事件仍会按期唤醒扫描线程", () =>
    {
        var gate = new ScanRefreshGate();
        gate.Signal(ScanRefreshReason.Startup); gate.Consume(0);
        gate.Signal(ScanRefreshReason.TaskbarLayout);
        Equal(ScanRefreshReason.None, gate.Consume(40)); Equal(40, gate.WaitMs(40));
        Equal(0, gate.WaitMs(90)); Equal(ScanRefreshReason.TaskbarLayout, gate.Consume(90));
        Equal(Timeout.Infinite, gate.WaitMs(91));
    }),
    ("任务栏响应布局变更，普通应用事件不触发 Shell 重扫", () =>
    {
        True(ScanPolicy.ShouldRefreshShell(ScanRefreshReason.Startup));
        True(ScanPolicy.ShouldRefreshShell(ScanRefreshReason.WindowLifecycle));
        True(ScanPolicy.ShouldRefreshShell(ScanRefreshReason.TaskbarLayout));
        True(ScanPolicy.ShouldRefreshShell(ScanRefreshReason.TaskbarProbe));
        True(ScanPolicy.ShouldRefreshShell(ScanRefreshReason.Focus | ScanRefreshReason.WindowLifecycle));
        foreach (var reason in new[] { ScanRefreshReason.Focus, ScanRefreshReason.Foreground, ScanRefreshReason.Input,
            ScanRefreshReason.Structure, ScanRefreshReason.Property, ScanRefreshReason.Invocation, ScanRefreshReason.Explicit })
            True(!ScanPolicy.ShouldRefreshShell(reason));
    }),
    ("已存在的窗口反复显示和关闭只记录一次生命周期", () =>
    {
        var tracker = new WindowLifecycleTracker(); tracker.Seed(10);
        True(!tracker.Open(10, true)); True(!tracker.Open(10, true));
        True(tracker.Close(10)); True(!tracker.Close(10));
    }),
    ("托盘隐藏和同一窗口恢复分别刷新布局，重复事件去重，销毁清理", () =>
    {
        var tracker = new WindowLifecycleTracker(); tracker.Seed(10);
        True(!tracker.Hide(20)); True(tracker.Hide(10)); True(!tracker.Hide(10));
        True(tracker.Restore(10)); True(!tracker.Restore(10)); True(!tracker.Open(10, true));
        True(tracker.Hide(10)); True(tracker.Close(10)); True(!tracker.Restore(10)); True(tracker.Open(10, true));
    }),
    ("Task View和系统菜单不计作应用启动关闭", () =>
    {
        var tracker = new WindowLifecycleTracker();
        True(!tracker.Open(20, false)); True(!tracker.Close(20));
        True(tracker.Open(30, true)); True(!tracker.Open(30, true)); True(tracker.Close(30));
        True(!tracker.Open(0, true));
    }),
    ("App和活动界面缓存仅按前台上下文判断不再检查时间", () =>
    {
        True(ScanPolicy.IsUsable(ScanScope.Foreground, 99, 99, false));
        True(ScanPolicy.IsUsable(ScanScope.Attention, 99, 99, false));
        True(!ScanPolicy.IsUsable(ScanScope.Attention, 1, 99, false));
    }),
    ("应用窗口有焦点时即使桌面局部可见也不允许桌面吸附", () =>
    {
        True(!ScanPolicy.IsUsable(ScanScope.Desktop, 1, 1, false));
        True(ScanPolicy.IsUsable(ScanScope.Taskbar, 1, 1, false));
    }),
    ("回到桌面恢复桌面图标吸附任务栏始终可用", () =>
    {
        True(ScanPolicy.IsUsable(ScanScope.Desktop, 1, 2, true));
        True(ScanPolicy.IsUsable(ScanScope.Taskbar, 1, 2, true));
        True(ScanPolicy.IsUsable(ScanScope.Taskbar, 1, 3, false));
    }),
    ("设置绑定直接更新引擎共用配置并通知数值标签", () =>
    {
        var settings = new Settings(); var model = new SettingsViewModel(settings); var properties = new List<string?>(); var changes = new List<string>();
        model.PropertyChanged += (_, args) => properties.Add(args.PropertyName); model.SettingChanged += changes.Add;
        model.SnapRadius = 250;
        Near(250, settings.SnapRadius); True(properties.Contains("SnapRadius") && properties.Contains("SnapRadiusLabel")); Equal("SnapRadius", changes.Single());
        model.SnapRadius = 250; Equal(1, changes.Count);
    }),
    ("设置开关和手柄选择兼容原配置", () =>
    {
        var settings = new Settings { PreferredController = "DualSense" }; var model = new SettingsViewModel(settings);
        Equal(2, model.ControllerIndex); model.ControllerIndex = 1; Equal("Xbox", settings.PreferredController);
        model.SnapEnabled = false; True(!settings.SnapEnabled); model.InvertScroll = true; True(settings.InvertScroll);
        model.ControllerIndex = -1; Equal("Auto", settings.PreferredController);
    }),
    ("界面设置越界时使用有效值并通知界面", () =>
    {
        var settings = new Settings(); var model = new SettingsViewModel(settings); model.DeadZone = 1; Near(0.45, model.DeadZone);
        model.LongPressMs = 100; Near(250, settings.LongPressMs); model.CursorSpeed = double.NaN; Near(1050, settings.CursorSpeed);
    }),
    ("控件标识的几何格式化不会递归", () => { Equal("(2, 3)", new Vec(2, 3).ToString()); Equal("(1, 2, 3, 4)", new Box(1, 2, 3, 4).ToString()); }),
    ("正前方射线命中优先于侧下方更近的控件，且排除反方向控件", () =>
    {
        var behind = T("behind", 30, 0);
        var straightLeft = T("straight-left", -75, 0); // Box [-85..-65, -10..10], ray hit at t=65
        var bottomLeft = T("bottom-left", -45, 32); // Box [-55..-35, 22..42], Euclidean dist ~41 < 65
        Equal("straight-left", SnapSelector.Find(default, new(-1, 0), [behind, bottomLeft, straightLeft], 80, 30)?.Name);
    }),
    ("窄走廊抗抖动命中优先于扇形边缘的斜向控件", () =>
    {
        // Slightly offset vertically by 4px (within 6px corridor), still beats a closer diagonal target.
        var almostStraight = new Target("corridor", "corridor", new Box(-75, 4, 20, 12), 0); // Left-going edge (-55, 4), perp=4
        var diagonal = new Target("diagonal", "diagonal", new Box(-50, 22, 20, 20), 0); // Edge (-30, 22), Euclidean ~37 < 55
        Equal("corridor", SnapSelector.Find(default, new(-1, 0), [diagonal, almostStraight], 80, 40)?.Name);
    }),
    ("射线和窄走廊未命中时按平方正弦评分，优先方向更正的目标", () =>
    {
        // Both miss the 6px corridor. With k=4 the scores are about 63 and 88.
        var betterAligned = new Target("aligned", "aligned", new Box(-75, 10, 20, 20), 0); // Edge (-55, 10)
        var coneEdge = new Target("cone-edge", "cone-edge", new Box(-55, 22, 20, 20), 0); // Edge (-35, 22)
        Equal("aligned", SnapSelector.Find(default, new(-1, 0), [coneEdge, betterAligned], 80, 40)?.Name);
    }),
    ("摇杆与十字键默认半角分别为 25° 和 15°，旧默认值只迁移一次", () =>
    {
        var fresh = new Settings();
        Near(25, fresh.ConeDegrees); Near(15, fresh.DPadConeDegrees);
        Near(25, Settings.FromJson("""{"ConeDegrees":30}""").ConeDegrees);
        Near(20, Settings.FromJson("""{"ConeDegrees":20}""").ConeDegrees);
        var upgraded = Settings.FromJson("""{"ConeDegrees":20,"DPadConeDegrees":13}""");
        Near(25, upgraded.ConeDegrees); Near(13, upgraded.DPadConeDegrees);
        Near(15, Settings.FromJson("""{"ConeDegrees":15,"DPadConeDegrees":15}""").ConeDegrees);
        Near(30, Settings.FromJson("""{"ConeDegrees":30,"DPadConeDegrees":15}""").ConeDegrees);
        upgraded.ConeDegrees = 20;
        Near(20, Settings.FromJson(JsonSerializer.Serialize(upgraded)).ConeDegrees);
        Near(35, Settings.FromJson("""{"ConeDegrees":35}""").ConeDegrees);
        var model = new SettingsViewModel(fresh) { ConeDegrees = 30, DPadConeDegrees = 23 };
        Equal("30°", model.ConeDegreesLabel); Equal("23°", model.DPadConeDegreesLabel);
        var saved = Settings.FromJson(JsonSerializer.Serialize(fresh));
        Near(30, saved.ConeDegrees); Near(23, saved.DPadConeDegrees);
        model.DPadConeDegrees = 90; Near(45, fresh.DPadConeDegrees);
        model.DPadConeDegrees = 0; Near(5, fresh.DPadConeDegrees);
        model.DPadConeDegrees = double.NaN; model.ConeDegrees = double.PositiveInfinity;
        Near(15, fresh.DPadConeDegrees); Near(25, fresh.ConeDegrees);
    }),
    ("半角包含边界，窄走廊不突破摇杆 25°，十字键半角独立生效", () =>
    {
        static Target At(double degrees, double x) => new("edge", "edge", new(x, x * Math.Tan(degrees * Math.PI / 180), 8, 8), 0);
        var stick = new Settings().ConeDegrees;
        Equal("edge", SnapSelector.Find(default, new(1, 0), [At(25, 10)], 80, stick)?.Id);
        Equal(null, SnapSelector.Find(default, new(1, 0), [At(25.01, 10)], 80, stick));
        Equal(At(15, 100).Bounds.Center, PadLanding([At(15, 100)]));
        Equal(default(Vec), PadLanding([At(15.01, 100)]));
        Equal(At(17, 100).Bounds.Center, PadLanding([At(17, 100)], new() { ConeDegrees = 15, DPadConeDegrees = 18 }));
    }),
    ("相同角度档位内按方案 B 评分，十字键比摇杆更重视方向", () =>
    {
        // Edge offsets (100,20) and (84,22) are both in the 10°–15° band.
        // The first wins at k=12, the second at k=4.
        var aligned = T("aligned", 110, 30);
        var nearer = T("nearer", 94, 32);
        Equal(nearer, SnapSelector.Find(default, new(1, 0), [aligned, nearer], 140, 20));
        Equal(aligned.Bounds.Center, PadLanding([nearer, aligned]));
        Equal(aligned.Bounds.Center, PadLanding([aligned, nearer]));
    }),
    ("十字键按射线、5°、10°、15°分级，行列优先且有三倍距离保护", () =>
    {
        var near = T("outer", 110, 34);
        var middle = T("middle", 170, 31);
        var inner = T("inner", 240, 22);
        var straight = T("straight", 300, 0);
        Equal(middle.Bounds.Center, PadLanding([near, middle]));
        Equal(inner.Bounds.Center, PadLanding([middle, inner, near]));
        Equal(straight.Bounds.Center, PadLanding([near, straight, inner, middle]));
        // Edge (40,9) is 41 px away, putting the inclusive cutoff at 123 px.
        var side = T("side", 50, 19);
        Equal(new Vec(133, 0), PadLanding([side, T("limit", 133, 0)]));
        Equal(side.Bounds.Center, PadLanding([side, T("too-far", 134, 0)]));
    }),
    ("被遮挡近邻不参与三倍距离保护，八方向的斜向搜索按单位向量计算", () =>
    {
        var covered = T("covered", 50, 18);
        Equal(new Vec(2000, 0), PadLanding([covered, T("far", 2000, 0)], rootAt: p => p.X == 50 ? 1 : 0));
        var diagonal = new Vec(1, -1);
        Equal(default(Vec), PadLanding([T("outside", 110, -60)], direction: diagonal));
        Equal(new Vec(110, -70), PadLanding([T("inside", 110, -70)], direction: diagonal));
    }),
    ("方向锥排除侧面的控件", () => Equal(null, SnapSelector.Find(default, new(1, 0), [T("side", 20, 100)], 420, 40))),
    ("半径外控件不吸附", () => Equal(null, SnapSelector.Find(default, new(1, 0), [T("far", 500, 0)], 420, 40))),
    ("排除光标所在控件，支持重叠目标", () => Equal("next", SnapSelector.Find(default, new(1, 0), [T("current", 0, 0), T("next", 50, 0)], 420, 40)?.Name)),
    ("支持负坐标屏幕", () => Equal("left", SnapSelector.Find(new(-500, -100), new(-1, 0), [T("left", -600, -100)], 420, 40)?.Name)),
    ("零方向不会吸附", () => Equal(null, SnapSelector.Find(default, default, [T("next", 40, 0)], 420, 40))),
    ("死区内完全静止", () => Equal(default(Vec), new Vec(0.1, -0.1).WithDeadZone(0.22))),
    ("满幅对角线限幅", () => Near(1, new Vec(1, 1).WithDeadZone(0.22).Length)),
    ("死区边缘连续", () => True(new Vec(0.221, 0).WithDeadZone(0.22).Length < 0.002)),
    ("扳机短扣松开只触发一次左键", () =>
    {
        var g = new TriggerGesture(); Equal(TriggerEvent.None, g.Update(0.8, 0, 480)); Equal(TriggerEvent.LeftClick, g.Update(0, 100, 480)); Equal(TriggerEvent.None, g.Update(0, 200, 480));
    }),
    ("长扣达到阈值只触发一次右键且释放不触发左键", () =>
    {
        var g = new TriggerGesture(); g.Update(1, 0, 480); Equal(TriggerEvent.RightClick, g.Update(1, 480, 480)); Equal(TriggerEvent.None, g.Update(1, 900, 480)); Equal(TriggerEvent.None, g.Update(0, 1000, 480));
    }),
    ("长扣释放发生在延迟帧仍然判为右键", () =>
    {
        var g = new TriggerGesture(); g.Update(1, 0, 480); Equal(TriggerEvent.RightClick, g.Update(0, 700, 480)); Equal(TriggerEvent.None, g.Update(0, 800, 480));
    }),
    ("扳机迟滞防止阈值抖动", () =>
    {
        var g = new TriggerGesture(); g.Update(0.3, 0, 480); Equal(TriggerEvent.None, g.Update(0.2, 80, 480)); Equal(TriggerEvent.None, g.Update(0.13, 100, 480)); Equal(TriggerEvent.LeftClick, g.Update(0.1, 110, 480));
    }),
    ("重置取消待发点击", () => { var g = new TriggerGesture(); g.Update(1, 0, 480); g.Reset(); Equal(TriggerEvent.None, g.Update(0, 800, 480)); }),
    ("首次启动询问标记与关闭到托盘设置独立保存，旧版默认关闭到托盘", () =>
    {
        var settings = Settings.FromJson("{}");
        True(!settings.StartupPrompted && settings.MinimizeOnClose);
        var model = new SettingsViewModel(settings);
        string? changed = null;
        model.SettingChanged += name => changed = name;
        model.MinimizeOnClose = false;
        Equal(nameof(SettingsViewModel.MinimizeOnClose), changed);
        settings.StartupPrompted = true;
        var saved = Settings.FromJson(JsonSerializer.Serialize(settings));
        True(saved.StartupPrompted && !saved.MinimizeOnClose);
    }),
    ("Xbox 与 DualSense USB、蓝牙各报告格式支持八方向和回中", () =>
    {
        Vec[] directions = [new(0,-1), new(1,-1), new(1,0), new(1,1), new(0,1), new(-1,1), new(-1,0), new(-1,-1), default];
        ushort[] xbox = [1,9,8,10,2,6,4,5,0];
        for (var i = 0; i < directions.Length; i++)
        {
            Equal(directions[i], ControllerState.XInputDPad((ushort)(0x1010 | xbox[i])));
            foreach (var (size, id, index) in new[] { (64, 1, 8), (10, 1, 5), (78, 1, 5), (78, 0x31, 9) })
            {
                var packet = new byte[size]; packet[0] = (byte)id; packet[index] = (byte)(0x20 | i);
                True(DualSenseReport.TryParse(packet, out var state));
                Equal(directions[i], state.DPad); True(state.IsPressed(GamepadButton.South));
            }
        }
        Equal(default(Vec), ControllerState.XInputDPad(15));
    }),
    ("十字键不受固定半径限制，过远的直线目标让位，反向和原位置除外", () =>
    {
        var (d, e) = Engine(new() { SnapRadius = 20, ConeDegrees = 15 });
        Target[] targets = [T("self", 0, 0), T("back", -40, 0), T("outside", 10, 40), T("far", 2000, 0), T("near", 450, 100)];
        e.Tick(new ControllerState { DPad = new(1, 0) }, targets, 10, 0.008);
        True(d.Cursor.X is > 0 and < 450 && e.SnapVisual.Active);
        e.Tick(default, targets, 200, 0.008);
        Equal(new Vec(450, 100), d.Cursor); True(!e.SnapVisual.Active);
        e.Tick(new ControllerState { DPad = new(1, 0) }, targets, 210, 0.008);
        True(d.Cursor.X is > 450 and < 2000 && e.SnapVisual.Active);
        e.Tick(default, targets, 400, 0.008);
        Equal(new Vec(2000, 0), d.Cursor);
    }),
    ("失效目标取消进行中的滑动，松开方向键后不再移向旧坐标", () =>
    {
        var (d, e) = Engine();
        Target[] targets = [T("old", 500, 0)];
        e.Tick(new ControllerState { DPad = new(1, 0) }, targets, 10, 0.008);
        var current = d.Cursor;
        True(e.SnapTarget == targets[0] && e.SnapVisual.Active);
        e.CancelInvalidTarget();
        e.Tick(default, Array.Empty<Target>(), 210, 0.008);
        Equal(current, d.Cursor);
        True(e.SnapTarget is null && !e.SnapVisual.Active);
    }),
    ("十字键按边缘距离排序，跳过被遮挡落点，斜向一次跳转", () =>
    {
        var d = new FakeDesktop(); var e = new InputEngine(d, new(), p => p.X == 60 ? 99 : 0);
        e.Tick(default, [], 0, 0.008);
        Target[] targets = [T("covered", 60, 0), T("further-edge", 180, 0), new("wide", "wide", new(90, -20, 800, 40), 0)];
        e.Tick(new ControllerState { DPad = new(1, 0) }, targets, 10, 0.008);
        e.Tick(default, targets, 150, 0.008);
        Equal(new Vec(110, 0), d.Cursor);
        e.Tick(new ControllerState { DPad = new(1, -1) }, [T("right", 155, 0), T("diagonal", 390, -200)], 160, 0.008);
        True(e.SnapVisual.Active && d.Cursor.X > 110 && d.Cursor.Y < 0);
        e.Tick(default, [], 360, 0.008);
        Equal(new Vec(390, -200), d.Cursor);
    }),
    ("十字键按下与换向立即导航，长按按间隔查询，超时不补跳", () =>
    {
        var (d, e) = Engine(); var count = 0;
        IReadOnlyList<Target> Query(Vec origin, double radius)
        {
            True(double.IsPositiveInfinity(radius)); count++;
            return [T("next", origin.X + 500, 0), T("previous", origin.X - 500, 0)];
        }
        var right = new ControllerState { DPad = new(1, 0) };
        foreach (var time in new[] { 10, 20, 339 }) e.Tick(right, Query, time, 0.008);
        Equal(1, count); Near(500, d.Cursor.X);
        foreach (var time in new[] { 340, 569, 570, 2000 }) e.Tick(right, Query, time, 0.008);
        Equal(4, count); True(d.Cursor.X is > 1500 and < 2000);
        e.Tick(right, Query, 2180, 0.008);
        Equal(4, count); Near(2000, d.Cursor.X);
        e.Tick(right with { DPad = new(-1, 0) }, Query, 2190, 0.008);
        True(e.SnapVisual.Active && d.Cursor.X is > 1500 and < 2000);
        e.Tick(default, Query, 2400, 0.008);
        Equal(5, count); Near(1500, d.Cursor.X);
    }),
    ("十字键与摇杆在不同 DPI 下的吸附位置、速度、圆圈半径和淡出逐帧一致", () =>
    {
        foreach (var scale in new[] { 1.0, 1.5, 2.0 })
        {
            var (padDesktop, pad) = Engine(new() { SnapRadius = 20 });
            var (stickDesktop, stick) = Engine(new() { SnapRadius = 160 });
            Target[] targets = [T("button", 140 * scale, 0)];
            foreach (var time in new[] { 10, 26, 58, 92, 114, 130 })
            {
                pad.Tick(time <= 26 ? new ControllerState { DPad = new(1, 0) } : default, targets, time, 0.008, scale);
                stick.Tick(time <= 26 ? State(lx: 1) : default, targets, time, 0.008, scale);
                Equal(stickDesktop.Cursor, padDesktop.Cursor);
                Equal(stick.SnapVisual, pad.SnapVisual);
                if (time == 10) True(pad.SnapVisual.Active && pad.SnapVisual.RadiusDip > SnapVisualState.MinRadiusDip);
                if (time == 114) True(pad.SnapVisual.Opacity is > 0 and < 1);
            }
            Near(140 * scale, padDesktop.Cursor.X); True(!pad.SnapVisual.Active);
        }
    }),
    ("十字键同向连按衔接下一目标，滑行中确认先落位并隐藏圆圈", () =>
    {
        var (d, e) = Engine();
        var right = new ControllerState { DPad = new(1, 0) };
        Target[] targets = [T("first", 500, 0), T("second", 1000, 0)];
        e.Tick(right, targets, 10, 0.008);
        e.Tick(default, targets, 25, 0.008);
        True(e.SnapVisual.Active && d.Cursor.X is > 0 and < 500);
        e.Tick(right, targets, 40, 0.008);
        True(e.SnapVisual.Active && d.Cursor.X is > 500 and < 1000);
        e.Tick(State(buttons: GamepadButtons.South), targets, 55, 0.008);
        Near(1000, d.Cursor.X); Equal(0, d.Clicks.Count); True(!e.SnapVisual.Active);
        e.Tick(default, targets, 63, 0.008);
        Near(1000, d.Cursor.X); Equal(false, d.Clicks.Single()); True(!e.SnapVisual.Active);
    }),
    ("十字键中途反向从当前位置滑行，换到空方向后立即停止", () =>
    {
        var (d, e) = Engine();
        Target[] targets = [T("right", 700, 0), T("left", -700, 0)];
        e.Tick(new ControllerState { DPad = new(1, 0) }, targets, 10, 0.008);
        var mid = d.Cursor.X;
        e.Tick(new ControllerState { DPad = new(-1, 0) }, targets, 20, 0.008);
        True(e.SnapVisual.Active && d.Cursor.X < mid && d.Cursor.X > -700);
        var at = d.Cursor;
        e.Tick(new ControllerState { DPad = new(0, 1) }, targets, 30, 0.008);
        e.Tick(default, [], 230, 0.008);
        Equal(at, d.Cursor); True(!e.SnapVisual.Active);
    }),
    ("十字键长按间隔短于滑行时长时先到达目标再选下一项", () =>
    {
        var (d, e) = Engine(new() { RepeatMs = 120 });
        var right = new ControllerState { DPad = new(1, 0) };
        Target[] targets = [T("first", 500, 0), T("second", 1000, 0), T("third", 1500, 0)];
        foreach (var time in new[] { 10, 200, 340, 460 }) e.Tick(right, targets, time, 0.008);
        True(d.Cursor.X is > 500 and < 1000 && e.SnapVisual.Active);
        e.Tick(right, targets, 520, 0.008);
        True(d.Cursor.X is > 1000 and < 1500 && e.SnapVisual.Active);
        e.Tick(default, [], 710, 0.008); Near(1500, d.Cursor.X);
    }),
    ("十字键无目标时取消惯性和正在进行的吸附，原地停留且右摇杆照常滚动", () =>
    {
        foreach (var glide in new[] { false, true })
        {
            var (d, e) = Engine();
            Target[] targets = glide ? [T("glide", 80, 0)] : [];
            e.Tick(State(lx: 1), targets, 10, 0.016);
            var origin = d.Cursor;
            var up = State(ry: -1) with { DPad = new(0, -1) };
            e.Tick(up, targets, 20, 0.016); e.Tick(up, targets, 520, 0.016);
            e.Tick(default, targets, 550, 0.016);
            Equal(origin, d.Cursor); True(!e.SnapVisual.Active && d.Vertical != 0);
        }
    }),
    ("十字键遵守过滤、吸附开关、拖动与重连回中要求", () =>
    {
        var settings = new Settings(); var (d, e) = Engine(settings);
        var right = new ControllerState { DPad = new(1, 0) };
        Target[] targets = [T("target", 900, 0)];
        e.Tick(right, targets, 10, 0.008, snapAllowed: false); e.Tick(right, targets, 500, 0.008);
        Equal(default(Vec), d.Cursor);
        e.Tick(default, [], 510, 0.008);
        settings.SnapEnabled = false; e.Tick(right, targets, 520, 0.008); settings.SnapEnabled = true;
        Equal(default(Vec), d.Cursor);
        e.Reset(); e.Tick(right, targets, 530, 0.008); e.Tick(right, targets, 900, 0.008);
        Equal(default(Vec), d.Cursor);
        e.Tick(default, [], 910, 0.008);
        e.Tick(State(lx: 1, lt: 1), targets, 920, 0.008);
        True(e.IsDragging); var at = d.Cursor;
        e.Tick(right with { LeftTrigger = 1 }, targets, 930, 0.008); Equal(at, d.Cursor);
    }),
    ("USB DualSense 解析轴、扳机、肩键", () =>
    {
        var report = new byte[64]; report[0] = 1; report[1] = 255; report[2] = 0; report[3] = 128; report[4] = 128; report[5] = 255; report[6] = 64; report[9] = 3;
        True(DualSenseReport.TryParse(report, out var state)); Equal(new Vec(1, -1), state.Left); Equal(default(Vec), state.Right); Near(1, state.LeftTrigger); Near(64 / 255.0, state.RightTrigger); True(state.IsPressed(GamepadButton.LeftShoulder) && state.IsPressed(GamepadButton.RightShoulder));
    }),
    ("蓝牙增强报告偏移", () =>
    {
        var report = new byte[78]; report[0] = 0x31; report[2] = 128; report[3] = 128; report[4] = 0; report[5] = 255; report[7] = 255; report[10] = 2;
        True(DualSenseReport.TryParse(report, out var state)); Equal(default(Vec), state.Left); Equal(new Vec(-1, 1), state.Right); Near(1, state.RightTrigger); True(state.IsPressed(GamepadButton.RightShoulder) && !state.IsPressed(GamepadButton.LeftShoulder));
    }),
    ("蓝牙默认短报告与 USB 使用不同布局", () =>
    {
        byte[] report = [1, 128, 128, 128, 128, 8, 1, 0, 255, 0];
        True(DualSenseReport.TryParse(report, out var state)); Near(1, state.LeftTrigger); Near(0, state.RightTrigger); True(state.IsPressed(GamepadButton.LeftShoulder) && !state.IsPressed(GamepadButton.RightShoulder));
    }),
    ("填充后的蓝牙短报告", () =>
    {
        var report = new byte[78]; report[0] = 1; report[6] = 2; report[9] = 255;
        True(DualSenseReport.TryParse(report, out var state)); Near(1, state.RightTrigger); True(state.IsPressed(GamepadButton.RightShoulder));
    }),
    ("损坏或未知 HID 报告不解析", () => { True(!DualSenseReport.TryParse([1, 2], out _)); True(!DualSenseReport.TryParse(new byte[64], out _)); var p = new byte[10]; p[0] = 0x31; True(!DualSenseReport.TryParse(p, out _)); }),
    ("启动或重连时持有扳机不点击", () =>
    {
        var d = new FakeDesktop(); var e = new InputEngine(d, new()); e.Tick(State(lt: 1), [], 0, 0.016); e.Tick(State(lt: 1), [], 900, 0.016); e.Tick(default, [], 1000, 0.016); Equal(0, d.Clicks.Count);
        e.Tick(State(lt: 1), [], 1100, 0.016); e.Tick(default, [], 1200, 0.016); Equal(false, d.Clicks.Single());
    }),
    ("重置时丢弃未完成手势", () =>
    {
        var (d, e) = Engine(); e.Tick(State(lt: 1), [], 10, 0.016); e.Reset(); e.Tick(default, [], 1000, 0.016); Equal(0, d.Clicks.Count);
    }),
    ("左摇杆平滑吸附并在重复间隔内停住", () =>
    {
        var (d, e) = Engine(); Target[] targets = [T("first", 80, 0), T("second", 160, 0)];
        e.Tick(State(lx: 1), targets, 10, 0.016); True(d.Cursor.X > 0 && d.Cursor.X < 80); True(e.SnapVisual.Active);
        e.Tick(State(lx: 1), targets, 150, 0.016); Near(80, d.Cursor.X); True(!e.SnapVisual.Active);
        e.Tick(State(lx: 1), targets, 250, 0.016); Near(80, d.Cursor.X);
        e.Tick(State(lx: 1), targets, 400, 0.016); True(d.Cursor.X > 80 && d.Cursor.X < 160);
        e.Tick(State(lx: 1), targets, 550, 0.016); Near(160, d.Cursor.X);
    }),
    ("吸附后无下一控件也不会立即漂移", () =>
    {
        var (d, e) = Engine(); e.Tick(State(lx: 1), [T("only", 80, 0)], 10, 0.016);
        e.Tick(State(lx: 1), [T("only", 80, 0)], 150, 0.016); Near(80, d.Cursor.X);
        e.Tick(State(lx: 1), [T("only", 80, 0)], 200, 0.016); Near(80, d.Cursor.X);
    }),
    ("松开再推可以立即衔接下一目标", () =>
    {
        var (d, e) = Engine(); Target[] targets = [T("first", 80, 0), T("second", 160, 0)];
        e.Tick(State(lx: 1), targets, 10, 0.016);
        e.Tick(default, targets, 30, 0.016);
        e.Tick(State(lx: 1), targets, 40, 0.016); True(d.Cursor.X > 80 && d.Cursor.X < 160);
        e.Tick(default, targets, 200, 0.016); Near(160, d.Cursor.X);
    }),
    ("吸附过程松开摇杆仍平滑滑行到位并随速度缩放圆圈半径", () =>
    {
        var (d, e) = Engine(new Settings { SnapRadius = 150 });
        Target[] targets = [T("target", 140, 0)];
        e.Tick(State(lx: 1), targets, 10, 0.008);
        True(e.SnapVisual.Active);
        var fastRadius = e.SnapVisual.RadiusDip;
        var fastSpeed = e.SnapVisual.SpeedDipPerSec;
        True(fastRadius > SnapVisualState.MinRadiusDip);
        // Release stick mid-glide: cursor keeps smoothly gliding and decelerating, ring shrinks toward MinRadiusDip.
        e.Tick(default, targets, 100, 0.008);
        True(e.SnapVisual.Active);
        True(e.SnapVisual.SpeedDipPerSec < fastSpeed);
        True(e.SnapVisual.RadiusDip < fastRadius && e.SnapVisual.RadiusDip >= SnapVisualState.MinRadiusDip);
        // Settle completely.
        e.Tick(default, targets, 200, 0.008);
        Near(140, d.Cursor.X); True(!e.SnapVisual.Active);
    }),
    ("低速移动时圆圈半径稳定显示为最小半径", () =>
    {
        Near(SnapVisualState.MinRadiusDip, SnapVisualState.RadiusForSpeed(0));
        Near(SnapVisualState.MinRadiusDip, SnapVisualState.RadiusForSpeed(SnapVisualState.LowSpeedDipPerSec));
        Near(SnapVisualState.MaxRadiusDip, SnapVisualState.RadiusForSpeed(SnapVisualState.HighSpeedDipPerSec * 2));
        True(SnapVisualState.RadiusForSpeed(1200) > SnapVisualState.RadiusForSpeed(400));
    }),
    ("平滑吸附途中点击扳机会先精确落位再点击", () =>
    {
        var (d, e) = Engine(); Target[] targets = [T("btn", 80, 0)];
        e.Tick(State(lx: 1), targets, 10, 0.016); True(d.Cursor.X < 80);
        e.Tick(State(lt: 1), targets, 20, 0.016);
        e.Tick(default, targets, 30, 0.016);
        Near(80, d.Cursor.X); Equal(false, d.Clicks.Single()); True(!e.SnapVisual.Active);
    }),
    ("平滑吸附途中反向推摇杆会立即取消当前吸附", () =>
    {
        var (d, e) = Engine(); Target[] targets = [T("btn", 80, 0)];
        e.Tick(State(lx: 1), targets, 10, 0.016); var midX = d.Cursor.X; True(midX > 0 && midX < 80);
        e.Tick(State(lx: -1), targets, 20, 0.016);
        True(d.Cursor.X < midX); True(!e.SnapVisual.Active); Equal("自由移动", e.LastAction);
    }),
    ("无控件时自由移动且对卡顿限速", () =>
    {
        var (d, e) = Engine(); e.Tick(State(lx: 1), [], 100, 10); True(d.Cursor.X > 0 && d.Cursor.X <= 53);
    }),
    ("关闭吸附后仍可以自由移动", () =>
    {
        var (d, e) = Engine(new Settings { SnapEnabled = false }); e.Tick(State(lx: 1), [T("far", 200, 0)], 10, 0.016); True(d.Cursor.X > 0 && d.Cursor.X < 30);
    }),
    ("旧配置默认启用两种惯性，独立修改后可保存", () =>
    {
        var settings = JsonSerializer.Deserialize<Settings>("{}")!;
        var model = new SettingsViewModel(settings);
        True(model.CursorInertia && model.ScrollInertia);
        var changes = new List<string>();
        model.SettingChanged += changes.Add;
        model.ScrollInertia = false;
        True(model.CursorInertia && !model.ScrollInertia);
        model.CursorInertia = false;
        True(changes.SequenceEqual(["ScrollInertia", "CursorInertia"]));
        var loaded = JsonSerializer.Deserialize<Settings>(JsonSerializer.Serialize(settings))!;
        True(!loaded.CursorInertia && !loaded.ScrollInertia);
    }),
    ("惯性光标与滚动起步加速，松手滑行后完全停止", () =>
    {
        var (d, e) = Engine();
        var held = State(lx: 1, ry: -1);
        e.Tick(held, [], 16, 0.016);
        var firstX = d.Cursor.X; var firstY = d.Vertical;
        True(firstX > 0 && firstY > 0);
        for (var i = 2; i <= 15; i++) e.Tick(held, [], i * 16, 0.016);
        var x = d.Cursor.X; var y = d.Vertical;
        e.Tick(held, [], 256, 0.016);
        True(d.Cursor.X - x > firstX && d.Vertical - y > firstY);
        x = d.Cursor.X; y = d.Vertical;
        e.Tick(default, [], 272, 0.016);
        True(d.Cursor.X > x && d.Vertical > y);
        for (var i = 18; i <= 55; i++) e.Tick(default, [], i * 16, 0.016);
        // Bound coast by the equivalent of 100 ms at full speed, independent of the configured rate.
        True(d.Cursor.X - x < 50 && d.Vertical - y < Settings.DefaultScrollSpeed * 120 * 0.1);
        x = d.Cursor.X; y = d.Vertical;
        for (var i = 56; i <= 80; i++) e.Tick(default, [], i * 16, 0.016);
        Near(x, d.Cursor.X); Equal(y, d.Vertical);
    }),
    ("惯性开关互相独立，关闭时立即停止余速", () =>
    {
        foreach (var cursor in new[] { false, true })
        {
            var settings = new Settings { CursorSpeed = 1000, ScrollSpeed = 10, CursorInertia = cursor, ScrollInertia = !cursor };
            var (d, e) = Engine(settings);
            e.Tick(State(lx: 1, rx: 1), [], 50, 0.05);
            var x = d.Cursor.X; var scroll = d.Horizontal;
            if (!cursor) Near(50, x); else Equal(60, scroll);
            e.Tick(default, [], 66, 0.016);
            Equal(cursor, d.Cursor.X > x); Equal(!cursor, d.Horizontal > scroll);
            settings.CursorInertia = settings.ScrollInertia = false;
            x = d.Cursor.X; scroll = d.Horizontal;
            e.Tick(default, [], 82, 0.016);
            Near(x, d.Cursor.X); Equal(scroll, d.Horizontal);
        }
    }),
    ("惯性反向与滚动切轴立即响应，点击后不漂移", () =>
    {
        var (d, e) = Engine();
        for (int i = 1; i <= 8; i++) e.Tick(State(lx: 1, ry: 1), [], i * 16, 0.016);
        var x = d.Cursor.X; var y = d.Vertical;
        e.Tick(State(lx: -1, rx: 1), [], 144, 0.016);
        True(d.Cursor.X < x && d.Horizontal > 0); Equal(y, d.Vertical);
        x = d.Cursor.X; var scroll = d.Horizontal;
        e.Tick(State(buttons: GamepadButtons.South), [], 160, 0.016);
        e.Tick(default, [], 176, 0.016);
        Equal(false, d.Clicks.Single()); Near(x, d.Cursor.X); Equal(scroll, d.Horizontal);
    }),
    ("吸附接管自由移动时清除余速，断连重置不会继续滑行", () =>
    {
        var (d, e) = Engine();
        e.Tick(State(lx: 1), [], 32, 0.032);
        e.Tick(State(lx: 1), [T("snap", 75, 0)], 48, 0.016);
        True(e.SnapVisual.Active);
        e.Tick(default, [], 240, 0.016); e.Tick(default, [], 256, 0.016);
        Near(75, d.Cursor.X);
        e.Tick(State(lx: 1, ry: 1), [], 272, 0.016);
        var x = d.Cursor.X; var scroll = d.Vertical;
        e.Reset();
        e.Tick(default, [], 288, 0.016); e.Tick(default, [], 304, 0.016);
        Near(x, d.Cursor.X); Equal(scroll, d.Vertical);
    }),
    ("不同轮询间隔下的惯性位移一致", () =>
    {
        (double X, int Scroll) Simulate(int ms)
        {
            var (d, e) = Engine();
            for (var t = ms; t <= 320; t += ms)
                e.Tick(t <= 160 ? State(lx: 1, ry: -1) : default, [], t, ms / 1000.0);
            return (d.Cursor.X, d.Vertical);
        }
        Equal(Simulate(8), Simulate(16));
    }),
    ("右摇杆纵向优先锁轴", () => { var (d, e) = Engine(); e.Tick(State(rx: 0.3, ry: 1), [], 10, 0.016); True(d.Vertical < 0); Equal(0, d.Horizontal); }),
    ("右摇杆横向滚动", () => { var (d, e) = Engine(); e.Tick(State(rx: 1), [], 10, 0.016); True(d.Horizontal > 0); Equal(0, d.Vertical); }),
    ("反转滚动", () => { var (d, e) = Engine(new Settings { InvertScroll = true }); e.Tick(State(ry: 1), [], 10, 0.016); True(d.Vertical > 0); }),
    ("左右扳机都支持点击", () =>
    {
        var (d, e) = Engine(); e.Tick(State(rt: 1), [], 10, 0.016); e.Tick(default, [], 100, 0.016); e.Tick(State(lt: 1), [], 200, 0.016); e.Tick(State(lt: 1), [], 700, 0.016); Equal(2, d.Clicks.Count); Equal(false, d.Clicks[0]); Equal(true, d.Clicks[1]);
    }),
    ("肩键按住不重复且同时按下不双触发", () =>
    {
        var (d, e) = Engine(); e.Tick(State(lb: true), [], 10, 0.016); e.Tick(State(lb: true, rb: true), [], 100, 0.016); Equal(1, d.TaskViews); e.Tick(default, [], 200, 0.016); e.Tick(State(rb: true), [], 300, 0.016); Equal(2, d.TaskViews);
    }),
    ("未知类型且名称缺失使用 Undefined", () => { Equal("Undefined", NodeRetryPolicy.Label(null, null)); Equal("Undefined", NodeRetryPolicy.Label(" ", "")); }),
    ("控件名称优先且已知类型仍有回退", () => { Equal("确认", NodeRetryPolicy.Label("确认", null)); Equal("Button", NodeRetryPolicy.Label(null, "ControlType.Button")); }),
    ("未知类型没有模式也先作为可交互候选", () => { True(ScanPolicy.IsActionable(false, false, false, false, false, false, unknownType: true)); True(!ScanPolicy.IsActionable(true, false, true, true, true, true)); }),
    ("分段遍历提供当前读取与边的稳定路径", () =>
    {
        var root = new TestNode(0); root.Add(new(1)); root.Add(new(2));
        var walk = new IncrementalTreeWalk<TestNode>(root);
        Equal("r|Read", walk.PendingOperation.Key); walk.Step(_ => { }, node => node.Children.FirstOrDefault(), NextNode);
        Equal("r|FirstChild", walk.PendingOperation.Key); walk.Step(_ => { }, node => node.Children.FirstOrDefault(), NextNode);
        Equal("r/0|Read", walk.PendingOperation.Key);
    }),
    ("大控件按最近边缘距离吸附而非中心距离", () =>
    {
        var wide = new Target("wide", "wide", new Box(60, -20, 400, 40), 0); // Center at x=260, left edge at x=60
        Equal("wide", SnapSelector.Find(default, new(1, 0), [wide], 80, 40)?.Name);
        Equal(null, SnapSelector.Find(default, new(1, 0), [wide], 50, 40));
    }),
    ("远距控件不直接吸走，自由移动靠近至边缘阈值内才磁吸捕获", () =>
    {
        var (d, e) = Engine(new Settings { SnapRadius = 60, CursorSpeed = 1000, CursorInertia = false });
        Target[] targets = [T("far", 160, 0)]; // Left edge at x=150
        e.Tick(State(lx: 1), targets, 10, 0.05); // Moves +50 -> x=50 (edge dist 100 > 60)
        Near(50, d.Cursor.X); Equal("自由移动", e.LastAction);
        e.Tick(State(lx: 1), targets, 60, 0.05); // Moves +50 -> x=100 (edge dist 50 <= 60 next tick)
        Near(100, d.Cursor.X); Equal("自由移动", e.LastAction);
        e.Tick(State(lx: 1), targets, 110, 0.05); // Now within 60px of edge -> starts smooth capture!
        True(d.Cursor.X > 100 && d.Cursor.X <= 160); Equal("吸附 · far", e.LastAction);
        e.Tick(State(lx: 1), targets, 260, 0.016); // Settles on target
        Near(160, d.Cursor.X);
    }),
    ("磁吸后继续推摇杆可顺畅滑出且不会粘连吸回原控件", () =>
    {
        var (d, e) = Engine(new Settings { SnapRadius = 80, RepeatMs = 150, CursorSpeed = 1000 });
        Target[] targets = [new("box", "box", new Box(50, -10, 40, 20), 0)]; // Center (70, 0), right edge 90
        e.Tick(State(lx: 1), targets, 10, 0.016); True(e.SnapVisual.Active); // Captured, gliding
        e.Tick(State(lx: 1), targets, 150, 0.016); Near(70, d.Cursor.X); // Settled in detent hold
        e.Tick(State(lx: 1), targets, 400, 0.05); True(d.Cursor.X > 90); Equal("自由移动", e.LastAction); // Escaped
        // Curving back toward the dismissed control while still within SnapRadius must not sticky re-capture it.
        var escapedX = d.Cursor.X;
        e.Tick(State(lx: -1), targets, 450, 0.016);
        True(d.Cursor.X < escapedX && Math.Abs(d.Cursor.X - 70) > 5); Equal("自由移动", e.LastAction);
    }),
    ("DPI 缩放按比例换算物理磁吸触发距离", () =>
    {
        var (d, e) = Engine(new Settings { SnapRadius = 50 });
        Target[] targets = [T("btn", 100, 0)]; // Left edge at x=90
        e.Tick(State(lx: 1), targets, 10, 0.016, dpiScale: 1.0); True(d.Cursor.X < 50); // 90 > 50 -> free move
        var (d2, e2) = Engine(new Settings { SnapRadius = 50 });
        e2.Tick(State(lx: 1), targets, 10, 0.016, dpiScale: 2.0); True(e2.SnapVisual.Active); // 90 <= 100 -> captured
        e2.Tick(State(lx: 1), targets, 200, 0.016, dpiScale: 2.0); Near(100, d2.Cursor.X);
    }),
    ("嵌套控件共边或内边距容差内优先选中内层小控件，且与顺序无关", () =>
    {
        var row = new Target("row", "row", new Box(100, 100, 400, 50), 0);
        var check = new Target("check", "check", new Box(104, 115, 20, 20), 0);
        Equal("check", SnapSelector.Find(new(60, 125), new(1, 0), [row, check], 80, 40)?.Name);
        Equal("check", SnapSelector.Find(new(60, 125), new(1, 0), [check, row], 80, 40)?.Name);
        // Approaching middle of the row far from the checkbox still selects the row itself.
        Equal("row", SnapSelector.Find(new(300, 70), new(0, 1), [row, check], 80, 40)?.Name);
        // Exact shared left edge (SplitButton + inner Button) breaks tie in favor of inner button.
        var split = new Target("split", "split", new Box(100, 100, 100, 32), 0);
        var main = new Target("main", "main", new Box(100, 100, 70, 32), 0);
        Equal("main", SnapSelector.Find(new(60, 116), new(1, 0), [split, main], 80, 40)?.Name);
    }),
    ("大控件安全落点贴近进入边内缩，不跨半屏跳正中心", () =>
    {
        var wide = new Target("wide", "wide", new Box(60, -20, 400, 40), 0);
        var landing = SnapSelector.LandingPoint(default, wide, [wide], 1.0);
        True(wide.Bounds.Contains(landing));
        Near(80, landing.X); Near(0, landing.Y);
        var (d, e) = Engine(new Settings { SnapRadius = 80 });
        e.Tick(State(lx: 1), [wide], 10, 0.016); True(e.SnapVisual.Active);
        e.Tick(State(lx: 1), [wide], 200, 0.016);
        Near(80, d.Cursor.X); Near(0, d.Cursor.Y);
    }),
    ("父控件中心被内层子控件覆盖时安全落点自动避开子控件", () =>
    {
        var card = new Target("card", "card", new Box(100, 100, 120, 60), 0); // Center (160, 130)
        var centerBtn = new Target("btn", "btn", new Box(145, 115, 30, 30), 0); // Covers (160, 130)
        var landing = SnapSelector.LandingPoint(new(160, 70), card, [card, centerBtn], 1.0);
        True(card.Bounds.Contains(landing) && !centerBtn.Bounds.Contains(landing));
    }),
    ("分段遍历提供从根到当前节点的有序祖先链", () =>
    {
        var root = new TestNode(0); var child = new TestNode(1); var leaf = new TestNode(2);
        root.Add(child); child.Add(leaf);
        var walk = new IncrementalTreeWalk<TestNode>(root);
        int[]? leafPath = null;
        while (walk.Step(node => { if (node.Id == 2) leafPath = walk.ActivePath.Select(n => n.Id).ToArray(); },
            node => node.Children.FirstOrDefault(), NextNode)) { }
        True(leafPath is not null && leafPath.SequenceEqual([0, 1, 2]));
    }),
    ("DualSense 面板键（叉/圆/方/三角）与系统键解析正确", () =>
    {
        var usb = new byte[64]; usb[0] = 1; usb[8] = 0x20 | 0x40; usb[9] = 0x10 | 0x40;
        True(DualSenseReport.TryParse(usb, out var u));
        True(u.IsPressed(GamepadButton.South) && u.IsPressed(GamepadButton.East) && !u.IsPressed(GamepadButton.West));
        True(u.IsPressed(GamepadButton.Back) && u.IsPressed(GamepadButton.LeftStickPress));
        var bt = new byte[78]; bt[0] = 0x31; bt[9] = 0x10 | 0x80; bt[10] = 0x20 | 0x80;
        True(DualSenseReport.TryParse(bt, out var b));
        True(b.IsPressed(GamepadButton.West) && b.IsPressed(GamepadButton.North) && b.IsPressed(GamepadButton.Start) && b.IsPressed(GamepadButton.RightStickPress));
    }),
    ("默认叉键（South）作为确定执行左键单击且按住不重复，滑行途中先落位", () =>
    {
        var (d, e) = Engine(); Target[] targets = [T("ok", 80, 0)];
        e.Tick(State(lx: 1), targets, 10, 0.016); True(d.Cursor.X < 80);
        e.Tick(State(buttons: GamepadButtons.South), targets, 20, 0.016);
        Near(80, d.Cursor.X); Equal(0, d.Clicks.Count);
        e.Tick(State(buttons: GamepadButtons.South), targets, 60, 0.016);
        Equal(0, d.Clicks.Count);
        e.Tick(default, targets, 90, 0.016);
        Equal(false, d.Clicks.Single());
    }),
    ("默认 13.5 格每秒，纵横满推均为旧版的 1.5 倍，滑块上限 36", () =>
    {
        var settings = new Settings { ScrollInertia = false };
        Near(13.5, settings.ScrollSpeed);
        var (d, e) = Engine(settings);
        for (var i = 1; i <= 20; i++) e.Tick(State(ry: -1), [], 50 * i, 0.05);
        for (var i = 21; i <= 40; i++) e.Tick(State(rx: 1), [], 50 * i, 0.05);
        Equal(1620, d.Vertical); Equal(1620, d.Horizontal);
        settings.ScrollSpeed = 50; settings.Clamp(); Near(36, settings.ScrollSpeed);
        settings.ScrollSpeed = double.NaN; settings.Clamp(); Near(13.5, settings.ScrollSpeed);
    }),
    ("手柄和界面切换吸附时均通知界面更新与保存，按住不重复", () =>
    {
        var settings = new Settings();
        var model = new SettingsViewModel(settings);
        var (_, engine) = Engine(settings.Copy());
        engine.SnapToggled += enabled => model.SnapEnabled = enabled;
        var updates = 0;
        var saves = 0;
        model.PropertyChanged += (_, args) => { if (args.PropertyName == nameof(model.SnapEnabled)) updates++; };
        model.SettingChanged += name => { if (name == nameof(model.SnapEnabled)) saves++; };
        for (var i = 1; i <= 3; i++) engine.Tick(State(buttons: GamepadButtons.North), [], i * 8, 0.008);
        True(!model.SnapEnabled); Equal(1, updates); Equal(1, saves);
        True(!Settings.FromJson(JsonSerializer.Serialize(settings)).SnapEnabled);
        model.SnapEnabled = true;
        True(settings.SnapEnabled); Equal(2, updates); Equal(2, saves);
    }),
    ("扳机绑定的操作在按下阈值附近抖动时不会重复触发", () =>
    {
        var settings = new Settings();
        True(settings.Bindings.TryAssign(BindingAction.NavigateBack, 0, GamepadButton.LeftTrigger, true));
        var (desktop, engine) = Engine(settings);
        var shortcut = new WindowShortcut(() => false);
        GamepadButton[] keys = [GamepadButton.RightTrigger];
        var opened = 0;
        var now = 0;
        foreach (var value in new[] { 0, .25, .2, .28, .13, .26, .12, .25 })
        {
            var state = State(lt: value, rt: value);
            engine.Tick(state, [], now += 8, .008);
            if (shortcut.ShouldOpen(state, keys, false)) opened++;
        }
        Equal(2, desktop.Backs);
        Equal(2, opened);
    }),
    ("默认圈或 B 返回、三角或 Y 切换吸附，按住不重复", () =>
    {
        var settings = new Settings();
        var (d, e) = Engine(settings);
        for (var i = 1; i <= 5; i++) e.Tick(State(buttons: GamepadButtons.East), [], i * 8, 0.008);
        Equal(1, d.Backs);
        Equal(0, d.Clicks.Count);
        for (var i = 6; i <= 11; i++) e.Tick(State(buttons: GamepadButtons.North), [], i * 8, 0.008);
        True(!settings.SnapEnabled);
        e.Tick(default, [], 96, 0.008);
        e.Tick(State(buttons: GamepadButtons.North), [], 104, 0.008);
        True(settings.SnapEnabled);
    }),
    ("v0.6 默认升级并保留自定义键位，v0.7 显式解绑不被覆盖", () =>
    {
        var old = Settings.FromJson("""{"ScrollSpeed":9,"Bindings":{"RightClick":0,"ToggleSnap":0}}""");
        Near(13.5, old.ScrollSpeed);
        Equal(GamepadButton.East, old.Bindings[BindingAction.NavigateBack][0]);
        Equal(GamepadButton.North, old.Bindings[BindingAction.ToggleSnap][0]);
        Equal(GamepadButton.Start, old.Bindings[BindingAction.ShowWindow][0]);
        var custom = Settings.FromJson("""{"ScrollSpeed":12.5,"Bindings":{"Confirm":2,"TaskView":12,"RightClick":0,"ToggleSnap":3}}""");
        Near(12.5, custom.ScrollSpeed);
        Equal(GamepadButton.None, custom.Bindings[BindingAction.RightClick][0]);
        Equal(GamepadButton.West, custom.Bindings[BindingAction.ToggleSnap][0]);
        Equal(GamepadButton.None, custom.Bindings[BindingAction.ShowWindow][0]);
        var partial = Settings.FromJson("""{"Bindings":{"Confirm":2,"TaskView":4}}""");
        Equal(GamepadButton.None, partial.Bindings[BindingAction.RightClick][0]);
        Equal(GamepadButton.None, partial.Bindings[BindingAction.ToggleSnap][0]);
        old.ScrollSpeed = 9;
        foreach (var action in new[] { BindingAction.RightClick, BindingAction.ToggleSnap, BindingAction.ShowWindow })
            True(old.Bindings.TryAssign(action, 0, GamepadButton.None));
        var saved = Settings.FromJson(JsonSerializer.Serialize(old));
        Near(9, saved.ScrollSpeed);
        Equal(GamepadButton.None, saved.Bindings[BindingAction.RightClick][0]);
        Equal(GamepadButton.None, saved.Bindings[BindingAction.ToggleSnap][0]);
        Equal(GamepadButton.None, saved.Bindings[BindingAction.ShowWindow][0]);
    }),
    ("Menu 唤起按下沿生效，焦点和副屏全屏白名单独立拦截且不会延迟触发", () =>
    {
        var fullscreen = false; var checks = 0;
        var shortcut = new WindowShortcut(() => { checks++; return fullscreen; });
        var settings = new Settings { DisabledApps = ["game.exe"] };
        var start = State(buttons: GamepadButtons.Start);
        bool Open(ControllerState state, string app = "other") => shortcut.ShouldOpen(state, settings.Bindings[BindingAction.ShowWindow],
            AppFilterPolicy.Evaluate(app, null, settings) == AppFilterMode.Pause);
        True(!Open(start)); True(!Open(default));
        True(!Open(start, "GAME")); True(!Open(start)); Equal(0, checks);
        fullscreen = AppFilterPolicy.CoversMonitor(new(-1920, -60, 1920, 1080), new(-1920, -60, 1920, 1080));
        True(!Open(default)); True(!Open(start)); Equal(1, checks);
        fullscreen = AppFilterPolicy.CoversMonitor(new(-1920, -60, 1920, 1040), new(-1920, -60, 1920, 1080));
        True(!Open(start)); True(!Open(default)); True(Open(start)); True(!Open(start)); Equal(2, checks);
        shortcut.Reset(); True(!Open(start));
        var model = new SettingsViewModel(settings);
        True(!model.TryBind(BindingAction.ShowWindow, 0, GamepadButton.Back));
        True(model.TryBind(BindingAction.ShowWindow, 0, GamepadButton.Back, replace: true));
        True(!Open(default)); True(!Open(start)); True(Open(State(buttons: GamepadButtons.Back)));
        True(model.TryBind(BindingAction.ShowWindow, 0, GamepadButton.None));
        True(!Open(default)); True(!Open(start));
        model.ResetBindings(); Equal(GamepadButton.Start, settings.Bindings[BindingAction.ShowWindow][0]);
    }),
    ("白名单暂停立即取消滑行，回中前不会继续旧窗口的吸附", () =>
    {
        var (d, e) = Engine();
        e.Tick(State(lx: 1), [T("first", 80, 0)], 10, 0.008);
        True(e.SnapVisual.Active); var x = d.Cursor.X;
        e.Reset(paused: true);
        e.Tick(default, [], 30, 0.008);
        e.Reset(paused: false);
        e.Tick(State(lx: 1), [T("first", 80, 0)], 50, 0.008);
        True(!e.SnapVisual.Active); Near(x, d.Cursor.X);
    }),
    ("自定义键位绑定与恢复默认生效", () =>
    {
        var settings = new Settings();
        var vm = new SettingsViewModel(settings);
        True(vm.TryBind(BindingAction.LeftClick, 0, GamepadButton.East, replace: true));
        True(vm.TryBind(BindingAction.RightClick, 0, GamepadButton.West));
        True(vm.TryBind(BindingAction.ToggleSnap, 0, GamepadButton.North));
        var (d, e) = Engine(settings);
        e.Tick(State(buttons: GamepadButtons.South), [], 10, 0.016); Equal(0, d.Clicks.Count);
        e.Tick(State(buttons: GamepadButtons.East), [], 20, 0.016); Equal(0, d.Clicks.Count);
        e.Tick(default, [], 25, 0.016); Equal(false, d.Clicks.Single());
        e.Tick(State(buttons: GamepadButtons.West), [], 30, 0.016); Equal(true, d.Clicks[1]);
        e.Tick(State(buttons: GamepadButtons.North), [], 40, 0.016); True(!settings.SnapEnabled);
        vm.ResetBindings();
        Equal(GamepadButton.South, settings.Bindings[BindingAction.LeftClick][0]);
        Equal(GamepadButton.East, settings.Bindings[BindingAction.NavigateBack][0]);
        Equal(GamepadButton.North, settings.Bindings[BindingAction.ToggleSnap][0]);
        Equal(GamepadButton.Start, settings.Bindings[BindingAction.ShowWindow][0]);
        Equal(GamepadButton.Back, settings.Bindings[BindingAction.VoiceTyping][0]);
    }),
    ("左键四槽保存与冲突确认，拒绝替换不更改已绑定的两个动作", () =>
    {
        var settings = new Settings();
        var vm = new SettingsViewModel(settings);
        int commits = 0;
        vm.SettingChanged += _ => commits++;
        True(vm.TryBind(BindingAction.LeftClick, 3, GamepadButton.West));
        True(!vm.TryBind(BindingAction.LeftClick, 4, GamepadButton.Back));
        True(!vm.TryBind(BindingAction.LeftClick, 2, GamepadButton.West));
        True(!vm.TryBind(BindingAction.LeftClick, 3, GamepadButton.East));
        Equal(1, commits);
        Equal(GamepadButton.West, settings.Bindings[BindingAction.LeftClick][3]);
        Equal(GamepadButton.East, settings.Bindings[BindingAction.NavigateBack][0]);
        True(vm.TryBind(BindingAction.LeftClick, 3, GamepadButton.East, replace: true));
        Equal(2, commits);
        var copy = Settings.FromJson(JsonSerializer.Serialize(settings)).Bindings;
        Equal(GamepadButton.None, copy[BindingAction.NavigateBack][0]);
        True(copy[BindingAction.LeftClick].SequenceEqual([GamepadButton.South, GamepadButton.LeftTrigger,
            GamepadButton.RightTrigger, GamepadButton.East]));
        True(copy.OwnerOf(GamepadButton.West) is null);
    }),
    ("旧版多键和冲突迁移，损坏或过长的键位数组不会导致重复触发", () =>
    {
        var old = Settings.FromJson("""{"Bindings":{"Confirm":3,"PrimaryTrigger":0,"SecondaryTrigger":9,"TaskView":3,"SecondaryTaskView":11,"ShowWindow":0}}""").Bindings;
        True(old[BindingAction.LeftClick].SequenceEqual([GamepadButton.West, GamepadButton.None, GamepadButton.LeftStickPress, GamepadButton.None]));
        Equal(GamepadButton.None, old[BindingAction.TaskView][0]);
        Equal(GamepadButton.Back, old[BindingAction.TaskView][1]);
        Equal(GamepadButton.None, old[BindingAction.VoiceTyping][0]);
        Equal(GamepadButton.None, old[BindingAction.ShowWindow][0]);
        var bad = Settings.FromJson("""{"Bindings":{"LeftClick":[3,3,null,500,1],"RightClick":[3,2]}}""").Bindings;
        True(bad[BindingAction.LeftClick].SequenceEqual([GamepadButton.West, GamepadButton.None, GamepadButton.None, GamepadButton.None]));
        Equal(GamepadButton.None, bad[BindingAction.RightClick][0]);
        Equal(GamepadButton.East, bad[BindingAction.RightClick][1]);
    }),
    ("叉键和自定义第四左键均短按释放单击、长按右键、按住拨杆拖动", () =>
    {
        var settings = new Settings();
        True(settings.Bindings.TryAssign(BindingAction.LeftClick, 3, GamepadButton.West));
        foreach (var key in new[] { GamepadButtons.South, GamepadButtons.West })
        {
            var (d, e) = Engine(settings);
            var held = State(buttons: key);
            e.Tick(held, [], 10, 0.008);
            Equal(0, d.Clicks.Count);
            e.Tick(default, [], 50, 0.008);
            Equal(false, d.Clicks.Single());
            e.Tick(held, [], 100, 0.008);
            e.Tick(held, [], 580, 0.008);
            Equal(true, d.Clicks[1]);
            e.Tick(held, [], 900, 0.008);
            e.Tick(default, [], 910, 0.008);
            e.Tick(held, [], 1000, 0.008);
            e.Tick(held with { Left = new(1, 0) }, [], 1100, 0.008);
            True(e.IsDragging && d.Cursor.X > 0);
            e.Tick(State(lt: 1, buttons: key), [], 1600, 0.008);
            e.Tick(State(lt: 1), [], 1700, 0.008);
            True(e.IsDragging);
            e.Tick(default, [], 1800, 0.008);
            True(!e.IsDragging);
            Equal(2, d.Clicks.Count);
            Equal(2, d.ButtonEvents.Count);
            Equal((false, true), d.ButtonEvents[0]); Equal((false, false), d.ButtonEvents[1]);
        }
    }),
    ("第四绑定可唤起窗口、开关吸附、独立右键及任务视图", () =>
    {
        var settings = new Settings();
        var b = settings.Bindings;
        True(b.TryAssign(BindingAction.ShowWindow, 3, GamepadButton.Back, replace: true));
        True(b.TryAssign(BindingAction.ToggleSnap, 3, GamepadButton.LeftStickPress));
        True(b.TryAssign(BindingAction.RightClick, 3, GamepadButton.RightStickPress));
        True(b.TryAssign(BindingAction.TaskView, 3, GamepadButton.West));
        var shortcut = new WindowShortcut(() => false);
        True(!shortcut.ShouldOpen(default, b[BindingAction.ShowWindow], false));
        True(shortcut.ShouldOpen(State(buttons: GamepadButtons.Back), b[BindingAction.ShowWindow], false));
        var (d, e) = Engine(settings);
        e.Tick(State(buttons: GamepadButtons.LeftStickPress), [], 10, 0.008);
        True(!settings.SnapEnabled);
        e.Tick(State(buttons: GamepadButtons.RightStickPress), [], 20, 0.008);
        Equal(true, d.Clicks.Single());
        e.Tick(State(buttons: GamepadButtons.West), [], 30, 0.008);
        Equal("任务视图", e.LastAction);
    }),
    ("View / Create 默认触发 Windows 语音输入，按住不重复，轮盘激活时也可用且迁移尊重旧绑定", () =>
    {
        var settings = new Settings();
        Equal(GamepadButton.Back, settings.Bindings[BindingAction.VoiceTyping][0]);
        var (d, e) = Engine(settings);
        e.Tick(State(buttons: GamepadButtons.Back), [], 10, 0.008);
        e.Tick(State(buttons: GamepadButtons.Back), [], 20, 0.008);
        Equal(1, d.VoiceTypings);
        Equal("语音输入", e.LastAction);
        e.Tick(default, [], 30, 0.008);
        e.Tick(State(buttons: GamepadButtons.Back), [], 40, 0.008);
        Equal(2, d.VoiceTypings);
        // Dragging ignores VoiceTyping and does not fire on release while still held.
        e.Tick(default, [], 50, 0.008);
        e.Tick(State(buttons: GamepadButtons.South), [], 60, 0.008);
        e.Tick(State(lx: 1, buttons: GamepadButtons.South), [], 70, 0.008);
        True(e.IsDragging);
        e.Tick(State(lx: 1, buttons: GamepadButtons.South | GamepadButtons.Back), [], 80, 0.008);
        e.Tick(State(buttons: GamepadButtons.Back), [], 90, 0.008);
        Equal(2, d.VoiceTypings);

        // Active text wheel passes Back through when bound to VoiceTyping, but blocks non-shortcut bindings.
        var wheelSettings = new Settings { WheelEnabled = true, WheelTutorialCompleted = true };
        var (wd, we) = Engine(wheelSettings);
        var keys = new List<TextKey>();
        var wheel = new TextWheel(keys.Add);
        var clock = 0;
        void TickWheel(ControllerState s = default) => we.Tick(wheel.Route("editor", s, wheelSettings), [], clock += 10, 0.01);
        TickWheel();
        TickWheel(State(buttons: GamepadButtons.Back));
        TickWheel(State(buttons: GamepadButtons.Back));
        TickWheel();
        TickWheel(State(buttons: GamepadButtons.Back));
        Equal(2, wd.VoiceTypings);
        Equal(0, keys.Count);
        True(wheelSettings.Bindings.TryAssign(BindingAction.NavigateBack, 0, GamepadButton.Back, replace: true));
        TickWheel();
        TickWheel(State(buttons: GamepadButtons.Back));
        Equal(2, wd.VoiceTypings);
        Equal(0, wd.Backs);

        // Migration: missing VoiceTyping gets Back if free, preserves Back if taken, and honors explicit unbinding.
        var migrated = Settings.FromJson("""{"Bindings":{"ShowWindow":[12,0,0,0]}}""").Bindings;
        Equal(GamepadButton.Back, migrated[BindingAction.VoiceTyping][0]);
        var taken = Settings.FromJson("""{"Bindings":{"ShowWindow":[11,0,0,0]}}""").Bindings;
        Equal(GamepadButton.Back, taken[BindingAction.ShowWindow][0]);
        Equal(GamepadButton.None, taken[BindingAction.VoiceTyping][0]);
        var unbound = Settings.FromJson("""{"Bindings":{"VoiceTyping":[0,0,0,0]}}""").Bindings;
        Equal(GamepadButton.None, unbound[BindingAction.VoiceTyping][0]);
    }),
    ("带标题的 WinUI 滑块上下左右吸附均落在轨道内", () =>
    {
        foreach (var scale in new[] { 1.0, 1.5, 2.0 })
        {
            var bounds = new Box(-600, 100, 350 * scale, 55 * scale);
            var slider = new Target("s", "Volume", bounds, 1, (int)Math.Ceiling(19 * scale));
            foreach (var from in new[] { new Vec(-800, 100), new Vec(500, 100), new Vec(-400, 0), new Vec(-400, 500) })
            {
                var hit = SnapSelector.LandingPoint(from, slider, [slider], scale);
                True(bounds.Contains(hit) && Math.Abs(hit.Y - (100 + 39 * scale)) <= 3 * scale);
            }
        }
    }),
    ("拖动绝对坐标在负原点、多屏和边缘像素上往返无误差", () =>
    {
        foreach (var (start, size) in new[] { (0, 1920), (-3840, 5760), (-1080, 2160), (0, 1366), (-9999, 32768) })
        {
            for (var i = 0; i < size; i++)
            {
                var absolute = PointerCoordinates.Absolute(start + i, start, size);
                Equal(i, (int)((long)absolute * size / 65536));
            }
            Equal(PointerCoordinates.Absolute(start, start, size), PointerCoordinates.Absolute(start - 2, start, size));
            Equal(PointerCoordinates.Absolute(start + size - 1, start, size), PointerCoordinates.Absolute(start + size, start, size));
        }
    }),
    ("拖动发送按下、连续移动、释放，普通移动不进入拖动通道", () =>
    {
        var (desktop, engine) = Engine(new Settings { CursorInertia = false, SnapEnabled = false });
        engine.Tick(State(lx: 1), [], 10, .01);
        True(desktop.Cursor.X > 0 && desktop.DragMoves == 0);
        for (int i = 0; i < 10; i++)
            engine.Tick(State(lx: 1, buttons: GamepadButtons.South), [], 20 + i * 10, .01);
        engine.Tick(State(buttons: GamepadButtons.South), [], 120, .01);
        engine.Tick(default, [], 130, .01);
        engine.Tick(State(lx: 1), [], 140, .01);
        Equal(10, desktop.DragMoves);
        True(desktop.ButtonEvents.SequenceEqual([(false, true), (false, false)]));
    }),
    ("按压扳机并拨动左摇杆执行左键拖动，期间不触发右键或吸附，松开释放", () =>
    {
        var (d, e) = Engine(new Settings { SnapRadius = 80, CursorSpeed = 1000, LongPressMs = 480 });
        Target[] targets = [T("nearby", 60, 0)];
        e.Tick(State(lt: 1), targets, 10, 0.016); Equal(0, d.ButtonEvents.Count);
        e.Tick(State(lx: 1, lt: 1), targets, 20, 0.02);
        True(e.IsDragging); Equal("拖动中", e.LastAction);
        Equal(1, d.ButtonEvents.Count); Equal((false, true), d.ButtonEvents[0]);
        True(d.Cursor.X > 0 && d.Cursor.X < 40); // Free move, did not snap to (60, 0)
        // Holding trigger past LongPressMs while dragging must not fire right click.
        e.Tick(State(lx: 1, lt: 1), targets, 700, 0.02);
        Equal(0, d.Clicks.Count);
        // Releasing trigger ends drag with MouseUp and no extra LeftClick.
        e.Tick(State(lx: 0, lt: 0), targets, 720, 0.02);
        True(!e.IsDragging); Equal(0, d.Clicks.Count);
        Equal(2, d.ButtonEvents.Count); Equal((false, false), d.ButtonEvents[1]);
    }),
    ("拖动过程中重置会自动释放左键防止卡死", () =>
    {
        var (d, e) = Engine();
        e.Tick(State(lx: 1, rt: 1), [], 10, 0.016);
        True(e.IsDragging); Equal((false, true), d.ButtonEvents.Single());
        e.Reset();
        True(!e.IsDragging); Equal(2, d.ButtonEvents.Count); Equal((false, false), d.ButtonEvents[1]);
    }),
    ("内置规则不写入用户列表，关闭旧开关也不扫描 Steam，手动完全关闭优先", () =>
    {
        var settings = Settings.FromJson("""{"SchemaVersion":2,"FilterSteam":false,"DisabledApps":["Example"]}""");
        True(settings.ScanDisabledApps.Count == 0 && settings.DisabledApps.Count == 1);
        foreach (var process in new[] { "steam", "steamwebhelper" })
        {
            var file = process.ToUpperInvariant() + ".EXE";
            Equal(AppFilterMode.SkipAppScan, AppFilterPolicy.Evaluate(file, null, settings));
            Equal(AppFilterMode.SkipAppScan, AppFilterPolicy.Evaluate(null, Path.Combine(AppContext.BaseDirectory, file), settings));
        }
        Equal(AppFilterMode.Normal, AppFilterPolicy.Evaluate("SteamVR", null, settings));
        settings.GameFolders.Add(@"D:\Steam");
        Equal(AppFilterMode.SkipAppScan, AppFilterPolicy.Evaluate("steam", @"D:\Steam\steam.exe", settings));
        Equal(AppFilterMode.Pause, AppFilterPolicy.Evaluate("Game", @"D:\Steam\steamapps\common\Game\Game.exe", settings));
        var saved = Settings.FromJson(JsonSerializer.Serialize(settings));
        Equal(AppFilterMode.SkipAppScan, AppFilterPolicy.Evaluate("steamwebhelper", null, saved));
        True(!JsonSerializer.Serialize(settings).Contains("FilterSteam"));
        Equal(AppFilterMode.Pause, AppFilterPolicy.Evaluate("Example", null, saved));
        saved.DisabledApps.Add("steam.exe");
        Equal(AppFilterMode.Pause, AppFilterPolicy.Evaluate("steam", null, saved));
    }),
    ("读取新版配置保留滚动速度，过滤器按实际匹配规则去重，手动和自动目录独立", () =>
    {
        var settings = Settings.FromJson("""
            {"SchemaVersion":5,"ScrollSpeed":9,
             "DisabledApps":["Editor.exe","editor","D:/Tools/Editor.exe"],
             "ScanDisabledApps":["EDITOR","d:\\tools\\editor.exe","Reader",null],
             "GameFolders":["D:/Games/","d:\\Games"],"DetectedGameFolders":["D:/Games"]}
            """);
        Near(9, settings.ScrollSpeed);
        True(settings.DisabledApps.SequenceEqual(["Editor.exe", "D:/Tools/Editor.exe"]));
        Equal("Reader", settings.ScanDisabledApps.Single());
        Equal("D:/Games/", settings.GameFolders.Single());
        Equal("D:/Games", settings.DetectedGameFolders!.Single());
        var rules = settings.DisabledApps;
        new SettingsViewModel(settings).CursorSpeed = 500;
        True(ReferenceEquals(rules, settings.DisabledApps));
    }),
    ("两级过滤支持进程、完整路径、跨组移动及移除，应用规则优先于目录", () =>
    {
        var settings = new Settings { GameFolders = [@"D:\Games"] };
        var model = new SettingsViewModel(settings);
        int changes = 0;
        model.SettingChanged += property => { if (property == "AppFilters") changes++; };
        model.SetAppFilter("   ", AppFilterMode.Pause);
        model.SetAppFilter(" Client.EXE ", AppFilterMode.SkipAppScan);
        Equal(AppFilterMode.SkipAppScan, AppFilterPolicy.Evaluate("client", @"D:\Games\Client.exe", settings));
        model.SetAppFilter("CLIENT", AppFilterMode.Pause);
        True(settings.ScanDisabledApps.Count == 0);
        Equal(AppFilterMode.Pause, AppFilterPolicy.Evaluate("Client.exe", null, settings));
        model.SetAppFilter("client.exe", AppFilterMode.Normal);
        Equal(AppFilterMode.Normal, AppFilterPolicy.Evaluate("client", null, settings));
        model.SetAppFilter("\"D:/Games/Editor.exe\"", AppFilterMode.Pause);
        model.SetAppFilter(@"d:\games\editor.exe", AppFilterMode.SkipAppScan);
        model.SetAppFilter(@"D:\Games\EDITOR.EXE", AppFilterMode.SkipAppScan);
        Equal(6, changes);
        var saved = Settings.FromJson(JsonSerializer.Serialize(settings));
        True(saved.DisabledApps.Count == 0 && saved.ScanDisabledApps.Count == 1);
        Equal(AppFilterMode.SkipAppScan, AppFilterPolicy.Evaluate("Editor", @"D:\Games\Editor.exe", saved));
        Equal(AppFilterMode.Normal, AppFilterPolicy.Evaluate("Editor", @"C:\Tools\Editor.exe", saved));
        Equal(AppFilterMode.Pause, AppFilterPolicy.Evaluate("Game", @"D:\Games\Game.exe", saved));
        saved.DisabledApps.Add("Editor");
        Equal(AppFilterMode.Pause, AppFilterPolicy.Evaluate("Editor", @"D:\Games\Editor.exe", saved));
    }),
    ("游戏目录只在首次识别或手动刷新时更新，空结果也保留，手动目录保持独立", () =>
    {
        var settings = Settings.FromJson("""{"SchemaVersion":2,"GameFolders":["D:/Manual"]}""");
        True(settings.DetectedGameFolders is null);
        settings.DetectedGameFolders = [];
        var saved = Settings.FromJson(JsonSerializer.Serialize(settings));
        True(saved.DetectedGameFolders is { Count: 0 });
        saved.DetectedGameFolders = [@"E:\Games"];
        var previous = saved.Copy();
        saved.DetectedGameFolders = [@"F:\NewGames"];
        saved = Settings.FromJson(JsonSerializer.Serialize(saved));
        Equal(AppFilterMode.Pause, AppFilterPolicy.Evaluate("a", @"E:\Games\a.exe", previous));
        Equal(AppFilterMode.Normal, AppFilterPolicy.Evaluate("a", @"E:\Games\a.exe", saved));
        Equal(AppFilterMode.Pause, AppFilterPolicy.Evaluate("b", @"F:\NewGames\b.exe", saved));
        saved.AutoDetectGameFolders = false;
        Equal(AppFilterMode.Normal, AppFilterPolicy.Evaluate("b", @"F:\NewGames\b.exe", saved));
        Equal(AppFilterMode.Pause, AppFilterPolicy.Evaluate("c", @"D:\Manual\c.exe", saved));
    }),
    ("Steam 可移动、点击、滚动和打开控制台，副屏游戏全屏时才暂停", () =>
    {
        var settings = new Settings();
        var game = false;
        var monitor = new AppFilterMonitor(_ => (AppFilterPolicy.Evaluate("steamwebhelper", null, settings), "steamwebhelper"),
            () => game ? "game" : null);
        monitor.Poll(1, 0);
        True(!monitor.Paused);
        var (desktop, engine) = Engine(settings);
        var shortcut = new WindowShortcut(() => game);
        var start = settings.Bindings[BindingAction.ShowWindow];
        shortcut.ShouldOpen(default, start, monitor.Paused);
        True(shortcut.ShouldOpen(State(buttons: GamepadButtons.Start), start, monitor.Paused));
        engine.Tick(State(lx: 1, ry: 1), [], 10, 0.016);
        engine.Tick(State(rt: 1), [], 20, 0.016);
        engine.Tick(default, [], 30, 0.016);
        True(desktop.Cursor.X > 0 && desktop.Vertical < 0 && !desktop.Clicks.Single());
        game = true;
        monitor.Poll(1, 120);
        Equal("game", monitor.BlockingApp);
        game = false;
        monitor.Poll(1, 240);
        True(!monitor.Paused);
    }),
    ("自定义 Steam 库无需重启即可匹配，遵守游戏目录开关和路径边界", () =>
    {
        var settings = new Settings { DetectedGameFolders = [] };
        const string game = "Z:/Custom/SteamApps/Common/MyGame/bin/MyGame.exe";
        Equal(AppFilterMode.Pause, AppFilterPolicy.Evaluate("MyGame", game, settings));
        Equal(AppFilterMode.Normal, AppFilterPolicy.Evaluate("MyGame", @"Z:\SteamApps\CommonTools\MyGame.exe", settings));
        Equal(AppFilterMode.Normal, AppFilterPolicy.Evaluate("MyGame", @"Z:\OtherSteamApps\Common\MyGame.exe", settings));
        settings.AutoDetectGameFolders = false;
        Equal(AppFilterMode.Normal, AppFilterPolicy.Evaluate("MyGame", game, settings));
    }),
    ("任务管理器名称精确匹配但不默认禁用吸附", () =>
    {
        Equal(AppFilterMode.Normal, AppFilterPolicy.Evaluate("Taskmgr", null, new Settings()));
        True(AppFilterPolicy.IsTaskManager("TASKMGR.exe"));
        True(!AppFilterPolicy.IsTaskManager("taskmgrhelper.exe"));
    }),
    ("白名单前台与副屏全屏任一命中就暂停，设置变更立即重新判断", () =>
    {
        var settings = new Settings { DisabledApps = ["launcher"] };
        string? fullscreen = null;
        var checks = 0;
        var filter = new AppFilterMonitor(hwnd =>
        {
            var name = hwnd == 1 ? "launcher" : "editor";
            return (AppFilterPolicy.Evaluate(name, null, settings), name);
        }, () => { checks++; return fullscreen; });
        filter.Poll(2, 0);
        True(!filter.Paused);
        fullscreen = "game";
        filter.Poll(2, 8);
        Equal(1, checks);
        filter.Poll(2, 120);
        Equal("game", filter.BlockingApp);
        Equal("editor", filter.ForegroundName);
        filter.Poll(1, 121);
        Equal("launcher", filter.BlockingApp);
        filter.Poll(2, 122);
        Equal("game", filter.BlockingApp);
        fullscreen = null;
        filter.Poll(2, 250);
        True(!filter.Paused);
        filter.Poll(1, 251);
        True(filter.Paused);
        settings.DisabledApps.Clear();
        filter.Invalidate();
        filter.Poll(1, 252);
        True(!filter.Paused);
    }),
    ("暂停释放拖拽，禁止鼠标、滚动、快捷键与目标查询，恢复后等待回中", () =>
    {
        var settings = new Settings();
        var (desktop, engine) = Engine(settings);
        engine.Tick(State(lx: 1, rt: 1), [], 10, 0.016);
        True(engine.IsDragging);
        var position = desktop.Cursor;
        engine.Reset(paused: true);
        True(!engine.IsDragging && !engine.SnapVisual.Active);
        var input = State(lx: 1, ry: 1, rt: 1, lb: true, buttons: GamepadButtons.East | GamepadButtons.North);
        IReadOnlyList<Target> Unexpected(Vec origin, double radius) => throw new Exception("Unexpected query");
        engine.Tick(default, Unexpected, 20, 0.016);
        engine.Tick(input, Unexpected, 30, 0.016);
        engine.Tick(new ControllerState { DPad = new(1, 0) }, Unexpected, 40, 0.016);
        engine.Tick(default, Unexpected, 50, 0.016);
        engine.Reset(paused: false);
        engine.Tick(input, Unexpected, 60, 0.016);
        engine.Tick(default, Unexpected, 70, 0.016);
        True(desktop.ButtonEvents.SequenceEqual([(false, true), (false, false)]));
        True(desktop.Cursor == position && desktop.Clicks.Count == 0 && desktop.TaskViews == 0);
        True(desktop.Vertical == 0 && desktop.Horizontal == 0 && settings.SnapEnabled);
        engine.Tick(State(lx: 1, buttons: GamepadButtons.East), [], 80, 0.016);
        True(desktop.Cursor.X > position.X && desktop.Backs == 1);
    }),
    ("前台切换取消滑行，从过滤窗口返回时十字键须先回中", () =>
    {
        var (desktop, engine) = Engine();
        var right = new ControllerState { DPad = new(1, 0) };
        Target[] targets = [T("button", 90, 0)];
        engine.Tick(right, targets, 8, 0.008);
        True(engine.SnapVisual.Active);
        engine.ForegroundChanged();
        var stopped = desktop.Cursor;
        engine.Reset(paused: true);
        engine.Tick(right, targets, 16, 0.008);
        True(!engine.SnapVisual.Active && desktop.Cursor == stopped);
        engine.Reset(paused: false);
        engine.Tick(right, targets, 24, 0.008);
        True(!engine.SnapVisual.Active && desktop.Cursor == stopped);
        engine.Tick(default, targets, 32, 0.008);
        engine.Tick(right, targets, 40, 0.008);
        True(engine.SnapVisual.Active && desktop.Cursor.X > stopped.X);
    }),
    ("按进程、可执行文件、手动与自动识别的游戏目录匹配白名单", () =>
    {
        var settings = new Settings
        {
            DisabledApps = ["notepad.exe", @"D:\Tools\CustomApp.exe"],
            GameFolders = [@"E:\MyGames"],
            AutoDetectGameFolders = true
        };
        settings.DetectedGameFolders = [@"D:\SteamLibrary\steamapps\common"];
        Equal(AppFilterMode.Pause, AppFilterPolicy.Evaluate("Notepad", @"C:\Windows\System32\notepad.exe", settings));
        Equal(AppFilterMode.Pause, AppFilterPolicy.Evaluate("CustomApp", @"d:\tools\customapp.exe", settings));
        Equal(AppFilterMode.Pause, AppFilterPolicy.Evaluate("Game", @"E:\MyGames\ActionRPG\bin\Game.exe", settings));
        Equal(AppFilterMode.Pause, AppFilterPolicy.Evaluate("Game", @"D:\SteamLibrary\steamapps\common\Hades\Hades.exe", settings));
        // Prefix boundary check: E:\MyGamesTools must NOT match E:\MyGames!
        Equal(AppFilterMode.Normal, AppFilterPolicy.Evaluate("Tool", @"E:\MyGamesTools\Tool.exe", settings));
        settings.AutoDetectGameFolders = false;
        Equal(AppFilterMode.Normal, AppFilterPolicy.Evaluate("Game", @"D:\SteamLibrary\steamapps\common\Hades\Hades.exe", settings));
    }),
    ("仅在可吸附时查询，滑行停留跳过，反向与重新拨动立即查询", () =>
    {
        var (d, e) = Engine();
        var queries = new List<Vec>();
        IReadOnlyList<Target> Query(Vec origin, double radius)
        {
            queries.Add(origin);
            Near(80, radius);
            return [T("first", 80, 0), T("second", 160, 0)];
        }
        e.Tick(State(lx: 1), Query, 10, 0.008);
        e.Tick(State(lx: 1), Query, 20, 0.008);
        e.Tick(default, Query, 30, 0.008);
        Equal(1, queries.Count);
        e.Tick(State(lx: 1), Query, 40, 0.008);
        Equal(2, queries.Count); Near(80, queries[1].X);
        e.Tick(State(lx: 1), Query, 200, 0.008);
        e.Tick(State(lx: 1), Query, 210, 0.008);
        Equal(2, queries.Count); Near(160, d.Cursor.X);
        e.Tick(State(lx: -1), Query, 220, 0.008);
        Equal(3, queries.Count);
        e.Tick(State(lx: 1, lt: 1), Query, 230, 0.008);
        True(e.IsDragging); Equal(3, queries.Count);
    }),
    ("HID 批量包取最后一份有效报告并拒绝截断和异常长度", () =>
    {
        byte[] packet = [10, 0, 0, 0, 3, 0, 0, 0,
            1, 128, 128, 128, 128, 0, 0, 0, 0, 0,
            1, 255, 128, 128, 128, 0, 0, 0, 255, 0,
            0, 128, 128, 128, 128, 0, 0, 0, 0, 0];
        True(DualSenseReport.TryParseHidPacket(packet, out var state));
        Near(1, state.Left.X); Near(1, state.LeftTrigger);
        True(!DualSenseReport.TryParseHidPacket(packet.AsSpan(0, packet.Length - 1), out _));
        packet[7] = 127;
        True(!DualSenseReport.TryParseHidPacket(packet, out _));
        packet[0] = 0;
        True(!DualSenseReport.TryParseHidPacket(packet, out _));
    }),
    ("运行时设置与编辑列表及键位互相隔离", () =>
    {
        var source = new Settings { DisabledApps = ["A"], GameFolders = ["B"], ScanDisabledApps = ["C"], DetectedGameFolders = ["D"] };
        var copy = source.Copy();
        source.DisabledApps.Clear(); source.GameFolders.Clear(); source.ScanDisabledApps.Clear(); source.DetectedGameFolders.Clear();
        source.Bindings.TryAssign(BindingAction.NavigateBack, 0, GamepadButton.None);
        Equal("A", copy.DisabledApps.Single()); Equal("B", copy.GameFolders.Single());
        Equal("C", copy.ScanDisabledApps.Single()); Equal("D", copy.DetectedGameFolders!.Single());
        Equal(GamepadButton.East, copy.Bindings[BindingAction.NavigateBack][0]);
        var (desktop, engine) = Engine(source);
        engine.ApplySettings(copy);
        engine.Tick(State(buttons: GamepadButtons.East), [], 10, 0.008);
        Equal(1, desktop.Backs);
    }),
    ("滚动刷新保留首尾并限制连续请求", () =>
    {
        var gate = new ScrollRefreshGate();
        True(gate.Poll(0, true));
        for (var ms = 8; ms < 240; ms += 8) True(!gate.Poll(ms, true));
        True(gate.Poll(240, true)); True(!gate.Poll(319, false)); True(gate.Poll(320, false));
        True(!gate.Poll(400, false)); True(gate.Poll(410, true));
    }),
    ("无效配置归一化", () =>
    {
        var s = new Settings { DeadZone = 1, SnapRadius = -1, CursorSpeed = double.NaN, PreferredController = "bad", Language = "bad" };
        s.Clamp();
        Near(0.45, s.DeadZone); Near(20, s.SnapRadius); Near(1050, s.CursorSpeed); Equal("Auto", s.PreferredController); Equal("Auto", s.Language);
    }),
    ("五种语言表键值完整且格式占位符一致", () =>
    {
        var baseline = L.TableOf(L.ZhCn);
        True(baseline.Count > 100);
        foreach (var lang in L.SupportedLanguages)
        {
            var table = L.TableOf(lang);
            Equal(baseline.Count, table.Count);
            foreach (var (key, zhValue) in baseline)
            {
                True(table.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value));
                for (var i = 0; i < 3; i++)
                {
                    var token = "{" + i;
                    Equal(zhValue.Contains(token, StringComparison.Ordinal), value!.Contains(token, StringComparison.Ordinal));
                }
            }
        }
    }),
    ("语言自动解析与运行时切换立即生效", () =>
    {
        Equal(L.ZhCn, L.Resolve(L.Auto, new CultureInfo("zh-CN")));
        Equal(L.ZhTw, L.Resolve(L.Auto, new CultureInfo("zh-TW")));
        Equal(L.ZhTw, L.Resolve(L.Auto, new CultureInfo("zh-HK")));
        Equal(L.JaJp, L.Resolve(L.Auto, new CultureInfo("ja-JP")));
        Equal(L.KoKr, L.Resolve(L.Auto, new CultureInfo("ko-KR")));
        Equal(L.EnUs, L.Resolve(L.Auto, new CultureInfo("en-US")));
        Equal(L.EnUs, L.Resolve(L.Auto, new CultureInfo("de-DE")));
        var settings = new Settings();
        var model = new SettingsViewModel(settings);
        Equal(0, model.LanguageIndex);
        model.LanguageIndex = Array.IndexOf(L.LanguageOptions, L.EnUs);
        Equal(L.EnUs, settings.Language);
        L.SetLanguage(settings.Language);
        Equal("Free move", L.Get("ActionFreeMove"));
        Equal("Unbound", SettingsViewModel.LabelOf(GamepadButton.None));
        L.SetLanguage(L.JaJp);
        Equal("自由移動", L.Get("ActionFreeMove"));
        L.SetLanguage(L.KoKr);
        Equal("자유 이동", L.Get("ActionFreeMove"));
        L.SetLanguage(L.ZhTw);
        Equal("自由移動", L.Get("ActionFreeMove"));
        L.SetLanguage(L.ZhCn);
        Equal("自由移动", L.Get("ActionFreeMove"));
    })
};

var failed = 0;
foreach (var (name, run) in tests)
{
    try { run(); Console.WriteLine("PASS " + name); }
    catch (Exception ex) { failed++; Console.WriteLine("FAIL " + name + " · " + ex.Message); }
}
Console.WriteLine($"{tests.Length - failed}/{tests.Length} tests passed.");
return failed == 0 ? 0 : 1;

static Target T(string name, double x, double y) => new(name, name, new Box(x - 10, y - 10, 20, 20), 0);
static Vec PadLanding(Target[] targets, Settings? settings = null, Vec? direction = null, Func<Vec, nint>? rootAt = null)
{
    var desktop = new FakeDesktop();
    var engine = new InputEngine(desktop, settings ?? new(), rootAt);
    engine.Tick(default, [], 0, 0.008);
    engine.Tick(new ControllerState { DPad = direction ?? new Vec(1, 0) }, targets, 10, 0.008);
    engine.Tick(default, [], 210, 0.008);
    return desktop.Cursor;
}
static TestNode? NextNode(TestNode node)
{
    if (node.Parent is null) return null;
    var index = node.Parent.Children.IndexOf(node) + 1;
    return index < node.Parent.Children.Count ? node.Parent.Children[index] : null;
}
static ControllerState State(double lx = 0, double ly = 0, double rx = 0, double ry = 0, double lt = 0, double rt = 0, bool lb = false, bool rb = false, GamepadButtons buttons = GamepadButtons.None) =>
    new(new(lx, ly), new(rx, ry), lt, rt, buttons | (lb ? GamepadButtons.LeftShoulder : 0) | (rb ? GamepadButtons.RightShoulder : 0));
static (FakeDesktop, InputEngine) Engine(Settings? settings = null)
{
    var d = new FakeDesktop(); var e = new InputEngine(d, settings ?? new()); e.Tick(default, [], 0, 0.016); return (d, e);
}
static void Equal(object? expected, object? actual) { if (!Equals(expected, actual)) throw new Exception($"Expected {expected ?? "null"}, got {actual ?? "null"}"); }
static void Near(double expected, double actual) { if (Math.Abs(expected - actual) > 0.00001) throw new Exception($"Expected {expected}, got {actual}"); }
static void True(bool value) { if (!value) throw new Exception("Condition is false"); }

sealed class FakeDesktop : IDesktopInput
{
    public Vec Cursor { get; private set; }
    public List<bool> Clicks { get; } = [];
    public List<(bool Right, bool Down)> ButtonEvents { get; } = [];
    public int Vertical, Horizontal, TaskViews, VoiceTypings, Backs;
    public void NavigateBack() => Backs++;
    public int DragMoves { get; private set; }
    public void DragTo(Vec position)
    {
        if (ButtonEvents.Last() != (false, true)) throw new Exception("Drag without left button down");
        DragMoves++;
        Cursor = position;
    }
    public void Move(Vec position) => Cursor = position;
    public void Click(bool right) => Clicks.Add(right);
    public void MouseButton(bool right, bool down) => ButtonEvents.Add((right, down));
    public void Scroll(int vertical, int horizontal) { Vertical += vertical; Horizontal += horizontal; }
    public void TaskView() => TaskViews++;
    public void VoiceTyping() => VoiceTypings++;
}

sealed class TestNode(int id)
{
    public int Id { get; } = id;
    public TestNode? Parent;
    public List<TestNode> Children { get; } = [];
    public void Add(TestNode child) { child.Parent = this; Children.Add(child); }
}
