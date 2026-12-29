using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Wintools.Controls;
using Wintools.Core;
using Wintools.Core.Network;

namespace Wintools.Pages;

public sealed partial class PortsPage : ToolPage
{
    private IReadOnlyList<PortRow> _ports = [];

    public PortsPage() => InitializeComponent();

    protected override ToolView View => Tool;

    protected override async Task LoadAsync()
    {
        var endpoints = await App.Backend.Network.GetEndpointsAsync();
        _ports = await Task.Run<IReadOnlyList<PortRow>>(() =>
            [.. endpoints.Where(e => e.IsListening)
                // The same port is usually open for the old and the new kind of address.
                .GroupBy(e => (e.Port, e.IsTcp, e.ProcessId))
                .Select(g => new PortRow(g.OrderBy(e => e.IsLocalOnly).First(), this))
                .OrderBy(r => r.Endpoint.Port).ThenByDescending(r => r.Endpoint.IsTcp)]);
    }

    protected override void SetFilter(string text) => FilterBox.Text = text;

    protected override void Show()
    {
        var shown = _ports.Where(p => (ShowBox.SelectedIndex == 1 || !p.IsPartOfWindows) && Matches(FilterBox.Text, p.Port, p.Name, p.Endpoint.ProcessName)).ToList();
        Rows.ItemsSource = shown;
        if (shown.Count > 0)
            Tool.ShowContent();
        else if (FilterBox.Text.Length > 0)
            Tool.ShowEmpty("", "No open port found", "No app is using it. If you expected Windows here, show parts of Windows too.");
        else
            Tool.ShowEmpty("", "No open ports", "None of your apps is waiting for connections right now.");
    }

    private void Filter_Changed(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args) => Refresh();

    private void Show_Changed(object sender, SelectionChangedEventArgs e) => Refresh();

    private void Refresh_Click(object sender, RoutedEventArgs e) => _ = ReloadAsync();

    internal async Task EndAsync(PortRow row)
    {
        if (await Popups.ConfirmAsync($"End {row.Name}?", $"This closes the app at once and frees port {row.Port}. Anything not saved in it is lost.", "End app"))
            await ChangeAsync(() => App.Backend.Network.EndProcessAsync(row.Endpoint.ProcessId, row.Endpoint.ProcessName), $"{row.Name} ended");
    }

    internal static void ShowMore(PortRow row, FrameworkElement owner) => Popups.ShowMenu(owner,
        new("", "Open in browser", () => _ = Windows.System.Launcher.LaunchUriAsync(new Uri($"http://localhost:{row.Port}"))) { IsEnabled = row.Endpoint.IsTcp },
        new("", "Copy address", () => Copy($"localhost:{row.Port}", "Address")),
        new("", "Open file location", () => OpenFolderOf(row.Program!)) { IsEnabled = File.Exists(row.Program) });
}

public sealed partial class PortRow(Endpoint endpoint, PortsPage page)
{
    private readonly ProgramInfo _info = ProgramInfo.For(endpoint.Program);

    public Endpoint Endpoint => endpoint;
    public string Port => endpoint.Port.ToString();
    public string Name => _info.Name is { } name && !_info.IsPartOfWindows ? name : endpoint.ProcessName;
    public string? Program => endpoint.Program;
    public string Glyph => "";
    public string Protocol => endpoint.IsTcp ? "" : "UDP";
    public bool IsPartOfWindows => _info.IsPartOfWindows || endpoint.Program is null;
    public bool CanEnd => !IsPartOfWindows;
    public string EndName => $"End {Name}";
    public string MoreName => $"More for port {Port}";
    public string Description => Format.Join("  ·  ", endpoint.IsLocalOnly ? "Only this PC can connect" : "Other devices can connect, unless the firewall blocks them", $"{endpoint.ProcessName}, process {endpoint.ProcessId}");

    public void End() => _ = page.EndAsync(this);

    public void More(object sender, RoutedEventArgs e) => PortsPage.ShowMore(this, (FrameworkElement)sender);
}
