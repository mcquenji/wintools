using System.ComponentModel;
using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using Windows.ApplicationModel.DataTransfer;
using Wintools.Controls;
using Wintools.Core;

namespace Wintools;

/// <summary>What a page does with its data: load it, show the matching part of it, and carry out changes.</summary>
public abstract partial class ToolPage : Page
{
    private int _version;
    private bool _isLoaded;

    protected abstract ToolView View { get; }

    /// <summary>Fetches the data. Runs again after changes, while the old content stays visible.</summary>
    protected abstract Task LoadAsync();

    /// <summary>Puts the loaded data on the screen, as far as it matches the filters.</summary>
    protected abstract void Show();

    /// <summary>Takes over the text of a search that led here.</summary>
    protected virtual void SetFilter(string text)
    {
    }

    /// <summary>Opens something for a screenshot.</summary>
    protected virtual void OpenForTest(string what)
    {
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        View.Retry += () => _ = ReloadAsync();
        if (e.Parameter is string { Length: > 0 } filter)
            SetFilter(filter);
        _ = ReloadAsync();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        _version++;
    }

    protected async Task ReloadAsync()
    {
        var version = ++_version;
        if (!_isLoaded)
            View.ShowLoading();
        try
        {
            await LoadAsync();
            if (version != _version)
                return; // The page was left or is loading again.
            var isFirst = !_isLoaded;
            _isLoaded = true;
            Show();
            if (isFirst && DevOptions.Open is { } open)
            {
                await Task.Delay(500); // Dialogs need a window that is already there.
                OpenForTest(open);
            }
        }
        catch (Exception error) when (version == _version)
        {
            Log.Write(error);
            _isLoaded = false;
            View.ShowError(error);
        }
        DevOptions.Ready(GetType().Name);
    }

    protected void Refresh()
    {
        if (_isLoaded)
            Show();
    }

    /// <summary>Carries out a change, says so when it fails, and shows the state after it.</summary>
    protected async Task<bool> ChangeAsync(Func<Task> change, string? success = null)
    {
        var worked = await TryAsync(change, success);
        await ReloadAsync();
        return worked;
    }

    public static async Task<bool> TryAsync(Func<Task> change, string? success = null)
    {
        try
        {
            await change();
            if (success is not null)
                App.Window.ShowMessage(success);
            return true;
        }
        catch (Exception error)
        {
            if (error is not PermissionDeclinedException)
                Log.Write(error);
            App.Window.ShowMessage(Errors.Describe(error), error is PermissionDeclinedException ? InfoBarSeverity.Informational : InfoBarSeverity.Error);
            return false;
        }
    }

    protected static void Copy(string text, string what)
    {
        var data = new DataPackage();
        data.SetText(text);
        Clipboard.SetContent(data);
        App.Window.ShowMessage($"{what} copied");
    }

    protected static bool Matches(string filter, params string?[] texts) =>
        filter.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(word => texts.Any(t => t?.Contains(word, StringComparison.CurrentCultureIgnoreCase) == true));

    protected static void OpenFolderOf(string file)
    {
        using var _ = System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{file}\"");
    }
}

public abstract class Observable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected void Changed([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
            return false;
        field = value;
        Changed(name);
        return true;
    }
}

/// <summary>A row with a switch. The switch goes back when the change does not work.</summary>
public abstract class SwitchRow(bool isOn) : Observable
{
    private bool _isOn = isOn;
    private bool _isIdle = true;

    public bool IsOn
    {
        get => _isOn;
        set
        {
            if (value != _isOn && _isIdle)
                _ = SwitchAsync(value);
        }
    }

    /// <summary>False while a change is being made.</summary>
    public bool IsIdle { get => _isIdle; private set { if (Set(ref _isIdle, value)) Changed(nameof(CanSwitch)); } }

    public bool CanSwitch => IsIdle && AllowsSwitching;

    protected virtual bool AllowsSwitching => true;

    protected abstract Task ApplyAsync(bool isOn);

    /// <summary>Called after a change that worked.</summary>
    protected virtual void Applied()
    {
    }

    private async Task SwitchAsync(bool value)
    {
        _isOn = value;
        IsIdle = false;
        var worked = await ToolPage.TryAsync(() => ApplyAsync(value));
        IsIdle = true;
        if (!worked)
            _isOn = !value;
        Changed(nameof(IsOn));
        if (worked)
            Applied();
    }
}

/// <summary>The name of a group between rows.</summary>
public sealed record GroupHeader(string Text);

/// <summary>Picks the template for a row or a group name.</summary>
public sealed partial class RowTemplates : DataTemplateSelector
{
    public DataTemplate? Row { get; set; }
    public DataTemplate? Header { get; set; }

    protected override DataTemplate? SelectTemplateCore(object item) => item is GroupHeader ? Header : Row;

    protected override DataTemplate? SelectTemplateCore(object item, DependencyObject container) => SelectTemplateCore(item);
}
