using System.Reflection;
using Velopack;
using Velopack.Sources;

namespace Wintools;

/// <summary>Finds and downloads new versions from the GitHub releases. Call it from the UI thread.</summary>
public sealed class Updater
{
    private const string Repository = "https://github.com/mcquenji/wintools";
    private static readonly TimeSpan CheckInterval = TimeSpan.FromHours(6);

    private readonly UpdateManager _manager;
    private readonly Action _quit;
    private VelopackAsset? _ready;
    private DateTimeOffset _lastCheck;
    private bool _busy;

    public Updater(Action quit)
    {
        _quit = quit;
        // The override lets a local package folder stand in for the releases, to test an update before publishing it.
        IUpdateSource source = Environment.GetEnvironmentVariable("WINTOOLS_UPDATES") is { Length: > 0 } folder
            ? new SimpleFileSource(new DirectoryInfo(folder))
            : new GithubSource(Repository, accessToken: null, prerelease: false);
        _manager = new UpdateManager(source);
        Status = _manager.IsInstalled ? "" : "This development build does not update itself";
    }

    public event Action? Changed;

    public static string Version => typeof(Updater).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion.Split('+')[0];

    public string Status { get; private set; }

    public bool CanCheck => _manager.IsInstalled && !_busy;

    public bool IsReady => _ready is not null;

    /// <summary>Checks when it is time to, or right away when asked to.</summary>
    public async Task CheckAsync(bool force = false)
    {
        if (!CanCheck || IsReady || (!force && DateTimeOffset.Now - _lastCheck < CheckInterval))
            return;

        _busy = true;
        _lastCheck = DateTimeOffset.Now;
        SetStatus("Checking for updates…");
        try
        {
            if (await _manager.CheckForUpdatesAsync() is not { } update)
            {
                SetStatus($"Up to date, checked at {DateTime.Now:t}");
                return;
            }

            var version = update.TargetFullRelease.Version;
            SetStatus($"Downloading version {version}…");
            await _manager.DownloadUpdatesAsync(update);
            _ready = update.TargetFullRelease;
            SetStatus($"Version {version} is ready and installs when Wintools restarts");
        }
        catch (Exception)
        {
            // Offline, a rate limit or a damaged download: all are worth another try at the next check.
            SetStatus("Could not check for updates");
        }
        finally
        {
            _busy = false;
            Changed?.Invoke();
        }
    }

    /// <summary>Quits, installs the downloaded version and starts again.</summary>
    public void Restart()
    {
        if (_ready is null)
            return;
        _manager.WaitExitThenApplyUpdates(_ready, silent: true, restart: true);
        _ready = null; // Closing the window would install it a second time.
        _quit();
    }

    /// <summary>Lets a downloaded version install itself after the window was closed.</summary>
    public void InstallOnExit()
    {
        if (_ready is not null)
            _manager.WaitExitThenApplyUpdates(_ready, silent: true, restart: false);
    }

    private void SetStatus(string status)
    {
        Status = status;
        Changed?.Invoke();
    }
}
