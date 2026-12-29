using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Wintools.Controls;
using Wintools.Core.SignIn;

namespace Wintools.Pages;

public sealed partial class SignInPage : ToolPage
{
    private SignInState _state = new(false, null, false, null, true, false);
    private bool _isShowing;

    public SignInPage() => InitializeComponent();

    protected override ToolView View => Tool;

    private static ISignIn SignIn => App.Backend.SignIn;

    protected override async Task LoadAsync() => _state = await SignIn.LoadAsync();

    protected override void OpenForTest(string what)
    {
        if (what == "auto")
            _ = EnableAsync();
    }

    protected override void Show()
    {
        // Setting a switch reports a change, just like the user flipping it.
        _isShowing = true;
        AutoSwitch.IsOn = _state.IsAutomatic;
        SleepSwitch.IsOn = _state.AsksAfterSleep == true;
        LockScreenSwitch.IsOn = _state.ShowsLockScreen;
        AppsSwitch.IsOn = _state.ReopensApps;
        _isShowing = false;

        AutoCard.Description = _state.IsAutomatic
            ? $"The PC starts straight to the desktop of {_state.AutomaticUser}."
            : "Start straight to your desktop, without a password. Anyone who turns on the PC can then use your account.";
        SleepCard.Visibility = Format.VisibleIf(_state.AsksAfterSleep is not null);
        ReadableBar.IsOpen = _state.HasReadablePassword;
        Tool.ShowContent();
    }

    private void Auto_Toggled(object sender, RoutedEventArgs e)
    {
        if (_isShowing)
            return;
        _ = AutoSwitch.IsOn ? EnableAsync() : ChangeAsync(SignIn.DisableAsync, "Windows asks for your password again");
    }

    private async Task EnableAsync()
    {
        var password = new PasswordBox { Header = $"Windows password of {_state.User}" };
        var form = new StackPanel
        {
            Spacing = 16,
            Width = 440,
            Children =
            {
                new TextBlock
                {
                    Text = "Windows needs your password to sign in for you, and keeps it in its protected storage. Only turn this on if nobody else can get to your PC.",
                    TextWrapping = TextWrapping.Wrap,
                },
                password,
                new TextBlock
                {
                    Text = _state.MicrosoftAccount is { } account
                        ? $"This is the password of your Microsoft account {account}, not your PIN."
                        : "This is your password, not your PIN. Leave it empty if your account has none.",
                    TextWrapping = TextWrapping.Wrap,
                    Style = (Style)Application.Current.Resources["SecondaryTextStyle"],
                },
            },
        };
        if (await Popups.ShowFormAsync("Sign in automatically", form, "Turn on", () => SignIn.EnableAsync(password.Password)))
            App.Window.ShowMessage("Windows signs you in the next time the PC starts");
        await ReloadAsync();
    }

    private void Sleep_Toggled(object sender, RoutedEventArgs e) => Change(() => SignIn.SetAsksAfterSleepAsync(SleepSwitch.IsOn));

    private void LockScreen_Toggled(object sender, RoutedEventArgs e) => Change(() => SignIn.SetLockScreenAsync(LockScreenSwitch.IsOn));

    private void Apps_Toggled(object sender, RoutedEventArgs e) => Change(() => SignIn.SetReopensAppsAsync(AppsSwitch.IsOn));

    private void Change(Func<Task> change)
    {
        if (!_isShowing)
            _ = ChangeAsync(change);
    }

    private void Options_Click(object sender, RoutedEventArgs e) => _ = Windows.System.Launcher.LaunchUriAsync(new Uri("ms-settings:signinoptions"));
}
