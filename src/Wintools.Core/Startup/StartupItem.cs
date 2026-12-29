namespace Wintools.Core.Startup;

public enum StartupKind
{
    /// <summary>An entry in one of the registry's Run lists.</summary>
    Registry,

    /// <summary>A file in one of the Startup folders.</summary>
    Folder,

    /// <summary>A scheduled task that runs at sign-in or when the PC starts.</summary>
    Task,

    /// <summary>An app from the Store or another package.</summary>
    StoreApp,

    /// <summary>A service that starts with Windows.</summary>
    Service,

    /// <summary>Runs a single time at the next sign-in.</summary>
    Once,

    /// <summary>Set by a policy.</summary>
    Policy,
}

/// <param name="Location">Where the entry is, in a form its source understands.</param>
/// <param name="Key">The name of the entry at that place.</param>
public sealed record StartupItem(StartupKind Kind, Scope Scope, string Location, string Key, string Name)
{
    public string? Company { get; init; }
    public string Command { get; init; } = "";
    public string? Program { get; init; }
    public bool IsEnabled { get; init; } = true;

    /// <summary>The program was uninstalled or moved, so the entry does nothing.</summary>
    public bool IsMissing { get; init; }
    public bool IsPartOfWindows { get; init; }

    /// <summary>Starts before anyone signs in.</summary>
    public bool RunsAtBoot { get; init; }

    /// <summary>Whether changing it needs administrator rights.</summary>
    public bool NeedsPermission { get; init; }

    public bool CanToggle => Kind is not (StartupKind.Once or StartupKind.Policy);
    public bool CanRemove => Kind is not (StartupKind.StoreApp or StartupKind.Service) && !(Kind == StartupKind.Task && IsPartOfWindows);
}

/// <param name="Problems">Places that could not be read, in words for the user.</param>
public sealed record StartupList(IReadOnlyList<StartupItem> Items, IReadOnlyList<string> Problems, bool HidesProtectedTasks);

public interface IStartup
{
    Task<StartupList> LoadAsync();

    /// <summary>Also lists the tasks Windows shows only to administrators.</summary>
    Task<StartupList> LoadWithPermissionAsync();

    Task SetEnabledAsync(StartupItem item, bool enabled);
    Task RemoveAsync(StartupItem item);
    Task AddAsync(string name, string program, string arguments);
}
