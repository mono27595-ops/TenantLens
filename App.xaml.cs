using System;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using TenantLens.Services;
using TenantLens.Views;

namespace TenantLens;

public sealed partial class App : Application
{
    private Window? _window;

    /// <summary>
    /// A single-file app is unpacked to a temporary folder at startup. Windows App SDK looks for the interface
    /// resources next to the .exe unless these variables point it to that folder. A module initializer runs when
    /// the .exe loads, before WinUI starts; the App constructor would be too late.
    /// </summary>
    [ModuleInitializer]
    internal static void SetWindowsAppRuntimeBaseDirectory()
    {
        Environment.SetEnvironmentVariable("MICROSOFT_WINDOWSAPPRUNTIME_BASE_DIRECTORY", AppContext.BaseDirectory);
        Environment.SetEnvironmentVariable(
            "MICROSOFT_WINDOWSAPPRUNTIME_BASE_DIRECTORY_PID", Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
    }

    public App()
    {
        InitializeComponent();
        UnhandledException += OnUnhandledException;
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        _window = new MainWindow();
        _window.Activate();
    }

    /// <summary>
    /// Writes the error to %LOCALAPPDATA%\TenantLens\error.log before the app closes, so a crash can be diagnosed.
    /// The log holds only the error's type, code and where in the code it happened: not its message, which can quote
    /// tenant data, and not search results or sign-in data.
    /// </summary>
    private static void OnUnhandledException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs e)
    {
        try
        {
            var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TenantLens");
            Directory.CreateDirectory(folder);
            File.AppendAllText(Path.Combine(folder, "error.log"),
                CrashReport.Format(e.Exception, DateTime.Now, typeof(App).Assembly.GetName().Version?.ToString() ?? "unknown"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
