using System;
using System.IO;
using System.Threading;
using Microsoft.UI.Xaml;

namespace MagicJoystick.App;

public partial class App : Application
{
    private Mutex? instance;
    private MainWindow? window;

    public App()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            TryWriteLog("fatal-error.log", args.ExceptionObject?.ToString() ?? "");
        UnhandledException += (_, args) =>
            TryWriteLog("startup-error.log", args.Message + Environment.NewLine + args.Exception);
        InitializeComponent();
    }

    private static void TryWriteLog(string fileName, string content)
    {
        try { File.WriteAllText(Path.Combine(AppContext.BaseDirectory, fileName), content); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        var smokeTest = Array.IndexOf(Environment.GetCommandLineArgs(), "--smoke-test") >= 0;
        var background = !smokeTest && Array.IndexOf(Environment.GetCommandLineArgs(), StartupRegistration.Argument) >= 0;
        if (smokeTest) TryWriteLog("smoke-trace.log", "Launching test instance\n");
        // A read-only smoke test can run alongside the user's live navigation instance.
        bool created;
        try { instance = new Mutex(true, smokeTest ? "Local\\MagicJoystick.SmokeTest" : "Local\\MagicJoystick.Desktop", out created); }
        catch (UnauthorizedAccessException)
        {
            // A copy started with higher privileges may own the desktop mutex.
            created = false;
        }
        // The old process exits only after the user accepts the UAC prompt. A
        // newly started copy may reach OnLaunched before the old one releases.
        if (!created && instance is not null && !smokeTest && InputAccess.Elevated &&
            Array.IndexOf(Environment.GetCommandLineArgs(), InputAccess.RestartArgument) >= 0)
        {
            try { created = instance.WaitOne(TimeSpan.FromSeconds(10)); }
            catch (AbandonedMutexException) { created = true; }
        }
        if (!created)
        {
            if (smokeTest) Environment.ExitCode = 2;
            else if (!background) Native.MessageBox(0, "MagicJoystick 已在运行，请从系统托盘打开。", "MagicJoystick", 0x40);
            instance?.Dispose();
            instance = null;
            Exit();
            return;
        }
        window = new MainWindow(smokeTest);
        window.Closed += (_, _) =>
        {
            if (instance is null) return;
            try { instance.ReleaseMutex(); }
            catch (ApplicationException) { }
            instance.Dispose();
            instance = null;
        };
        if (!background) window.Activate();
    }
}
