using System.Collections.ObjectModel;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Navigation;
using Wintools.Controls;
using Wintools.Core;
using Wintools.Core.Network;

namespace Wintools.Pages;

public sealed partial class UsagePage : ToolPage
{
    private const int MostApps = 30;

    // Stays on once allowed, so that going to another page and back does not start over.
    private static bool _isMeasuring;
    private static DateTime _since;

    private readonly ObservableCollection<UsageRow> _rows = [];
    private readonly DispatcherQueueTimer _timer;
    private Dictionary<string, (long Received, long Sent)> _last = [];
    private DateTime _lastTime;
    private bool _isReading;

    public UsagePage()
    {
        InitializeComponent();
        Rows.ItemsSource = _rows;
        _timer = DispatcherQueue.CreateTimer();
        _timer.Interval = TimeSpan.FromSeconds(2);
        _timer.Tick += (_, _) => _ = ReadAppsAsync();
    }

    protected override ToolView View => Tool;

    protected override Task LoadAsync()
    {
        App.Traffic.Start();
        return Task.CompletedTask;
    }

    protected override void Show()
    {
        Tool.ShowContent();
        ShowTraffic();
        if (_isMeasuring || App.Backend.Network.CanMeasureApps)
            _ = StartAsync();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        App.Traffic.Changed += ShowTraffic;
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        App.Traffic.Changed -= ShowTraffic;
        _timer.Stop();
    }

    private void ShowTraffic()
    {
        var traffic = App.Traffic;
        Chart.Show(traffic.Samples);
        if (traffic.Samples.Count == 0)
            return;
        ReceivedNow.Text = Format.Speed(traffic.Samples[^1].Received);
        SentNow.Text = Format.Speed(traffic.Samples[^1].Sent);
        ReceivedTotal.Text = $"{Format.Bytes(traffic.Total.Received)} since {traffic.Since:t}";
        SentTotal.Text = $"{Format.Bytes(traffic.Total.Sent)} since {traffic.Since:t}";
    }

    private async void Measure_Click(object sender, RoutedEventArgs e)
    {
        MeasureButton.IsEnabled = false;
        await StartAsync();
        MeasureButton.IsEnabled = true;
    }

    private async Task StartAsync()
    {
        if (!await TryAsync(ReadAppsOnceAsync))
        {
            ShowStopped();
            return;
        }
        if (!_isMeasuring)
            _since = DateTime.Now;
        _isMeasuring = true;
        PermissionCard.Visibility = Visibility.Collapsed;
        AppsHeader.Text = $"Apps · since {_since:t}";
        _timer.Start();
    }

    private void ShowStopped()
    {
        _timer.Stop();
        _isMeasuring = false;
        _rows.Clear();
        AppsHeader.Text = "Apps";
        WaitingText.Visibility = Visibility.Collapsed;
        PermissionCard.Visibility = Visibility.Visible;
    }

    private async Task ReadAppsAsync()
    {
        if (_isReading)
            return;
        _isReading = true;
        try
        {
            await ReadAppsOnceAsync();
        }
        catch (Exception e)
        {
            ShowStopped();
            App.Window.ShowMessage(Errors.Describe(e), Microsoft.UI.Xaml.Controls.InfoBarSeverity.Warning);
        }
        finally
        {
            _isReading = false;
        }
    }

    private async Task ReadAppsOnceAsync()
    {
        var now = DateTime.UtcNow;
        var usage = await App.Backend.Network.GetUsageAsync();
        // Browsers and others run as many processes. For the user that is one app.
        var apps = usage.GroupBy(u => u.Program ?? u.ProcessName, StringComparer.OrdinalIgnoreCase)
            .Select(g => (Key: g.Key, First: g.First(), Received: g.Sum(u => u.Received), Sent: g.Sum(u => u.Sent))).ToList();

        var seconds = (now - _lastTime).TotalSeconds;
        var isFirst = _last.Count == 0;
        foreach (var app in apps)
        {
            var row = _rows.FirstOrDefault(r => r.Key == app.Key);
            if (row is null && _rows.Count < MostApps * 2)
                _rows.Add(row = new UsageRow(app.Key, app.First));
            var before = _last.GetValueOrDefault(app.Key);
            row?.Update(app.Received, app.Sent, isFirst ? 0 : (app.Received - before.Received) / seconds, isFirst ? 0 : (app.Sent - before.Sent) / seconds);
        }
        _last = apps.ToDictionary(a => a.Key, a => (a.Received, a.Sent));
        _lastTime = now;
        WaitingText.Visibility = Format.VisibleIf(_rows.Count == 0);

        // Moving only what is out of place keeps the list calm. The total decides, since the speed changes all the time.
        var order = _rows.OrderByDescending(r => r.TotalBytes).ToList();
        for (var i = 0; i < order.Count; i++)
        {
            if (_rows[i] != order[i])
                _rows.Move(_rows.IndexOf(order[i]), i);
        }
    }
}

public sealed partial class UsageRow(string key, AppUsage usage) : Observable
{
    private string _total = "", _received = "", _sent = "";

    public string Key => key;
    public string Name { get; } = usage.ProcessName.Equals("svchost", StringComparison.OrdinalIgnoreCase) ? "Windows services" : ProgramInfo.For(usage.Program).Name ?? usage.ProcessName;
    public string? Program => usage.Program;
    public string Glyph => "";
    public long TotalBytes { get; private set; }
    public string Total { get => _total; private set => Set(ref _total, value); }
    public string Received { get => _received; private set => Set(ref _received, value); }
    public string Sent { get => _sent; private set => Set(ref _sent, value); }

    public void Update(long received, long sent, double receivedPerSecond, double sentPerSecond)
    {
        TotalBytes = received + sent;
        Total = $"{Format.Bytes(received)} down, {Format.Bytes(sent)} up";
        Received = Format.Speed(receivedPerSecond);
        Sent = Format.Speed(sentPerSecond);
    }
}
