using System.Collections.ObjectModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Wintools.Core;
using Wintools.Core.Variables;

namespace Wintools.Pages;

/// <summary>The form for a variable. A list such as Path gets a line for each entry instead of one long text.</summary>
public sealed partial class VariableEditor : StackPanel
{
    private readonly Variable? _original;
    private readonly IReadOnlyList<Variable> _all;
    private readonly ObservableCollection<EntryRow> _entries = [];

    public VariableEditor(Variable? original, IReadOnlyList<ListEntry>? entries, IReadOnlyList<Variable> all)
    {
        InitializeComponent();
        _original = original;
        _all = all;
        NameBox.Text = original?.Name ?? "";
        ValueBox.Text = original?.Value ?? "";
        ScopeButtons.SelectedIndex = original?.Scope == Scope.Machine ? 1 : 0;
        ScopeButtons.SelectionChanged += (_, _) => CheckExisting();

        if (original is { IsEssential: true })
        {
            NameBox.IsEnabled = false;
            ScopeButtons.Visibility = Visibility.Collapsed;
        }
        if (IsList)
        {
            ValueBox.Visibility = Visibility.Collapsed;
            ListPanel.Visibility = Visibility.Visible;
            // Entries belong to the variable they are in, so a list keeps its name and place.
            NameBox.Visibility = Visibility.Collapsed;
            ScopeButtons.Visibility = Visibility.Collapsed;
            foreach (var entry in entries!)
                _entries.Add(new EntryRow(entry.Text, entry.IsEnabled, this));
            EntryRows.ItemsSource = _entries;
        }
    }

    private bool IsList => _original is { IsList: true, IsEnabled: true };

    public Task SaveAsync(VariableService service) => IsList
        ? service.SaveEntriesAsync(_original!, [.. _entries.Where(e => e.Text.Trim().Length > 0).Select(e => new ListEntry(e.Text.Trim(), e.IsOn))])
        : service.SaveAsync(_original, ScopeButtons.SelectedIndex == 1 ? Scope.Machine : Scope.User, NameBox.Text, ValueBox.Text);

    internal void ShowMore(EntryRow row, FrameworkElement owner)
    {
        var at = _entries.IndexOf(row);
        Popups.ShowMenu(owner,
            new("", "Move up", () => _entries.Move(at, at - 1)) { IsEnabled = at > 0 },
            new("", "Move down", () => _entries.Move(at, at + 1)) { IsEnabled = at < _entries.Count - 1 },
            new("", "Move to the top", () => _entries.Move(at, 0)) { IsEnabled = at > 0 },
            null,
            new("", "Remove", () => _entries.Remove(row)));
    }

    internal void MissingChanged()
    {
        if (_entries.Any(e => e is { IsMissing: true, IsOn: true }))
            CleanButton.Visibility = Visibility.Visible;
    }

    private void Name_Changed(object sender, TextChangedEventArgs e) => CheckExisting();

    private void CheckExisting()
    {
        var scope = ScopeButtons.SelectedIndex == 1 ? Scope.Machine : Scope.User;
        var other = _all.FirstOrDefault(v => v.IsEnabled && v != _original && v.Scope == scope && v.Name.Equals(NameBox.Text.Trim(), StringComparison.OrdinalIgnoreCase));
        ExistsBar.Message = $"{other?.Name} already exists. Its current value will be turned off, so you can switch back at any time.";
        ExistsBar.Visibility = Format.VisibleIf(other is not null && _original is not { IsEnabled: false });
    }

    private async void AddFolder_Click(object sender, RoutedEventArgs e)
    {
        if (await Pick.FolderAsync() is not { } folder)
            return;
        _entries.Add(new EntryRow(folder, true, this));
    }

    private void AddEntry_Click(object sender, RoutedEventArgs e) => _entries.Add(new EntryRow("", true, this));

    private void Clean_Click(object sender, RoutedEventArgs e)
    {
        foreach (var entry in _entries.Where(entry => entry.IsMissing))
            entry.IsOn = false;
        CleanButton.Visibility = Visibility.Collapsed;
    }
}

public sealed partial class EntryRow : Observable
{
    private readonly VariableEditor _editor;
    private string _text;
    private bool _isOn;
    private bool _isMissing;

    public EntryRow(string text, bool isOn, VariableEditor editor)
    {
        (_text, _isOn, _editor) = (text, isOn, editor);
        _ = CheckAsync();
    }

    public string Text
    {
        get => _text;
        set
        {
            if (Set(ref _text, value))
                _ = CheckAsync();
        }
    }

    public bool IsOn { get => _isOn; set => Set(ref _isOn, value); }

    public bool IsMissing { get => _isMissing; private set => Set(ref _isMissing, value); }

    public void More(object sender, RoutedEventArgs e) => _editor.ShowMore(this, (FrameworkElement)sender);

    private async Task CheckAsync()
    {
        var text = Text;
        var isMissing = await Task.Run(() => EntryList.IsMissing(text));
        if (text != Text)
            return;
        IsMissing = isMissing;
        _editor.MissingChanged();
    }
}

/// <summary>The file and folder dialogs of Windows.</summary>
internal static class Pick
{
    public static async Task<string?> FolderAsync()
    {
        var picker = new Microsoft.Windows.Storage.Pickers.FolderPicker(App.Window.AppWindow.Id);
        return (await picker.PickSingleFolderAsync())?.Path;
    }

    public static async Task<string?> ProgramAsync()
    {
        var picker = new Microsoft.Windows.Storage.Pickers.FileOpenPicker(App.Window.AppWindow.Id) { FileTypeFilter = { ".exe", ".bat", ".cmd", ".lnk" } };
        return (await picker.PickSingleFileAsync())?.Path;
    }
}
