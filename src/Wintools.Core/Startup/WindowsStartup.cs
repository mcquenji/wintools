using System.Text.Json;
using Wintools.Core.Admin;
using Wintools.Core.Services;

namespace Wintools.Core.Startup;

/// <summary>Everything that starts with Windows, collected from all the places it can be set up in.</summary>
/// <param name="folder">Where to remember services that were turned off here. Windows lists them like any other that never starts.</param>
public sealed class WindowsStartup(IAdmin admin, IServices services, string folder) : IStartup
{
    private readonly string _servicesFile = Path.Combine(folder, "turned-off-services.json");
    private readonly StartupRegistry _registry = StartupRegistry.ForWindows();

    public Task<StartupList> LoadAsync() => LoadAsync(admin.IsReady);

    public Task<StartupList> LoadWithPermissionAsync() => LoadAsync(true);

    private async Task<StartupList> LoadAsync(bool asAdministrator)
    {
        var problems = new List<string>();
        var sources = new (string Problem, Func<Task<IEnumerable<StartupItem>>> List)[]
        {
            ("The startup lists in the registry could not be read.", () => Task.Run<IEnumerable<StartupItem>>(() => _registry.List().ToList())),
            ("Store apps could not be read.", () => Task.Run<IEnumerable<StartupItem>>(() => PackageStartup.List(Packages.List()).ToList())),
            ("Scheduled tasks could not be read.", async () => asAdministrator
                ? JsonSerializer.Deserialize<List<StartupItem>>(await admin.RunAsync(new ListStartupTasks()) ?? "[]")!
                : await Task.Run(ScheduledTasks.List)),
            ("Services could not be read.", ListServicesAsync),
        };

        var lists = await Task.WhenAll(sources.Select(async source =>
        {
            try
            {
                return await source.List();
            }
            catch (PermissionDeclinedException)
            {
                throw;
            }
            catch (Exception)
            {
                lock (problems)
                    problems.Add(source.Problem);
                return [];
            }
        }));
        return new StartupList([.. lists.SelectMany(l => l).OrderBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase)], problems, !asAdministrator);
    }

    /// <summary>Services that start by themselves, and others that did until they were turned off here.</summary>
    private async Task<IEnumerable<StartupItem>> ListServicesAsync()
    {
        var turnedOff = ReadTurnedOff();
        return (await services.LoadAsync())
            .Where(s => !s.IsPartOfWindows && (StartsAlone(s) || turnedOff.ContainsKey(s.Name)))
            .Select(FromService);
    }

    private static bool StartsAlone(ServiceItem service) => service.Start is ServiceStart.Automatic or ServiceStart.AutomaticDelayed;

    private Dictionary<string, ServiceStart> ReadTurnedOff()
    {
        try
        {
            return File.Exists(_servicesFile) ? JsonSerializer.Deserialize<Dictionary<string, ServiceStart>>(File.ReadAllText(_servicesFile))! : [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private async Task SetServiceEnabledAsync(string name, bool enabled)
    {
        var turnedOff = ReadTurnedOff();
        if (enabled)
        {
            await services.SetStartAsync(name, turnedOff.GetValueOrDefault(name, ServiceStart.Automatic));
            turnedOff.Remove(name);
        }
        else
        {
            var before = (await services.LoadAsync()).FirstOrDefault(s => s.Name == name)?.Start ?? ServiceStart.Automatic;
            await services.SetStartAsync(name, ServiceStart.Manual);
            turnedOff[name] = before;
        }
        SafeFile.Write(_servicesFile, JsonSerializer.Serialize(turnedOff));
    }

    private static StartupItem FromService(ServiceItem service) => new(StartupKind.Service, Scope.Machine, "", service.Name, service.DisplayName)
    {
        Company = service.Company,
        Command = service.Command,
        Program = service.Program,
        IsEnabled = StartsAlone(service),
        IsMissing = service.IsMissing,
        RunsAtBoot = true,
        NeedsPermission = true,
    };

    public async Task SetEnabledAsync(StartupItem item, bool enabled)
    {
        switch (item.Kind)
        {
            case StartupKind.StoreApp:
                await Task.Run(() => PackageStartup.SetEnabled(item.Location, item.Key, enabled));
                break;
            case StartupKind.Service:
                await SetServiceEnabledAsync(item.Key, enabled);
                break;
            case StartupKind.Task:
                await TryThenAskAsync(() => ScheduledTasks.SetEnabled(item.Location, enabled), new EnableTask(item.Location, enabled));
                break;
            case var _ when item.Scope == Scope.Machine:
                await admin.RunAsync(new ApproveMachineStartup(item.Location, item.Key, enabled));
                break;
            default:
                await Task.Run(() => _registry.Approve(item.Location, item.Key, enabled));
                break;
        }
    }

    public async Task RemoveAsync(StartupItem item)
    {
        if (item.Kind == StartupKind.Task)
            await TryThenAskAsync(() => ScheduledTasks.Remove(item.Location), new RemoveTask(item.Location));
        else if (item.Scope == Scope.Machine)
            await admin.RunAsync(new RemoveMachineStartup(item.Location, item.Key));
        else
            await Task.Run(() => _registry.Remove(item.Location, item.Key));
    }

    public Task AddAsync(string name, string program, string arguments) => Task.Run(() => _registry.Add(name, program, arguments));

    /// <summary>Many tasks belong to the user, so Windows is only asked for permission when it turns out to be needed.</summary>
    private async Task TryThenAskAsync(Action change, AdminCommand command)
    {
        try
        {
            await Task.Run(change);
        }
        catch (Exception e) when (e is UnauthorizedAccessException or System.Runtime.InteropServices.COMException { HResult: unchecked((int)0x80070005) })
        {
            await admin.RunAsync(command);
        }
    }
}
