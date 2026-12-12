using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using Cocoa.Core;

namespace Cocoa.Desktop;

internal static class Program
{
    internal static bool Portable { get; private set; }
    internal static bool IsTesting { get; private set; }
    internal static string DataDirectory { get; private set; } = "";
    private static Mutex? _mutex;

    [STAThread]
    public static int Main(string[] args)
    {
        Portable = args.Contains("--portable");
        IsTesting = args.Contains("--test") || args.Contains("--test-menu") || args.Contains("--test-host") ||
            args.Contains("--test-outfits") || args.Contains("--render-cels");
        DataDirectory = IsTesting ? Path.Combine(AppContext.BaseDirectory, "test-data") :
            Portable ? PortableDataDirectory() :
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RabbitHouse", "Cocoa");
        try
        {
            bool renderQa = args.Contains("--render-qa") || args.Contains("--render-cels");
            if (!IsTesting && !renderQa)
            {
                _mutex = new Mutex(true, @"Local\CocoaRabbitHouseDesktopV1", out bool created);
                if (!created) { Native.PostMessage(Native.FindWindow(null, PetWindow.WindowTitle), args.Contains("--settings")?Native.WmAppSettings:Native.WmAppRestore, IntPtr.Zero, IntPtr.Zero); return 0; }
            }
            var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
            app.DispatcherUnhandledException += (_, e) => { Log(e.Exception.ToString()); MessageBox.Show("心爱遇到一个运行问题，详情已记录到：\n" + DataDirectory, "Rabbit House"); e.Handled = true; app.Shutdown(1); };
            if (renderQa)
            {
                int outfitIndex = Array.IndexOf(args, "--outfit");
                var catalogForRender = outfitIndex < 0
                    ? new SpriteCatalog(AppContext.BaseDirectory)
                    : OpenForOutfitQa(args[outfitIndex + 1]);
                if (args.Contains("--render-cels")) QaRunner.RenderCels(catalogForRender, args.Last());
                else QaRunner.Render(catalogForRender, args.Last());
                return 0;
            }
            var store = new SettingsStore(DataDirectory);bool firstLaunch=!File.Exists(store.FilePath);var settings=store.Load();
            var defaults=Path.Combine(AppContext.BaseDirectory,"config","default-settings.json");
            if(firstLaunch&&File.Exists(defaults))
            {try{settings=JsonSerializer.Deserialize<PetSettings>(File.ReadAllText(defaults),SettingsStore.JsonOptions)??settings;settings.Validate();}catch(JsonException ex){Log("默认配置无效："+ex.Message);}}
            var wardrobe = new SpriteWardrobe(AppContext.BaseDirectory);
            var catalog = wardrobe.OpenInitial(settings);
            var pet = new PetWindow(settings, store, catalog, wardrobe); app.MainWindow = pet;
            if (args.Contains("--test-outfits")) return QaRunner.Outfits(pet, args.Last());
            if (args.Contains("--settings") || firstLaunch && !IsTesting && !args.Contains("--no-settings"))
                pet.Loaded += (_, _) => pet.OpenSettings();
            if (args.Contains("--test")) pet.Loaded += async (_, _) => await QaRunner.Integration(pet, args.Last());
            else if (args.Contains("--test-menu")) pet.Loaded += async (_, _) => await QaRunner.MenuIntegration(pet, args.Last());
            return app.Run(pet);
        }
        catch (Exception ex)
        { Log(ex.ToString()); MessageBox.Show("启动失败：" + ex.Message + "\n\n请保持 assets、config 文件夹与程序放在一起。", "Rabbit House"); return 1; }
        finally { _mutex?.Dispose(); }
    }

    internal static string? PublishedLauncher()
    {
        var runtime = new DirectoryInfo(AppContext.BaseDirectory);
        if (!runtime.Name.Equals("runtime", StringComparison.OrdinalIgnoreCase) || runtime.Parent == null)
            return null;

        string launcher = Path.Combine(runtime.Parent.FullName, "Cocoa.Desktop.exe");
        return File.Exists(launcher) ? launcher : null;
    }

    private static string PortableDataDirectory()
    {
        string profile = Path.Combine(AppContext.BaseDirectory, "user-data");
        if (Directory.Exists(profile) || PublishedLauncher() is not { } launcher)
            return profile;

        string legacyProfile = Path.Combine(Path.GetDirectoryName(launcher)!, "user-data");
        return Directory.Exists(legacyProfile) ? legacyProfile : profile;
    }

    private static SpriteCatalog OpenForOutfitQa(string id)
    {
        var settings = new PetSettings { OutfitId = id };
        var catalog = new SpriteWardrobe(AppContext.BaseDirectory).OpenInitial(settings);
        if (settings.OutfitId != id) throw new InvalidDataException("没有可用于渲染的服装：" + id);
        return catalog;
    }
    internal static void Log(string message)
    {
        try { Directory.CreateDirectory(DataDirectory); File.AppendAllText(Path.Combine(DataDirectory, "errors.log"), DateTime.Now.ToString("O") + " " + message + Environment.NewLine); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
