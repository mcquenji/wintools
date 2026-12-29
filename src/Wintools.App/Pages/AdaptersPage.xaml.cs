using System.Collections.ObjectModel;
using System.Net.Sockets;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Wintools.Controls;
using Wintools.Core.Network;

namespace Wintools.Pages;

public sealed partial class AdaptersPage : ToolPage
{
    private readonly ObservableCollection<TestRow> _results = [];
    private IReadOnlyList<AdapterInfo> _adapters = [];

    public AdaptersPage()
    {
        InitializeComponent();
        TestExpander.ItemsSource = _results;
    }

    protected override ToolView View => Tool;

    protected override async Task LoadAsync() => _adapters = await App.Backend.Network.GetAdaptersAsync();

    protected override void OpenForTest(string what)
    {
        if (what == "dns")
            _ = ChooseDnsAsync(_adapters[0]);
        else if (what == "test")
            Test_Click(this, new RoutedEventArgs());
    }

    protected override void Show()
    {
        var main = _adapters.FirstOrDefault(a => a is { IsConnected: true, Gateways.Count: > 0 });
        Rows.ItemsSource = _adapters.Select(a => new AdapterRow(a, a == main, this)).ToList();
        Tool.ShowContent();
    }

    private async void Test_Click(object sender, RoutedEventArgs e)
    {
        TestButton.IsEnabled = false;
        TestRing.IsActive = true;
        _results.Clear();
        TestExpander.IsExpanded = true;
        await TryAsync(async () =>
        {
            await foreach (var result in App.Backend.Network.TestAsync())
                _results.Add(new TestRow(result));
        });
        TestRing.IsActive = false;
        TestButton.IsEnabled = true;
    }

    private void Flush_Click(object sender, RoutedEventArgs e) => _ = TryAsync(App.Backend.Network.ClearDnsCacheAsync, "Saved website addresses are gone");

    internal async Task ChooseDnsAsync(AdapterInfo adapter)
    {
        var current = DnsProvider.Match(adapter);
        var choices = new RadioButtons();
        foreach (var provider in DnsProvider.All)
        {
            choices.Items.Add(new RadioButton
            {
                Tag = provider,
                Content = new StackPanel
                {
                    Children =
                    {
                        new TextBlock { Text = provider.Name },
                        new TextBlock { Text = provider.Description, Style = (Style)Application.Current.Resources["SecondaryTextStyle"], TextWrapping = TextWrapping.Wrap },
                    },
                },
            });
        }
        var own = new TextBox
        {
            PlaceholderText = "1.1.1.1, 1.0.0.1", IsSpellCheckEnabled = false, Margin = new Thickness(28, 0, 0, 0),
            Text = current is null ? string.Join(", ", adapter.DnsServers) : "",
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(own, "Addresses of your own DNS servers");
        choices.Items.Add(new RadioButton { Content = "Other servers" });
        choices.SelectedIndex = current is null ? DnsProvider.All.Count : DnsProvider.All.ToList().IndexOf(current);
        choices.SelectionChanged += (_, _) => own.IsEnabled = choices.SelectedIndex == DnsProvider.All.Count;
        own.IsEnabled = current is null;

        var form = new StackPanel
        {
            Width = 440,
            Spacing = 12,
            Children = { new TextBlock { Text = "DNS turns website names into addresses. Another provider can be faster or block harmful sites.", TextWrapping = TextWrapping.Wrap }, choices, own },
        };
        if (await Popups.ShowFormAsync($"DNS for {adapter.Name}", form, "Save", async () =>
            {
                var servers = choices.SelectedIndex < DnsProvider.All.Count ? DnsProvider.All[Math.Max(0, choices.SelectedIndex)].Servers
                    : own.Text.Split([',', ' ', ';'], StringSplitOptions.RemoveEmptyEntries);
                if (choices.SelectedIndex == DnsProvider.All.Count && servers.Length == 0)
                    throw new Core.WintoolsException("Enter the address of a DNS server, such as 1.1.1.1.");
                await App.Backend.Network.SetDnsAsync(adapter.Id, servers);
            }))
        {
            App.Window.ShowMessage("DNS changed");
            await ReloadAsync();
        }
    }

    internal static void CopyDetail(string value, string name) => Copy(value, name);
}

public sealed partial class AdapterRow(AdapterInfo adapter, bool isMain, AdaptersPage page)
{
    public string Name => adapter.Name;
    public bool IsMain => isMain;
    public string Status => adapter.IsConnected ? "Connected" : "Not connected";
    public BadgeTone Tone => adapter.IsConnected ? BadgeTone.Good : BadgeTone.Neutral;
    public string Description => Format.Join("  ·  ", adapter.Description, adapter.BitsPerSecond > 0 ? Format.BitRate(adapter.BitsPerSecond) : null);
    public bool CanSetDns => adapter is { IsConnected: true, Kind: AdapterKind.Ethernet or AdapterKind.WiFi or AdapterKind.Mobile };
    public string DnsText => $"DNS: {DnsProvider.Match(adapter)?.Name ?? "Other"}";
    public string DnsName => $"Change DNS for {Name}, now {DnsProvider.Match(adapter)?.Name ?? "other servers"}";

    public string Glyph => adapter.Kind switch
    {
        AdapterKind.WiFi => "",
        AdapterKind.Ethernet => "",
        AdapterKind.Vpn => "",
        AdapterKind.Mobile => "",
        _ => "",
    };

    public IReadOnlyList<DetailRow> Details =>
        [.. new[]
        {
            new DetailRow("IP address", string.Join(", ", adapter.Addresses.Where(a => a.AddressFamily == AddressFamily.InterNetwork))),
            new DetailRow("IPv6 address", adapter.Addresses.FirstOrDefault(a => a is { AddressFamily: AddressFamily.InterNetworkV6, IsIPv6LinkLocal: false })?.ToString() ?? ""),
            new DetailRow("Router", string.Join(", ", adapter.Gateways.Where(a => !a.IsIPv6LinkLocal))),
            new DetailRow("DNS servers", string.Join(", ", adapter.DnsServers)),
            new DetailRow("Hardware address (MAC)", adapter.HardwareAddress),
        }.Where(d => d.Value.Length > 0)];

    public void ChooseDns() => _ = page.ChooseDnsAsync(adapter);
}

public sealed partial record DetailRow(string Name, string Value)
{
    public string CopyName => $"Copy {Name}";

    public void CopyValue() => AdaptersPage.CopyDetail(Value, Name);
}

public sealed partial class TestRow(ConnectionTest test)
{
    public string Name => test.Name;
    public string Description => test.Problem ?? test.Target;
    public string Result => test.Milliseconds is { } time ? time < 1 ? "Under 1 ms" : $"{time} ms" : "No answer";
    public BadgeTone Tone => test.Milliseconds is null ? BadgeTone.Warning : BadgeTone.Good;
}
