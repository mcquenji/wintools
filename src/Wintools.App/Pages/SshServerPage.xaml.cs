using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Wintools.Controls;
using Wintools.Core;
using Wintools.Core.Ssh;

namespace Wintools.Pages;

public sealed partial class SshServerPage : ToolPage
{
    private SshServerState _state = new(null, false);
    private string? _keys;
    private bool _isShowing;

    public SshServerPage() => InitializeComponent();

    protected override ToolView View => Tool;

    private static ISsh Ssh => App.Backend.Ssh;

    protected override async Task LoadAsync()
    {
        _state = await Ssh.GetServerAsync();
        // The list for administrators is only read after a click, since it can open a permission prompt.
        if (_state.Settings is not null && (!_state.UsesAdministratorKeys || App.Backend.Admin.IsReady || _keys is not null))
            _keys = await Ssh.ReadAllowedKeysAsync(_state.UsesAdministratorKeys);
    }

    protected override void OpenForTest(string what)
    {
        if (what == "add")
            AddKey_Click(this, new RoutedEventArgs());
    }

    protected override void Show()
    {
        InstallCard.Visibility = Format.VisibleIf(_state.Settings is null);
        ServerPanel.Visibility = Format.VisibleIf(_state.Settings is not null);
        if (_state.Settings is { } settings)
        {
            // Setting a switch reports a change, just like the user flipping it.
            _isShowing = true;
            OnSwitch.IsOn = settings.IsOn;
            PasswordSwitch.IsOn = settings.AllowsPasswords;
            PortBox.Value = settings.Port;
            PortButton.Visibility = Visibility.Collapsed;
            _isShowing = false;
            OnCard.Description = settings.IsOn
                ? $"On. Connect with: ssh {DevOptions.Address}{(settings.Port == 22 ? "" : $" -p {settings.Port}")}"
                : "Off. No device can connect to this PC over SSH.";

            var keys = _keys is null ? [] : AuthorizedKeys.Parse(_keys).Keys;
            Rows.ItemsSource = keys.Select(k => new AllowedKeyRow(k, this)).ToList();
            LockedCard.Visibility = Format.VisibleIf(_keys is null);
            NoKeysText.Visibility = Format.VisibleIf(_keys is not null && keys.Count == 0);
            AddKeyButton.IsEnabled = _keys is not null;
        }
        Tool.ShowContent();
    }

    private async void Install_Click(object sender, RoutedEventArgs e)
    {
        InstallButton.IsEnabled = false;
        InstallRing.IsActive = true;
        await ChangeAsync(Ssh.InstallServerAsync, "The SSH server is installed. Turn it on when you need it.");
        InstallRing.IsActive = false;
        InstallButton.IsEnabled = true;
    }

    private void On_Toggled(object sender, RoutedEventArgs e) => Apply(s => s with { IsOn = OnSwitch.IsOn });

    private async void Password_Toggled(object sender, RoutedEventArgs e)
    {
        if (_isShowing)
            return;
        if (!PasswordSwitch.IsOn && (_keys is null || !AuthorizedKeys.Parse(_keys).Keys.Any(k => k.IsEnabled))
            && !await Popups.ConfirmAsync("Turn off passwords?", _keys is null
                ? "Wintools has not seen the list of keys yet. If no key may sign in, nobody can connect to this PC any more."
                : "No key may sign in yet, so nobody can connect to this PC any more. Add a key first.", "Turn off"))
        {
            Show();
            return;
        }
        Apply(s => s with { AllowsPasswords = PasswordSwitch.IsOn });
    }

    private void Port_Changed(NumberBox sender, NumberBoxValueChangedEventArgs args) =>
        PortButton.Visibility = Format.VisibleIf(!_isShowing && !double.IsNaN(sender.Value) && (int)sender.Value != _state.Settings?.Port);

    private void Port_Click(object sender, RoutedEventArgs e) => Apply(s => s with { Port = (int)PortBox.Value });

    private async void Apply(Func<SshServerSettings, SshServerSettings> change)
    {
        if (_isShowing || _state.Settings is not { } settings)
            return;
        BusyRing.IsActive = true;
        ServerPanel.IsHitTestVisible = false;
        await ChangeAsync(() => Ssh.ApplyServerAsync(change(settings)), "Saved");
        ServerPanel.IsHitTestVisible = true;
        BusyRing.IsActive = false;
    }

    private async void ShowKeys_Click(object sender, RoutedEventArgs e)
    {
        await TryAsync(async () => _keys = await Ssh.ReadAllowedKeysAsync(_state.UsesAdministratorKeys));
        Show();
    }

    private async void AddKey_Click(object sender, RoutedEventArgs e)
    {
        var key = new TextBox { Header = "Public key", PlaceholderText = "ssh-ed25519 AAAA…", TextWrapping = TextWrapping.Wrap, Height = 140, IsSpellCheckEnabled = false };
        var form = new StackPanel
        {
            Spacing = 16,
            Width = 480,
            Children =
            {
                new TextBlock
                {
                    Text = "Paste the public key of the other device. If Wintools runs there, copy it from SSH > Keys. Otherwise it is in a file that ends with .pub.", TextWrapping = TextWrapping.Wrap,
                },
                key,
            },
        };
        if (await Popups.ShowFormAsync("Add key", form, "Add", () => ChangeKeysAsync(keys => keys.Add(key.Text.ReplaceLineEndings(" ")))))
            await ReloadAsync();
    }

    /// <summary>Changes the list as it is now, since other programs edit it too.</summary>
    internal async Task ChangeKeysAsync(Action<AuthorizedKeys> change)
    {
        var keys = AuthorizedKeys.Parse(await Ssh.ReadAllowedKeysAsync(_state.UsesAdministratorKeys));
        change(keys);
        await Ssh.WriteAllowedKeysAsync(_state.UsesAdministratorKeys, keys.Text);
    }

    internal void Reload() => _ = ReloadAsync();

    internal async Task RemoveAsync(AllowedKeyRow row, string data)
    {
        if (await Popups.ConfirmAsync($"Remove {row.Name}?", "The device with this key can no longer sign in to this PC with it. To keep it for later, turn it off instead.", "Remove"))
            await ChangeAsync(() => ChangeKeysAsync(keys => keys.Remove(Find(keys, data))), $"{row.Name} removed");
    }

    internal static AuthorizedKey Find(AuthorizedKeys keys, string data) =>
        keys.Keys.FirstOrDefault(k => k.Key.Data == data) ?? throw new WintoolsException("The key is no longer in the list.");
}

public sealed partial class AllowedKeyRow(AuthorizedKey key, SshServerPage page) : SwitchRow(key.IsEnabled)
{
    public string Name => key.Key.Comment.Length > 0 ? key.Key.Comment : "Key without a name";
    public string Description => $"{key.Key.TypeName}  ·  {key.Key.Fingerprint}";
    public string RemoveName => $"Remove {Name}";

    public void Remove() => _ = page.RemoveAsync(this, key.Key.Data);

    protected override Task ApplyAsync(bool isOn) => page.ChangeKeysAsync(keys => keys.SetEnabled(SshServerPage.Find(keys, key.Key.Data), isOn));

    protected override void Applied() => page.Reload();
}
