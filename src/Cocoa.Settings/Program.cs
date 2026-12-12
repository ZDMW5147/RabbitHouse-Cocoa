using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;

namespace Cocoa.Settings;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (!args.Contains("--pipe"))
        {
            string backend = Path.Combine(AppContext.BaseDirectory, "Cocoa.Desktop.exe");
            if (!File.Exists(backend))
                backend = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "Cocoa.Desktop.exe"));
            if (File.Exists(backend))
                Process.Start(new ProcessStartInfo(backend, "--settings") { UseShellExecute = true });
            else
                MessageBoxW(IntPtr.Zero, "请先运行 Cocoa.Desktop.exe，再从托盘打开心爱的小屋。", "Rabbit House", 0);
            return 0;
        }

        int pipeIndex = Array.IndexOf(args, "--pipe");
        string pipeName = pipeIndex + 1 < args.Length ? args[pipeIndex + 1] : "";
        var app = new SettingsApplication();
        app.InitializeComponent();
        return app.Run(new MainWindow(pipeName, args));
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBoxW(IntPtr hwnd, string text, string caption, uint type);
}

public partial class SettingsApplication : Application
{
    private ResourceDictionary? _fluentDictionary;

    public SettingsApplication()
    {
        DispatcherUnhandledException += (_, e) => LogCrash(e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception ex) LogCrash(ex);
        };
    }

    internal void ApplyFluentTheme(bool dark)
    {
        string theme = dark ? "Dark" : "Light";
        var uri = new Uri($"pack://application:,,,/PresentationFramework.Fluent;component/Themes/Fluent.{theme}.xaml");
        if (_fluentDictionary?.Source == uri) return;

        var merged = Resources.MergedDictionaries;
        if (_fluentDictionary is not null)
            merged.Remove(_fluentDictionary);

        _fluentDictionary = new ResourceDictionary { Source = uri };
        // Insert before GlassStyles.xaml so custom Glassmorphism styles override Fluent defaults.
        merged.Insert(0, _fluentDictionary);
    }

    private static void LogCrash(Exception ex)
    {
        try
        {
            string folder = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "RabbitHouse", "Cocoa");
            Directory.CreateDirectory(folder);
            File.AppendAllText(Path.Combine(folder, "settings-errors.log"), DateTime.Now.ToString("O") + " " + ex + "\n");
        }
        catch { }
    }
}
