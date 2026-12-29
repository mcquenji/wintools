using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Wintools.Controls;
using Wintools.Core;
using Wintools.Core.Variables;

namespace Wintools.Pages;

public sealed partial class VariablesPage : ToolPage
{
    private IReadOnlyList<Variable> _variables = [];

    public VariablesPage() => InitializeComponent();

    protected override ToolView View => Tool;

    private static VariableService Service => App.Backend.Variables;

    protected override async Task LoadAsync() => _variables = await Service.LoadAsync();

    protected override void SetFilter(string text) => FilterBox.Text = text;

    protected override void OpenForTest(string what)
    {
        if (what == "add")
            _ = EditAsync(null);
        else if (_variables.FirstOrDefault(v => v.Name == what) is { } variable)
            _ = EditAsync(variable);
    }

    protected override void Show()
    {
        var shown = _variables
            .Where(v => ScopeBox.SelectedIndex switch { 1 => v.Scope == Scope.User, 2 => v.Scope == Scope.Machine, 3 => !v.IsEnabled || Service.CountDisabledEntries(v) > 0, _ => true })
            .Where(v => Matches(FilterBox.Text, v.Name, v.IsSecret ? null : v.Value))
            .Select(v => new VariableRow(v, Service.CountDisabledEntries(v), this)).ToList();
        Rows.ItemsSource = shown;
        if (shown.Count > 0)
            Tool.ShowContent();
        else if (FilterBox.Text.Length == 0 && ScopeBox.SelectedIndex == 3)
            Tool.ShowEmpty("", "Nothing is turned off", "Variables and folders you turn off stay here until you turn them on again.");
        else
            Tool.ShowEmpty("", "No variables found", "Try another word, or show all variables.");
    }

    private void Filter_Changed(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args) => Refresh();

    private void Scope_Changed(object sender, SelectionChangedEventArgs e) => Refresh();

    private void Add_Click(object sender, RoutedEventArgs e) => _ = EditAsync(null);

    internal async Task EditAsync(Variable? variable)
    {
        var editor = new VariableEditor(variable, variable is null ? null : Service.GetEntries(variable), _variables);
        if (await Popups.ShowFormAsync(variable is null ? "Add variable" : $"Edit {variable.Name}", editor, variable is null ? "Add" : "Save", () => editor.SaveAsync(Service)))
            await ReloadAsync();
    }

    internal async Task SwitchAsync(Variable variable, bool isOn)
    {
        if (!isOn)
        {
            await Service.TurnOffAsync(variable);
        }
        else if (await Service.TurnOnAsync(variable) is not null)
        {
            App.Window.ShowMessage($"{variable.Name} has this value now. The one before is turned off.");
        }
    }

    internal void Reload() => _ = ReloadAsync();

    internal async Task DeleteAsync(Variable variable)
    {
        var dialog = Popups.CreateDialog($"Delete {variable.Name}?",
            new TextBlock
            {
                Text = variable.IsEnabled ? "This cannot be undone. If you might need it again, turn it off instead: Wintools keeps the value for you." : "This cannot be undone.",
                TextWrapping = TextWrapping.Wrap,
            }, "Delete");
        if (variable.IsEnabled)
            dialog.SecondaryButtonText = "Turn off";
        switch (await dialog.ShowAsync())
        {
            case ContentDialogResult.Primary:
                await ChangeAsync(() => Service.DeleteAsync(variable), $"{variable.Name} deleted");
                break;
            case ContentDialogResult.Secondary:
                await ChangeAsync(() => Service.TurnOffAsync(variable), $"{variable.Name} turned off");
                break;
        }
    }

    internal void ShowMore(Variable variable, FrameworkElement owner) => Popups.ShowMenu(owner,
        new("", "Copy value", () => Copy(variable.Value, "Value")),
        new("", "Copy name", () => Copy(variable.Name, "Name")),
        null,
        new("", "Delete…", () => _ = DeleteAsync(variable)) { IsEnabled = !variable.IsEssential || !variable.IsEnabled });
}

public sealed partial class VariableRow : SwitchRow
{
    private readonly Variable _variable;
    private readonly VariablesPage _page;
    private bool _isRevealed;

    public VariableRow(Variable variable, int entriesOff, VariablesPage page) : base(variable.IsEnabled)
    {
        _variable = variable;
        _page = page;
        OffBadge = entriesOff switch { 0 => "", 1 => "1 entry off", _ => $"{entriesOff} entries off" };
        if (variable.IsList)
            _ = CountMissingAsync();
    }

    public string Name => _variable.Name;
    public string ScopeBadge => _variable.Scope == Scope.Machine ? "All users" : "";
    public string OffBadge { get; }
    public string MissingBadge { get; private set; } = "";
    public bool IsSecret => _variable.IsSecret;
    public string ShownValue => IsSecret && !_isRevealed ? "••••••••••••" : _variable.IsList ? string.Join("  ·  ", EntryList.Split(_variable.Value)) : _variable.Value;
    public string EditName => $"Edit {Name}";
    public string MoreName => $"More for {Name}";
    public string SecretName => $"Show or hide the value of {Name}";
    public string SwitchHint => _variable.IsEssential ? "Windows needs this variable" : IsOn ? "Turn off and keep for later" : "Turn on";

    protected override bool AllowsSwitching => !_variable.IsEssential || !_variable.IsEnabled;

    public void ToggleSecret()
    {
        _isRevealed = !_isRevealed;
        Changed(nameof(ShownValue));
    }

    public void Edit() => _ = _page.EditAsync(_variable);

    public void More(object sender, RoutedEventArgs e) => _page.ShowMore(_variable, (FrameworkElement)sender);

    protected override Task ApplyAsync(bool isOn) => _page.SwitchAsync(_variable, isOn);

    protected override void Applied() => _page.Reload();

    private async Task CountMissingAsync()
    {
        var missing = await Task.Run(() => EntryList.Split(_variable.Value).Count(EntryList.IsMissing));
        if (missing == 0)
            return;
        MissingBadge = missing == 1 ? "1 folder is missing" : $"{missing} folders are missing";
        Changed(nameof(MissingBadge));
    }
}
