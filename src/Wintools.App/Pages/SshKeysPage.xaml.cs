using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Wintools.Controls;
using Wintools.Core;
using Wintools.Core.Ssh;

namespace Wintools.Pages;

public sealed partial class SshKeysPage : ToolPage
{
    private SshKeyList _list = new([], true);

    public SshKeysPage() => InitializeComponent();

    protected override ToolView View => Tool;

    protected override async Task LoadAsync() => _list = await App.Backend.Ssh.GetKeysAsync();

    protected override void OpenForTest(string what)
    {
        if (what == "add")
            Create_Click(this, new RoutedEventArgs());
    }

    protected override void Show()
    {
        Rows.ItemsSource = _list.Keys.Select(k => new SshKeyRow(k, this)).ToList();
        AgentCard.Visibility = Format.VisibleIf(!_list.IsAgentRunning);
        if (_list.Keys.Count > 0)
            Tool.ShowContent();
        else
            Tool.ShowEmpty("", "No keys yet", "Create one and give its public key to your servers, or to GitHub.");
    }

    private async void Create_Click(object sender, RoutedEventArgs e)
    {
        var name = new TextBox { Header = "File name", Text = _list.Keys.Any(k => k.Name == "id_ed25519") ? "" : "id_ed25519", PlaceholderText = "id_work", IsSpellCheckEnabled = false };
        var comment = new TextBox { Header = "Note, to recognise the key on servers", Text = DevOptions.Address, IsSpellCheckEnabled = false };
        var passphrase = new PasswordBox { Header = "Passphrase (recommended)" };
        var repeat = new PasswordBox { Header = "Repeat the passphrase" };
        var form = new StackPanel
        {
            Spacing = 16,
            Width = 440,
            Children =
            {
                name, comment, passphrase, repeat,
                new TextBlock
                {
                    Text = "Without a passphrase, anyone who gets hold of the file can use the key.", TextWrapping = TextWrapping.Wrap,
                    Style = (Style)Application.Current.Resources["SecondaryTextStyle"],
                },
            },
        };
        if (await Popups.ShowFormAsync("Create key", form, "Create", async () =>
            {
                if (passphrase.Password != repeat.Password)
                    throw new WintoolsException("The passphrases are not the same.");
                await App.Backend.Ssh.CreateKeyAsync(name.Text, comment.Text, passphrase.Password);
            }))
        {
            await ReloadAsync();
        }
    }

    private void Agent_Click(object sender, RoutedEventArgs e) => _ = ChangeAsync(App.Backend.Ssh.StartAgentAsync, "Unlocked keys are remembered now");

    internal static void CopyPublic(SshKey key) => Copy(key.Public.ToString(), "Public key");

    internal void ShowMore(SshKey key, FrameworkElement owner) => Popups.ShowMenu(owner,
        key.IsLoaded
            ? new("", "Lock again", () => _ = ChangeAsync(() => App.Backend.Ssh.SetLoadedAsync(key, false)))
            : new("", "Unlock and remember", () => _ = ChangeAsync(() => App.Backend.Ssh.SetLoadedAsync(key, true))) { IsEnabled = _list.IsAgentRunning && key.HasPrivatePart },
        new("", "Copy fingerprint", () => Copy(key.Public.Fingerprint, "Fingerprint")),
        new("", "Open file location", () => OpenFolderOf(key.Path + ".pub")),
        null,
        new("", "Delete…", () => _ = DeleteAsync(key)));

    private async Task DeleteAsync(SshKey key)
    {
        if (await Popups.ConfirmAsync($"Delete {key.Name}?", "Servers that only know this key will no longer let you in. The files go to the recycle bin.", "Delete"))
            await ChangeAsync(() => App.Backend.Ssh.DeleteKeyAsync(key), $"{key.Name} is in the recycle bin");
    }
}

public sealed partial class SshKeyRow(SshKey key, SshKeysPage page)
{
    public string Name => key.Name;
    public string Description => Format.Join("  ·  ", key.Public.TypeName, key.Public.Comment, $"created {key.Created:d}");
    public string LoadedBadge => key.IsLoaded ? "Unlocked" : "";
    public string MissingBadge => key.HasPrivatePart ? "" : "Private key is missing";
    public string CopyName => $"Copy public key {Name}";
    public string MoreName => $"More for {Name}";

    public void CopyPublic() => SshKeysPage.CopyPublic(key);

    public void More(object sender, RoutedEventArgs e) => page.ShowMore(key, (FrameworkElement)sender);
}
