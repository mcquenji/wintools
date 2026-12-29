using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Wintools.Controls;
using Wintools.Core;
using Wintools.Core.Startup;

namespace Wintools.Pages;

public sealed partial class StartupPage : ToolPage
{
    private StartupList _list = new([], [], false);
    private bool _withPermission;

    public StartupPage() => InitializeComponent();

    protected override ToolView View => Tool;

    protected override async Task LoadAsync()
    {
        try
        {
            _list = await (_withPermission ? App.Backend.Startup.LoadWithPermissionAsync() : App.Backend.Startup.LoadAsync());
        }
        catch (PermissionDeclinedException e)
        {
            _withPermission = false;
            _list = await App.Backend.Startup.LoadAsync();
            App.Window.ShowMessage(e.Message, InfoBarSeverity.Informational);
        }
    }

    protected override void SetFilter(string text)
    {
        FilterBox.Text = text;
    }

    protected override void OpenForTest(string what)
    {
        if (what == "add")
            Add_Click(this, new RoutedEventArgs());
        else if (what == "menu" && Popups.FindChild<Button>(Rows) is { } button)
            ShowMore(_list.Items.First(i => i.CanRemove), button);
    }

    protected override void Show()
    {
        var items = _list.Items
            .Where(i => ShowBox.SelectedIndex switch { 1 => !i.IsPartOfWindows && i.IsEnabled, 2 => !i.IsEnabled, 3 => true, _ => !i.IsPartOfWindows })
            .Where(i => Matches(FilterBox.Text, i.Name, i.Company, i.Key))
            .ToList();

        var rows = new List<object>();
        foreach (var group in items.GroupBy(i => i.Kind switch { StartupKind.Task => 1, StartupKind.Service => 2, _ => 0 }).OrderBy(g => g.Key))
        {
            var name = group.Key switch { 1 => "Scheduled tasks", 2 => "Services", _ => "Apps" };
            rows.Add(new GroupHeader($"{name} · {group.Count(i => i.IsEnabled)} of {group.Count()} on"));
            rows.AddRange(group.Select(i => new StartupRow(i, this)));
        }
        Rows.ItemsSource = rows;

        ProblemBar.Message = string.Join(' ', _list.Problems);
        ProblemBar.IsOpen = _list.Problems.Count > 0;
        ProtectedCard.Visibility = Format.VisibleIf(_list.HidesProtectedTasks && FilterBox.Text.Length == 0);
        if (rows.Count > 0)
            Tool.ShowContent();
        else if (ShowBox.SelectedIndex == 2 && FilterBox.Text.Length == 0)
            Tool.ShowEmpty("\uE7B5", "Nothing is turned off", "Apps you turn off stay in the list, so you can turn them on again.");
        else
            Tool.ShowEmpty("\uE721", "Nothing found", "Try another word, or show parts of Windows too.");
    }

    private void Filter_Changed(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args) => Refresh();

    private void Show_Changed(object sender, SelectionChangedEventArgs e) => Refresh();

    private void ShowProtected_Click(object sender, RoutedEventArgs e)
    {
        _withPermission = true;
        _ = ReloadAsync();
    }

    internal void Reload() => _ = ReloadAsync();

    internal void ShowMore(StartupItem item, FrameworkElement owner) => Popups.ShowMenu(owner,
        new("\uE838", "Open file location", () => OpenFolderOf(item.Program!)) { IsEnabled = File.Exists(item.Program) },
        new("\uE8C8", "Copy command", () => Copy(item.Command, "Command")) { IsEnabled = item.Command.Length > 0 },
        null,
        new("\uE74D", "Remove…", () => _ = RemoveAsync(item)) { IsEnabled = item.CanRemove });

    private async Task RemoveAsync(StartupItem item)
    {
        var text = item.CanToggle
            ? "The app stays installed, but this entry is gone for good. If you might need it again, turn it off instead."
            : "The app stays installed, but it no longer starts by itself.";
        if (await Popups.ConfirmAsync($"Remove {item.Name} from startup?", text, "Remove"))
            await ChangeAsync(() => App.Backend.Startup.RemoveAsync(item), $"{item.Name} removed from startup");
    }

    private async void Add_Click(object sender, RoutedEventArgs e)
    {
        var program = new TextBox { Header = "Program", PlaceholderText = @"C:\Program Files\…", IsSpellCheckEnabled = false };
        var name = new TextBox { Header = "Name" };
        var arguments = new TextBox { Header = "Options for the program (rarely needed)", IsSpellCheckEnabled = false };
        var browse = new Button { Content = "Browse…", VerticalAlignment = VerticalAlignment.Bottom };
        browse.Click += async (_, _) =>
        {
            if (await Pick.ProgramAsync() is not { } path)
                return;
            program.Text = path;
            if (name.Text.Length == 0)
                name.Text = ProgramInfo.For(path).Name ?? Path.GetFileNameWithoutExtension(path);
        };
        var line = new Grid { ColumnSpacing = 8, ColumnDefinitions = { new(), new() { Width = GridLength.Auto } }, Children = { program, browse } };
        Grid.SetColumn(browse, 1);
        var form = new StackPanel { Spacing = 16, Width = 480, Children = { line, name, arguments } };

        if (await Popups.ShowFormAsync("Start an app with Windows", form, "Add", async () =>
            {
                var path = program.Text.Trim().Trim('"');
                if (!File.Exists(path))
                    throw new WintoolsException("Choose a program that exists.");
                await App.Backend.Startup.AddAsync(name.Text.Trim() is { Length: > 0 } text ? text : Path.GetFileNameWithoutExtension(path), path, arguments.Text.Trim());
            }))
        {
            await ReloadAsync();
        }
    }
}

public sealed partial class StartupRow(StartupItem item, StartupPage page) : SwitchRow(item.IsEnabled)
{
    public string Name => item.Name;
    public string? Program => item.Program;
    public string Glyph => item.Kind switch { StartupKind.Task => "\uE823", StartupKind.Service => "\uE9F5", _ => "\uECAA" };
    public string MissingBadge => item.IsMissing ? "Program is missing" : "";
    public string MoreName => $"More for {Name}";

    public string Description => Format.Join("  ·  ", item.Company, item.Kind switch
    {
        StartupKind.Once => "Runs once at the next sign-in",
        StartupKind.Policy => "Set by a policy",
        StartupKind.Service => "Runs in the background, even before you sign in",
        StartupKind.Task when item.RunsAtBoot => "Runs when the PC starts",
        StartupKind.Task => "Runs when you sign in",
        StartupKind.StoreApp => "Store app",
        StartupKind.Folder => "From the Startup folder",
        _ => null,
    }, item is { Scope: Scope.Machine, Kind: StartupKind.Registry or StartupKind.Folder } ? "For all users" : null);

    protected override bool AllowsSwitching => item.CanToggle;

    public void More(object sender, RoutedEventArgs e) => page.ShowMore(item, (FrameworkElement)sender);

    protected override Task ApplyAsync(bool isOn) => App.Backend.Startup.SetEnabledAsync(item, isOn);

    protected override void Applied() => page.Reload();
}
