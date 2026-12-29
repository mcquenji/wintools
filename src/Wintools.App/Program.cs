using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;
using Velopack;
using Wintools.Core.Admin;
using Wintools.Core.Ssh;

namespace Wintools;

public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        // The copy with administrator rights that carries out changes for the app. It never shows anything.
        if (args is [AdminConnection.HelperArgument, var pipe, var app] && int.TryParse(app, out var appId))
            return Task.Run(() => AdminConnection.RunHelperAsync(pipe, appId)).GetAwaiter().GetResult();

        // The copy that SSH starts to ask for a password.
        if (SshPrompts.AnswerIfAsked(args) is { } code)
            return code;

        // During an install, update or uninstall this handles the step and exits.
        VelopackApp.Build().OnBeforeUninstallFastCallback(_ => Uninstall.RemoveUserData()).Run();
        WinRT.ComWrappersSupport.InitializeComWrappers();

        // A test run has a data folder of its own and must not be mistaken for the installed app.
        var instance = AppInstance.FindOrRegisterForKey(DevOptions.IsTest ? $"Wintools-{Environment.ProcessId}" : "Wintools");
        if (!instance.IsCurrent)
        {
            // The call must not block an STA thread.
            var activation = AppInstance.GetCurrent().GetActivatedEventArgs();
            Task.Run(() => instance.RedirectActivationToAsync(activation).AsTask()).Wait();
            return 0;
        }

        Application.Start(_ =>
        {
            var dispatcher = DispatcherQueue.GetForCurrentThread();
            SynchronizationContext.SetSynchronizationContext(new DispatcherQueueSynchronizationContext(dispatcher));
            new App();
            instance.Activated += (_, _) => dispatcher.TryEnqueue(() => App.Window.BringToFront());
        });
        return 0;
    }
}

/// <summary>Switches for test runs and screenshots.</summary>
internal static class DevOptions
{
    /// <summary>Another folder for the settings, so that a test never touches the real ones.</summary>
    public static string? DataFolder { get; } = Read("DATA");

    /// <summary>Shows made-up content and changes nothing on this PC.</summary>
    public static bool IsDemo { get; } = Read("DEMO") == "1";

    /// <summary>The user and the PC as in an SSH command.</summary>
    public static string Address { get; } = IsDemo ? "alex@laptop" : $"{Environment.UserName}@{Environment.MachineName}".ToLowerInvariant();

    /// <summary>The page to open, such as "network/ports".</summary>
    public static string? Page { get; } = Read("PAGE");

    /// <summary>Something to open on that page, such as a dialog.</summary>
    public static string? Open { get; } = Read("OPEN");

    /// <summary>The size of the window, such as "1200x800".</summary>
    public static string? Size { get; } = Read("SIZE");

    public static bool IsTest => DataFolder is not null;

    /// <summary>Notes that a page shows its content, so that a screenshot is not taken too early.</summary>
    public static void Ready(string page)
    {
        if (Read("READY") is { } file)
            File.AppendAllText(file, page + Environment.NewLine);
    }

    private static string? Read(string name) => Environment.GetEnvironmentVariable("WINTOOLS_" + name) is { Length: > 0 } value ? value : null;
}
