using System.Net;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Wintools.Controls;
using Wintools.Core;
using Wintools.Core.Network;

namespace Wintools.Pages;

public sealed partial class ConnectionsPage : ToolPage
{
    private IReadOnlyList<Endpoint> _connections = [];

    public ConnectionsPage() => InitializeComponent();

    protected override ToolView View => Tool;

    protected override async Task LoadAsync() =>
        _connections = [.. (await App.Backend.Network.GetEndpointsAsync()).Where(e => e.Remote is { } remote && !IPAddress.IsLoopback(remote))];

    protected override void SetFilter(string text) => FilterBox.Text = text;

    protected override void Show()
    {
        var rows = _connections
            .GroupBy(c => c.Program ?? c.ProcessName, StringComparer.OrdinalIgnoreCase)
            .Select(g => new ConnectionRow([.. g]))
            .Where(r => Matches(FilterBox.Text, [r.Name, .. r.Servers.SelectMany(s => new[] { s.Name, s.Address })]))
            .OrderByDescending(r => r.Servers.Count).ThenBy(r => r.Name).ToList();
        Rows.ItemsSource = rows;
        if (rows.Count > 0)
            Tool.ShowContent();
        else if (FilterBox.Text.Length > 0)
            Tool.ShowEmpty("", "No connection found", "Try another word.");
        else
            Tool.ShowEmpty("", "No connections", "No app is connected to another computer right now.");
    }

    private void Filter_Changed(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args) => Refresh();

    private void Refresh_Click(object sender, RoutedEventArgs e) => _ = ReloadAsync();
}

public sealed partial class ConnectionRow
{
    public ConnectionRow(IReadOnlyList<Endpoint> connections)
    {
        var info = ProgramInfo.For(connections[0].Program);
        Program = connections[0].Program;
        Name = connections[0].ProcessName.Equals("svchost", StringComparison.OrdinalIgnoreCase) ? "Windows services" : info.Name ?? connections[0].ProcessName;
        Servers = [.. connections.GroupBy(c => (c.Remote, c.RemotePort)).Select(g => new ServerRow(g.First(), g.Count())).OrderBy(s => s.Name)];
        Description = string.Join(", ", Servers.Select(s => s.Name).Distinct().Take(3)) + (Servers.Count > 3 ? " and more" : "");
        Count = Servers.Count == 1 ? "1 server" : $"{Servers.Count} servers";
    }

    public string Name { get; }
    public string? Program { get; }
    public string Glyph => "";
    public string Description { get; }
    public string Count { get; }
    public IReadOnlyList<ServerRow> Servers { get; }
}

public sealed partial class ServerRow(Endpoint connection, int count)
{
    public string Name => connection.RemoteName ?? connection.Remote!.ToString();
    public string Address => $"{connection.Remote}, port {connection.RemotePort}";

    public string Kind => Format.Join("  ·  ", connection.RemotePort switch
    {
        443 => "Encrypted web",
        80 => "Web, not encrypted",
        22 => "SSH",
        25 or 465 or 587 or 143 or 993 => "Mail",
        53 or 853 => "DNS",
        445 => "File sharing",
        3389 => "Remote desktop",
        5228 or 5223 => "Notifications",
        _ => null,
    }, count > 1 ? $"{count} connections" : null);
}
