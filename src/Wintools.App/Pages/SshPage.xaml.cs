namespace Wintools.Pages;

public sealed partial class SshPage : TabsPage
{
    public SshPage()
    {
        InitializeComponent();
        Build("SSH", "Sign in to other computers from here, and to this PC from elsewhere.",
            new("connections", "Saved connections", typeof(SshConnectionsPage)),
            new("keys", "Keys", typeof(SshKeysPage)),
            new("server", "This PC", typeof(SshServerPage)));
    }
}
