using System;
using System.IO;
using Microsoft.UI.Xaml;
using TenantLens.Views;

namespace TenantLens;

public sealed partial class App : Application
{
    private Window? _window;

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
    /// The log holds only the error and where in the code it happened, not search results or sign-in data.
    /// </summary>
    private static void OnUnhandledException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs e)
    {
        try
        {
            var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TenantLens");
            Directory.CreateDirectory(folder);
            File.AppendAllText(Path.Combine(folder, "error.log"),
                $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} Tenant Lens {typeof(App).Assembly.GetName().Version}{Environment.NewLine}{e.Exception}{Environment.NewLine}{Environment.NewLine}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
