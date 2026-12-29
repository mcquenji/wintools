using System.Diagnostics;
using Microsoft.Win32;
using Wintools.Core.Admin;
using Wintools.Core.Startup;

namespace Wintools.Core.Menus;

public sealed record MenuEntry(string Id, string Name)
{
    /// <summary>What to right-click to see it, such as "Files" and "Folders".</summary>
    public IReadOnlyList<string> AppliesTo { get; init; } = [];
    public string? Company { get; init; }
    public string? Program { get; init; }
    public bool IsEnabled { get; init; }
    public bool IsPartOfWindows { get; init; }
    public bool NeedsPermission { get; init; }

    /// <summary>Set when a program adds the entry. Such an entry is turned off by the ID of the program.</summary>
    public string? HandlerId { get; init; }

    /// <summary>Set for a plain command: its keys below Software\Classes.</summary>
    public IReadOnlyList<MenuKey> Keys { get; init; } = [];
}

public sealed record MenuKey(Scope Scope, string Path);

public interface IMenus
{
    Task<IReadOnlyList<MenuEntry>> LoadAsync();
    Task SetEnabledAsync(MenuEntry entry, bool enabled);

    /// <summary>Whether a right-click shows the full menu at once instead of behind "Show more options".</summary>
    bool IsClassic { get; }
    Task SetClassicAsync(bool classic);
    Task RestartExplorerAsync();
}

/// <summary>Entries apps add to the menu that opens with a right-click on files, folders and drives.</summary>
public sealed class MenuRegistry(IAdmin admin) : IMenus
{
    private const string Classes = @"Software\Classes\";
    private const string Blocked = @"Software\Microsoft\Windows\CurrentVersion\Shell Extensions\Blocked";
    private const string NewMenu = @"Software\Classes\CLSID\{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}";

    private static readonly (string Key, string Label)[] Places =
    [
        ("*", "Files"),
        ("AllFilesystemObjects", "Files and folders"),
        ("Directory", "Folders"),
        ("Folder", "Folders"),
        (@"Directory\Background", "Inside a folder"),
        ("DesktopBackground", "Desktop"),
        ("Drive", "Drives"),
        (@"SystemFileAssociations\image", "Pictures"),
        (@"SystemFileAssociations\video", "Videos"),
        (@"SystemFileAssociations\audio", "Music"),
        (@"SystemFileAssociations\text", "Text files"),
    ];

    public Task<IReadOnlyList<MenuEntry>> LoadAsync() => Task.Run<IReadOnlyList<MenuEntry>>(() =>
    {
        using var blockedByUser = Registry.CurrentUser.OpenSubKey(Blocked);
        using var blockedForAll = Registry.LocalMachine.OpenSubKey(Blocked);
        bool IsBlocked(string id) => blockedByUser?.GetValue(id) is not null || blockedForAll?.GetValue(id) is not null;

        return [.. Handlers(IsBlocked).Concat(Commands()).Concat(PackageCommands(IsBlocked))
            // One program often adds itself in many places. For the user that is one entry.
            .GroupBy(e => e.Id, StringComparer.OrdinalIgnoreCase)
            .Select(same => same.First() with
            {
                AppliesTo = [.. same.SelectMany(e => e.AppliesTo).Distinct()],
                Keys = [.. same.SelectMany(e => e.Keys).Distinct()],
                IsEnabled = same.Any(e => e.IsEnabled),
                NeedsPermission = same.Any(e => e.NeedsPermission),
            })
            .OrderBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase)];
    });

    public async Task SetEnabledAsync(MenuEntry entry, bool enabled)
    {
        if (entry.HandlerId is { } id)
        {
            using var blocked = Registry.CurrentUser.CreateSubKey(Blocked);
            if (enabled)
                blocked.DeleteValue(id, throwOnMissingValue: false);
            else
                blocked.SetValue(id, entry.Name);
            return;
        }

        foreach (var key in entry.Keys)
        {
            if (key.Scope == Scope.Machine)
                await admin.RunAsync(new EnableMachineVerb(key.Path, enabled));
            else
                SetVerb(Registry.CurrentUser, key.Path, enabled);
        }
    }

    public bool IsClassic
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(NewMenu + @"\InprocServer32");
            return key?.GetValue("") is "";
        }
    }

    public Task SetClassicAsync(bool classic) => Task.Run(() =>
    {
        // An empty entry for the new menu makes File Explorer fall back to the full one.
        if (classic)
        {
            using var key = Registry.CurrentUser.CreateSubKey(NewMenu + @"\InprocServer32");
            key.SetValue("", "");
        }
        else
        {
            Registry.CurrentUser.DeleteSubKeyTree(NewMenu, throwOnMissingSubKey: false);
        }
    });

    public Task RestartExplorerAsync() => Task.Run(async () =>
    {
        var session = Process.GetCurrentProcess().SessionId;
        foreach (var explorer in Process.GetProcessesByName("explorer").Where(p => p.SessionId == session))
        {
            using (explorer)
            {
                explorer.Kill();
                explorer.WaitForExit(5000);
            }
        }
        // Windows normally brings the taskbar back by itself.
        await Task.Delay(2500);
        if (!Process.GetProcessesByName("explorer").Any(p => p.SessionId == session))
            Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe")) { UseShellExecute = true })?.Dispose();
    });

    internal static void SetMachineVerb(string path, bool enabled)
    {
        if (!Places.Any(p => path.StartsWith(p.Key + @"\shell\", StringComparison.OrdinalIgnoreCase)))
            throw new WintoolsException("This menu entry is in an unknown place.");
        SetVerb(Registry.LocalMachine, path, enabled);
    }

    private static void SetVerb(RegistryKey root, string path, bool enabled)
    {
        using var key = root.OpenSubKey(Classes + path, writable: true) ?? throw new WintoolsException("The menu entry no longer exists.");
        if (enabled)
            key.DeleteValue("LegacyDisable", throwOnMissingValue: false);
        else
            key.SetValue("LegacyDisable", "");
    }

    private static IEnumerable<MenuEntry> Handlers(Func<string, bool> isBlocked)
    {
        foreach (var (place, label) in Places)
        {
            using var handlers = Registry.ClassesRoot.OpenSubKey(place + @"\shellex\ContextMenuHandlers");
            foreach (var name in handlers?.GetSubKeyNames() ?? [])
            {
                using var handler = handlers!.OpenSubKey(name);
                // The ID is usually the value and the key has a readable name, but it can be the other way round.
                var id = new[] { handler?.GetValue("") as string, name }.FirstOrDefault(IsId)?.Trim();
                if (id is null)
                    continue;

                using var program = Registry.ClassesRoot.OpenSubKey($@"CLSID\{id}\InprocServer32");
                if (program is null)
                    continue; // Left behind by an app that was removed.
                using var description = Registry.ClassesRoot.OpenSubKey($@"CLSID\{id}");
                var info = ProgramInfo.For(CommandLine.FindProgram(program.GetValue("") as string));
                var readable = IsId(name) ? null : name;
                yield return new MenuEntry(id, (info.IsPartOfWindows ? null : info.Name) ?? readable ?? description?.GetValue("") as string ?? id)
                {
                    HandlerId = id,
                    AppliesTo = [label],
                    Company = info.Company,
                    Program = info.Path,
                    IsEnabled = !isBlocked(id),
                    IsPartOfWindows = info.IsPartOfWindows,
                };
            }
        }
    }

    private static IEnumerable<MenuEntry> Commands()
    {
        foreach (var scope in new[] { Scope.User, Scope.Machine })
        {
            var root = scope == Scope.User ? Registry.CurrentUser : Registry.LocalMachine;
            foreach (var (place, label) in Places)
            {
                using var shell = root.OpenSubKey(Classes + place + @"\shell");
                foreach (var verb in shell?.GetSubKeyNames() ?? [])
                {
                    using var key = shell!.OpenSubKey(verb);
                    // Entries without a menu item of their own.
                    if (key is null || key.GetValue("ProgrammaticAccessOnly") is not null)
                        continue;
                    using var command = key.OpenSubKey("command");
                    var info = ProgramInfo.For(CommandLine.FindProgram(command?.GetValue("") as string));
                    var name = (IndirectString.Resolve(key.GetValue("MUIVerb") as string) ?? IndirectString.Resolve(key.GetValue("") as string) ?? verb).Replace("&", "");
                    yield return new MenuEntry($"{scope}:{verb}:{name}", name)
                    {
                        AppliesTo = [label],
                        Company = info.Company,
                        Program = info.Path,
                        IsEnabled = key.GetValue("LegacyDisable") is null,
                        IsPartOfWindows = info.IsPartOfWindows || info.Path is null && scope == Scope.Machine,
                        NeedsPermission = scope == Scope.Machine,
                        Keys = [new MenuKey(scope, $@"{place}\shell\{verb}")],
                    };
                }
            }
        }
    }

    /// <summary>Entries of packaged apps, which are the only ones that show up in the short menu of Windows 11.</summary>
    private static IEnumerable<MenuEntry> PackageCommands(Func<string, bool> isBlocked) =>
        from package in Packages.List()
        from item in package.Extensions("windows.fileExplorerContextMenus").SelectMany(e => e.Descendants()).Where(e => e.Name.LocalName == "ItemType")
        from verb in item.Elements().Where(e => e.Name.LocalName == "Verb")
        let id = "{" + ((string?)verb.Attribute("Clsid"))?.Trim('{', '}').ToUpperInvariant() + "}"
        where IsId(id)
        select new MenuEntry(id, package.Name)
        {
            HandlerId = id,
            AppliesTo = [(string?)item.Attribute("Type") switch
            {
                "*" => "Files",
                "Directory" => "Folders",
                @"Directory\Background" => "Inside a folder",
                "Drive" => "Drives",
                { } type => type,
                null => "Files",
            }],
            Company = package.Publisher,
            IsEnabled = !isBlocked(id),
            IsPartOfWindows = package.IsSystem,
        };

    private static bool IsId(string? text) => text is { Length: >= 38 } && Guid.TryParseExact(text.Trim(), "B", out _);
}
