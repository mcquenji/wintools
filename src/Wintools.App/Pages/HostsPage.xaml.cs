using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Wintools.Controls;
using Wintools.Core.Hosts;

namespace Wintools.Pages;

public sealed partial class HostsPage : ToolPage
{
    private string _text = "";

    public HostsPage() => InitializeComponent();

    protected override ToolView View => Tool;

    protected override async Task LoadAsync() => _text = await App.Backend.Hosts.ReadAsync();

    protected override void SetFilter(string text) => FilterBox.Text = text;

    protected override void OpenForTest(string what)
    {
        if (what == "add")
            _ = EditAsync(null);
    }

    protected override void Show()
    {
        var entries = HostsFile.Parse(_text).Entries;
        var rows = entries.Where(e => Matches(FilterBox.Text, e.Names, e.Address, e.Comment)).Select(e => new HostRow(e, this)).ToList();
        Rows.ItemsSource = rows;
        if (rows.Count > 0)
            Tool.ShowContent();
        else if (entries.Count == 0)
            Tool.ShowEmpty("", "No entries", "All names lead to where the internet says. Most people never need to change that.");
        else
            Tool.ShowEmpty("", "No entry found", "Try another word.");
    }

    private void Filter_Changed(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args) => Refresh();

    private void Add_Click(object sender, RoutedEventArgs e) => _ = EditAsync(null);

    /// <summary>Entries are found by their line, so this works on the text they were read from.</summary>
    internal Task ChangeFileAsync(Action<HostsFile> change)
    {
        var file = HostsFile.Parse(_text);
        change(file);
        return App.Backend.Hosts.WriteAsync(_text, file.Text);
    }

    internal void Reload() => _ = ReloadAsync();

    internal async Task EditAsync(HostEntry? entry)
    {
        var names = new TextBox { Header = "Name", PlaceholderText = "myapp.test", Text = entry?.Names ?? "", IsSpellCheckEnabled = false };
        var address = new TextBox { Header = "Leads to this IP address", PlaceholderText = "127.0.0.1", Text = entry?.Address ?? "127.0.0.1", IsSpellCheckEnabled = false };
        var comment = new TextBox { Header = "Note (optional)", Text = entry?.Comment ?? "" };
        var form = new StackPanel
        {
            Spacing = 16,
            Width = 440,
            Children =
            {
                names, address,
                new TextBlock
                {
                    Text = "127.0.0.1 is this PC. Use 0.0.0.0 to block a name.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, -8, 0, 0),
                    Style = (Style)Application.Current.Resources["SecondaryTextStyle"],
                },
                comment,
            },
        };
        if (await Popups.ShowFormAsync(entry is null ? "Add entry" : "Edit entry", form, entry is null ? "Add" : "Save", () => ChangeFileAsync(file =>
            {
                if (entry is null)
                    file.Add(address.Text, names.Text, comment.Text);
                else
                    file.Update(entry, address.Text, names.Text, comment.Text);
            })))
        {
            await ReloadAsync();
        }
    }

    internal async Task DeleteAsync(HostEntry entry)
    {
        if (await Popups.ConfirmAsync($"Delete {entry.Names}?", "This cannot be undone. To keep the entry for later, turn it off instead.", "Delete"))
            await ChangeAsync(() => ChangeFileAsync(file => file.Remove(entry)), "Entry deleted");
    }
}

public sealed partial class HostRow(HostEntry entry, HostsPage page) : SwitchRow(entry.IsEnabled)
{
    public string Name => entry.Names;
    public string Description => Format.Join("  ·  ", $"leads to {entry.Address}", entry.Comment);
    public string EditName => $"Edit {Name}";
    public string DeleteName => $"Delete {Name}";

    public void Edit() => _ = page.EditAsync(entry);

    public void Delete() => _ = page.DeleteAsync(entry);

    protected override Task ApplyAsync(bool isOn) => page.ChangeFileAsync(file => file.SetEnabled(entry, isOn));

    protected override void Applied() => page.Reload();
}
