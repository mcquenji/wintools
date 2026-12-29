namespace Wintools.Pages;

public sealed partial class NetworkPage : TabsPage
{
    public NetworkPage()
    {
        InitializeComponent();
        Build("Network", "See what uses your network, which ports are open, and how this PC is connected.",
            new("usage", "Usage", typeof(UsagePage)),
            new("ports", "Open ports", typeof(PortsPage)),
            new("connections", "Connections", typeof(ConnectionsPage)),
            new("adapters", "Adapters and DNS", typeof(AdaptersPage)));
    }
}
