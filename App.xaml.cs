using Microsoft.Maui.Controls;
using System;
using System.IO;

namespace BookViewer;

public partial class App : Application
{
    public App()
    {
        AppDomain.CurrentDomain.UnhandledException += (s, e) =>
            LogCrash(e.ExceptionObject?.ToString() ?? "Unknown unhandled exception");

        try
        {
            InitializeComponent();
        }
        catch (Exception ex)
        {
            LogCrash("InitializeComponent failed:\n" + ex);
            throw;
        }
    }

    protected override Window CreateWindow(IActivationState? activationState)
    {
        try
        {
            return new Window(new NavigationPage(new Views.LibraryPage()));
        }
        catch (Exception ex)
        {
            LogCrash("CreateWindow failed:\n" + ex);
            throw;
        }
    }

    private static void LogCrash(string message)
    {
        try
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                "BookViewer");
            Directory.CreateDirectory(dir);
            File.WriteAllText(
                Path.Combine(dir, "startup_crash.txt"),
                $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}\n{message}");
        }
        catch { }
    }
}
