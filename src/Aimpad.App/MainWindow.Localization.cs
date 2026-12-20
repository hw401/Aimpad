using Aimpad.Core;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Aimpad.App;

public sealed partial class MainWindow
{
    private void ApplyLocalization()
    {
        Title = L.Get("WindowTitle");

        OverviewItem.Content = L.Get("NavOverview");
        SettingsItem.Content = L.Get("NavSettings");
        InputSettingsItem.Content = L.Get("NavInputSettings");
        BindingsItem.Content = L.Get("NavBindings");
        AppFiltersItem.Content = L.Get("NavAppFilters");
        AppSettingsItem.Content = L.Get("NavAppSettings");
        PageTitle.Text = (Navigation.SelectedItem as NavigationViewItem)?.Content?.ToString() ?? L.Get("NavOverview");

        ControllerStatus.Text = L.Get("ControllerWaitingShort");
        ActionStatus.Text = L.Get("ActionWaiting");
        ScanStatus.Text = L.Get("ScanWaiting");

        GuideTitleText.Text = L.Get("GuideTitle");
        PracticeButton.Content = L.Get("GuidePracticeButton");
        GuideLeftStickText.Text = L.Get("GuideLeftStick");
        GuideLeftStickDescText.Text = L.Get("GuideLeftStickDesc");
        GuideRightStickText.Text = L.Get("GuideRightStick");
        GuideRightStickDescText.Text = L.Get("GuideRightStickDesc");
        GuideConfirmDescText.Text = L.Get("GuideConfirmDesc");
        GuideBackDescText.Text = L.Get("GuideBackDesc");
        GuideDragText.Text = L.Get("GuideDrag");
        GuideDragDescText.Text = L.Get("GuideDragDesc");
        GuideTaskViewDescText.Text = L.Get("GuideTaskViewDesc");
        GuideSnapDescText.Text = L.Get("GuideSnapDesc");
        GuideShowWindowDescText.Text = L.Get("GuideShowWindowDesc");
        GuideVoiceTypingDescText.Text = L.Get("GuideVoiceTypingDesc");
        GuideDPadText.Text = L.Get("GuideDPad");
        GuideDPadDescText.Text = L.Get("GuideDPadDesc");
        GuideTrayText.Text = L.Get("GuideTray");
        GuideTrayDescText.Text = L.Get("GuideTrayDesc");

        LanguageTitleText.Text = L.Get("LanguageTitle");
        LanguageDescText.Text = L.Get("LanguageDesc");
        LanguageAutoItem.Content = L.Get("LanguageAuto");
        AutomationProperties.SetName(LanguageChoice, L.Get("LanguageTitle"));
        AdminAccessTitleText.Text = L.Get("AdminAccessTitle");
        AccessDescription.Text = InputAccess.Elevated ? L.Get("AdminAccessElevatedDesc") : L.Get("AdminAccessDesc");
        RestartAdmin.Content = L.Get("RestartAdminButton");
        StartupTitleText.Text = L.Get("StartupTitle");
        StartupDescText.Text = L.Get("StartupDesc");
        AutomationProperties.SetName(StartupSwitch, L.Get("StartupTitle"));
        MinimizeTitleText.Text = L.Get("MinimizeTitle");
        MinimizeDescText.Text = L.Get("MinimizeDesc");
        AutomationProperties.SetName(MinimizeSwitch, L.Get("MinimizeTitle"));

        SettingsAutoSaveText.Text = L.Get("SettingsAutoSaveHint");
        SaveStatus.Text = saveTimer.IsRunning ? L.Get("SaveStatusSaving") : saveWarning is null ? L.Get("SaveStatusSaved") : L.Get("SaveStatusFailed");
        PreferredControllerText.Text = L.Get("PreferredController");
        AutomationProperties.SetName(ControllerChoice, L.Get("PreferredController"));
        ControllerAutoItem.Content = L.Get("ControllerAuto");
        ControllerXboxItem.Content = L.Get("ControllerXbox");
        ControllerDualSenseItem.Content = L.Get("ControllerDualSense");
        ControlSnapText.Text = L.Get("ControlSnap");
        AutomationProperties.SetName(SnapSwitch, L.Get("EnableControlSnap"));
        CursorInertiaText.Text = L.Get("CursorInertia");
        CursorInertiaDescText.Text = L.Get("CursorInertiaDesc");
        AutomationProperties.SetName(CursorInertiaSwitch, L.Get("CursorInertia"));
        ScrollInertiaText.Text = L.Get("ScrollInertia");
        ScrollInertiaDescText.Text = L.Get("ScrollInertiaDesc");
        AutomationProperties.SetName(ScrollInertiaSwitch, L.Get("ScrollInertia"));
        MovementSectionText.Text = L.Get("SectionMovementSnap");
        SnapRadiusText.Text = L.Get("SnapRadius");
        AutomationProperties.SetName(RadiusSlider, L.Get("SnapRadius"));
        StickConeText.Text = L.Get("StickCone");
        AutomationProperties.SetName(StickConeSlider, L.Get("StickCone"));
        DPadConeText.Text = L.Get("DPadCone");
        AutomationProperties.SetName(DPadConeSlider, L.Get("DPadCone"));
        DeadZoneText.Text = L.Get("DeadZone");
        AutomationProperties.SetName(DeadZoneSlider, L.Get("DeadZone"));
        CursorSpeedText.Text = L.Get("CursorSpeed");
        AutomationProperties.SetName(CursorSpeedSlider, L.Get("CursorSpeed"));
        ScrollSectionText.Text = L.Get("SectionScrollTrigger");
        ScrollSpeedText.Text = L.Get("ScrollSpeed");
        AutomationProperties.SetName(ScrollSpeedSlider, L.Get("ScrollSpeed"));
        InvertScrollText.Text = L.Get("InvertScroll");
        AutomationProperties.SetName(InvertScrollSwitch, L.Get("InvertScroll"));
        LongPressText.Text = L.Get("LongPressMs");
        AutomationProperties.SetName(LongPressSlider, L.Get("LongPressMs"));
        RepeatText.Text = L.Get("RepeatMs");
        AutomationProperties.SetName(RepeatSlider, L.Get("RepeatMs"));

        WheelEnabledTitleText.Text = L.Get("WheelEnabledTitle");
        WheelEnabledDescText.Text = L.Get("WheelEnabledDesc");
        AutomationProperties.SetName(WheelEnabledSwitch, L.Get("WheelEnabledTitle"));

        BindingsHintText.Text = L.Get("BindingsHint");
        ResetBindingsButton.Content = L.Get("ResetDefaults");
        PopulateButtonChoices();
        UpdateGuideLabels();

        SkipScanTitleText.Text = L.Get("SkipScanTitle");
        SkipScanHintText.Text = L.Get("SkipScanHint");
        PauseTitleText.Text = L.Get("PauseTitle");
        PauseHintText.Text = L.Get("PauseHint");
        SkipScanInput.PlaceholderText = AppInput.PlaceholderText = L.Get("AppInputPlaceholder");
        AutomationProperties.SetName(SkipScanInput, SkipScanTitleText.Text + " · " + SkipScanInput.PlaceholderText);
        AutomationProperties.SetName(AppInput, PauseTitleText.Text + " · " + AppInput.PlaceholderText);
        AddSkipScanButton.Content = AddAppButton.Content = L.Get("AddButton");
        BrowseSkipScanButton.Content = BrowseAppButton.Content = L.Get("BrowseAppButton");
        GameFoldersTitleText.Text = L.Get("GameFoldersTitle");
        GameFoldersHintText.Text = L.Get("GameFoldersHint");
        BrowseFolderButton.Content = L.Get("BrowseFolderButton");
        AutoDetectGamesText.Text = L.Get("AutoDetectGames");
        AutomationProperties.SetName(AutoDetectGamesSwitch, L.Get("AutoDetectGames"));
        AutomationProperties.SetName(RefreshFoldersButton, L.Get("RefreshFolders"));
        RefreshFiltersUi();

        if (trayOpenItem is not null) trayOpenItem.Text = L.Get("TrayOpenSettings");
        if (trayAdminItem is not null) trayAdminItem.Text = L.Get("TrayRestartAdmin");
        traySnap.Text = L.Get("TraySnapToggle");
        if (trayExitItem is not null) trayExitItem.Text = L.Get("TrayExit");
        UpdateSnapStatus();

        tutorial?.ApplyLocalization();
        lastStatus = default;
    }
}
