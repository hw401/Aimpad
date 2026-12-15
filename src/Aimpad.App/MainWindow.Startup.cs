using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Aimpad.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Aimpad.App;

public sealed partial class MainWindow
{
    private Task? startupLoadTask;

    private void InitializeStartup()
    {
        if (!smokeTest) Root.Loaded += FirstRun;
        if (smokeTest)
        {
            StartupSwitch.IsOn = false;
            StartupSwitch.Toggled += StartupToggled;
            return;
        }
        if (PackageIdentity.IsPackaged)
        {
            StartupSwitch.IsEnabled = false;
            startupLoadTask = InitializePackagedStartupAsync();
            return;
        }
        try
        {
            StartupSwitch.IsOn = StartupRegistration.Load();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            startupError = L.Format("StartupReadError", ex.Message);
            StartupSwitch.IsEnabled = false;
            return;
        }
        StartupSwitch.Toggled += StartupToggled;
    }

    private async Task InitializePackagedStartupAsync()
    {
        try
        {
            var enabled = await StartupRegistration.LoadPackagedAsync();
            if (closed) return;
            updatingStartup = true;
            try { StartupSwitch.IsOn = enabled; }
            finally { updatingStartup = false; }
            StartupSwitch.IsEnabled = true;
            StartupSwitch.Toggled += StartupToggled;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or COMException)
        {
            if (closed) return;
            startupError = L.Format("StartupReadError", ex.Message);
            StartupSwitch.IsEnabled = false;
        }
    }

    private void FirstRun(object sender, RoutedEventArgs args)
    {
        Root.Loaded -= FirstRun;
        if (!settings.TutorialCompleted) ShowTutorial();
        else AskAboutStartup();
    }

    private void PracticeClick(object sender, RoutedEventArgs args) => ShowTutorial();

    private void ShowTutorial()
    {
        if (tutorial is not null) return;
        runtime?.SetLesson(true);
        snapRing?.Hide();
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
        runtime?.SetLesson(false);
        snapRing?.Hide();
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
        Title = L.Get("StartupDialogTitle"),
        Content = L.Get("StartupDialogContent"),
        PrimaryButtonText = L.Get("StartupDialogEnable"),
        CloseButtonText = L.Get("StartupDialogLater"),
        DefaultButton = ContentDialogButton.Close
    };

    private async void AskAboutStartup()
    {
        if (startupLoadTask is not null) await startupLoadTask;
        if (closed || exitRequested || settings.StartupPrompted || !StartupSwitch.IsEnabled || StartupSwitch.IsOn) return;
        var choice = await StartupDialog().ShowAsync();
        if (closed || exitRequested) return;
        if (choice == ContentDialogResult.Primary) StartupSwitch.IsOn = true;
        settings.StartupPrompted = true;
        SaveSettings();
    }

    private async void StartupToggled(object sender, RoutedEventArgs args)
    {
        if (updatingStartup) return;
        var desired = StartupSwitch.IsOn;
        try
        {
            if (!smokeTest)
            {
                if (PackageIdentity.IsPackaged)
                {
                    StartupSwitch.IsEnabled = false;
                    try { await StartupRegistration.SetPackagedAsync(desired); }
                    finally { if (!closed) StartupSwitch.IsEnabled = true; }
                }
                else StartupRegistration.Set(desired);
            }
            startupError = null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException or COMException)
        {
            if (closed) return;
            startupError = L.Format("StartupWriteError", ex.Message);
            updatingStartup = true;
            try { StartupSwitch.IsOn = !desired; }
            finally { updatingStartup = false; }
        }
    }
}
