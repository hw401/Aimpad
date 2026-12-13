using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.Json;
using System.Threading.Tasks;
using MagicJoystick.Core;
using MagicJoystick.Scanning;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics;
using Windows.Graphics.Imaging;
using Forms = System.Windows.Forms;

namespace MagicJoystick.App;

public sealed partial class MainWindow : Window
{
    private static readonly JsonSerializerOptions IndentedJson = new() { WriteIndented = true };

    private readonly Settings settings;
    private readonly SettingsViewModel model;
    private readonly DesktopInput desktop = new();
    private readonly InputEngine engine;
    private readonly TargetScanner scanner;
    private readonly DispatcherQueueTimer timer, saveTimer;
    private DispatcherQueueTimer? finishTimer;
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private readonly bool smokeTest;
    private readonly nint handle;
    private readonly WindowMessageSink messages;
    private readonly List<string> startupWarnings = new();
    private Controllers? controllers;
    private SnapRingOverlay? snapRing;
    private Forms.NotifyIcon? tray;
    private bool ready, enabled = true, hotkeyRegistered, closed;
    private int hotkeyError;
    private double lastTick, lastUi;
    private string controllerId = "";
    private readonly string settingsPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MagicJoystick", "settings.json");
    private string? saveWarning;

    private double WindowScale => Math.Max(96, Native.GetDpiForWindow(handle)) / 96.0;

    internal MainWindow(bool smokeTest)
    {
        this.smokeTest = smokeTest;
        SmokeTrace("Constructing window");
        settings = LoadSettings();
        model = new SettingsViewModel(settings);
        engine = new InputEngine(desktop, settings);
        InitializeComponent();
        SmokeTrace("XAML initialized");
        var appVersion = typeof(MainWindow).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(appVersion)) AboutTitle.Text = "MagicJoystick v" + appVersion;
        Root.DataContext = model;
        handle = WinRT.Interop.WindowNative.GetWindowHandle(this);
        messages = new WindowMessageSink(handle, WindowMessage);
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(TitleBarArea);
        if (MicaController.IsSupported()) SystemBackdrop = new MicaBackdrop();
        else Root.Background = (Brush)Application.Current.Resources["ApplicationPageBackgroundThemeBrush"];
        ResizeAndCenter();
        scanner = new TargetScanner();
        SmokeTrace("Scanner started");
        desktop.Changed = () => scanner.RequestRefresh(ScanRefreshReason.Input);
        timer = DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(8);
        timer.Tick += Tick;
        saveTimer = DispatcherQueue.CreateTimer();
        saveTimer.Interval = TimeSpan.FromMilliseconds(700);
        saveTimer.IsRepeating = false;
        saveTimer.Tick += (_, _) => SaveSettings();
        model.SettingChanged += SettingChanged;
        Closed += OnClosed;
        ready = true;
        Navigation.SelectedItem = OverviewItem;
        InitializeNative();
        SmokeTrace("Native initialization finished");
    }

    private void ResizeAndCenter()
    {
        var scale = WindowScale;
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        var width = Math.Min((int)(1080 * scale), area.Width);
        var height = Math.Min((int)(880 * scale), area.Height);
        AppWindow.Resize(new SizeInt32(width, height));
        AppWindow.Move(new PointInt32(area.X + (area.Width - width) / 2, area.Y + (area.Height - height) / 2));
    }

    private Settings LoadSettings()
    {
        try
        {
            var result = File.Exists(settingsPath) ? JsonSerializer.Deserialize<Settings>(File.ReadAllText(settingsPath)) ?? new Settings() : new Settings();
            result.Clamp(); return result;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        { startupWarnings.Add("设置读取失败，已采用默认值：" + ex.Message); return new Settings(); }
    }

    private void InitializeNative()
    {
        try { controllers = new Controllers(handle); }
        catch (Win32Exception ex) { startupWarnings.Add(ex.Message); }
        hotkeyRegistered = Native.RegisterHotKey(handle, 1, Native.ModNoRepeat, Native.VkF8);
        hotkeyError = hotkeyRegistered ? 0 : Marshal.GetLastWin32Error();
        if (!hotkeyRegistered) startupWarnings.Add($"F8 全局快捷键注册失败（错误码 {hotkeyError}），可用窗口或托盘菜单暂停。");
        if (!smokeTest)
        {
            snapRing = new SnapRingOverlay();
            tray = new Forms.NotifyIcon { Text = "MagicJoystick · 导航已启用", Icon = System.Drawing.SystemIcons.Application, Visible = true };
            var menu = new Forms.ContextMenuStrip();
            // WinForms tray callbacks are explicitly dispatched to the WinUI thread.
            menu.Items.Add("打开设置", null, (_, _) => DispatcherQueue.TryEnqueue(RestoreWindow));
            menu.Items.Add("暂停 / 恢复 (F8)", null, (_, _) => DispatcherQueue.TryEnqueue(Toggle));
            menu.Items.Add(new Forms.ToolStripSeparator());
            menu.Items.Add("退出", null, (_, _) => DispatcherQueue.TryEnqueue(Close));
            tray.ContextMenuStrip = menu;
            tray.DoubleClick += (_, _) => DispatcherQueue.TryEnqueue(RestoreWindow);
        }
        else
        {
            Toggle();
            finishTimer = DispatcherQueue.CreateTimer();
            finishTimer.Interval = TimeSpan.FromSeconds(3);
            finishTimer.IsRepeating = false;
            finishTimer.Tick += (_, _) => FinishSmokeTest();
            finishTimer.Start();
        }
        timer.Start();
    }

    private bool WindowMessage(int message, nint wParam, nint lParam)
    {
        if (message == Native.WmInput) controllers?.ReadRaw(lParam);
        if (message == Native.WmInputDeviceChange) controllers?.DeviceChanged(lParam, wParam == 2);
        if (message == Native.WmHotkey && wParam == 1) { Toggle(); return true; }
        if (message == Native.WmSize && wParam == 1 && !smokeTest) DispatcherQueue.TryEnqueue(() => AppWindow.Hide());
        if (message == Native.WmGetMinMaxInfo)
        {
            var info = Marshal.PtrToStructure<Native.MinMaxInfo>(lParam);
            var scale = WindowScale;
            info.MinTrackSize = new NativeWindows.Point { X = (int)(760 * scale), Y = (int)(580 * scale) };
            Marshal.StructureToPtr(info, lParam, false);
            return true;
        }
        // WM_INPUT reaches WinUI/DefWindowProc for foreground raw-input cleanup.
        return false;
    }

    private void Tick(DispatcherQueueTimer sender, object args)
    {
        var now = clock.Elapsed.TotalMilliseconds;
        var dt = (now - lastTick) / 1000;
        lastTick = now;
        var connected = false;
        var state = default(ControllerState);
        var id = "";
        var name = "手柄输入未初始化";
        if (controllers is not null) connected = controllers.Poll(settings.PreferredController, out state, out id, out name);
        if (id != controllerId) { engine.Reset(); controllerId = id; }
        var foreground = NativeWindows.GetForegroundWindow();
        scanner.NotifyForegroundWindow(foreground);
        var snapshot = scanner.Snapshot;
        var scanNow = Environment.TickCount64;
        if (enabled && connected && !smokeTest)
        {
            var searching = settings.SnapEnabled && state.Left.Length > settings.DeadZone;
            var needsDpi = searching || engine.SnapVisual.Active;
            var origin = needsDpi ? desktop.Cursor : default;
            var dpiScale = needsDpi ? Native.DpiScaleAt(origin) : 1.0;
            var effectiveRadius = settings.SnapRadius * dpiScale;
            var targets = searching ? snapshot.UsableTargets(foreground, scanNow).Where(t => t.Bounds.EdgeDistance(origin) <= effectiveRadius &&
                NativeWindows.RootAt(t.Bounds.Center) == t.Window).ToArray() : Array.Empty<Target>();
            engine.Tick(state, targets, now, dt, dpiScale);
            snapRing?.Update(engine.SnapVisual, dpiScale);
        }
        else
        {
            snapRing?.Hide();
        }
        if (now - lastUi < 150) return;
        lastUi = now;
        ControllerStatus.Text = name;
        ActionStatus.Text = !enabled ? "导航已暂停" : !connected ? "连接手柄，开始桌面导航" : engine.LastAction;
        ScanStatus.Text = snapshot.Status;
        var warning = desktop.Error ?? saveWarning ?? (startupWarnings.Count > 0 ? string.Join(" ", startupWarnings) : null);
        WarningBar.Message = warning ?? "";
        WarningBar.IsOpen = !string.IsNullOrEmpty(warning);
    }

    private void Toggle()
    {
        if (closed) return;
        enabled = !enabled;
        engine.Reset();
        snapRing?.Hide();
        scanner.RequestRefresh(ScanRefreshReason.Explicit);
        ToggleButton.Content = enabled ? "暂停导航" : "恢复导航";
        RunStatus.Text = enabled ? "● 导航已启用" : "● 导航已暂停";
        RunStatus.Opacity = enabled ? 1 : 0.65;
        if (tray is not null) tray.Text = enabled ? "MagicJoystick · 导航已启用" : "MagicJoystick · 导航已暂停";
    }

    private void ToggleClick(object sender, RoutedEventArgs e) => Toggle();

    private void LocalPauseInvoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        // If registration failed, the accelerator still works while our own window has focus.
        if (!hotkeyRegistered) Toggle();
        args.Handled = true;
    }

    private void TrayClick(object sender, RoutedEventArgs e) => AppWindow.Hide();

    private void RestoreWindow()
    {
        if (closed) return;
        if (AppWindow.Presenter is OverlappedPresenter presenter && presenter.State == OverlappedPresenterState.Minimized) presenter.Restore();
        AppWindow.Show(); Activate();
    }

    private void NavigationChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (!ready || args.SelectedItem is not NavigationViewItem item) return;
        var page = item.Tag as string;
        OverviewPanel.Visibility = page == "Overview" ? Visibility.Visible : Visibility.Collapsed;
        SettingsPanel.Visibility = page == "Settings" ? Visibility.Visible : Visibility.Collapsed;
        HelpPanel.Visibility = page == "Help" ? Visibility.Visible : Visibility.Collapsed;
        PageTitle.Text = page switch { "Settings" => "导航设置", "Help" => "手柄与帮助", _ => "桌面导航" };
        PageScroll.ChangeView(null, 0, null, true);
        scanner.RequestRefresh(ScanRefreshReason.Explicit);
    }

    private void SettingChanged(string property)
    {
        if (property == nameof(SettingsViewModel.ControllerIndex)) { engine.Reset(); controllerId = ""; }
        if (!ready || smokeTest) return;
        SaveStatus.Text = "等待保存…";
        saveTimer.Stop(); saveTimer.Start();
    }

    private void SaveSettings()
    {
        saveTimer.Stop();
        if (smokeTest) return;
        try
        {
            settings.Clamp();
            Directory.CreateDirectory(Path.GetDirectoryName(settingsPath)!);
            var temporary = settingsPath + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(settings, IndentedJson));
            File.Move(temporary, settingsPath, true);
            saveWarning = null;
            SaveStatus.Text = "设置已保存";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { SaveStatus.Text = "保存失败"; saveWarning = ex.Message; }
    }

    private void OnClosed(object sender, WindowEventArgs args)
    {
        closed = true;
        timer.Stop(); finishTimer?.Stop();
        if (saveTimer.IsRunning) SaveSettings();
        saveTimer.Stop();
        model.SettingChanged -= SettingChanged;
        desktop.Changed = null;
        tray?.ContextMenuStrip?.Dispose();
        tray?.Dispose();
        if (hotkeyRegistered) Native.UnregisterHotKey(handle, 1);
        controllers?.Dispose(); snapRing?.Dispose(); messages.Dispose(); scanner.Dispose();
    }

    private static async Task<bool> WaitUntilAsync(Func<bool> condition, int timeoutMs, int pollMs = 40)
    {
        var timer = Stopwatch.StartNew();
        while (!condition() && timer.ElapsedMilliseconds < timeoutMs) await Task.Delay(pollMs);
        return condition();
    }

    private async Task SaveScreenshot(string name)
    {
        // RenderTargetBitmap does not include the compositor's Mica surface. Use an opaque
        // theme background for the diagnostic PNG so transparent areas remain readable.
        var previous = Root.Background;
        try
        {
            Root.Background = (Brush)Application.Current.Resources["ApplicationPageBackgroundThemeBrush"];
            var image = new RenderTargetBitmap();
            await image.RenderAsync(Root);
            var pixels = await image.GetPixelsAsync();
            using var stream = File.Create(Path.Combine(AppContext.BaseDirectory, name));
            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream.AsRandomAccessStream());
            encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
                (uint)image.PixelWidth, (uint)image.PixelHeight, 96, 96, pixels.ToArray());
            await encoder.FlushAsync();
        }
        finally { Root.Background = previous; }
    }

    private async void FinishSmokeTest()
    {
        SmokeTrace("Smoke timer fired");
        var path = Path.Combine(AppContext.BaseDirectory, "smoke-test.json");
        try
        {
            AppWindow.Hide();
            var hidden = !NativeWindows.IsWindowVisible(handle);
            await Task.Delay(180);
            RestoreWindow();
            await Task.Delay(180);
            var windowRestored = hidden && NativeWindows.IsWindowVisible(handle);
            SmokeTrace("Window restored");
            var ownTargets = await Task.Run(() => TargetScanner.InspectWindow(handle)).WaitAsync(TimeSpan.FromSeconds(5));
            await SaveScreenshot("smoke-test.png");
            Navigation.SelectedItem = SettingsItem;
            await Task.Delay(180);
            var settingsTargets = await Task.Run(() => TargetScanner.InspectWindow(handle)).WaitAsync(TimeSpan.FromSeconds(5));
            var radius = settings.SnapRadius;
            RadiusSlider.Value = radius >= 390 ? radius - 10 : radius + 10;
            await Task.Delay(100);
            var sliderBound = Math.Abs(settings.SnapRadius - RadiusSlider.Value) < 0.01 && settings.SnapRadius != radius;
            RadiusSlider.Value = radius;
            var snap = settings.SnapEnabled;
            SnapSwitch.IsOn = !snap;
            var switchBound = settings.SnapEnabled == !snap;
            SnapSwitch.IsOn = snap;
            await Task.Delay(250);
            await SaveScreenshot("smoke-settings.png");
            Navigation.SelectedItem = HelpItem;
            await Task.Delay(180);
            var controller = ControllerChoice.SelectedIndex;
            ControllerChoice.SelectedIndex = controller == 1 ? 2 : 1;
            var controllerBound = model.ControllerIndex == ControllerChoice.SelectedIndex;
            ControllerChoice.SelectedIndex = controller;
            await SaveScreenshot("smoke-help.png");
            SmokeTrace("Pages verified");
            var before = enabled;
            Native.SendMessage(handle, Native.WmHotkey, 1, 0);
            var hotkeyDispatched = enabled != before;
            Native.SendMessage(handle, Native.WmHotkey, 1, 0);
            Navigation.SelectedItem = OverviewItem;
            var scannerEvents = await VerifyScannerEvents();
            SmokeTrace("Scanner events verified");
            var scannerLifecycle = await VerifyScannerLifecycle();
            SmokeTrace("Scanner lifetime isolation verified");
            var report = new
            {
                UiFramework = typeof(Window).FullName,
                WindowHandle = $"0x{handle:X}",
                WindowsAppSdk = "2.5.1",
                RawInputRegistered = controllers is not null,
                HotkeyRegistered = hotkeyRegistered,
                HotkeyError = hotkeyError,
                HotkeyDispatched = hotkeyDispatched,
                WindowRestored = windowRestored,
                NativeInputSize = Marshal.SizeOf<Native.Input>(),
                CursorAvailable = Native.GetCursorPos(out _),
                SliderBinding = sliderBound,
                ToggleBinding = switchBound,
                ControllerBinding = controllerBound,
                SettingsRestored = Math.Abs(settings.SnapRadius - radius) < 0.01 && settings.SnapEnabled == snap,
                OverviewTargets = ownTargets.Length,
                SettingsTargets = settingsTargets.Length,
                TargetsFound = scanner.Snapshot.Targets.Length,
                ScannerEvents = scannerEvents,
                ScannerLifecycle = scannerLifecycle,
                ScannerDiagnostics = scanner.Diagnostics,
                ScanRoots = scanner.Snapshot.Roots.Select(root => new
                {
                    Scope = root.Root.Scope.ToString(), Handle = $"0x{root.Root.Handle:X}",
                    root.Complete, root.Visited, root.PendingDepth, Count = root.Targets.Length,
                    root.NodeRetries, root.SkippedNodes, root.SkippedBranches, root.UndefinedTargets, root.Failure,
                    root.FailureKind, root.FailureOperation, root.FailurePhase,
                    root.EventsSubscribed, root.RejectedType, root.RejectedVisibility, root.RejectedHit, root.Errors
                }).ToArray(),
                ScanStatus = scanner.Snapshot.Status,
                Controllers = ControllerStatus.Text,
                InjectedInput = false
            };
            File.WriteAllText(path, JsonSerializer.Serialize(report, IndentedJson));
            if (!report.RawInputRegistered || !report.CursorAvailable || !sliderBound || !switchBound || !controllerBound ||
                !hotkeyDispatched || !windowRestored || (!scannerEvents.Passed && scannerEvents.SkippedReason is null) || !scannerLifecycle.Passed || !report.SettingsRestored || ownTargets.Length < 3 || settingsTargets.Length < 3 || report.NativeInputSize != 40)
                Environment.ExitCode = 1;
        }
        catch (Exception ex) { File.WriteAllText(path, ex.ToString()); Environment.ExitCode = 1; }
        Close();
    }

    private void SmokeTrace(string text)
    {
        if (smokeTest) File.AppendAllText(Path.Combine(AppContext.BaseDirectory, "smoke-trace.log"), text + Environment.NewLine);
    }

    private sealed record ScannerEventCheck(bool Structure, bool Property, bool Focus, bool ProbeExposed, bool ProbeDiscovered, bool Passed, string? SkippedReason = null);
    private sealed record ScannerLifecycleCheck(bool Opened, bool Closed, bool ShellRefreshedOnOpen,
        bool ShellRefreshedOnClose, bool FocusAndTaskViewRequestsLeaveShellUnchanged, bool Passed);

    private async Task<ScannerLifecycleCheck> VerifyScannerLifecycle()
    {
        await WaitUntilAsync(() => scanner.Diagnostics.LifecycleHookRegistered && scanner.Diagnostics.DesktopScanPasses > 0 && scanner.Diagnostics.TaskbarScanPasses > 0, 5000);
        var before = scanner.Diagnostics;
        var probe = new Window { Title = "MagicJoystick lifecycle probe", Content = new TextBlock { Text = "Scanner lifecycle check" } };
        bool opened, refreshedOpen;
        try
        {
            probe.Activate();
            opened = await WaitUntilAsync(() => scanner.Diagnostics.WindowLifecycleEvents > before.WindowLifecycleEvents, 5000);
            refreshedOpen = await WaitUntilAsync(() => scanner.Diagnostics.DesktopScanPasses > before.DesktopScanPasses &&
                scanner.Diagnostics.TaskbarScanPasses > before.TaskbarScanPasses, 5000);
            // Finish the launch follow-up before measuring the close operation.
            await Task.Delay(750);
            before = scanner.Diagnostics;
        }
        finally { probe.Close(); }
        var closed = await WaitUntilAsync(() => scanner.Diagnostics.WindowLifecycleEvents > before.WindowLifecycleEvents, 5000);
        var refreshedClose = await WaitUntilAsync(() => scanner.Diagnostics.DesktopScanPasses > before.DesktopScanPasses &&
            scanner.Diagnostics.TaskbarScanPasses > before.TaskbarScanPasses, 5000);
        RestoreWindow();
        await Task.Delay(1000);
        before = scanner.Diagnostics;
        scanner.RequestRefresh(ScanRefreshReason.Focus | ScanRefreshReason.Foreground | ScanRefreshReason.Input | ScanRefreshReason.Explicit);
        await Task.Delay(2800); // Longer than the old 1800 ms Shell polling and 2500 ms cache lifetime.
        var after = scanner.Diagnostics;
        var unchanged = after.DesktopScanPasses == before.DesktopScanPasses && after.TaskbarScanPasses == before.TaskbarScanPasses;
        return new(opened, closed, refreshedOpen, refreshedClose, unchanged, opened && closed && refreshedOpen && refreshedClose && unchanged);
    }

    private async Task<ScannerEventCheck> VerifyScannerEvents()
    {
        RestoreWindow();
        Native.SetForegroundWindow(handle);
        if (!await WaitUntilAsync(() => NativeWindows.GetForegroundWindow() == handle, 4000, 50))
            return new(false, false, false, false, false, false, "Windows 未允许测试窗口获得前台焦点；未执行依赖前台的事件检查。");
        scanner.NotifyForegroundWindow(handle);
        scanner.RequestRefresh();
        await WaitUntilAsync(() => scanner.Snapshot.Roots.Any(root => root.Root.Handle == handle && root.EventsSubscribed), 4000, 50);
        var probe = new Button
        {
            Content = "Scanner event probe", HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(250, 80, 0, 0)
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(probe, "ScannerRefreshProbe");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(probe, "Scanner event probe");
        Grid.SetRow(probe, 1);
        try
        {
            var before = scanner.Diagnostics;
            Root.Children.Add(probe);
            Root.UpdateLayout();
            var structure = await WaitUntilAsync(() => scanner.Diagnostics.StructureEvents > before.StructureEvents, 4000, 50);
            before = scanner.Diagnostics;
            probe.Focus(FocusState.Programmatic);
            var focus = await WaitUntilAsync(() => scanner.Diagnostics.FocusEvents > before.FocusEvents, 4000, 50);
            // WinUI creates automation peers lazily. Wait until the provider has
            // exposed this button before expecting its property-change events.
            var exposed = await WaitUntilAsync(() => scanner.Snapshot.UsableTargets(handle, Environment.TickCount64)
                .Any(target => target.Name == "Scanner event probe"), 4000, 50);
            before = scanner.Diagnostics;
            probe.Content = "Scanner event probe updated";
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(probe, "Scanner event probe updated");
            probe.IsEnabled = false;
            var property = await WaitUntilAsync(() => scanner.Diagnostics.PropertyEvents > before.PropertyEvents, 4000, 50) && exposed;
            probe.IsEnabled = true;
            var discovered = await WaitUntilAsync(() => scanner.Snapshot.UsableTargets(handle, Environment.TickCount64)
                .Any(target => target.Name == "Scanner event probe updated"), 4000, 50);
            return new(structure, property, focus, exposed, discovered, structure && property && focus && exposed && discovered,
                NativeWindows.GetForegroundWindow() != handle ? "测试期间前台窗口发生切换，事件检查结果无效。" : null);
        }
        finally { Root.Children.Remove(probe); }
    }
}
