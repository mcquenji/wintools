using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Wintools.Controls;
using Wintools.Core.Services;

namespace Wintools.Pages;

public sealed partial class ServicesPage : ToolPage
{
    private IReadOnlyList<ServiceItem> _services = [];

    public ServicesPage() => InitializeComponent();

    protected override ToolView View => Tool;

    protected override async Task LoadAsync() => _services = await App.Backend.Services.LoadAsync();

    protected override void SetFilter(string text)
    {
        FilterBox.Text = text;
        ShowBox.SelectedIndex = 2;
    }

    protected override void Show()
    {
        var rows = _services
            .Where(s => ShowBox.SelectedIndex switch { 1 => s.IsRunning, 2 => true, _ => !s.IsPartOfWindows })
            .Where(s => Matches(FilterBox.Text, s.DisplayName, s.Name, s.Description, s.Company))
            .Select(s => new ServiceRow(s, this)).ToList();
        Rows.ItemsSource = rows;
        if (rows.Count > 0)
            Tool.ShowContent();
        else
            Tool.ShowEmpty("", "No services found", "Try another word, or show all services.");
    }

    private void Filter_Changed(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args) => Refresh();

    private void Show_Changed(object sender, SelectionChangedEventArgs e) => Refresh();

    internal Task<bool> ApplyAsync(Func<Task> change, string success) => ChangeAsync(change, success);

    internal void ShowMore(ServiceItem service, ServiceRow row, FrameworkElement owner) => Popups.ShowMenu(owner,
        service.IsRunning
            ? new("", "Stop", () => _ = row.RunAsync(ServiceAction.Stop)) { IsEnabled = service.CanStop && !service.IsEssential }
            : new("", "Start", () => _ = row.RunAsync(ServiceAction.Start)) { IsEnabled = service.Start != ServiceStart.Disabled },
        new("", "Restart", () => _ = row.RunAsync(ServiceAction.Restart)) { IsEnabled = service.CanStop && !service.IsEssential },
        null,
        new("", "Open file location", () => OpenFolderOf(service.Program!)) { IsEnabled = File.Exists(service.Program) },
        new("", "Copy service name", () => Copy(service.Name, "Service name")));
}

public sealed partial class ServiceRow(ServiceItem service, ServicesPage page) : Observable
{
    private int _start = (int)service.Start;
    private bool _isBusy;

    public string Name => service.DisplayName;
    public string? Program => service.IsPartOfWindows ? null : service.Program;
    public string Glyph => "";
    public string RunningBadge => service.IsRunning ? "Running" : "";
    public string MissingBadge => service.IsMissing ? "Program is missing" : "";
    public string Description => service.Description ?? service.Company ?? service.Name;
    public string StartName => $"When {Name} starts";
    public string? StartHint => service.IsEssential ? "Windows needs this service" : null;
    public string MoreName => $"Start, stop and more for {Name}";
    public bool IsBusy { get => _isBusy; private set { if (Set(ref _isBusy, value)) Changed(nameof(CanChange)); } }
    public bool CanChange => !IsBusy && !service.IsEssential;

    public int Start
    {
        get => _start;
        set
        {
            if (value != _start && value >= 0 && !IsBusy)
                _ = SetStartAsync(value);
        }
    }

    public void More(object sender, RoutedEventArgs e) => page.ShowMore(service, this, (FrameworkElement)sender);

    public async Task RunAsync(ServiceAction action)
    {
        if (action != ServiceAction.Start && await App.Backend.Services.GetDependentsAsync(service.Name) is { Count: > 0 } others
            && !await Popups.ConfirmAsync($"Stop {Name}?", $"These services need it and stop too: {string.Join(", ", others)}.", action == ServiceAction.Stop ? "Stop" : "Restart"))
        {
            return;
        }
        IsBusy = true;
        await page.ApplyAsync(() => App.Backend.Services.RunAsync(service.Name, action), $"{Name} {(action == ServiceAction.Stop ? "stopped" : action == ServiceAction.Start ? "started" : "restarted")}");
        IsBusy = false;
    }

    private async Task SetStartAsync(int value)
    {
        var before = _start;
        _start = value;
        IsBusy = true;
        if (!await ToolPage.TryAsync(() => App.Backend.Services.SetStartAsync(service.Name, (ServiceStart)value)))
        {
            _start = before;
            Changed(nameof(Start));
        }
        IsBusy = false;
    }
}
