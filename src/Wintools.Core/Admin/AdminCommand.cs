using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using Wintools.Core.Hosts;
using Wintools.Core.Menus;
using Wintools.Core.Network;
using Wintools.Core.Services;
using Wintools.Core.SignIn;
using Wintools.Core.Ssh;
using Wintools.Core.Startup;
using Wintools.Core.Variables;

namespace Wintools.Core.Admin;

/// <summary>
/// Everything the part with administrator rights can do. Each command is one narrow change that checks its input:
/// there is deliberately none that runs a program or writes a file of the caller's choice.
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "do")]
[JsonDerivedType(typeof(WriteMachineVariable), "variable")]
[JsonDerivedType(typeof(ApproveMachineStartup), "startup-approve")]
[JsonDerivedType(typeof(RemoveMachineStartup), "startup-remove")]
[JsonDerivedType(typeof(ListStartupTasks), "tasks")]
[JsonDerivedType(typeof(EnableTask), "task-enable")]
[JsonDerivedType(typeof(RemoveTask), "task-remove")]
[JsonDerivedType(typeof(SetServiceStart), "service-start")]
[JsonDerivedType(typeof(ControlService), "service-control")]
[JsonDerivedType(typeof(EnableMachineVerb), "menu-verb")]
[JsonDerivedType(typeof(WriteHostsFile), "hosts")]
[JsonDerivedType(typeof(SetDnsServers), "dns")]
[JsonDerivedType(typeof(SampleNetworkUsage), "usage")]
[JsonDerivedType(typeof(EndProcess), "process-end")]
[JsonDerivedType(typeof(InstallSshServer), "ssh-install")]
[JsonDerivedType(typeof(ConfigureSshServer), "ssh-configure")]
[JsonDerivedType(typeof(ReadAdministratorKeys), "ssh-keys-read")]
[JsonDerivedType(typeof(WriteAdministratorKeys), "ssh-keys-write")]
[JsonDerivedType(typeof(SetAutoSignIn), "sign-in-auto")]
[JsonDerivedType(typeof(ClearAutoSignIn), "sign-in-manual")]
[JsonDerivedType(typeof(SetAskAfterSleep), "sign-in-sleep")]
[JsonDerivedType(typeof(SetLockScreen), "lock-screen")]
public abstract record AdminCommand
{
    public abstract Task<string?> ExecuteAsync();

    protected static Task<string?> Done => Task.FromResult<string?>(null);
}

public sealed record WriteMachineVariable(string Name, string? Value, bool Expandable) : AdminCommand
{
    public override Task<string?> ExecuteAsync()
    {
        RegistryVariables.WriteMachine(Name, Value, Expandable);
        return Done;
    }
}

public sealed record ApproveMachineStartup(string Location, string Name, bool Enabled) : AdminCommand
{
    public override Task<string?> ExecuteAsync()
    {
        StartupRegistry.ForWindows().Approve(Location, Name, Enabled);
        return Done;
    }
}

public sealed record RemoveMachineStartup(string Location, string Name) : AdminCommand
{
    public override Task<string?> ExecuteAsync()
    {
        StartupRegistry.ForWindows().Remove(Location, Name);
        return Done;
    }
}

public sealed record ListStartupTasks : AdminCommand
{
    public override Task<string?> ExecuteAsync() => Task.FromResult<string?>(JsonSerializer.Serialize(ScheduledTasks.List()));
}

public sealed record EnableTask(string Path, bool Enabled) : AdminCommand
{
    public override Task<string?> ExecuteAsync()
    {
        ScheduledTasks.SetEnabled(Path, Enabled);
        return Done;
    }
}

public sealed record RemoveTask(string Path) : AdminCommand
{
    public override Task<string?> ExecuteAsync()
    {
        ScheduledTasks.Remove(Path);
        return Done;
    }
}

public sealed record SetServiceStart(string Name, ServiceStart Start) : AdminCommand
{
    public override Task<string?> ExecuteAsync()
    {
        ServiceControl.SetStart(Name, Start);
        return Done;
    }
}

public sealed record ControlService(string Name, ServiceAction Action) : AdminCommand
{
    public override Task<string?> ExecuteAsync()
    {
        ServiceControl.Run(Name, Action);
        return Done;
    }
}

public sealed record EnableMachineVerb(string Path, bool Enabled) : AdminCommand
{
    public override Task<string?> ExecuteAsync()
    {
        MenuRegistry.SetMachineVerb(Path, Enabled);
        return Done;
    }
}

public sealed record WriteHostsFile(string Expected, string Text) : AdminCommand
{
    public override Task<string?> ExecuteAsync()
    {
        WindowsHostsFile.WriteAsAdministrator(Expected, Text);
        return Done;
    }
}

public sealed record SetDnsServers(Guid Adapter, string[] Servers) : AdminCommand
{
    public override Task<string?> ExecuteAsync()
    {
        DnsSettings.Set(Adapter, Servers);
        return Done;
    }
}

public sealed record SampleNetworkUsage : AdminCommand
{
    public override Task<string?> ExecuteAsync() => Task.FromResult<string?>(JsonSerializer.Serialize(NetworkTrace.Shared.Sample()));
}

public sealed record EndProcess(int Id, string Name) : AdminCommand
{
    public override async Task<string?> ExecuteAsync()
    {
        // The number could belong to another program by now.
        using var process = Process.GetProcessById(Id);
        if (!string.Equals(process.ProcessName, Name, StringComparison.OrdinalIgnoreCase))
            throw new WintoolsException("The app has already closed.");
        process.Kill();
        await process.WaitForExitAsync(new CancellationTokenSource(5000).Token);
        return null;
    }
}

public sealed record InstallSshServer : AdminCommand
{
    public override async Task<string?> ExecuteAsync()
    {
        await SshServer.InstallAsync();
        return null;
    }
}

public sealed record ConfigureSshServer(SshServerSettings Settings) : AdminCommand
{
    public override async Task<string?> ExecuteAsync()
    {
        await SshServer.ApplyAsync(Settings);
        return null;
    }
}

public sealed record ReadAdministratorKeys : AdminCommand
{
    public override Task<string?> ExecuteAsync() => Task.FromResult<string?>(SshServer.ReadAdministratorKeys());
}

public sealed record WriteAdministratorKeys(string Text) : AdminCommand
{
    public override Task<string?> ExecuteAsync()
    {
        SshServer.WriteAdministratorKeys(Text);
        return Done;
    }
}

public sealed record SetAutoSignIn(string User, string Domain, string Password) : AdminCommand
{
    public override Task<string?> ExecuteAsync()
    {
        AutoSignIn.Enable(User, Domain, Password);
        return Done;
    }

    // Records print their values, and the password must never end up in a log.
    public override string ToString() => nameof(SetAutoSignIn);
}

public sealed record ClearAutoSignIn : AdminCommand
{
    public override Task<string?> ExecuteAsync()
    {
        AutoSignIn.Disable();
        return Done;
    }
}

public sealed record SetAskAfterSleep(bool Ask) : AdminCommand
{
    public override Task<string?> ExecuteAsync()
    {
        SleepLock.Write(Ask);
        return Done;
    }
}

public sealed record SetLockScreen(bool Show) : AdminCommand
{
    public override Task<string?> ExecuteAsync()
    {
        AutoSignIn.SetLockScreen(Show);
        return Done;
    }
}
