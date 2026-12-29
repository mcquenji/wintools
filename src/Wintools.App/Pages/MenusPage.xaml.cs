using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Wintools.Controls;
using Wintools.Core.Menus;

namespace Wintools.Pages;

public sealed partial class MenusPage : ToolPage
{
    // Stays until File Explorer was restarted, also after looking at another page.
    private static bool _needsRestart;

    private IReadOnlyList<MenuEntry> _entries = [];
    private bool _isShowing;

    public MenusPage() => InitializeComponent();

    protected override ToolView View => Tool;

    private static IMenus Menus => App.Backend.Menus;

    protected override async Task LoadAsync() => _entries = await Menus.LoadAsync();

    protected override void SetFilter(string text) => FilterBox.Text = text;

    protected override void Show()
    {
        _isShowing = true;
        ClassicSwitch.IsOn = Menus.IsClassic;
        _isShowing = false;
        RestartBar.IsOpen = _needsRestart;

        var rows = _entries
            .Where(e => ShowBox.SelectedIndex switch { 1 => !e.IsEnabled, 2 => true, _ => !e.IsPartOfWindows })
            .Where(e => Matches(FilterBox.Text, e.Name, e.Company))
            .Select(e => new MenuRow(e, this)).ToList();
        Rows.ItemsSource = rows;
        NothingText.Text = FilterBox.Text.Length > 0 ? "Nothing found. Try another word."
            : ShowBox.SelectedIndex == 1 ? "Nothing is turned off." : "Your apps have not added anything.";
        NothingText.Visibility = Format.VisibleIf(rows.Count == 0);
        Tool.ShowContent();
    }

    private void Filter_Changed(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args) => Refresh();

    private void Show_Changed(object sender, SelectionChangedEventArgs e) => Refresh();

    private async void Classic_Toggled(object sender, RoutedEventArgs e)
    {
        if (_isShowing)
            return;
        _needsRestart |= await TryAsync(() => Menus.SetClassicAsync(ClassicSwitch.IsOn));
        Show();
    }

    private async void Restart_Click(object sender, RoutedEventArgs e)
    {
        RestartButton.IsEnabled = false;
        if (await TryAsync(Menus.RestartExplorerAsync))
            _needsRestart = false;
        RestartButton.IsEnabled = true;
        Show();
    }

    internal void EntryChanged()
    {
        _needsRestart = true;
        _ = ReloadAsync();
    }
}

public sealed partial class MenuRow(MenuEntry entry, MenusPage page) : SwitchRow(entry.IsEnabled)
{
    public string Name => entry.Name;
    public string? Program => entry.Program;
    public string Glyph => "";
    public string Description => Format.Join("  ·  ", entry.Company, string.Join(", ", entry.AppliesTo));

    protected override Task ApplyAsync(bool isOn) => App.Backend.Menus.SetEnabledAsync(entry, isOn);

    protected override void Applied() => page.EntryChanged();
}
