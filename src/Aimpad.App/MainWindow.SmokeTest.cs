using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.Json;
using System.Threading.Tasks;
using Aimpad.Core;
using Aimpad.Scanning;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;

namespace Aimpad.App;

public sealed partial class MainWindow
{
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
            foreach (var dark in new[] { false, true })
            foreach (var sampleWheel in new[] { new WheelVisual(true, true, 0, 1), new WheelVisual(true, false, 0, 4) })
            {
                var (width, height) = WheelOverlay.Dimensions(sampleWheel);
                using var image = new System.Drawing.Bitmap(width * 2, height * 2);
                using (var graphics = System.Drawing.Graphics.FromImage(image))
                {
                    graphics.ScaleTransform(2, 2);
                    WheelOverlay.Paint(graphics, sampleWheel, sampleWheel.Tutorial, dark, WheelOverlay.Accent(new(), dark));
                }
                var sampleName = "smoke-wheel" + (sampleWheel.Tutorial ? "-guide" : "") + (dark ? "-dark" : "");
                image.Save(Path.Combine(AppContext.BaseDirectory, sampleName + ".png"),
                    System.Drawing.Imaging.ImageFormat.Png);
            }
            bool ringRendered;
            using (var overlay = new SnapRingOverlay())
            {
                ringRendered = true;
                for (int i = 0; i < 100; i++)
                    ringRendered &= overlay.DrawBuffer(new(true, default, 100, 18 + i % 39, 0.8), 1 + i % 3) > 0;
            }
            var settingsProbe = new SettingsStore(Path.Combine(AppContext.BaseDirectory, "smoke-storage.json"));
            var sample = new Settings { SnapRadius = 60 };
            var first = settingsProbe.Save(sample);
            sample.SnapRadius = 93;
            var second = settingsProbe.Save(sample);
            sample.SnapRadius = 100;
            var savedInOrder = await first is null && await second is null && settingsProbe.Load().SnapRadius == 93;
            var interval = await Task.Run(() =>
            {
                using var wake = new System.Threading.AutoResetEvent(false);
                using var timer = new InputTimer(wake);
                var samples = new double[200];
                for (var i = 0; i < samples.Length; i++)
                {
                    var start = Stopwatch.GetTimestamp();
                    timer.Wait(true, 0);
                    samples[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                }
                Array.Sort(samples);
                return new { MedianMs = samples[99], P99Ms = samples[197] };
            });
            var minimize = settings.MinimizeOnClose;
            MinimizeSwitch.IsOn = true;
            Native.SendMessage(handle, 0x0010, 0, 0); // WM_CLOSE through the real AppWindow handler
            await Task.Delay(80);
            var hidden = !NativeWindows.IsWindowVisible(handle);
            await Task.Delay(180);
            // Test the real restore path with simulated button states, independent of the user's foreground app.
            var testShortcut = new WindowShortcut(() => false);
            var menu = new ControllerState { Buttons = GamepadButtons.Start };
            void TestShortcut(ControllerState input, bool filtered)
            {
                if (testShortcut.ShouldOpen(input, [GamepadButton.Start], filtered)) ShowFromController();
            }
            TestShortcut(default, true);
            TestShortcut(menu, true);
            TestShortcut(menu, false);
            var filteredMenuBlocked = !NativeWindows.IsWindowVisible(handle);
            TestShortcut(default, false);
            TestShortcut(menu, false);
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
            Navigation.SelectedItem = InputSettingsItem;
            await Task.Delay(180);
            var wheelEnabled = settings.WheelEnabled;
            WheelEnabledSwitch.IsOn = !wheelEnabled;
            var inputSettingsBound = InputSettingsPanel.Visibility == Visibility.Visible && settings.WheelEnabled == !wheelEnabled;
            WheelEnabledSwitch.IsOn = wheelEnabled;
            inputSettingsBound &= settings.WheelEnabled == wheelEnabled;
            await Task.Delay(180);
            await SaveScreenshot("smoke-input-settings.png");
            Navigation.SelectedItem = BindingsItem;
            await Task.Delay(180);
            var savedBindings = settings.Bindings;
            model.ResetBindings();
            var choice = bindingChoices[(BindingAction.ShowWindow, 0)];
            choice.SelectedIndex = 0;
            var showKeyBound = settings.Bindings[BindingAction.ShowWindow][0] == GamepadButton.None &&
                bindingChoices[(BindingAction.VoiceTyping, 0)].SelectedIndex == Array.IndexOf(SettingsViewModel.ButtonOptions, GamepadButton.Back);
            choice.SelectedIndex = Array.IndexOf(SettingsViewModel.ButtonOptions, GamepadButton.Start);
            var fourth = bindingChoices[(BindingAction.LeftClick, 3)];
            fourth.SelectedIndex = Array.IndexOf(SettingsViewModel.ButtonOptions, GamepadButton.East);
            await Task.Delay(300);
            var conflictShown = bindingConflict?.Content is string content &&
                content.Contains(SettingsViewModel.LabelOf(GamepadButton.East)) &&
                content.Contains(ActionLabel(BindingAction.NavigateBack)) && content.Contains(ActionLabel(BindingAction.LeftClick));
            if (bindingConflict is not null)
            {
                // Render the dialog surface without the surrounding full-window scrim.
                var template = VisualTreeHelper.GetChild(bindingConflict, 0) as FrameworkElement;
                await SaveScreenshot("smoke-conflict.png", template?.FindName("BackgroundElement") as FrameworkElement ?? bindingConflict);
            }
            bindingConflict?.Hide();
            var conflictPreserved = await WaitUntilAsync(() => bindingConflict is null, 1500) &&
                fourth.SelectedIndex == 0 && settings.Bindings.OwnerOf(GamepadButton.East) == BindingAction.NavigateBack;
            settings.Bindings = savedBindings;
            SettingChanged(nameof(Settings.Bindings));
            await Task.Delay(80);
            await SaveScreenshot("smoke-help.png");
            Navigation.SelectedItem = AppFiltersItem;
            await Task.Delay(180);
            await SaveScreenshot("smoke-filters.png");
            var originalFilters = settings.Copy();
            const string probeApp = "AimpadFilterProbe.exe";
            SkipScanInput.Text = probeApp;
            AddAppClick(AddSkipScanButton, new RoutedEventArgs());
            var filtersBound = AppFiltersPanel.Visibility == Visibility.Visible &&
                AppFilterPolicy.Evaluate(probeApp, null, filterSnapshot) == AppFilterMode.SkipAppScan;
            AppInput.Text = probeApp;
            AddAppClick(AddAppButton, new RoutedEventArgs());
            filtersBound &= !settings.ScanDisabledApps.Contains(probeApp) &&
                AppFilterPolicy.Evaluate(probeApp, null, filterSnapshot) == AppFilterMode.Pause;
            if (settings.AutoDetectGameFolders)
            {
                RefreshGameFolders();
                filtersBound &= await WaitUntilAsync(() => !refreshingFolders, 5000) && foldersRefreshed &&
                    RefreshFoldersButton.IsEnabled && filterSnapshot.DetectedGameFolders is not null &&
                    originalFilters.GameFolders.SequenceEqual(filterSnapshot.GameFolders);
            }
            settings.DisabledApps = originalFilters.DisabledApps;
            settings.ScanDisabledApps = originalFilters.ScanDisabledApps;
            settings.DetectedGameFolders = originalFilters.DetectedGameFolders;
            model.NotifyFiltersChanged();
            Navigation.SelectedItem = AppSettingsItem;
            await Task.Delay(180);
            var language = settings.Language;
            var languageIdx = LanguageChoice.SelectedIndex;
            LanguageChoice.SelectedIndex = Array.IndexOf(L.LanguageOptions, L.EnUs);
            await Task.Delay(80);
            var languageBound = settings.Language == L.EnUs && Title == L.TableOf(L.EnUs)["WindowTitle"];
            LanguageChoice.SelectedIndex = Array.IndexOf(L.LanguageOptions, L.JaJp);
            await Task.Delay(80);
            languageBound &= settings.Language == L.JaJp && Title == L.TableOf(L.JaJp)["WindowTitle"];
            LanguageChoice.SelectedIndex = languageIdx;
            await Task.Delay(80);
            languageBound &= settings.Language == language;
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
                OverlayBufferRendered = ringRendered,
                SettingsWritesOrdered = savedInOrder,
                InputTimer = interval,
                RawInputRegistered = controllers is not null,
                TraySnapBinding = traySnapBound,
                WindowRestored = windowRestored,
                CloseToTray = hidden,
                AppSettingsBound = appSettingsBound,
                InputSettingsBound = inputSettingsBound,
                LanguageBound = languageBound,
                StartupPromptDismissed = promptDismissed,
                FilteredMenuBlocked = filteredMenuBlocked,
                FiltersBound = filtersBound,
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
                    settings.CursorInertia == cursorInertia && settings.ScrollInertia == scrollInertia &&
                    settings.WheelEnabled == wheelEnabled && settings.Bindings == savedBindings,
                OverviewTargets = ownTargets.Length,
                SettingsTargets = settingsTargets.Length,
                TargetsFound = scanner.Snapshot.Roots.Sum(root => root.Targets.Length),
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
            if (!ringRendered || !savedInOrder || !anglesBound || !appSettingsBound || !inputSettingsBound || !languageBound || !promptDismissed || !report.BindingConflict || !report.RawInputRegistered || !report.CursorAvailable || !sliderBound || !switchBound || !inertiaBound || !controllerBound ||
                !traySnapBound || !windowRestored || !filteredMenuBlocked || !filtersBound || !showKeyBound || (!scannerEvents.Passed && scannerEvents.SkippedReason is null) || !scannerLifecycle.Passed || !report.SettingsRestored || ownTargets.Length < 3 || settingsTargets.Length < 3 || report.NativeInputSize != 40)
                Environment.ExitCode = 1;
        }
        catch (Exception ex) { File.WriteAllText(path, ex.ToString()); Environment.ExitCode = 1; }
        ExitApplication();
    }

    private void SmokeTrace(string text)
    {
        if (smokeTest) File.AppendAllText(Path.Combine(AppContext.BaseDirectory, "smoke-trace.log"), text + Environment.NewLine);
    }

    private sealed record ScannerEventCheck(bool Structure, bool Property, bool Focus, bool ProbeExposed, bool ProbeDiscovered,
        bool Passed, string? SkippedReason = null, bool EditableDetected = false, bool ReadOnlyExcluded = false);
    private sealed record ScannerLifecycleCheck(bool Opened, bool Closed, bool ShellRefreshedOnOpen,
        bool ShellRefreshedOnClose, bool FocusAndTaskViewRequestsLeaveShellUnchanged, bool Passed);

    private async Task<ScannerLifecycleCheck> VerifyScannerLifecycle()
    {
        await WaitUntilAsync(() => scanner.Diagnostics.LifecycleHookRegistered && scanner.Diagnostics.DesktopScanPasses > 0 && scanner.Diagnostics.TaskbarScanPasses > 0, 5000);
        var before = scanner.Diagnostics;
        var probe = new Window { Title = "Aimpad lifecycle probe", Content = new TextBlock { Text = "Scanner lifecycle check" } };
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
            var field = new TextBox { Width = 190, HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(250, 140, 0, 0) };
            Grid.SetRow(field, 1);
            Root.Children.Add(field);
            Root.UpdateLayout();
            field.Focus(FocusState.Programmatic);
            var editing = await WaitUntilAsync(() => scanner.FocusedEditor(handle) is not null, 3500);
            field.IsReadOnly = true;
            scanner.RequestRefresh();
            await Task.Delay(350);
            var readOnly = await WaitUntilAsync(() => scanner.FocusedEditor(handle) is null, 2000);
            Root.Children.Remove(field);
            SmokeTrace($"Editor detected={editing}, read-only excluded={readOnly}");
            var before = scanner.Diagnostics;
            Root.Children.Add(probe);
            Root.UpdateLayout();
            var structure = await WaitUntilAsync(() => scanner.Diagnostics.StructureEvents > before.StructureEvents, 4000, 50);
            before = scanner.Diagnostics;
            probe.Focus(FocusState.Programmatic);
            var focus = await WaitUntilAsync(() => scanner.Diagnostics.FocusEvents > before.FocusEvents, 4000, 50);
            // WinUI creates automation peers lazily. Wait until the provider has
            // exposed this button before expecting its property-change events.
            var exposed = await WaitUntilAsync(() => scanner.Snapshot.UsableTargets(handle)
                .Any(target => target.Name == "Scanner event probe"), 4000, 50);
            before = scanner.Diagnostics;
            probe.Content = "Scanner event probe updated";
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(probe, "Scanner event probe updated");
            Root.UpdateLayout();
            // Wait for the probe itself. Any unrelated property event (for
            // example the dialog closing) used to race the disable/enable pair.
            bool HasProbe(string name) => scanner.Snapshot.UsableTargets(handle)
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
            return new(structure, property, focus, exposed, discovered, structure && property && focus && exposed && discovered && editing && readOnly,
                NativeWindows.GetForegroundWindow() != handle ? "测试期间前台窗口发生切换，事件检查结果无效。" : null,
                editing, readOnly);
        }
        finally { Root.Children.Remove(probe); }
    }
}
