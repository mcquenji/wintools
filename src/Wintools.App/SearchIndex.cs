using Wintools.Core.Hosts;
using Wintools.Core.Ssh;

namespace Wintools;

/// <param name="Address">The page to open, see <see cref="MainWindow.Navigate"/>.</param>
/// <param name="Filter">What to show there.</param>
public sealed record SearchHit(string Title, string Place, string Glyph, string Address, string? Filter, string Words = "")
{
    public string SpokenName => $"{Title}, {Place}";

    // The search box reads this out and shows it when there is no template.
    public override string ToString() => Title;
}

/// <summary>Finds things by name on all pages, and settings by what people would call them.</summary>
public sealed class SearchIndex
{
    private static readonly TimeSpan Fresh = TimeSpan.FromSeconds(30);

    private static readonly SearchHit[] Tasks =
    [
        new("Environment variables", "Variables", "", "variables", null, "env path system umgebungsvariablen"),
        new("Path", "Variables", "", "variables", "Path", "env folder command not found"),
        new("Apps that start with Windows", "Startup", "", "startup", null, "autostart boot slow"),
        new("Data usage per app", "Network", "", "network/usage", null, "bandwidth speed traffic internet monitor"),
        new("Open ports", "Network", "", "network/ports", null, "listening localhost server in use blocked"),
        new("Active connections", "Network", "", "network/connections", null, "netstat servers"),
        new("Change DNS", "Network", "", "network/adapters", null, "cloudflare google quad9 adguard name server"),
        new("IP address", "Network", "", "network/adapters", null, "ipconfig mac gateway router wifi ethernet"),
        new("Test the internet connection", "Network", "", "network/adapters", null, "ping offline slow"),
        new("Saved SSH connections", "SSH", "", "ssh/connections", null, "server host config terminal"),
        new("Create an SSH key", "SSH", "", "ssh/keys", null, "keygen ed25519 github public agent passphrase"),
        new("Sign in to this PC over SSH", "SSH", "", "ssh/server", null, "sshd server remote authorized keys"),
        new("Sign in automatically", "Sign-in", "", "sign-in", null, "autologon auto login password netplwiz"),
        new("Ask for the password after sleep", "Sign-in", "", "sign-in", null, "lock wake standby"),
        new("Show the full right-click menu", "Right-click menu", "", "menus", null, "context classic old windows 10 show more options"),
        new("Hosts file", "Hosts file", "", "hosts", null, "domain redirect block website local"),
        new("Theme", "Settings", "", "settings", null, "dark light mode"),
        new("Updates", "Settings", "", "settings", null, "version"),
    ];

    private IReadOnlyList<SearchHit> _items = [];
    private DateTime _loadedAt;
    private Task? _loading;

    public Task LoadAsync()
    {
        if (_loading is { IsCompleted: false })
            return _loading;
        return DateTime.UtcNow - _loadedAt < Fresh ? Task.CompletedTask : _loading = ReadAsync();
    }

    public IReadOnlyList<SearchHit> Find(string text)
    {
        const int most = 8;
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0)
            return [];
        return [.. Tasks.Concat(_items)
            .Where(hit => words.All(w => hit.Title.Contains(w, StringComparison.CurrentCultureIgnoreCase) || hit.Words.Contains(w, StringComparison.CurrentCultureIgnoreCase)))
            .OrderByDescending(hit => hit.Title.StartsWith(text.Trim(), StringComparison.CurrentCultureIgnoreCase))
            .ThenByDescending(hit => hit.Title.Contains(text.Trim(), StringComparison.CurrentCultureIgnoreCase))
            .Take(most)];
    }

    private async Task ReadAsync()
    {
        var backend = App.Backend;
        var lists = await Task.WhenAll(
            Try(async () => (await backend.Variables.LoadAsync()).Select(v => new SearchHit(v.Name, v.IsEnabled ? "Variable" : "Variable, turned off", "", "variables", v.Name))),
            Try(async () => (await backend.Startup.LoadAsync()).Items.Where(i => !i.IsPartOfWindows)
                .Select(i => new SearchHit(i.Name, i.IsEnabled ? "Starts with Windows" : "Startup, turned off", "", "startup", i.Name, i.Company ?? ""))),
            Try(async () => (await backend.Services.LoadAsync()).Select(s => new SearchHit(s.DisplayName, "Service", "", "services", s.DisplayName, s.Name))),
            Try(async () => SshConfig.Parse(await backend.Ssh.ReadConfigAsync()).Hosts.Where(h => !h.IsPattern)
                .Select(h => new SearchHit(h.Alias, "SSH connection", "", "ssh/connections", h.Alias, h.Address))),
            Try(async () => (await backend.Menus.LoadAsync()).Where(m => !m.IsPartOfWindows)
                .Select(m => new SearchHit(m.Name, "Right-click menu", "", "menus", m.Name))),
            Try(async () => HostsFile.Parse(await backend.Hosts.ReadAsync()).Entries
                .Select(e => new SearchHit(e.Names, "Hosts file", "", "hosts", e.Names, e.Address))));
        _items = [.. lists.SelectMany(l => l)];
        _loadedAt = DateTime.UtcNow;
    }

    private static async Task<IEnumerable<SearchHit>> Try(Func<Task<IEnumerable<SearchHit>>> read)
    {
        try
        {
            return [.. await read()];
        }
        catch (Exception e)
        {
            Log.Write(e);
            return [];
        }
    }
}
