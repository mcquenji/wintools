using Microsoft.Win32;

namespace Wintools.Core.Startup;

/// <summary>
/// The Run lists and Startup folders. They are turned off the way Task Manager does it, in the StartupApproved keys,
/// so both always agree and nothing depends on Wintools staying installed.
/// </summary>
public sealed class StartupRegistry(RegistryKey user, RegistryKey machine, string userFolder, string machineFolder)
{
    private const string Windows = @"SOFTWARE\Microsoft\Windows\CurrentVersion";
    private const string Windows32 = @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion";
    private const string Approved = Windows + @"\Explorer\StartupApproved\";

    private sealed record Place(string Id, StartupKind Kind, Scope Scope, string Path, string? ApprovedPath);

    private static readonly Place[] Places =
    [
        new("user-run", StartupKind.Registry, Scope.User, Windows + @"\Run", Approved + "Run"),
        new("machine-run", StartupKind.Registry, Scope.Machine, Windows + @"\Run", Approved + "Run"),
        new("machine-run32", StartupKind.Registry, Scope.Machine, Windows32 + @"\Run", Approved + "Run32"),
        new("user-once", StartupKind.Once, Scope.User, Windows + @"\RunOnce", null),
        new("machine-once", StartupKind.Once, Scope.Machine, Windows + @"\RunOnce", null),
        new("machine-once32", StartupKind.Once, Scope.Machine, Windows32 + @"\RunOnce", null),
        new("user-policy", StartupKind.Policy, Scope.User, Windows + @"\Policies\Explorer\Run", null),
        new("machine-policy", StartupKind.Policy, Scope.Machine, Windows + @"\Policies\Explorer\Run", null),
        new("user-folder", StartupKind.Folder, Scope.User, "", Approved + "StartupFolder"),
        new("machine-folder", StartupKind.Folder, Scope.Machine, "", Approved + "StartupFolder"),
    ];

    public static StartupRegistry ForWindows() => new(Registry.CurrentUser, Registry.LocalMachine,
        Environment.GetFolderPath(Environment.SpecialFolder.Startup), Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup));

    public IEnumerable<StartupItem> List() => Places.SelectMany(place => place.Kind == StartupKind.Folder ? ListFolder(place) : ListKey(place));

    public void Approve(string location, string name, bool enabled)
    {
        var place = Find(location);
        if (place.ApprovedPath is null)
            throw new WintoolsException("This entry cannot be turned off, only removed.");
        using var key = Root(place).CreateSubKey(place.ApprovedPath);
        // The first byte is the state, the last eight say when it was turned off.
        var state = new byte[12];
        state[0] = (byte)(enabled ? 2 : 3);
        if (!enabled)
            BitConverter.TryWriteBytes(state.AsSpan(4), DateTime.UtcNow.ToFileTimeUtc());
        key.SetValue(name, state, RegistryValueKind.Binary);
    }

    public void Remove(string location, string name)
    {
        var place = Find(location);
        if (place.Kind == StartupKind.Folder)
        {
            // The name must stay a name: this also runs with administrator rights.
            if (name != Path.GetFileName(name))
                throw new WintoolsException("The entry has an invalid name.");
            File.Delete(Path.Combine(Folder(place), name));
        }
        else
        {
            using var key = Root(place).OpenSubKey(place.Path, writable: true);
            key?.DeleteValue(name, throwOnMissingValue: false);
        }

        if (place.ApprovedPath is not null)
        {
            using var approved = Root(place).OpenSubKey(place.ApprovedPath, writable: true);
            approved?.DeleteValue(name, throwOnMissingValue: false);
        }
    }

    public void Add(string name, string program, string arguments)
    {
        using var key = user.CreateSubKey(Windows + @"\Run");
        var free = name;
        for (var number = 2; key.GetValue(free) is not null; number++)
            free = $"{name} ({number})";
        key.SetValue(free, $"\"{program}\" {arguments}".TrimEnd());
        // A leftover from an earlier entry of that name could keep it turned off.
        Approve("user-run", free, true);
    }

    /// <summary>The state is even when it is on (2, 6) and odd when it is off (3, 7).</summary>
    public static bool IsApproved(byte[]? state) => state is not { Length: > 0 } || (state[0] & 1) == 0;

    private IEnumerable<StartupItem> ListKey(Place place)
    {
        using var key = Root(place).OpenSubKey(place.Path);
        if (key is null)
            yield break;
        using var approved = place.ApprovedPath is null ? null : Root(place).OpenSubKey(place.ApprovedPath);
        foreach (var name in key.GetValueNames())
        {
            if (name.Length == 0 || key.GetValue(name)?.ToString() is not { Length: > 0 } command)
                continue;
            yield return Item(place, name, name, command, CommandLine.FindProgram(command), approved);
        }
    }

    private IEnumerable<StartupItem> ListFolder(Place place)
    {
        var folder = new DirectoryInfo(Folder(place));
        if (!folder.Exists)
            yield break;
        using var approved = Root(place).OpenSubKey(place.ApprovedPath!);
        foreach (var file in folder.EnumerateFiles().Where(f => f.Name != "desktop.ini"))
        {
            var isShortcut = file.Extension.Equals(".lnk", StringComparison.OrdinalIgnoreCase);
            var (target, arguments) = isShortcut ? Shortcut.Read(file.FullName) : (file.FullName, "");
            // Some shortcuts lead to a Store app or a web page and have no file as their target.
            yield return Item(place, file.Name, Path.GetFileNameWithoutExtension(file.Name),
                target is null ? file.FullName : $"{target} {arguments}".TrimEnd(), target, approved);
        }
    }

    private static StartupItem Item(Place place, string key, string name, string command, string? program, RegistryKey? approved)
    {
        var info = ProgramInfo.For(program);
        return new StartupItem(place.Kind, place.Scope, place.Id, key, info.Name ?? name)
        {
            Company = info.Company,
            Command = command,
            Program = info.Path,
            IsEnabled = IsApproved(approved?.GetValue(key) as byte[]),
            IsMissing = info.Path is not null && !info.Exists && Path.IsPathFullyQualified(info.Path),
            IsPartOfWindows = info.IsPartOfWindows,
            NeedsPermission = place.Scope == Scope.Machine,
        };
    }

    private static Place Find(string location) =>
        Places.FirstOrDefault(p => p.Id == location) ?? throw new WintoolsException("The entry is in an unknown place.");

    private RegistryKey Root(Place place) => place.Scope == Scope.User ? user : machine;

    private string Folder(Place place) => place.Scope == Scope.User ? userFolder : machineFolder;
}

internal static class Shortcut
{
    public static (string? Target, string Arguments) Read(string path)
    {
        try
        {
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
            var link = shell.CreateShortcut(path);
            string target = link.TargetPath;
            string arguments = link.Arguments;
            return (target.Length == 0 ? null : target, arguments);
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
        {
            return (null, "");
        }
    }
}
