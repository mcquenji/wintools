using System.Runtime.InteropServices;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Navigation;
using Windows.System;
using Wintools.Pages;

namespace Wintools;

public sealed partial class MainWindow : Window
{
    private static readonly Dictionary<string, Type> PageTypes = new()
    {
        ["variables"] = typeof(VariablesPage),
        ["startup"] = typeof(StartupPage),
        ["services"] = typeof(ServicesPage),
        ["network"] = typeof(NetworkPage),
        ["ssh"] = typeof(SshPage),
        ["sign-in"] = typeof(SignInPage),
        ["menus"] = typeof(MenusPage),
        ["hosts"] = typeof(HostsPage),
        ["settings"] = typeof(SettingsPage),
    };

    private readonly SearchIndex _search = new();
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _messageTimer;
    private bool? _isFrameDark;

    public MainWindow()
    {
        InitializeComponent();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "App.ico"));
        SystemBackdrop = new MicaBackdrop();

        _messageTimer = DispatcherQueue.CreateTimer();
        _messageTimer.IsRepeating = false;
        _messageTimer.Tick += (_, _) => Message.IsOpen = false;

        Root.ActualThemeChanged += (_, _) => ColorFrame();
        ApplyTheme();
        // The title bar must never hold the focus itself, or shortcuts would stop working.
        AppTitleBar.IsTabStop = false;
        Popups.KeepSuggestionsInWindow(SearchBox);
        Root.SizeChanged += (_, e) =>
        {
            const double buttonsAndName = 344;
            SearchBox.Width = Math.Clamp(Math.Min(e.NewSize.Width * 0.36, e.NewSize.Width - buttonsAndName), 100, 480);
            AppTitleBar.Title = e.NewSize.Width < 640 ? "" : Title;
            SearchBox.PlaceholderText = SearchBox.Width < 260 ? "Search" : "Search everything (Ctrl+E)";
        };
        AddShortcuts();

        Closed += (_, _) =>
        {
            App.Updater.InstallOnExit();
            (App.Backend.Admin as IDisposable)?.Dispose();
        };
    }

    public ElementTheme Theme => Root.ActualTheme;

    public void Open()
    {
        var scale = GetDpiForWindow(Handle) / 96.0;
        var size = DevOptions.Size?.Split('x').Select(int.Parse).ToArray() ?? [1160, 800];
        AppWindow.Resize(new((int)(size[0] * scale), (int)(size[1] * scale)));
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.PreferredMinimumWidth = (int)(420 * scale);
            presenter.PreferredMinimumHeight = (int)(400 * scale);
        }

        Activate();

        Navigate(DevOptions.Page ?? App.Settings.Page);
        _ = CheckForUpdatesAsync();
    }

    public void BringToFront()
    {
        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } presenter)
            presenter.Restore();
        Activate();
        SetForegroundWindow(Handle);
    }

    /// <param name="address">The name of a page, with the name of a tab behind a slash if it has tabs.</param>
    /// <param name="filter">What to look for on the page.</param>
    public void Navigate(string address, string? filter = null)
    {
        var parts = address.Split('/');
        if (!PageTypes.TryGetValue(parts[0], out var page))
            page = typeof(VariablesPage);
        object? parameter = parts.Length > 1 ? new TabRequest(parts[1], filter) : filter;
        ContentFrame.Navigate(page, parameter, new EntranceNavigationTransitionInfo());
    }

    public void ShowMessage(string text, InfoBarSeverity severity = InfoBarSeverity.Success, Button? action = null)
    {
        Message.Message = text;
        Message.Severity = severity;
        Message.ActionButton = action;
        Message.IsOpen = true;
        _messageTimer.Interval = TimeSpan.FromSeconds(severity == InfoBarSeverity.Error || action is not null ? 12 : 4);
        _messageTimer.Start();
    }

    public void ApplyTheme()
    {
        Root.RequestedTheme = App.Settings.Theme;
        ColorFrame();
    }

    private nint Handle => WinRT.Interop.WindowNative.GetWindowHandle(this);

    private async Task CheckForUpdatesAsync()
    {
        await App.Updater.CheckAsync();
        // Runs while the window is open. A downloaded version installs itself when the window closes.
        var timer = DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromHours(1);
        timer.Tick += (_, _) => _ = App.Updater.CheckAsync();
        timer.Start();
    }

    private void AddShortcuts()
    {
        Root.KeyboardAcceleratorPlacementMode = KeyboardAcceleratorPlacementMode.Hidden;
        Add(VirtualKey.E, VirtualKeyModifiers.Control, () => SearchBox.Focus(FocusState.Keyboard));
        Add(VirtualKey.Left, VirtualKeyModifiers.Menu, GoBack);
        Add(VirtualKey.GoBack, VirtualKeyModifiers.None, GoBack);
        Add(VirtualKey.F5, VirtualKeyModifiers.None, () => ContentFrame.Navigate(ContentFrame.CurrentSourcePageType, null, new SuppressNavigationTransitionInfo()));
        Root.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, e) =>
        {
            if (e.GetCurrentPoint(Root).Properties.IsXButton1Pressed)
            {
                GoBack();
                e.Handled = true;
            }
        }), handledEventsToo: true);

        void Add(VirtualKey key, VirtualKeyModifiers modifiers, Action run)
        {
            var shortcut = new KeyboardAccelerator { Key = key, Modifiers = modifiers };
            shortcut.Invoked += (_, e) =>
            {
                run();
                e.Handled = true;
            };
            Root.KeyboardAccelerators.Add(shortcut);
        }
    }

    private void GoBack()
    {
        if (ContentFrame.CanGoBack)
            ContentFrame.GoBack();
    }

    private void Back_Requested(TitleBar sender, object args) => GoBack();

    private void PaneToggle_Requested(TitleBar sender, object args) => Navigation.IsPaneOpen = !Navigation.IsPaneOpen;

    private void Navigation_ItemInvoked(NavigationView sender, NavigationViewItemInvokedEventArgs args)
    {
        if (args.InvokedItemContainer?.Tag is string page && PageTypes[page] != ContentFrame.CurrentSourcePageType)
            Navigate(page);
    }

    private void ContentFrame_Navigated(object sender, NavigationEventArgs e)
    {
        var page = PageTypes.First(p => p.Value == e.SourcePageType).Key;
        Navigation.SelectedItem = Navigation.MenuItems.Concat(Navigation.FooterMenuItems).OfType<NavigationViewItem>().First(i => (string)i.Tag == page);
        AppTitleBar.IsBackButtonEnabled = ContentFrame.CanGoBack;
        if (page == "settings" || App.Settings.Page == page)
            return;
        App.Settings.Page = page;
        App.Settings.Save();
    }

    private void Search_GotFocus(object sender, RoutedEventArgs e) => _ = _search.LoadAsync();

    private async void Search_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason != AutoSuggestionBoxTextChangeReason.UserInput)
            return;
        var text = sender.Text;
        await _search.LoadAsync();
        // Typing went on while the lists were being read.
        if (text == sender.Text)
            sender.ItemsSource = _search.Find(text);
    }

    private void Search_Submitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        if ((args.ChosenSuggestion as SearchHit ?? _search.Find(args.QueryText).FirstOrDefault()) is not { } hit)
            return;
        sender.Text = "";
        sender.ItemsSource = null;
        Navigate(hit.Address, hit.Filter);
        ContentFrame.Focus(FocusState.Programmatic);
    }

    /// <summary>The caption buttons and the edge of the window follow the Windows theme, not the one chosen in the app.</summary>
    private void ColorFrame()
    {
        var isDark = Root.ActualTheme == ElementTheme.Dark;
        if (_isFrameDark == isDark)
            return;
        _isFrameDark = isDark;

        var ink = (byte)(isDark ? 255 : 0);
        var bar = AppWindow.TitleBar;
        bar.ButtonBackgroundColor = bar.ButtonInactiveBackgroundColor = Microsoft.UI.Colors.Transparent;
        bar.ButtonForegroundColor = bar.ButtonHoverForegroundColor = bar.ButtonPressedForegroundColor = Ink(255);
        bar.ButtonInactiveForegroundColor = Ink(0x72);
        bar.ButtonHoverBackgroundColor = Ink(isDark ? 0x15 : 0x0F);
        bar.ButtonPressedBackgroundColor = Ink(isDark ? 0x0B : 0x09);

        const int useDarkFrame = 20;
        var value = isDark ? 1 : 0;
        DwmSetWindowAttribute(Handle, useDarkFrame, ref value, sizeof(int));

        Windows.UI.Color Ink(int alpha) => Windows.UI.Color.FromArgb((byte)alpha, ink, ink, ink);
    }

    [LibraryImport("user32.dll")]
    private static partial uint GetDpiForWindow(nint window);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetForegroundWindow(nint window);

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);
}
