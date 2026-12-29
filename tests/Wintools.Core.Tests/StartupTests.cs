using Microsoft.Win32;
using Wintools.Core.Startup;

namespace Wintools.Core.Tests;

/// <summary>Works on keys and folders of its own, never on the real startup lists.</summary>
public sealed class StartupRegistryTests : IDisposable
{
    private const string Run = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
    private const string Approved = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";

    private readonly string _root = @"Software\WintoolsTest-" + Guid.NewGuid().ToString("N");
    private readonly string _folder = Directory.CreateTempSubdirectory("wintools-test").FullName;
    private readonly RegistryKey _user;
    private readonly RegistryKey _machine;
    private readonly StartupRegistry _startup;

    public StartupRegistryTests()
    {
        _user = Registry.CurrentUser.CreateSubKey(_root + @"\user");
        _machine = Registry.CurrentUser.CreateSubKey(_root + @"\machine");
        _startup = new StartupRegistry(_user, _machine, Path.Combine(_folder, "user"), Path.Combine(_folder, "machine"));
    }

    public void Dispose()
    {
        _user.Dispose();
        _machine.Dispose();
        Registry.CurrentUser.DeleteSubKeyTree(_root);
        Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public void An_added_app_is_on_and_can_be_turned_off_and_on()
    {
        _startup.Add("Notes", @"C:\Apps\My Notes\notes.exe", "--tray");
        var item = Assert.Single(_startup.List());
        Assert.Equal((@"C:\Apps\My Notes\notes.exe", true, true), (item.Program, item.IsEnabled, item.IsMissing));
        Assert.Equal("\"C:\\Apps\\My Notes\\notes.exe\" --tray", item.Command);

        _startup.Approve(item.Location, item.Key, false);
        Assert.False(Assert.Single(_startup.List()).IsEnabled);
        _startup.Approve(item.Location, item.Key, true);
        Assert.True(Assert.Single(_startup.List()).IsEnabled);
    }

    [Fact]
    public void Entries_turned_off_in_Task_Manager_are_off()
    {
        using (var run = _machine.CreateSubKey(Run))
            run.SetValue("Agent", @"C:\agent.exe");
        using (var approved = _machine.CreateSubKey(Approved))
            approved.SetValue("Agent", new byte[] { 3, 0, 0, 0, 1, 2, 3, 4, 5, 6, 7, 8 });
        var item = Assert.Single(_startup.List());
        Assert.False(item.IsEnabled);
        Assert.True(item.NeedsPermission);
    }

    [Fact]
    public void Adding_the_same_name_twice_keeps_both()
    {
        _startup.Add("Notes", @"C:\a.exe", "");
        _startup.Add("Notes", @"C:\b.exe", "");
        Assert.Equal(["Notes", "Notes (2)"], _startup.List().Select(i => i.Key).Order());
    }

    [Fact]
    public void Removing_takes_the_state_along()
    {
        _startup.Add("Notes", @"C:\a.exe", "");
        _startup.Approve("user-run", "Notes", false);
        _startup.Remove("user-run", "Notes");
        Assert.Empty(_startup.List());
        using var approved = _user.OpenSubKey(Approved);
        Assert.Empty(approved!.GetValueNames());
    }

    [Fact]
    public void Files_in_the_startup_folder_are_listed_and_a_path_is_no_name()
    {
        Directory.CreateDirectory(Path.Combine(_folder, "machine"));
        File.WriteAllText(Path.Combine(_folder, "machine", "backup.cmd"), "");
        File.WriteAllText(Path.Combine(_folder, "machine", "desktop.ini"), "");
        File.WriteAllText(Path.Combine(_folder, "precious.txt"), "");

        var item = Assert.Single(_startup.List());
        Assert.Equal(("backup", StartupKind.Folder, Scope.Machine), (item.Name, item.Kind, item.Scope));

        Assert.Throws<WintoolsException>(() => _startup.Remove("machine-folder", @"..\precious.txt"));
        _startup.Remove("machine-folder", "backup.cmd");
        Assert.Empty(_startup.List());
        Assert.True(File.Exists(Path.Combine(_folder, "precious.txt")));
    }
}

public sealed class ScheduledTaskTests
{
    private static string Task(string triggers) => $"""
        <?xml version="1.0" encoding="UTF-16"?>
        <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
          <Triggers>{triggers}</Triggers>
          <Actions Context="Author"><Exec><Command>"C:\Program Files\Acme\sync.exe"</Command><Arguments>/quiet</Arguments></Exec></Actions>
        </Task>
        """;

    [Fact]
    public void A_task_at_sign_in_is_a_startup_item()
    {
        var item = ScheduledTasks.Parse(@"\Acme\Acme Sync", Task("<LogonTrigger><Enabled>true</Enabled></LogonTrigger>"), true)!;
        Assert.Equal(("Acme Sync", @"C:\Program Files\Acme\sync.exe", false, false), (item.Name, item.Program, item.RunsAtBoot, item.IsPartOfWindows));
        Assert.True(item.CanRemove);
    }

    [Fact]
    public void Tasks_of_Windows_cannot_be_removed()
    {
        var item = ScheduledTasks.Parse(@"\Microsoft\Windows\Thing", Task("<BootTrigger />"), true)!;
        Assert.True(item is { IsPartOfWindows: true, RunsAtBoot: true, CanRemove: false });
        Assert.Throws<WintoolsException>(() => ScheduledTasks.Remove(item.Location));
    }

    [Theory]
    [InlineData("<TimeTrigger><StartBoundary>2026-01-01T00:00:00</StartBoundary></TimeTrigger>")]
    [InlineData("<LogonTrigger><Enabled>false</Enabled></LogonTrigger>")]
    public void Other_tasks_are_not(string triggers) => Assert.Null(ScheduledTasks.Parse(@"\x", Task(triggers), true));
}

public sealed class CommandLineTests
{
    [Theory]
    [InlineData("\"C:\\Program Files\\App\\app.exe\" --min", @"C:\Program Files\App\app.exe")]
    [InlineData(@"C:\Program Files\App\app.exe --min", @"C:\Program Files\App\app.exe")]
    [InlineData(@"C:\Program Files\App\app --min", @"C:\Program Files\App\app.exe")]
    [InlineData(@"C:\Gone Folder\gone.exe -x", @"C:\Gone Folder\gone.exe")]
    [InlineData("", null)]
    public void The_program_is_found(string command, string? expected) =>
        Assert.Equal(expected, CommandLine.FindProgram(command, path => path == @"C:\Program Files\App\app.exe"));

    [Fact]
    public void Programs_of_Windows_need_no_folder() =>
        Assert.Equal(Path.Combine(Environment.SystemDirectory, "cmd.exe"), CommandLine.FindProgram("cmd /c dir"), ignoreCase: true);
}
