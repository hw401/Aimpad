using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Tasks;
using Aimpad.Core;
using Aimpad.Scanning;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Forms = System.Windows.Forms;

namespace Aimpad.App;

public sealed partial class MainWindow : Window
{
    private static readonly JsonSerializerOptions IndentedJson = new() { WriteIndented = true };

    private readonly Settings settings;
    private readonly SettingsViewModel model;
    private InputRuntime? runtime;
    private int resetVersion;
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
    private WheelOverlay? wheelOverlay;
    private Forms.NotifyIcon? tray;
    private readonly Forms.ContextMenuStrip trayMenu = new();
    private Forms.ToolStripMenuItem? trayOpenItem, trayAdminItem, trayExitItem;
    private readonly Forms.ToolStripMenuItem traySnap = new();
    private System.Drawing.Icon? trayIcon;
    private bool ready, closed;
    private bool exitRequested, updatingStartup;
    private TutorialView? tutorial;
    private string? startupError;
    private double lastTick, lastUi;
    private nint cachedFilterWindow = -1;
    private string? filterMessage;
    private (string? Controller, string? Action, string? Scan, string? Filter, string? Warning) lastStatus;
    private readonly SettingsStore store = new(PackageIdentity.SettingsPath);
    private int saveRevision;
    private string? saveWarning;

    private double WindowScale => Math.Max(96, Native.GetDpiForWindow(handle)) / 96.0;

    internal MainWindow(bool smokeTest)
    {
        this.smokeTest = smokeTest;
        SmokeTrace("Constructing window");
        if (!smokeTest) PackageIdentity.MigrateLegacySettingsIfNeeded();
        settings = LoadSettings();
        L.SetLanguage(settings.Language);
        var discovery = settings.AutoDetectGameFolders && settings.DetectedGameFolders is null
            ? Task.Run(GameFolderDiscovery.Discover) : null;
        model = new SettingsViewModel(settings);
        InitializeComponent();
        SmokeTrace("XAML initialized");
        var appVersion = typeof(MainWindow).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(appVersion)) VersionBadge.Text = "v" + appVersion;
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
        // Overlap disk discovery with XAML initialization. Never scan a game before filtering is ready.
        if (discovery is not null) settings.DetectedGameFolders = [.. discovery.GetAwaiter().GetResult()];
        filterSnapshot = settings.Copy();
        scanner = new TargetScanner(skipApplication: window => FilterMode(window, out _) != AppFilterMode.Normal, startPaused: true);
        SmokeTrace("Scanner started");
        timer = DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(150);
        timer.Tick += (_, _) => PresentInput();
        saveTimer = DispatcherQueue.CreateTimer();
        saveTimer.Interval = TimeSpan.FromMilliseconds(700);
        saveTimer.IsRepeating = false;
        saveTimer.Tick += (_, _) => SaveSettings();
        model.SettingChanged += SettingChanged;
        Closed += OnClosed;
        ready = true;
        Navigation.SelectedItem = OverviewItem;
        // Persist discovery even if controller initialization later raises a warning.
        if (discovery is not null && startupWarnings.Count == 0) SaveSettings();
        InitializeNative(iconPath);
        ApplyLocalization();
        AppWindow.Closing += OnWindowClosing;
        InitializeStartup();
        SmokeTrace("Native initialization finished");
    }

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
            return store.Load();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        { startupWarnings.Add(L.Format("SettingsLoadFailed", ex.Message)); return new Settings(); }
    }

    private void InitializeNative(string iconPath)
    {
        try { controllers = new Controllers(handle); }
        catch (Win32Exception ex) { startupWarnings.Add(ex.Message); }
        trayOpenItem = new Forms.ToolStripMenuItem(L.Get("TrayOpenSettings"), null, (_, _) => DispatcherQueue.TryEnqueue(RestoreWindow));
        trayMenu.Items.Add(trayOpenItem);
        InitializeInputAccess();
        traySnap.Text = L.Get("TraySnapToggle");
        traySnap.Click += (_, _) => DispatcherQueue.TryEnqueue(() =>
        {
            if (!closed) model.SnapEnabled = !model.SnapEnabled;
        });
        trayMenu.Items.Add(traySnap);
        trayMenu.Items.Add(new Forms.ToolStripSeparator());
        trayExitItem = new Forms.ToolStripMenuItem(L.Get("TrayExit"), null, (_, _) => DispatcherQueue.TryEnqueue(ExitApplication));
        trayMenu.Items.Add(trayExitItem);
        if (!smokeTest)
        {
            snapRing = new SnapRingOverlay();
            wheelOverlay = new WheelOverlay();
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
        var dispatcher = DispatcherQueue;
        DispatcherQueueHandler present = PresentInput;
        runtime = new InputRuntime(scanner, controllers, settings, handle, smokeTest,
            window => (FilterMode(window, out var name), name), FindFilteredFullscreen,
            enabled => dispatcher.TryEnqueue(() => { if (!closed) model.SnapEnabled = enabled; }),
            () => dispatcher.TryEnqueue(ShowFromController),
            () => dispatcher.TryEnqueue(present));
        timer.Start();
    }

    private bool WindowMessage(int message, nint wParam, nint lParam)
    {
        if (message == 0x007E && ready) scanner.RequestRefresh(ScanRefreshReason.TaskbarLayout); // WM_DISPLAYCHANGE
        if (message == Native.WmInput) controllers?.ReadRaw(lParam);
        if (message == Native.WmInputDeviceChange)
        {
            controllers?.DeviceChanged(lParam, wParam == 2);
            runtime?.DeviceChanged();
        }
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

    private void UpdateSnapStatus()
    {
        var status = filterMessage is not null ? L.Get("ActionPaused") :
            model.SnapEnabled ? L.Get("SnapStatusOn") : L.Get("SnapStatusOff");
        traySnap.Checked = model.SnapEnabled;
        SnapStatus.Text = "● " + status;
        SnapStatus.Opacity = model.SnapEnabled ? 1 : 0.65;
        if (tray is not null) tray.Text = "Aimpad · " + status;
    }

    private void OnWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (exitRequested || !settings.MinimizeOnClose || (!smokeTest && tray is null)) return;
        args.Cancel = true;
        sender.Hide();
        if (saveTimer.IsRunning) SaveSettings();
        tray?.ShowBalloonTip(4000, "Aimpad", L.Get("TrayMinimized"), Forms.ToolTipIcon.Info);
    }

    private void ExitApplication()
    {
        if (closed) return;
        exitRequested = true;
        Close();
    }

    private void ShowFromController()
    {
        if (closed) return;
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
        InputSettingsPanel.Visibility = page == "InputSettings" ? Visibility.Visible : Visibility.Collapsed;
        BindingsPanel.Visibility = page == "Bindings" ? Visibility.Visible : Visibility.Collapsed;
        AppFiltersPanel.Visibility = page == "AppFilters" ? Visibility.Visible : Visibility.Collapsed;
        AppSettingsPanel.Visibility = page == "AppSettings" ? Visibility.Visible : Visibility.Collapsed;
        PageTitle.Text = item.Content?.ToString() ?? "";
        PageScroll.ChangeView(null, 0, null, true);
        scanner.RequestRefresh(ScanRefreshReason.ContextChanged);
    }

    private void ResetBindingsClick(object sender, RoutedEventArgs e)
    {
        model.ResetBindings();
    }

    private void SettingChanged(string property)
    {
        if (property == nameof(SettingsViewModel.LanguageIndex))
        {
            L.SetLanguage(settings.Language);
            model.NotifyLanguageChanged();
            ApplyLocalization();
        }
        if (property == nameof(SettingsViewModel.SnapEnabled)) UpdateSnapStatus();
        var reset = property is nameof(SettingsViewModel.ControllerIndex) or nameof(Settings.Bindings);
        if (property == nameof(Settings.Bindings))
        {
            RefreshBindingChoices();
            UpdateGuideLabels();
        }
        var refilter = property is nameof(SettingsViewModel.AutoDetectGameFolders) or "AppFilters";
        if (refilter)
        {
            cachedFilterWindow = -1;
            filterSnapshot = settings.Copy();
            scanner.RequestRefresh(ScanRefreshReason.ContextChanged);
            RefreshFiltersUi();
            if (property == nameof(SettingsViewModel.AutoDetectGameFolders) && settings.AutoDetectGameFolders &&
                settings.DetectedGameFolders is null) RefreshGameFolders();
        }
        runtime?.Configure(settings, reset, refilter);
        if (!ready || smokeTest) return;
        SaveStatus.Text = L.Get("SaveStatusSaving");
        saveTimer.Stop(); saveTimer.Start();
    }

    private async void SaveSettings()
    {
        saveTimer.Stop();
        if (smokeTest) return;
        var revision = ++saveRevision;
        var error = await store.Save(settings);
        if (closed || revision != saveRevision || saveTimer.IsRunning) return;
        saveWarning = error;
        SaveStatus.Text = error is null ? L.Get("SaveStatusSaved") : L.Get("SaveStatusFailed");
    }

    private void OnClosed(object sender, WindowEventArgs args)
    {
        closed = true;
        timer.Stop(); finishTimer?.Stop();
        if (saveTimer.IsRunning) SaveSettings();
        saveTimer.Stop();
        runtime?.Dispose();
        store.Flush();
        runtime = null;
        model.SettingChanged -= SettingChanged;
        tray?.Dispose();
        trayMenu.Dispose();
        trayIcon?.Dispose();
        controllers?.Dispose(); snapRing?.Dispose(); wheelOverlay?.Dispose(); messages.Dispose(); scanner.Dispose();
    }
}
