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
    private readonly WindowShortcut windowShortcut;
    private readonly List<Target> nearby = new();
    private readonly Func<Vec, double, IReadOnlyList<Target>> queryTargets;
    private readonly TargetScanner scanner;
    private readonly DispatcherQueueTimer timer, saveTimer;
    private DispatcherQueueTimer? finishTimer;
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private readonly bool smokeTest;
    private readonly nint handle;
    private readonly WindowMessageSink messages;
    private readonly List<string> startupWarnings = new();
    private readonly string[] detectedGameFolders;
    private Controllers? controllers;
    private SnapRingOverlay? snapRing;
    private Forms.NotifyIcon? tray;
    private readonly Forms.ContextMenuStrip trayMenu = new();
    private readonly Forms.ToolStripMenuItem traySnap = new("控件吸附");
    private System.Drawing.Icon? trayIcon;
    private bool ready, closed;
    private bool exitRequested, updatingStartup;
    private TutorialView? tutorial;
    private bool practicing;
    private string? startupError;
    private const string TrayMessage = "Magic Joystick已最小化到托盘";
    private double lastTick, lastUi;
    private string controllerId = "";
    private nint cachedFilterWindow = -1;
    private string? filterMessage;
    private (string? Controller, string? Action, string? Scan, string? Filter, string? Warning) lastStatus;
    private bool cachedSnapDisabled;
    private bool desktopHasFocus = true;
    private readonly string settingsPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MagicJoystick", "settings.json");
    private string? saveWarning;

    private double WindowScale => Math.Max(96, Native.GetDpiForWindow(handle)) / 96.0;

    internal MainWindow(bool smokeTest)
    {
        this.smokeTest = smokeTest;
        SmokeTrace("Constructing window");
        settings = LoadSettings();
        detectedGameFolders = GameFolderDiscovery.Discover();
        model = new SettingsViewModel(settings);
        engine = new InputEngine(desktop, settings, NativeWindows.RootAt);
        windowShortcut = new WindowShortcut(HasFilteredFullscreen);
        queryTargets = QueryTargets;
        engine.SnapToggled += model.NotifySnapEnabledChanged;
        InitializeComponent();
        SmokeTrace("XAML initialized");
        var appVersion = typeof(MainWindow).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(appVersion)) VersionBadge.Text = "v" + appVersion;
        PopulateButtonChoices();
        Root.DataContext = model;
        handle = WinRT.Interop.WindowNative.GetWindowHandle(this);
        messages = new WindowMessageSink(handle, WindowMessage);
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(TitleBarArea);
        var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico");
        if (File.Exists(iconPath)) AppWindow.SetIcon(iconPath);
        if (MicaController.IsSupported()) SystemBackdrop = new MicaBackdrop();
        else Root.Background = (Brush)Application.Current.Resources["ApplicationPageBackgroundThemeBrush"];
        ResizeAndCenter();
        filterSnapshot = CopyFilter();
        scanner = new TargetScanner(skipApplication: window => IsFiltered(window, out _));
        FilterSteamSwitch.IsOn = settings.FilterSteam;
        FilterSteamSwitch.Toggled += (_, _) =>
        {
            settings.FilterSteam = FilterSteamSwitch.IsOn;
            model.NotifyWhitelistChanged();
        };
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
        UpdateGuideLabels();
        RefreshWhitelistUi();
        Navigation.SelectedItem = OverviewItem;
        InitializeNative(iconPath);
        AppWindow.Closing += OnWindowClosing;
        InitializeStartup();
        SmokeTrace("Native initialization finished");
    }


    private void RefreshWhitelistUi()
    {
        DisabledAppsList.Children.Clear();
        if (settings.DisabledApps.Count == 0)
        {
            DisabledAppsList.Children.Add(new TextBlock
            {
                Text = "暂无自定义程序",
                Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
                Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"]
            });
        }
        else
        {
            foreach (var app in settings.DisabledApps.ToArray())
                DisabledAppsList.Children.Add(CreateRemovableRow(app, () =>
                {
                    settings.DisabledApps.Remove(app);
                    model.NotifyWhitelistChanged();
                }));
        }

        GameFoldersList.Children.Clear();
        foreach (var folder in settings.GameFolders.ToArray())
            GameFoldersList.Children.Add(CreateRemovableRow(folder, () =>
            {
                settings.GameFolders.Remove(folder);
                model.NotifyWhitelistChanged();
            }));

        DetectedFoldersText.Text = !settings.AutoDetectGameFolders
            ? "已关闭自动识别游戏目录"
            : detectedGameFolders.Length == 0
                ? "未在本机检测到常见游戏库目录，可手动添加。"
                : $"已自动识别 {detectedGameFolders.Length} 个游戏目录：" + string.Join("；", detectedGameFolders);
    }

    private static Grid CreateRemovableRow(string text, Action remove)
    {
        var row = new Grid { ColumnSpacing = 12 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var label = new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        var button = new Button { Content = "移除", MinWidth = 104 };
        button.Click += (_, _) => remove();
        Grid.SetColumn(button, 1);
        row.Children.Add(label);
        row.Children.Add(button);
        return row;
    }

    // Publish immutable copies of the two editable lists to the scanner thread.
    private volatile Settings filterSnapshot;
    private Settings CopyFilter() => new()
    {
        DisabledApps = [.. settings.DisabledApps],
        GameFolders = [.. settings.GameFolders],
        FilterSteam = settings.FilterSteam,
        AutoDetectGameFolders = settings.AutoDetectGameFolders
    };

    private void ResizeAndCenter()
    {
        var scale = WindowScale;
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        var width = Math.Min((int)(980 * scale), area.Width);
        var height = Math.Min((int)(780 * scale), area.Height);
        AppWindow.Resize(new SizeInt32(width, height));
        AppWindow.Move(new PointInt32(area.X + (area.Width - width) / 2, area.Y + (area.Height - height) / 2));
    }

    private Settings LoadSettings()
    {
        try
        {
            return File.Exists(settingsPath) ? Settings.FromJson(File.ReadAllText(settingsPath)) : new Settings();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        { startupWarnings.Add("设置读取失败，已采用默认值：" + ex.Message); return new Settings(); }
    }

    private void InitializeNative(string iconPath)
    {
        try { controllers = new Controllers(handle); }
        catch (Win32Exception ex) { startupWarnings.Add(ex.Message); }
        trayMenu.Items.Add("打开设置", null, (_, _) => DispatcherQueue.TryEnqueue(RestoreWindow));
        InitializeInputAccess();
        traySnap.Click += (_, _) => DispatcherQueue.TryEnqueue(() =>
        {
            if (!closed) model.SnapEnabled = !model.SnapEnabled;
        });
        trayMenu.Items.Add(traySnap);
        trayMenu.Items.Add(new Forms.ToolStripSeparator());
        trayMenu.Items.Add("退出", null, (_, _) => DispatcherQueue.TryEnqueue(ExitApplication));
        if (!smokeTest)
        {
            snapRing = new SnapRingOverlay();
            if (File.Exists(iconPath))
            {
                try { trayIcon = new System.Drawing.Icon(iconPath); }
                catch (Exception ex) when (ex is IOException or ArgumentException or Win32Exception) { }
            }
            tray = new Forms.NotifyIcon { ContextMenuStrip = trayMenu, Icon = trayIcon ?? System.Drawing.SystemIcons.Application, Visible = true };
            tray.DoubleClick += (_, _) => DispatcherQueue.TryEnqueue(RestoreWindow);
            tray.BalloonTipClicked += (_, _) => DispatcherQueue.TryEnqueue(RestoreWindow);
        }
        else
        {
            finishTimer = DispatcherQueue.CreateTimer();
            finishTimer.Interval = TimeSpan.FromSeconds(3);
            finishTimer.IsRepeating = false;
            finishTimer.Tick += (_, _) => FinishSmokeTest();
            finishTimer.Start();
        }
        UpdateSnapStatus();
        timer.Start();
    }

    private bool WindowMessage(int message, nint wParam, nint lParam)
    {
        if (message == 0x007E && ready) scanner.RequestRefresh(ScanRefreshReason.TaskbarLayout); // WM_DISPLAYCHANGE
        if (message == Native.WmInput) controllers?.ReadRaw(lParam);
        if (message == Native.WmInputDeviceChange) controllers?.DeviceChanged(lParam, wParam == 2);
        if (message == Native.WmSize && wParam == 1 && !smokeTest) DispatcherQueue.TryEnqueue(() => AppWindow.Hide());
        if (message == Native.WmGetMinMaxInfo)
        {
            var info = Marshal.PtrToStructure<Native.MinMaxInfo>(lParam);
            var scale = WindowScale;
            info.MinTrackSize = new NativeWindows.Point { X = (int)(740 * scale), Y = (int)(560 * scale) };
            Marshal.StructureToPtr(info, lParam, false);
            return true;
        }
        // WM_INPUT reaches WinUI/DefWindowProc for foreground raw-input cleanup.
        return false;
    }

    private IReadOnlyList<Target> QueryTargets(Vec origin, double radius)
    {
        scanner.CheckNearbyTaskbar(origin, radius);
        if (double.IsPositiveInfinity(radius))
        {
            // D-pad searches rank cached controls before testing visibility.
            nearby.Clear();
            foreach (var root in scanner.Snapshot.Roots)
                if (ScanPolicy.IsUsable(root.Root.Scope, root.Foreground, cachedFilterWindow, desktopHasFocus))
                    nearby.AddRange(root.Targets);
            return nearby;
        }
        scanner.Snapshot.CollectNearby(cachedFilterWindow, desktopHasFocus, origin, radius, NativeWindows.RootAt, nearby);
        return nearby;
    }

    private bool IsFiltered(nint window, out string? name)
    {
        (name, var path) = window != 0 ? NativeWindows.TryGetProcessInfo(window) : (null, null);
        return AppFilterPolicy.IsSnapDisabled(name, path, filterSnapshot, detectedGameFolders);
    }

    private bool HasFilteredFullscreen()
    {
        if (!settings.FilterSteam && settings.DisabledApps.Count == 0 && settings.GameFolders.Count == 0 &&
            (!settings.AutoDetectGameFolders || detectedGameFolders.Length == 0)) return false;
        var blocked = false;
        NativeWindows.EnumWindows((window, parameter) =>
        {
            if (window != handle && Native.IsFullscreen(window) && IsFiltered(window, out _))
                blocked = true;
            return !blocked;
        }, 0);
        return blocked;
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
        if (id != controllerId) { engine.Reset(); windowShortcut.Reset(); tutorial?.Pause(); controllerId = id; }
        var foreground = NativeWindows.GetForegroundWindow();
        if (foreground != cachedFilterWindow)
        {
            engine.ForegroundChanged();
            cachedFilterWindow = foreground;
            desktopHasFocus = ScanRoots.DesktopHasFocus(foreground);
            cachedSnapDisabled = IsFiltered(foreground, out var procName);
            UpdateInputAccess(foreground, procName);
            filterMessage = cachedSnapDisabled ? $"当前应用（{procName ?? "未知"}）命中白名单，已禁用吸附和手柄唤起控制台" : null;
        }
        scanner.NotifyForegroundWindow(foreground);
        if (tutorial is not null && !smokeTest)
        {
            if (practicing != (foreground == handle))
            {
                practicing = foreground == handle;
                ResetInputForLesson();
                tutorial.Pause();
            }
            if (practicing)
            {
                tutorial.Tick(connected ? state : default, now, dt);
                return;
            }
        }
        if (connected && !smokeTest && taskManagerRestricted && !accessNotified)
            NotifyInputAccess();
        if (connected && !smokeTest) HandleWindowShortcut(windowShortcut, state, settings.Bindings[BindingAction.ShowWindow], cachedSnapDisabled);
        var snapAllowed = !cachedSnapDisabled;
        if (connected && !smokeTest)
        {
            var searching = settings.SnapEnabled && snapAllowed && !engine.IsDragging &&
                (state.DPad != default || state.Left.Length > settings.DeadZone);
            var needsDpi = searching || engine.SnapVisual.Active;
            var origin = needsDpi ? desktop.Cursor : default;
            var dpiScale = needsDpi ? Native.DpiScaleAt(origin) : 1.0;
            engine.Tick(state, queryTargets, now, dt, dpiScale, snapAllowed);
            nearby.Clear();
            snapRing?.Update(engine.SnapVisual, dpiScale);
        }
        else
        {
            snapRing?.Hide();
        }
        if (now - lastUi < 150) return;
        lastUi = now;
        var action = connected ? engine.LastAction : "等待连接 Xbox / DualSense 手柄";
        var scan = scanner.Snapshot.Status;
        var warning = accessWarning ?? startupError ?? desktop.Error ?? saveWarning ?? (startupWarnings.Count > 0 ? string.Join(" ", startupWarnings) : null);
        if (name != lastStatus.Controller) ControllerStatus.Text = name;
        if (action != lastStatus.Action) ActionStatus.Text = action;
        if (scan != lastStatus.Scan) ScanStatus.Text = scan;
        if (filterMessage != lastStatus.Filter)
        {
            FilterStatus.Visibility = filterMessage is null ? Visibility.Collapsed : Visibility.Visible;
            if (filterMessage is not null) FilterStatus.Text = filterMessage;
        }
        if (warning != lastStatus.Warning)
        {
            WarningBar.Message = warning ?? "";
            WarningBar.IsOpen = !string.IsNullOrEmpty(warning);
            WarningBar.Visibility = WarningBar.IsOpen ? Visibility.Visible : Visibility.Collapsed;
        }
        lastStatus = (name, action, scan, filterMessage, warning);
    }

    private void UpdateSnapStatus()
    {
        var status = model.SnapEnabled ? "控件吸附已开启" : "控件吸附已关闭";
        traySnap.Checked = model.SnapEnabled;
        SnapStatus.Text = "● " + status;
        SnapStatus.Opacity = model.SnapEnabled ? 1 : 0.65;
        if (tray is not null) tray.Text = "MagicJoystick · " + status;
    }

    private void OnWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (exitRequested || !settings.MinimizeOnClose || (!smokeTest && tray is null)) return;
        args.Cancel = true;
        sender.Hide();
        if (saveTimer.IsRunning) SaveSettings();
        tray?.ShowBalloonTip(4000, "Magic Joystick", TrayMessage, Forms.ToolTipIcon.Info);
    }

    private void ExitApplication()
    {
        if (closed) return;
        exitRequested = true;
        Close();
    }

    private void InitializeStartup()
    {
        if (!smokeTest) Root.Loaded += FirstRun;
        try
        {
            StartupSwitch.IsOn = !smokeTest && StartupRegistration.Load();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            startupError = "读取自启动设置失败，" + ex.Message;
            StartupSwitch.IsEnabled = false;
            return;
        }
        StartupSwitch.Toggled += StartupToggled;
    }

    private void FirstRun(object sender, RoutedEventArgs args)
    {
        Root.Loaded -= FirstRun;
        if (!settings.TutorialCompleted) ShowTutorial();
        else AskAboutStartup();
    }

    private void PracticeClick(object sender, RoutedEventArgs args) => ShowTutorial();

    private void ResetInputForLesson()
    {
        engine.Reset();
        windowShortcut.Reset();
        snapRing?.Hide();
    }

    private void ShowTutorial()
    {
        if (tutorial is not null) return;
        ResetInputForLesson();
        Navigation.Visibility = Visibility.Collapsed;
        tutorial = new TutorialView();
        tutorial.Finished += FinishTutorial;
        Grid.SetRow(tutorial, 1);
        Root.Children.Add(tutorial);
    }

    private void FinishTutorial()
    {
        if (tutorial is null) return;
        tutorial.Finished -= FinishTutorial;
        Root.Children.Remove(tutorial);
        tutorial = null;
        practicing = false;
        ResetInputForLesson();
        Navigation.Visibility = Visibility.Visible;
        if (smokeTest || settings.TutorialCompleted) return;
        settings.TutorialCompleted = true;
        SaveSettings();
        // Let Esc or the final controller press finish before opening a dialog.
        DispatcherQueue.TryEnqueue(AskAboutStartup);
    }

    private ContentDialog StartupDialog() => new()
    {
        XamlRoot = Root.XamlRoot,
        Title = "登录 Windows 时自动启动 MagicJoystick？",
        Content = "开启后，MagicJoystick 将在系统托盘中运行。稍后也可以在“应用设置”中更改。",
        PrimaryButtonText = "开启自启动",
        CloseButtonText = "暂不开启",
        DefaultButton = ContentDialogButton.Close
    };

    private async void AskAboutStartup()
    {
        if (closed || exitRequested || settings.StartupPrompted || !StartupSwitch.IsEnabled || StartupSwitch.IsOn) return;
        var choice = await StartupDialog().ShowAsync();
        if (closed || exitRequested) return;
        if (choice == ContentDialogResult.Primary) StartupSwitch.IsOn = true;
        settings.StartupPrompted = true;
        SaveSettings();
    }

    private void StartupToggled(object sender, RoutedEventArgs args)
    {
        if (updatingStartup) return;
        try
        {
            if (!smokeTest) StartupRegistration.Set(StartupSwitch.IsOn);
            startupError = null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException)
        {
            startupError = "更改自启动设置失败，" + ex.Message;
            updatingStartup = true;
            try { StartupSwitch.IsOn = !StartupSwitch.IsOn; }
            finally { updatingStartup = false; }
        }
    }

    private void HandleWindowShortcut(WindowShortcut shortcut, ControllerState state, ReadOnlySpan<GamepadButton> buttons, bool filtered)
    {
        if (!shortcut.ShouldOpen(state, buttons, filtered)) return;
        RestoreWindow();
        Native.SetForegroundWindow(handle);
    }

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
        BindingsPanel.Visibility = page == "Bindings" ? Visibility.Visible : Visibility.Collapsed;
        WhitelistPanel.Visibility = page == "Whitelist" ? Visibility.Visible : Visibility.Collapsed;
        AppSettingsPanel.Visibility = page == "AppSettings" ? Visibility.Visible : Visibility.Collapsed;
        PageTitle.Text = page switch
        {
            "Settings" => "导航设置",
            "Bindings" => "键位设置",
            "Whitelist" => "应用白名单",
            "AppSettings" => "应用设置",
            _ => "概览"
        };
        PageScroll.ChangeView(null, 0, null, true);
        scanner.RequestRefresh(ScanRefreshReason.Explicit);
    }

    private void ResetBindingsClick(object sender, RoutedEventArgs e)
    {
        model.ResetBindings();
    }

    private void AddAppClick(object sender, RoutedEventArgs e)
    {
        var entry = AppInput.Text?.Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(entry)) return;
        settings.DisabledApps.Add(entry);
        settings.Clamp();
        AppInput.Text = "";
        model.NotifyWhitelistChanged();
    }

    private void BrowseAppClick(object sender, RoutedEventArgs e)
    {
        using var dialog = new Forms.OpenFileDialog
        {
            Title = "选择要禁用吸附的程序",
            Filter = "可执行程序 (*.exe)|*.exe|所有文件 (*.*)|*.*",
            CheckFileExists = true
        };
        if (dialog.ShowDialog() != Forms.DialogResult.OK || string.IsNullOrWhiteSpace(dialog.FileName)) return;
        settings.DisabledApps.Add(dialog.FileName);
        settings.Clamp();
        model.NotifyWhitelistChanged();
    }

    private void BrowseFolderClick(object sender, RoutedEventArgs e)
    {
        using var dialog = new Forms.FolderBrowserDialog
        {
            Description = "选择游戏安装目录（该目录下所有程序将自动禁用吸附）",
            UseDescriptionForTitle = true
        };
        if (dialog.ShowDialog() != Forms.DialogResult.OK || string.IsNullOrWhiteSpace(dialog.SelectedPath)) return;
        settings.GameFolders.Add(dialog.SelectedPath);
        settings.Clamp();
        model.NotifyWhitelistChanged();
    }

    private void SettingChanged(string property)
    {
        if (property == nameof(SettingsViewModel.SnapEnabled)) UpdateSnapStatus();
        if (property == nameof(SettingsViewModel.ControllerIndex)) { engine.Reset(); controllerId = ""; }
        if (property == nameof(Settings.Bindings))
        {
            engine.Reset();
            windowShortcut.Reset();
            RefreshBindingChoices();
        }
        if (property == nameof(SettingsViewModel.AutoDetectGameFolders) || property == "Whitelist")
        {
            cachedFilterWindow = -1;
            filterSnapshot = CopyFilter();
            scanner.RequestRefresh(ScanRefreshReason.Explicit);
            RefreshWhitelistUi();
        }
        UpdateGuideLabels();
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
            SaveStatus.Text = "已保存";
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
        engine.Reset();
        model.SettingChanged -= SettingChanged;
        desktop.Changed = null;
        tray?.Dispose();
        trayMenu.Dispose();
        trayIcon?.Dispose();
        controllers?.Dispose(); snapRing?.Dispose(); messages.Dispose(); scanner.Dispose();
    }

    private static async Task<bool> WaitUntilAsync(Func<bool> condition, int timeoutMs, int pollMs = 40)
    {
        var timer = Stopwatch.StartNew();
        while (!condition() && timer.ElapsedMilliseconds < timeoutMs) await Task.Delay(pollMs);
        return condition();
    }

    private async Task SaveScreenshot(string name, FrameworkElement? target = null)
    {
        // RenderTargetBitmap does not include the compositor's Mica surface. Use an opaque
        // theme background for the diagnostic PNG so transparent areas remain readable.
        var previous = Root.Background;
        try
        {
            Root.Background = (Brush)Application.Current.Resources["ApplicationPageBackgroundThemeBrush"];
            var image = new RenderTargetBitmap();
            if (target is null) await image.RenderAsync(Root);
            else await image.RenderAsync(target, (int)Math.Ceiling(target.ActualWidth * 2), (int)Math.Ceiling(target.ActualHeight * 2));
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
            var minimize = settings.MinimizeOnClose;
            MinimizeSwitch.IsOn = true;
            Native.SendMessage(handle, 0x0010, 0, 0); // WM_CLOSE through the real AppWindow handler
            await Task.Delay(80);
            var hidden = !NativeWindows.IsWindowVisible(handle);
            await Task.Delay(180);
            // Test the real restore path with simulated button states, independent of the user's foreground app.
            var testShortcut = new WindowShortcut(() => false);
            var menu = default(ControllerState) with { Buttons = GamepadButtons.Start };
            HandleWindowShortcut(testShortcut, default, [GamepadButton.Start], true);
            HandleWindowShortcut(testShortcut, menu, [GamepadButton.Start], true);
            HandleWindowShortcut(testShortcut, menu, [GamepadButton.Start], false);
            var filteredMenuBlocked = !NativeWindows.IsWindowVisible(handle);
            HandleWindowShortcut(testShortcut, default, [GamepadButton.Start], false);
            HandleWindowShortcut(testShortcut, menu, [GamepadButton.Start], false);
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
            var stickAngle = settings.ConeDegrees;
            var padAngle = settings.DPadConeDegrees;
            StickConeSlider.Value = stickAngle == 20 ? 25 : 20;
            var anglesBound = settings.ConeDegrees == StickConeSlider.Value && settings.DPadConeDegrees == padAngle;
            DPadConeSlider.Value = padAngle == 15 ? 10 : 15;
            anglesBound &= settings.ConeDegrees == StickConeSlider.Value && settings.DPadConeDegrees == DPadConeSlider.Value;
            StickConeSlider.Value = stickAngle;
            DPadConeSlider.Value = padAngle;
            var snap = settings.SnapEnabled;
            SnapSwitch.IsOn = !snap;
            var switchBound = settings.SnapEnabled == !snap && traySnap.Checked == !snap;
            SnapSwitch.IsOn = snap;
            switchBound &= traySnap.Checked == snap;
            bool SnapMatches(bool value) => settings.SnapEnabled == value && traySnap.Checked == value && SnapSwitch.IsOn == value;
            traySnap.PerformClick();
            var traySnapBound = await WaitUntilAsync(() => SnapMatches(!snap), 1000);
            traySnap.PerformClick();
            traySnapBound &= await WaitUntilAsync(() => SnapMatches(snap), 1000);
            var cursorInertia = settings.CursorInertia;
            var scrollInertia = settings.ScrollInertia;
            CursorInertiaSwitch.IsOn = !cursorInertia;
            var inertiaBound = settings.CursorInertia != cursorInertia && settings.ScrollInertia == scrollInertia;
            CursorInertiaSwitch.IsOn = cursorInertia;
            ScrollInertiaSwitch.IsOn = !scrollInertia;
            inertiaBound &= settings.ScrollInertia != scrollInertia && settings.CursorInertia == cursorInertia;
            ScrollInertiaSwitch.IsOn = scrollInertia;
            var controller = ControllerChoice.SelectedIndex;
            ControllerChoice.SelectedIndex = controller == 1 ? 2 : 1;
            var controllerBound = model.ControllerIndex == ControllerChoice.SelectedIndex;
            ControllerChoice.SelectedIndex = controller;
            await Task.Delay(250);
            await SaveScreenshot("smoke-settings.png");
            Navigation.SelectedItem = BindingsItem;
            await Task.Delay(180);
            var savedBindings = settings.Bindings;
            model.ResetBindings();
            var choice = bindingChoices[(BindingAction.ShowWindow, 0)];
            choice.SelectedIndex = 0;
            var showKeyBound = settings.Bindings[BindingAction.ShowWindow][0] == GamepadButton.None;
            choice.SelectedIndex = Array.IndexOf(SettingsViewModel.ButtonOptions, GamepadButton.Start);
            var fourth = bindingChoices[(BindingAction.LeftClick, 3)];
            fourth.SelectedIndex = Array.IndexOf(SettingsViewModel.ButtonOptions, GamepadButton.East);
            await Task.Delay(300);
            var conflictShown = bindingConflict?.Content is string content &&
                content.Contains(SettingsViewModel.LabelOf(GamepadButton.East)) &&
                content.Contains(ActionLabel(BindingAction.RightClick)) && content.Contains(ActionLabel(BindingAction.LeftClick));
            if (bindingConflict is not null)
            {
                // Render the dialog surface without the surrounding full-window scrim.
                var template = VisualTreeHelper.GetChild(bindingConflict, 0) as FrameworkElement;
                await SaveScreenshot("smoke-conflict.png", template?.FindName("BackgroundElement") as FrameworkElement ?? bindingConflict);
            }
            bindingConflict?.Hide();
            var conflictPreserved = await WaitUntilAsync(() => bindingConflict is null, 1500) &&
                fourth.SelectedIndex == 0 && settings.Bindings.OwnerOf(GamepadButton.East) == BindingAction.RightClick;
            settings.Bindings = savedBindings;
            SettingChanged(nameof(Settings.Bindings));
            await Task.Delay(80);
            await SaveScreenshot("smoke-help.png");
            Navigation.SelectedItem = WhitelistItem;
            await Task.Delay(180);
            await SaveScreenshot("smoke-whitelist.png");
            Navigation.SelectedItem = AppSettingsItem;
            await Task.Delay(180);
            MinimizeSwitch.IsOn = false;
            var appSettingsBound = !settings.MinimizeOnClose && AppSettingsPanel.Visibility == Visibility.Visible;
            MinimizeSwitch.IsOn = true;
            appSettingsBound &= settings.MinimizeOnClose;
            MinimizeSwitch.IsOn = minimize;
            StartupSwitch.IsOn = true;
            appSettingsBound &= StartupSwitch.IsOn;
            StartupSwitch.IsOn = false;
            await Task.Delay(180);
            await SaveScreenshot("smoke-app-settings.png");
            ShowTutorial();
            await Task.Delay(240);
            await SaveScreenshot("smoke-tutorial.png");
            FinishTutorial();
            var dialog = StartupDialog();
            var prompt = dialog.ShowAsync();
            await Task.Delay(300);
            dialog.Hide();
            var promptDismissed = await prompt != ContentDialogResult.Primary;
            SmokeTrace("Pages verified");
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
                TraySnapBinding = traySnapBound,
                WindowRestored = windowRestored,
                CloseToTray = hidden,
                AppSettingsBound = appSettingsBound,
                StartupPromptDismissed = promptDismissed,
                FilteredMenuBlocked = filteredMenuBlocked,
                ShowWindowBinding = showKeyBound,
                BindingConflict = conflictShown && conflictPreserved,
                NativeInputSize = Marshal.SizeOf<Native.Input>(),
                CursorAvailable = Native.GetCursorPos(out _),
                SliderBinding = sliderBound,
                SearchAngleBindings = anglesBound,
                ToggleBinding = switchBound,
                InertiaBindings = inertiaBound,
                ControllerBinding = controllerBound,
                SettingsRestored = settings.ConeDegrees == stickAngle && settings.DPadConeDegrees == padAngle &&
                    settings.MinimizeOnClose == minimize && Math.Abs(settings.SnapRadius - radius) < 0.01 && settings.SnapEnabled == snap &&
                    settings.CursorInertia == cursorInertia && settings.ScrollInertia == scrollInertia && settings.Bindings == savedBindings,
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
            if (!anglesBound || !appSettingsBound || !promptDismissed || !report.BindingConflict || !report.RawInputRegistered || !report.CursorAvailable || !sliderBound || !switchBound || !inertiaBound || !controllerBound ||
                !traySnapBound || !windowRestored || !filteredMenuBlocked || !showKeyBound || (!scannerEvents.Passed && scannerEvents.SkippedReason is null) || !scannerLifecycle.Passed || !report.SettingsRestored || ownTargets.Length < 3 || settingsTargets.Length < 3 || report.NativeInputSize != 40)
                Environment.ExitCode = 1;
        }
        catch (Exception ex) { File.WriteAllText(path, ex.ToString()); Environment.ExitCode = 1; }
        ExitApplication();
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
            await Task.Delay(1600);
            before = scanner.Diagnostics;
        }
        finally { probe.Close(); }
        var closed = await WaitUntilAsync(() => scanner.Diagnostics.WindowLifecycleEvents > before.WindowLifecycleEvents, 5000);
        var refreshedClose = await WaitUntilAsync(() => scanner.Diagnostics.DesktopScanPasses > before.DesktopScanPasses &&
            scanner.Diagnostics.TaskbarScanPasses > before.TaskbarScanPasses, 5000);
        RestoreWindow();
        // Let the bounded animation checks finish before testing idle isolation.
        await Task.Delay(3400);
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
            Root.UpdateLayout();
            // Wait for the probe itself. Any unrelated property event (for
            // example the dialog closing) used to race the disable/enable pair.
            bool HasProbe(string name) => scanner.Snapshot.UsableTargets(handle, Environment.TickCount64)
                .Any(target => target.Name == name);
            var renamed = await WaitUntilAsync(() => scanner.Diagnostics.PropertyEvents > before.PropertyEvents &&
                HasProbe("Scanner event probe updated"), 3000, 50);
            probe.IsEnabled = false;
            Root.UpdateLayout();
            var removed = await WaitUntilAsync(() => !HasProbe("Scanner event probe updated") && !HasProbe("Scanner event probe"), 3000, 50);
            var property = exposed && renamed && removed;
            before = scanner.Diagnostics;
            probe.IsEnabled = true;
            Root.UpdateLayout();
            var discovered = await WaitUntilAsync(() => HasProbe("Scanner event probe updated"), 4000, 50);
            SmokeTrace($"Probe renamed={renamed} removed={removed} restored={discovered}");
            var after = scanner.Diagnostics;
            SmokeTrace($"Re-enable events={after.PropertyEvents - before.PropertyEvents} patches={after.LeafPatches - before.LeafPatches} scans={after.AppScanPasses - before.AppScanPasses} subtrees={after.SubtreeScanPasses - before.SubtreeScanPasses}");
            return new(structure, property, focus, exposed, discovered, structure && property && focus && exposed && discovered,
                NativeWindows.GetForegroundWindow() != handle ? "测试期间前台窗口发生切换，事件检查结果无效。" : null);
        }
        finally { Root.Children.Remove(probe); }
    }
}
