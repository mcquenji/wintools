using System.Runtime.InteropServices;
using System.Xml;
using System.Xml.Linq;

namespace Wintools.Core.Startup;

/// <summary>Scheduled tasks that run at sign-in or when the PC starts. Neither Settings nor Task Manager shows them.</summary>
public static class ScheduledTasks
{
    private const int IncludeHidden = 1;

    public static List<StartupItem> List()
    {
        var items = new List<StartupItem>();
        dynamic service = Connect();
        Collect(service.GetFolder("\\"), items);
        return items;
    }

    public static void SetEnabled(string path, bool enabled) => Change(path, (_, task) => task.Enabled = enabled);

    public static void Remove(string path)
    {
        if (IsFromWindows(path))
            throw new WintoolsException("This task belongs to Windows and cannot be removed.");
        Change(path, (folder, task) => folder.DeleteTask((string)task.Name, 0));
    }

    /// <summary>Reads a task's definition. Null when it does not run at sign-in or startup.</summary>
    public static StartupItem? Parse(string path, string xml, bool enabled)
    {
        XElement root;
        try
        {
            root = XDocument.Parse(xml).Root!;
        }
        catch (XmlException)
        {
            return null;
        }

        var ns = root.Name.Namespace;
        var triggers = root.Element(ns + "Triggers")?.Elements()
            .Where(t => (string?)t.Element(ns + "Enabled") != "false").Select(t => t.Name.LocalName).ToList() ?? [];
        var atBoot = triggers.Contains("BootTrigger");
        if (!atBoot && !triggers.Contains("LogonTrigger"))
            return null;

        var action = root.Element(ns + "Actions")?.Element(ns + "Exec");
        var program = CommandLine.FindProgram((string?)action?.Element(ns + "Command"));
        var info = ProgramInfo.For(program);
        var name = path[(path.LastIndexOf('\\') + 1)..];
        var fromWindows = IsFromWindows(path) || info.IsPartOfWindows && action?.Element(ns + "Arguments") is null;
        return new StartupItem(StartupKind.Task, Scope.Machine, path, name, fromWindows ? name : info.Name ?? name)
        {
            Company = info.Company ?? (IsFromWindows(path) ? "Microsoft" : null),
            Command = action is null ? "" : $"{(string?)action.Element(ns + "Command")} {(string?)action.Element(ns + "Arguments")}".Trim(),
            Program = info.Path,
            IsEnabled = enabled,
            IsMissing = info.Path is not null && !info.Exists && Path.IsPathFullyQualified(info.Path),
            IsPartOfWindows = fromWindows,
            RunsAtBoot = atBoot,
        };
    }

    private static bool IsFromWindows(string path) => path.StartsWith(@"\Microsoft\", StringComparison.OrdinalIgnoreCase);

    private static dynamic Connect()
    {
        dynamic service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service")!)!;
        service.Connect();
        return service;
    }

    private static void Collect(dynamic folder, List<StartupItem> items)
    {
        foreach (dynamic task in folder.GetTasks(IncludeHidden))
        {
            try
            {
                if (Parse((string)task.Path, (string)task.Xml, (bool)task.Enabled) is { } item)
                    items.Add(item);
            }
            catch (Exception e) when (e is COMException or UnauthorizedAccessException or FileNotFoundException)
            {
                // A damaged task must not hide the others.
            }
        }

        foreach (dynamic child in folder.GetFolders(0))
        {
            try
            {
                Collect(child, items);
            }
            catch (Exception e) when (e is COMException or UnauthorizedAccessException)
            {
                // Only administrators may look into some folders.
            }
        }
    }

    private static void Change(string path, Action<dynamic, dynamic> change)
    {
        var split = path.LastIndexOf('\\');
        dynamic folder = Connect().GetFolder(split <= 0 ? "\\" : path[..split]);
        change(folder, folder.GetTask(path[(split + 1)..]));
    }
}
