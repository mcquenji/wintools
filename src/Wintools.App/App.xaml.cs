using Microsoft.UI.Xaml;
using Wintools.Core.Admin;
using Wintools.Core.Hosts;
using Wintools.Core.Menus;
using Wintools.Core.Network;
using Wintools.Core.Services;
using Wintools.Core.SignIn;
using Wintools.Core.Ssh;
using Wintools.Core.Startup;
using Wintools.Core.Variables;
using Wintools.Demo;

namespace Wintools;

/// <summary>Everything the pages work with.</summary>
public sealed record Backend(
    IAdmin Admin, VariableService Variables, IStartup Startup, IServices Services, INetwork Network, ISsh Ssh, ISignIn SignIn, IMenus Menus, IHosts Hosts)
{
    public static Backend ForWindows(string dataFolder)
    {
        var admin = new AdminConnection();
        var services = new WindowsServices(admin);
        return new Backend(admin, new VariableService(new RegistryVariables(admin), new VariableStore(dataFolder)),
            new WindowsStartup(admin, services, dataFolder), services, new WindowsNetwork(admin), new WindowsSsh(admin, services, dataFolder),
            new WindowsSignIn(admin), new MenuRegistry(admin), new WindowsHostsFile(admin, dataFolder));
    }
}

public partial class App : Application
{
    public static string DataFolder { get; } = DevOptions.DataFolder
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Wintools");

    public static Settings Settings { get; } = Settings.Load(DataFolder);

    public static Backend Backend { get; private set; } = null!;

    public static TrafficHistory Traffic { get; private set; } = null!;

    public static Updater Updater { get; private set; } = null!;

    public static MainWindow Window { get; private set; } = null!;

    public App()
    {
        InitializeComponent();
        UnhandledException += (_, e) =>
        {
            Log.Write(e.Exception);
            e.Handled = true;
        };
        TaskScheduler.UnobservedTaskException += (_, e) => Log.Write(e.Exception);
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        AccentContrast.Apply(Resources);
        Backend = DevOptions.IsDemo ? DemoBackend.Create(DataFolder) : Backend.ForWindows(DataFolder);
        Traffic = new TrafficHistory(Backend.Network);
        Window = new MainWindow();
        Updater = new Updater(() => Window.Close());
        Window.Open();
    }
}

/// <summary>A short log for problems nobody expected. It stays on this PC.</summary>
internal static class Log
{
    private const int MaxSize = 200_000;
    private static readonly Lock Gate = new();

    public static string FilePath => Path.Combine(App.DataFolder, "log.txt");

    public static void Write(Exception exception)
    {
        lock (Gate)
        {
            try
            {
                Directory.CreateDirectory(App.DataFolder);
                if (File.Exists(FilePath) && new FileInfo(FilePath).Length > MaxSize)
                    File.Delete(FilePath);
                File.AppendAllText(FilePath, $"{DateTime.Now:s} {Updater.Version} {exception}{Environment.NewLine}");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // There is nowhere left to report it.
            }
        }
    }
}
