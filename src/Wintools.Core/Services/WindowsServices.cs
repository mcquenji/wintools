using System.ComponentModel;
using System.ServiceProcess;
using Microsoft.Win32;
using Windows.Win32;
using Windows.Win32.Security;
using Windows.Win32.System.Services;
using Wintools.Core.Admin;

namespace Wintools.Core.Services;

public enum ServiceStart { Automatic, AutomaticDelayed, Manual, Disabled }

public enum ServiceAction { Start, Stop, Restart }

public sealed record ServiceItem(string Name, string DisplayName)
{
    public string? Description { get; init; }
    public string? Company { get; init; }
    public string Command { get; init; } = "";
    public string? Program { get; init; }
    public bool IsMissing { get; init; }
    public bool IsRunning { get; init; }
    public bool CanStop { get; init; }
    public ServiceStart Start { get; init; }
    public bool IsPartOfWindows { get; init; }

    /// <summary>Windows does not start, or nobody can sign in, without these.</summary>
    public bool IsEssential => Essential.Contains(Name);

    private static readonly HashSet<string> Essential = new(StringComparer.OrdinalIgnoreCase)
    {
        "RpcSs", "RpcEptMapper", "DcomLaunch", "LSM", "SamSs", "Power", "PlugPlay", "ProfSvc", "UserManager", "EventLog",
        "gpsvc", "Schedule", "SystemEventsBroker", "BrokerInfrastructure", "CoreMessagingRegistrar", "BFE", "mpssvc",
        "Winmgmt", "CryptSvc", "nsi", "Dhcp", "Dnscache", "StateRepository", "TrustedInstaller", "KeyIso", "VaultSvc",
        "WinDefend", "wscsvc", "SecurityHealthService", "AppXSvc", "Netlogon", "LanmanWorkstation", "DeviceInstall",
    };
}

public interface IServices
{
    Task<IReadOnlyList<ServiceItem>> LoadAsync();

    /// <summary>Running services that would stop together with this one.</summary>
    Task<IReadOnlyList<string>> GetDependentsAsync(string name);

    Task SetStartAsync(string name, ServiceStart start);
    Task RunAsync(string name, ServiceAction action);
}

public sealed class WindowsServices(IAdmin admin) : IServices
{
    private const string ServicesKey = @"SYSTEM\CurrentControlSet\Services\";
    private const int PerUserInstance = 0x80;

    public Task<IReadOnlyList<ServiceItem>> LoadAsync() => Task.Run<IReadOnlyList<ServiceItem>>(() =>
        [.. ServiceController.GetServices().AsParallel().Select(Read).OfType<ServiceItem>()
            .OrderBy(s => s.DisplayName, StringComparer.CurrentCultureIgnoreCase)]);

    public Task<IReadOnlyList<string>> GetDependentsAsync(string name) => Task.Run<IReadOnlyList<string>>(() =>
    {
        using var service = new ServiceController(name);
        return [.. service.DependentServices.Where(s => s.Status != ServiceControllerStatus.Stopped).Select(s => s.DisplayName)];
    });

    public Task SetStartAsync(string name, ServiceStart start) => admin.RunAsync(new SetServiceStart(name, start));

    public Task RunAsync(string name, ServiceAction action) => admin.RunAsync(new ControlService(name, action));

    private static ServiceItem? Read(ServiceController service)
    {
        using (service)
        {
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(ServicesKey + service.ServiceName);
                // Windows creates a copy of some services for each signed-in user, with a random name.
                if (key is null || ((key.GetValue("Type") as int? ?? 0) & PerUserInstance) != 0)
                    return null;

                var command = key.GetValue("ImagePath") as string ?? "";
                var host = CommandLine.FindProgram(command);
                var isHosted = Path.GetFileName(host)?.Equals("svchost.exe", StringComparison.OrdinalIgnoreCase) == true;
                using var parameters = isHosted ? key.OpenSubKey("Parameters") : null;
                var library = (parameters?.GetValue("ServiceDll") ?? key.GetValue("ServiceDll")) as string;
                var info = ProgramInfo.For(library ?? host);
                return new ServiceItem(service.ServiceName, service.DisplayName)
                {
                    Description = IndirectString.Resolve(key.GetValue("Description") as string),
                    Company = info.Company ?? (isHosted ? "Microsoft" : null),
                    Command = command,
                    Program = info.Path,
                    IsMissing = info.Path is not null && !info.Exists && !isHosted && Path.IsPathFullyQualified(info.Path),
                    IsRunning = service.Status is ServiceControllerStatus.Running or ServiceControllerStatus.StartPending,
                    CanStop = service.Status == ServiceControllerStatus.Running && service.CanStop,
                    Start = (key.GetValue("Start") as int? ?? 3) switch
                    {
                        <= 2 => key.GetValue("DelayedAutostart") is 1 ? ServiceStart.AutomaticDelayed : ServiceStart.Automatic,
                        3 => ServiceStart.Manual,
                        _ => ServiceStart.Disabled,
                    },
                    IsPartOfWindows = info.IsPartOfWindows || (isHosted && library is null)
                        || info.Company?.StartsWith("Microsoft", StringComparison.OrdinalIgnoreCase) == true
                        && info.Path?.Contains(@"\Windows Defender", StringComparison.OrdinalIgnoreCase) == true,
                };
            }
            catch (Exception e) when (e is InvalidOperationException or Win32Exception or System.Security.SecurityException)
            {
                // Removed in the meantime, or hidden from everyone but Windows.
                return null;
            }
        }
    }
}

/// <summary>Changes to services. Only runs with administrator rights.</summary>
internal static class ServiceControl
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    public static unsafe void SetStart(string name, ServiceStart start)
    {
        const uint noChange = 0xFFFFFFFF, connect = 1, queryConfig = 1, changeConfig = 2;
        using var manager = PInvoke.OpenSCManager(null, null, connect);
        using var service = manager.IsInvalid ? throw new Win32Exception()
            : PInvoke.OpenService(manager, name, changeConfig | queryConfig);
        if (service.IsInvalid)
            throw Explain(new Win32Exception());

        var type = start switch
        {
            ServiceStart.Automatic or ServiceStart.AutomaticDelayed => SERVICE_START_TYPE.SERVICE_AUTO_START,
            ServiceStart.Manual => SERVICE_START_TYPE.SERVICE_DEMAND_START,
            _ => SERVICE_START_TYPE.SERVICE_DISABLED,
        };
        if (!PInvoke.ChangeServiceConfig(service, (ENUM_SERVICE_TYPE)noChange, type, (SERVICE_ERROR)noChange, null, null, null, null, null, null))
            throw Explain(new Win32Exception());

        if (type == SERVICE_START_TYPE.SERVICE_AUTO_START)
        {
            var delayed = new SERVICE_DELAYED_AUTO_START_INFO { fDelayedAutostart = start == ServiceStart.AutomaticDelayed };
            // Some services do not support a delay, which is no reason to fail.
            PInvoke.ChangeServiceConfig2W(service, SERVICE_CONFIG.SERVICE_CONFIG_DELAYED_AUTO_START_INFO, &delayed);
        }
    }

    public static void Run(string name, ServiceAction action)
    {
        using var service = new ServiceController(name);
        try
        {
            if (action != ServiceAction.Start && service.Status != ServiceControllerStatus.Stopped)
            {
                service.Stop(stopDependentServices: true);
                service.WaitForStatus(ServiceControllerStatus.Stopped, Patience);
            }
            if (action != ServiceAction.Stop)
            {
                service.Start();
                service.WaitForStatus(ServiceControllerStatus.Running, Patience);
            }
        }
        catch (InvalidOperationException e) when (e.InnerException is Win32Exception inner)
        {
            throw Explain(inner);
        }
        catch (System.ServiceProcess.TimeoutException)
        {
            throw new WintoolsException("The service did not react in time.");
        }
    }

    private static WintoolsException Explain(Win32Exception e) => new(e.NativeErrorCode switch
    {
        5 => "Windows protects this service from changes.",
        1053 => "The service did not react in time.",
        1056 => "The service is already running.",
        1058 => "The service is turned off. Set it to start manually or automatically first.",
        1060 => "The service no longer exists.",
        1067 or 1064 => "The service stopped right after it was started.",
        1072 => "The service is being removed. Restart the PC to finish that.",
        _ => e.Message,
    }, e);
}
