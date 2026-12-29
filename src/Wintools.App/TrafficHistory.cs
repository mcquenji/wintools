using Microsoft.UI.Dispatching;
using Wintools.Core.Network;

namespace Wintools;

/// <param name="Received">Bytes per second.</param>
/// <param name="Sent">Bytes per second.</param>
public readonly record struct TrafficSample(DateTime Time, double Received, double Sent);

/// <summary>The speed of the network over the last two minutes. Starts when someone first looks at it.</summary>
public sealed class TrafficHistory(INetwork network)
{
    public const int Length = 120;

    private readonly List<TrafficSample> _samples = [];
    private DispatcherQueueTimer? _timer;
    private (DateTime Time, Traffic Traffic)? _last;
    private bool _isReading;

    public event Action? Changed;

    public IReadOnlyList<TrafficSample> Samples => _samples;

    /// <summary>What was transferred since the measuring began.</summary>
    public Traffic Total { get; private set; } = new(0, 0);

    public DateTime Since { get; private set; }

    public void Start()
    {
        if (_timer is not null)
            return;
        Since = DateTime.Now;
        _timer = DispatcherQueue.GetForCurrentThread().CreateTimer();
        _timer.Interval = TimeSpan.FromSeconds(1);
        _timer.Tick += (_, _) => _ = ReadAsync();
        _timer.Start();
        _ = ReadAsync();
    }

    private async Task ReadAsync()
    {
        if (_isReading)
            return;
        _isReading = true;
        try
        {
            var traffic = await Task.Run(network.GetTraffic);
            var now = DateTime.Now;
            if (_last is { } last)
            {
                var seconds = (now - last.Time).TotalSeconds;
                // An adapter that disconnects takes its count with it, which must not look like negative traffic.
                var received = Math.Max(0, traffic.Received - last.Traffic.Received);
                var sent = Math.Max(0, traffic.Sent - last.Traffic.Sent);
                Total = new Traffic(Total.Received + received, Total.Sent + sent);
                _samples.Add(new TrafficSample(now, received / seconds, sent / seconds));
                if (_samples.Count > Length)
                    _samples.RemoveAt(0);
                Changed?.Invoke();
            }
            _last = (now, traffic);
        }
        catch (Exception e)
        {
            Log.Write(e);
        }
        finally
        {
            _isReading = false;
        }
    }
}
