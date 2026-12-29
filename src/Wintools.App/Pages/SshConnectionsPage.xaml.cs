using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Wintools.Controls;
using Wintools.Core;
using Wintools.Core.Ssh;

namespace Wintools.Pages;

public sealed partial class SshConnectionsPage : ToolPage
{
    private IReadOnlyList<SshHost> _hosts = [];
    private IReadOnlyList<SshKey> _keys = [];

    public SshConnectionsPage() => InitializeComponent();

    protected override ToolView View => Tool;

    private static ISsh Ssh => App.Backend.Ssh;

    protected override async Task LoadAsync()
    {
        _hosts = SshConfig.Parse(await Ssh.ReadConfigAsync()).Hosts;
        try
        {
            _keys = (await Ssh.GetKeysAsync()).Keys;
        }
        catch (Exception e)
        {
            // Connections work without the list of keys to choose from.
            Log.Write(e);
        }
    }

    protected override void SetFilter(string text) => FilterBox.Text = text;

    protected override void OpenForTest(string what)
    {
        if (what is "add" or "new-key")
            _ = EditAsync(null, what == "new-key");
        else if (_hosts.FirstOrDefault(h => h.Alias == what) is { } host)
            _ = EditAsync(host);
    }

    protected override void Show()
    {
        var rows = _hosts.Where(h => Matches(FilterBox.Text, h.Alias, h.HostName, h.User)).Select(h => new SshHostRow(h, this)).ToList();
        Rows.ItemsSource = rows;
        if (rows.Count > 0)
            Tool.ShowContent();
        else if (_hosts.Count == 0)
            Tool.ShowEmpty("", "No saved connections", "Add a server once, then connect with a click or with “ssh” and its name in any terminal.");
        else
            Tool.ShowEmpty("", "No connection found", "Try another word.");
    }

    private void Filter_Changed(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args) => Refresh();

    private void Add_Click(object sender, RoutedEventArgs e) => _ = EditAsync(null);

    /// <summary>Changes the file as it is now, since other programs edit it too.</summary>
    private static async Task ChangeConfigAsync(Action<SshConfig> change)
    {
        var config = SshConfig.Parse(await Ssh.ReadConfigAsync());
        change(config);
        await Ssh.WriteConfigAsync(config.Text);
    }

    /// <summary>A name for a key that is only used for one connection.</summary>
    private string NewKeyName(string alias)
    {
        var name = $"id_{(alias.Length > 0 ? alias : "server")}";
        return Enumerable.Range(1, int.MaxValue).Select(i => i == 1 ? name : $"{name}_{i}").First(n => !_keys.Any(k => k.Name.Equals(n, StringComparison.OrdinalIgnoreCase)));
    }

    internal async Task EditAsync(SshHost? host, bool withNewKey = false)
    {
        const string NewKey = "new";
        var alias = new TextBox { Header = "Name", PlaceholderText = "homeserver", Text = host?.Alias ?? "", IsSpellCheckEnabled = false };
        var address = new TextBox { Header = "Address", PlaceholderText = "192.168.1.10 or example.com", Text = host?.HostName ?? "", IsSpellCheckEnabled = false };
        var port = new NumberBox { Header = "Port", Value = host?.Port ?? 22, Minimum = 1, Maximum = 65535, Width = 100 };
        var user = new TextBox { Header = "User name", PlaceholderText = "root", Text = host?.User ?? "", IsSpellCheckEnabled = false };

        var key = new ComboBox { Header = "Key", HorizontalAlignment = HorizontalAlignment.Stretch };
        key.Items.Add(new ComboBoxItem { Content = "Automatic, or a password", Tag = "" });
        key.Items.Add(new ComboBoxItem { Content = "Create a new key", Tag = NewKey });
        foreach (var known in _keys)
            key.Items.Add(new ComboBoxItem { Content = known.Name, Tag = "~/.ssh/" + known.Name });
        Select(key, withNewKey ? NewKey : host?.KeyFile ?? "");

        var passphrase = new PasswordBox { Header = "Passphrase (optional)" };
        var repeat = new PasswordBox { Header = "Repeat the passphrase" };
        Grid.SetColumn(repeat, 1);
        var newKeyText = new TextBlock { TextWrapping = TextWrapping.Wrap, Style = (Style)Application.Current.Resources["SecondaryTextStyle"] };
        var newKey = new StackPanel
        {
            Spacing = 8,
            Children = { new Grid { ColumnSpacing = 8, ColumnDefinitions = { new(), new() }, Children = { passphrase, repeat } }, newKeyText },
        };
        var send = new CheckBox { Content = new TextBlock { Text = "Send the key to the server, so that it lets you in without its password", TextWrapping = TextWrapping.Wrap } };
        var sender = new KeySender { Margin = new Thickness(28, 4, 0, 0) };
        var sending = new StackPanel { Children = { send, sender } };
        void ShowNewKeyName() => newKeyText.Text = $"The key is saved as {NewKeyName(alias.Text.Trim())}. A passphrase protects it if someone gets hold of the file, but SSH asks for it when you connect.";
        void ShowKeyOptions()
        {
            newKey.Visibility = Format.VisibleIf(Selected(key) == NewKey);
            sending.Visibility = Format.VisibleIf(Selected(key) == NewKey || KnownKey(Selected(key)) is not null);
        }
        send.Checked += (_, _) => sender.Visibility = Visibility.Visible;
        send.Unchecked += (_, _) => sender.Visibility = Visibility.Collapsed;
        sender.Visibility = Format.VisibleIf(withNewKey);
        send.IsChecked = withNewKey;
        ShowNewKeyName();
        ShowKeyOptions();
        alias.TextChanged += (_, _) => ShowNewKeyName();
        key.SelectionChanged += (_, _) =>
        {
            // A new key is of no use before the server knows it. One that exists has probably been sent before.
            send.IsChecked = Selected(key) == NewKey;
            ShowKeyOptions();
        };

        var via = new ComboBox { Header = "Go through another connection", HorizontalAlignment = HorizontalAlignment.Stretch };
        via.Items.Add(new ComboBoxItem { Content = "No, connect directly", Tag = "" });
        foreach (var other in _hosts.Where(h => !h.IsPattern && h.Alias != host?.Alias))
            via.Items.Add(new ComboBoxItem { Content = other.Alias, Tag = other.Alias });
        Select(via, host?.Via ?? "");

        var line = new Grid { ColumnSpacing = 8, ColumnDefinitions = { new(), new() { Width = GridLength.Auto } }, Children = { address, port } };
        Grid.SetColumn(port, 1);
        var form = new StackPanel { Spacing = 16, Width = 480, Children = { alias, line, user, key, newKey, sending, via } };
        var action = host is null ? "Add" : "Save";
        var message = "";

        if (await Popups.ShowFormAsync(host is null ? "Add connection" : $"Edit {host.Alias}", form, action, SaveAsync))
        {
            await ReloadAsync();
            if (message.Length > 0)
                App.Window.ShowMessage(message);
        }

        async Task SaveAsync()
        {
            var isNew = Selected(key) == NewKey;
            var changed = new SshHost(alias.Text.Trim())
            {
                HostName = address.Text.Trim(), User = user.Text.Trim(), Port = double.IsNaN(port.Value) ? 22 : (int)port.Value, KeyFile = isNew ? "" : Selected(key), Via = Selected(via),
            };
            // Finds mistakes in the form before anything happens on the server.
            SshConfig.Parse(await Ssh.ReadConfigAsync()).Save(host?.Alias, changed);
            if (isNew && passphrase.Password != repeat.Password)
                throw new WintoolsException("The passphrases are not the same.");

            var used = isNew ? await Ssh.CreateKeyAsync(NewKeyName(changed.Alias), DevOptions.Address, passphrase.Password) : KnownKey(changed.KeyFile);
            try
            {
                if (used is not null && send.IsChecked == true)
                {
                    await sender.SendAsync(changed with { KeyFile = host?.KeyFile ?? "" }, used, action);
                    message = $"{changed.Alias} saved. The server accepts your key now.";
                }
                if (isNew)
                    changed = changed with { KeyFile = "~/.ssh/" + used!.Name };
                await ChangeConfigAsync(config => config.Save(host?.Alias, changed));
            }
            catch when (isNew)
            {
                // The next try creates another one, with what the form says then.
                await Ssh.DeleteKeyAsync(used!, forever: true);
                throw;
            }
        }

        static string Selected(ComboBox box) => (string)((ComboBoxItem)box.SelectedItem).Tag;

        static void Select(ComboBox box, string value)
        {
            var item = box.Items.Cast<ComboBoxItem>().FirstOrDefault(i => ((string)i.Tag).Replace('\\', '/').Equals(value.Replace('\\', '/'), StringComparison.OrdinalIgnoreCase));
            if (item is null)
                box.Items.Add(item = new ComboBoxItem { Content = value, Tag = value });
            box.SelectedItem = item;
        }
    }

    internal void ShowMore(SshHost host, SshHostRow row, FrameworkElement owner) => Popups.ShowMenu(owner,
        new("", "Check whether it answers", () => _ = row.CheckAsync()),
        new("", "Send a key to the server…", () => _ = SendKeyAsync(host)) { IsEnabled = _keys.Count > 0 },
        new("", "Accept a changed server…", () => _ = ForgetAsync(host)),
        new("", "Copy command", () => Copy($"ssh {host.Alias}", "Command")),
        null,
        new("", "Delete…", () => _ = DeleteAsync(host)));

    /// <summary>The saved key a connection uses, unless it is somewhere else.</summary>
    private SshKey? KnownKey(string keyFile) => _keys.FirstOrDefault(k => keyFile.Replace('\\', '/') == "~/.ssh/" + k.Name);

    private async Task SendKeyAsync(SshHost host)
    {
        var current = KnownKey(host.KeyFile);
        var keys = new ComboBox { Header = "Key", HorizontalAlignment = HorizontalAlignment.Stretch, ItemsSource = _keys.Select(k => k.Name).ToList(), SelectedItem = (current ?? _keys[0]).Name };
        var sender = new KeySender();
        var form = new StackPanel
        {
            Spacing = 16,
            Width = 440,
            Children = { new TextBlock { Text = "The server then lets you in with this key instead of a password.", TextWrapping = TextWrapping.Wrap }, keys, sender },
        };
        var sent = await Popups.ShowFormAsync($"Send a key to {host.Alias}", form, "Send", async () =>
        {
            var key = _keys[keys.SelectedIndex];
            await sender.SendAsync(host, key, "Send");
            // SSH only tries keys with other names than the usual ones when the connection says so.
            if (host.KeyFile.Length == 0)
                await ChangeConfigAsync(config => config.Save(host.Alias, host with { KeyFile = "~/.ssh/" + key.Name }));
        });
        if (sent)
        {
            await ReloadAsync();
            App.Window.ShowMessage($"{host.Alias} accepts your key now");
        }
    }

    private static async Task ForgetAsync(SshHost host)
    {
        if (await Popups.ConfirmAsync($"Accept a changed server for {host.Alias}?",
                "SSH refuses to connect when a server suddenly identifies itself differently. That is normal after you set it up again. If you did not, someone could be pretending to be your server, so find out first.",
                "Accept"))
        {
            await TryAsync(() => Ssh.ForgetServerAsync(host), "SSH asks you to confirm the server the next time you connect");
        }
    }

    private async Task DeleteAsync(SshHost host)
    {
        if (await Popups.ConfirmAsync($"Delete {host.Alias}?", "This only removes the saved connection. Nothing changes on the server.", "Delete"))
            await ChangeAsync(() => ChangeConfigAsync(config => config.Remove(host.Alias)), $"{host.Alias} deleted");
    }
}

/// <summary>Asks for the password of the server and sends it a key.</summary>
public sealed partial class KeySender : StackPanel
{
    private readonly PasswordBox _password = new() { Header = "Password of the server", PlaceholderText = "Empty if another key already lets you in" };
    private string? _trusted;

    public KeySender()
    {
        Spacing = 8;
        Children.Add(_password);
        Children.Add(new TextBlock
        {
            Text = "Used once to send the key and not saved. Works with Linux and macOS servers.",
            TextWrapping = TextWrapping.Wrap, Style = (Style)Application.Current.Resources["SecondaryTextStyle"],
        });
    }

    /// <param name="action">The text of the button that sends, to click again after agreeing to an unknown server.</param>
    public async Task SendAsync(SshHost host, SshKey key, string action)
    {
        try
        {
            await App.Backend.Ssh.SendKeyAsync(host, key, _password.Password, _trusted);
        }
        catch (UnknownServerException e)
        {
            _trusted = e.Fingerprint;
            throw new QuestionException($"{e.Message} If you trust it, click “{action}” again.");
        }
    }
}

public sealed partial class SshHostRow(SshHost host, SshConnectionsPage page) : Observable
{
    private string _status = "";
    private BadgeTone _tone;

    public string Name => host.IsPattern ? (host.Alias == "*" ? "All connections" : host.Alias) : host.Alias;
    public string Description => host.IsPattern ? "Settings for several connections. Edit them in the SSH config file." : Format.Join("  ·  ", host.Address, host.Via.Length > 0 ? $"through {host.Via}" : null);
    public bool IsEditable => !host.IsPattern;
    public string ConnectName => $"Connect to {Name}";
    public string EditName => $"Edit {Name}";
    public string MoreName => $"More for {Name}";
    public string Status { get => _status; private set => Set(ref _status, value); }
    public BadgeTone Tone { get => _tone; private set => Set(ref _tone, value); }

    public void Connect() => _ = ToolPage.TryAsync(() =>
    {
        App.Backend.Ssh.Connect(host);
        return Task.CompletedTask;
    });

    public void Edit() => _ = page.EditAsync(host);

    public void More(object sender, RoutedEventArgs e) => page.ShowMore(host, this, (FrameworkElement)sender);

    public async Task CheckAsync()
    {
        Tone = BadgeTone.Neutral;
        Status = "Checking…";
        var answers = await App.Backend.Ssh.CanReachAsync(host);
        Tone = answers ? BadgeTone.Good : BadgeTone.Warning;
        Status = answers ? "Answers" : "Does not answer";
    }
}
