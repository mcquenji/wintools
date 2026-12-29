using System.Net;
using Wintools.Core;
using Wintools.Core.Admin;
using Wintools.Core.Hosts;
using Wintools.Core.Menus;
using Wintools.Core.Network;
using Wintools.Core.Services;
using Wintools.Core.SignIn;
using Wintools.Core.Ssh;
using Wintools.Core.Startup;
using Wintools.Core.Variables;

namespace Wintools.Demo;

/// <summary>A made-up PC for tests and screenshots. Everything works, but only in memory.</summary>
internal static class DemoBackend
{
    public static Backend Create(string folder)
    {
        var store = new VariableStore(folder);
        store.Data.Variables.Clear();
        store.Data.Entries.Clear();
        store.Data.Variables.Add(new StoredVariable { Id = "java17", Name = "JAVA_HOME", Value = @"C:\Program Files\Java\jdk-17" });
        store.Data.Variables.Add(new StoredVariable { Id = "proxy", Name = "HTTP_PROXY", Value = "http://proxy.contoso.com:8080" });
        store.Data.Entries.Add(new StoredEntry { Variable = "Path", Text = @"C:\Python311\Scripts", Position = 2 });
        var services = new DemoServices();
        return new Backend(new DemoAdmin(), new VariableService(new DemoVariables(), store), new DemoStartup(), services, new DemoNetwork(), new DemoSsh(), new DemoSignIn(), new DemoMenus(), new DemoHosts());
    }

    public static string Program(string name) => Path.Combine(Environment.SystemDirectory, name);

    private sealed class DemoAdmin : IAdmin
    {
        public bool IsReady => false;

        public Task<string?> RunAsync(AdminCommand command) => throw new InvalidOperationException("The demo never needs permission.");
    }
}

internal sealed class DemoVariables : IVariableBackend
{
    private readonly List<Variable> _variables =
    [
        new(Scope.User, "Path", @"%USERPROFILE%\bin;C:\Program Files\nodejs;C:\Program Files\Git\cmd;C:\Tools\old-sdk\bin", true),
        new(Scope.User, "JAVA_HOME", @"C:\Program Files\Java\jdk-21", false),
        new(Scope.User, "GITHUB_TOKEN", "made-up-value", false),
        new(Scope.User, "EDITOR", "code --wait", false),
        new(Scope.User, "TEMP", @"%USERPROFILE%\AppData\Local\Temp", true),
        new(Scope.Machine, "Path", @"%SystemRoot%\system32;%SystemRoot%;C:\Program Files\dotnet", true),
        new(Scope.Machine, "ComSpec", @"%SystemRoot%\system32\cmd.exe", true),
        new(Scope.Machine, "DOTNET_CLI_TELEMETRY_OPTOUT", "1", false),
    ];

    public IReadOnlyList<Variable> Read(Scope scope) => [.. _variables.Where(v => v.Scope == scope)];

    public Task WriteAsync(Scope scope, string name, string? value, bool expandable)
    {
        _variables.RemoveAll(v => v.Scope == scope && v.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (value is not null)
            _variables.Add(new Variable(scope, name, value, expandable));
        return Task.CompletedTask;
    }
}

internal sealed class DemoStartup : IStartup
{
    private readonly List<StartupItem> _items =
    [
        App("Contoso Chat", "Contoso", true, "notepad.exe"),
        App("Fabrikam Drive", "Fabrikam, Inc.", true, "mmc.exe") with { Kind = StartupKind.Folder },
        App("Game Launcher", "Northwind Games", false, "SnippingTool.exe"),
        App("Music", "Tailwind Audio", false, null) with { Kind = StartupKind.StoreApp },
        App("Old Printer Monitor", "Litware", true, null) with { IsMissing = true, Scope = Scope.Machine },
        App("Contoso Updater", "Contoso", true, null) with { Kind = StartupKind.Task, Scope = Scope.Machine },
        App("Fabrikam Telemetry", "Fabrikam, Inc.", true, null) with { Kind = StartupKind.Task, RunsAtBoot = true, Scope = Scope.Machine },
        App("Litware VPN Service", "Litware", true, null) with { Kind = StartupKind.Service, RunsAtBoot = true, Scope = Scope.Machine },
        App("Windows Security notification icon", "Microsoft Corporation", true, "SecurityHealthSystray.exe") with { IsPartOfWindows = true, Scope = Scope.Machine },
    ];

    private static StartupItem App(string name, string company, bool on, string? program) => new(StartupKind.Registry, Scope.User, "demo", name, name)
    {
        Company = company, IsEnabled = on, Program = program is null ? null : DemoBackend.Program(program), Command = $"\"C:\\Program Files\\{name}\\app.exe\" --background",
    };

    public Task<StartupList> LoadAsync() => Task.FromResult(new StartupList([.. _items], [], true));

    public Task<StartupList> LoadWithPermissionAsync() => Task.FromResult(new StartupList([.. _items], [], false));

    public Task SetEnabledAsync(StartupItem item, bool enabled)
    {
        _items[_items.FindIndex(i => i.Name == item.Name)] = item with { IsEnabled = enabled };
        return Task.CompletedTask;
    }

    public Task RemoveAsync(StartupItem item)
    {
        _items.RemoveAll(i => i.Name == item.Name);
        return Task.CompletedTask;
    }

    public Task AddAsync(string name, string program, string arguments)
    {
        _items.Insert(0, App(name, "", true, null) with { Program = program, Command = $"\"{program}\" {arguments}" });
        return Task.CompletedTask;
    }
}

internal sealed class DemoServices : IServices
{
    private readonly List<ServiceItem> _services =
    [
        new("ContosoSync", "Contoso Sync") { Company = "Contoso", Description = "Keeps your files in the Contoso cloud up to date.", IsRunning = true, CanStop = true, Start = ServiceStart.Automatic },
        new("FabrikamUpdate", "Fabrikam Update Service") { Company = "Fabrikam, Inc.", Description = "Installs new versions of Fabrikam apps.", Start = ServiceStart.AutomaticDelayed },
        new("LitwareVpn", "Litware VPN Service") { Company = "Litware", Description = "Connects this PC to your company network, even before you sign in.", IsRunning = true, CanStop = true, Start = ServiceStart.Automatic },
        new("NorthwindAntiCheat", "Northwind Anti-Cheat") { Company = "Northwind Games", Description = "Checks for cheats while you play.", Start = ServiceStart.Manual },
        new("OldPrinter", "Old Printer Monitor") { Company = "Litware", Description = "Shows the ink level.", IsMissing = true, Start = ServiceStart.Disabled },
        new("Spooler", "Print Spooler") { Company = "Microsoft Corporation", Description = "Manages print jobs and talks to your printer.", IsRunning = true, CanStop = true, IsPartOfWindows = true },
        new("RpcSs", "Remote Procedure Call (RPC)") { Company = "Microsoft Corporation", Description = "Lets the parts of Windows talk to each other.", IsRunning = true, IsPartOfWindows = true },
    ];

    public Task<IReadOnlyList<ServiceItem>> LoadAsync() => Task.FromResult<IReadOnlyList<ServiceItem>>([.. _services]);

    public Task<IReadOnlyList<string>> GetDependentsAsync(string name) => Task.FromResult<IReadOnlyList<string>>(name == "LitwareVpn" ? ["Litware Network Filter"] : []);

    public Task SetStartAsync(string name, ServiceStart start) => Change(name, s => s with { Start = start });

    public Task RunAsync(string name, ServiceAction action) => Change(name, s => s with { IsRunning = action != ServiceAction.Stop, CanStop = action != ServiceAction.Stop });

    private async Task Change(string name, Func<ServiceItem, ServiceItem> change)
    {
        await Task.Delay(500);
        var at = _services.FindIndex(s => s.Name == name);
        _services[at] = change(_services[at]);
    }
}

internal sealed class DemoNetwork : INetwork
{
    private readonly DateTime _start = DateTime.UtcNow;
    private long _received, _sent;
    private int _step;
    private bool _measures;
    private string[] _dns = [];

    public bool CanMeasureApps => _measures;

    public Task<IReadOnlyList<Endpoint>> GetEndpointsAsync() => Task.FromResult<IReadOnlyList<Endpoint>>(
    [
        Listen(3000, "node", IPAddress.IPv6Any, 4120),
        Listen(5173, "node", IPAddress.Loopback, 9812),
        Listen(5432, "postgres", IPAddress.Loopback, 5320),
        Listen(27036, "game-launcher", IPAddress.Any, 7144),
        Listen(5353, "browser", IPAddress.Any, 1544) with { IsTcp = false },
        Listen(445, "System", IPAddress.IPv6Any, 4) with { Program = null, ProcessName = "Windows" },
        Connect("browser", "203.0.113.10", 443, "www.example.com"), Connect("browser", "203.0.113.24", 443, "cdn.example.com"),
        Connect("browser", "198.51.100.7", 443, "mail.example.org"), Connect("browser", "198.51.100.90", 443, null),
        Connect("contoso-chat", "192.0.2.41", 443, "chat.contoso.com"), Connect("contoso-chat", "192.0.2.42", 5223, "push.contoso.com"),
        Connect("ssh", "192.168.1.20", 22, "homeserver.local"),
    ]);

    private static Endpoint Listen(int port, string process, IPAddress address, int id) => new(true, address, port, null, 0, id) { ProcessName = process, Program = $@"C:\Demo\{process}.exe" };

    private static Endpoint Connect(string process, string address, int port, string? name) =>
        new(true, IPAddress.Parse("192.168.1.5"), 50000, IPAddress.Parse(address), port, 1) { ProcessName = process, Program = $@"C:\Demo\{process}.exe", RemoteName = name };

    public Task<IReadOnlyList<AdapterInfo>> GetAdaptersAsync() => Task.FromResult<IReadOnlyList<AdapterInfo>>(
    [
        new(new Guid("11111111-1111-1111-1111-111111111111"), "Wi-Fi", "Contoso Wi-Fi 7 Adapter", AdapterKind.WiFi, true)
        {
            Addresses = [IPAddress.Parse("192.168.1.5"), IPAddress.Parse("2001:db8::5")], Gateways = [IPAddress.Parse("192.168.1.1")],
            DnsServers = [.. (_dns.Length > 0 ? _dns : ["192.168.1.1"]).Select(IPAddress.Parse)], HasOwnDns = _dns.Length > 0,
            BitsPerSecond = 1_201_000_000, HardwareAddress = "02:00:5E:10:00:01",
        },
        new(new Guid("22222222-2222-2222-2222-222222222222"), "Ethernet", "Contoso 2.5G Ethernet", AdapterKind.Ethernet, false) { HardwareAddress = "02:00:5E:10:00:02" },
        new(new Guid("33333333-3333-3333-3333-333333333333"), "Work", "WireGuard Tunnel", AdapterKind.Vpn, false),
    ]);

    public Traffic GetTraffic()
    {
        // A download that comes and goes over a quiet background.
        var t = _step++;
        var wave = Math.Max(0, Math.Sin(t / 9.0)) * 6_500_000 * (0.85 + 0.15 * Math.Sin(t * 1.7));
        _received += (long)(180_000 + 90_000 * Math.Sin(t / 2.0) + wave);
        _sent += (long)(90_000 + 60_000 * Math.Cos(t / 3.0) + wave / 7);
        return new Traffic(_received, _sent);
    }

    public Task<IReadOnlyList<AppUsage>> GetUsageAsync()
    {
        _measures = true;
        var seconds = (DateTime.UtcNow - _start).TotalSeconds + 60;
        return Task.FromResult<IReadOnlyList<AppUsage>>(
        [
            new(1, "browser", null, (long)(seconds * 2_400_000), (long)(seconds * 120_000)),
            new(2, "game-launcher", null, (long)(seconds * 900_000), (long)(seconds * 9_000)),
            new(3, "contoso-chat", null, (long)(seconds * 21_000), (long)(seconds * 14_000)),
            new(4, "svchost", null, (long)(seconds * 3_000), (long)(seconds * 1_200)),
        ]);
    }

    public Task EndProcessAsync(int id, string name) => Task.CompletedTask;

    public Task SetDnsAsync(Guid adapter, IReadOnlyList<string> servers)
    {
        _dns = [.. servers];
        return Task.CompletedTask;
    }

    public Task ClearDnsCacheAsync() => Task.CompletedTask;

    public async IAsyncEnumerable<ConnectionTest> TestAsync()
    {
        yield return new ConnectionTest("Router", "192.168.1.1", 1, null);
        await Task.Delay(200);
        yield return new ConnectionTest("Internet", "1.1.1.1", 9, null);
        await Task.Delay(200);
        yield return new ConnectionTest("Website names (DNS)", "www.microsoft.com", null, "Names cannot be looked up. Try another DNS provider.");
    }
}

internal sealed class DemoSsh : ISsh
{
    private const string Data = "AAAAC3NzaC1lZDI1NTE5AAAAIOMqqnkVzrm0SdG6UOoqKLsabgH5C9okWi0dh2l9GKJl";

    private readonly List<SshKey> _keys =
    [
        new(@"C:\Demo\id_ed25519", new PublicKey("ssh-ed25519", Data, "alex@laptop"), new DateTime(2026, 3, 14), true, true),
        new(@"C:\Demo\id_work", new PublicKey("ssh-ed25519", Data, "alex@contoso.com"), new DateTime(2026, 9, 2), false, true),
    ];

    private string _config = "Host homeserver\n    HostName 192.168.1.20\n    User alex\n    IdentityFile ~/.ssh/id_ed25519\n\nHost web\n    HostName web.example.com\n    User deploy\n    Port 2222\n\n"
        + "Host database\n    HostName 10.0.0.12\n    User admin\n    ProxyJump web\n\nHost *\n    ServerAliveInterval 30\n";

    private string _allowed = $"ssh-ed25519 {Data} alex@phone\n";
    private SshServerSettings? _server = new(true, 22, true);
    private bool _agent;

    public Task<string> ReadConfigAsync() => Task.FromResult(_config);
    public Task WriteConfigAsync(string text) => Do(() => _config = text);
    public Task<SshKeyList> GetKeysAsync() => Task.FromResult(new SshKeyList([.. _keys], _agent));
    public Task<SshKey> CreateKeyAsync(string name, string comment, string passphrase)
    {
        _keys.Add(new SshKey(@"C:\Demo\" + name, new PublicKey("ssh-ed25519", Data, comment), DateTime.Now, false, true));
        return Task.FromResult(_keys[^1]);
    }

    public Task DeleteKeyAsync(SshKey key, bool forever) => Do(() => _keys.Remove(key));
    public Task StartAgentAsync() => Do(() => _agent = true);
    public Task SetLoadedAsync(SshKey key, bool loaded) => Do(() => _keys[_keys.IndexOf(key)] = key with { IsLoaded = loaded });
    public Task<bool> CanReachAsync(SshHost host) => Task.FromResult(host.Alias != "database");
    public void Connect(SshHost host) { }
    public async Task SendKeyAsync(SshHost host, SshKey key, string password, string? trusted)
    {
        await Task.Delay(1000);
        if (trusted is null)
            throw new UnknownServerException("SHA256:+DiY3wvvV6TuJJhbpZisF/zLDA0zPMSvHdkr4UvCOqU");
        if (password != "demo")
            throw new WintoolsException("The server did not accept this user name and password.");
    }
    public Task ForgetServerAsync(SshHost host) => Task.CompletedTask;
    public Task<SshServerState> GetServerAsync() => Task.FromResult(new SshServerState(_server, false));
    public Task InstallServerAsync() => Do(() => _server = new SshServerSettings(false, 22, true));
    public Task ApplyServerAsync(SshServerSettings settings) => Do(() => _server = settings);
    public Task<string> ReadAllowedKeysAsync(bool administrator) => Task.FromResult(_allowed);
    public Task WriteAllowedKeysAsync(bool administrator, string text) => Do(() => _allowed = text);

    private static Task Do(Action change)
    {
        change();
        return Task.CompletedTask;
    }
}

internal sealed class DemoSignIn : ISignIn
{
    private SignInState _state = new(false, null, false, true, true, false) { User = "Alex" };

    public Task<SignInState> LoadAsync() => Task.FromResult(_state);

    public async Task EnableAsync(string password)
    {
        await Task.Delay(300);
        if (password == "wrong")
            throw new WintoolsException("The password is not correct. Use the password of the account, not the PIN.");
        _state = _state with { IsAutomatic = true, AutomaticUser = "Alex" };
    }

    public Task DisableAsync() => Set(_state with { IsAutomatic = false });
    public Task SetAsksAfterSleepAsync(bool ask) => Set(_state with { AsksAfterSleep = ask });
    public Task SetLockScreenAsync(bool show) => Set(_state with { ShowsLockScreen = show });
    public Task SetReopensAppsAsync(bool reopen) => Set(_state with { ReopensApps = reopen });

    private Task Set(SignInState state)
    {
        _state = state;
        return Task.CompletedTask;
    }
}

internal sealed class DemoMenus : IMenus
{
    private readonly List<MenuEntry> _entries =
    [
        new("1", "Fabrikam Drive") { Company = "Fabrikam, Inc.", AppliesTo = ["Files", "Folders"], IsEnabled = true, Program = DemoBackend.Program("mmc.exe") },
        new("2", "Open with Contoso Editor") { Company = "Contoso", AppliesTo = ["Files", "Folders", "Inside a folder"], IsEnabled = true, Program = DemoBackend.Program("notepad.exe") },
        new("3", "Pack and send") { Company = "Tailwind Tools", AppliesTo = ["Files"], IsEnabled = false },
        new("4", "Set as wallpaper") { Company = "Litware", AppliesTo = ["Pictures"], IsEnabled = true },
        new("5", "Sharing") { Company = "Microsoft Corporation", AppliesTo = ["Folders", "Drives"], IsEnabled = true, IsPartOfWindows = true },
    ];

    public bool IsClassic { get; private set; }

    public Task<IReadOnlyList<MenuEntry>> LoadAsync() => Task.FromResult<IReadOnlyList<MenuEntry>>([.. _entries]);

    public Task SetEnabledAsync(MenuEntry entry, bool enabled)
    {
        _entries[_entries.FindIndex(e => e.Id == entry.Id)] = entry with { IsEnabled = enabled };
        return Task.CompletedTask;
    }

    public Task SetClassicAsync(bool classic)
    {
        IsClassic = classic;
        return Task.CompletedTask;
    }

    public Task RestartExplorerAsync() => Task.Delay(500);
}

internal sealed class DemoHosts : IHosts
{
    private string _text = "# Demo\r\n127.0.0.1 shop.test api.shop.test # Web shop\r\n# 192.168.1.20 staging.contoso.com # New server, until the move\r\n0.0.0.0 ads.example.com # Blocked\r\n";

    public Task<string> ReadAsync() => Task.FromResult(_text);

    public Task WriteAsync(string expected, string text)
    {
        _text = text;
        return Task.CompletedTask;
    }
}
