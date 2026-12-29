using System.Net;

namespace Wintools.Core.Network;

/// <param name="Remote">Null for a port that waits for others to connect.</param>
public sealed record Endpoint(bool IsTcp, IPAddress Address, int Port, IPAddress? Remote, int RemotePort, int ProcessId)
{
    public string ProcessName { get; init; } = "";
    public string? Program { get; init; }

    /// <summary>The name that led to the remote address, such as github.com.</summary>
    public string? RemoteName { get; init; }

    public bool IsListening => Remote is null;

    /// <summary>Only programs on this PC can connect to it.</summary>
    public bool IsLocalOnly => IPAddress.IsLoopback(Address);
}

public sealed record AdapterInfo(Guid Id, string Name, string Description, AdapterKind Kind, bool IsConnected)
{
    public IReadOnlyList<IPAddress> Addresses { get; init; } = [];
    public IReadOnlyList<IPAddress> Gateways { get; init; } = [];
    public IReadOnlyList<IPAddress> DnsServers { get; init; } = [];

    /// <summary>The DNS servers were set by hand instead of coming from the network.</summary>
    public bool HasOwnDns { get; init; }
    public long BitsPerSecond { get; init; }
    public string HardwareAddress { get; init; } = "";
}

public enum AdapterKind { Ethernet, WiFi, Vpn, Mobile, Other }

/// <summary>Bytes an app has transferred since the measuring began.</summary>
public sealed record AppUsage(int ProcessId, string ProcessName, string? Program, long Received, long Sent);

public sealed record Traffic(long Received, long Sent);

public sealed record DnsProvider(string Id, string Name, string Description, string[] Servers)
{
    public static IReadOnlyList<DnsProvider> All { get; } =
    [
        new("automatic", "Automatic", "Use what the network suggests, usually your router", []),
        new("cloudflare", "Cloudflare", "Fast, with a focus on privacy", ["1.1.1.1", "1.0.0.1", "2606:4700:4700::1111", "2606:4700:4700::1001"]),
        new("quad9", "Quad9", "Blocks known harmful websites", ["9.9.9.9", "149.112.112.112", "2620:fe::fe", "2620:fe::9"]),
        new("google", "Google", "Fast and widely used", ["8.8.8.8", "8.8.4.4", "2001:4860:4860::8888", "2001:4860:4860::8844"]),
        new("adguard", "AdGuard", "Blocks ads and trackers", ["94.140.14.14", "94.140.15.15", "2a10:50c0::ad1:ff", "2a10:50c0::ad2:ff"]),
    ];

    public static DnsProvider? Match(AdapterInfo adapter)
    {
        if (!adapter.HasOwnDns)
            return All[0];
        var servers = adapter.DnsServers.Where(a => !a.IsIPv6SiteLocal).ToList();
        return All.Skip(1).FirstOrDefault(p => servers.Count > 0 && p.Servers.Select(IPAddress.Parse) is var own && own.Any(servers.Contains)
            && servers.Where(s => s.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork).All(own.Contains));
    }
}

/// <param name="Milliseconds">How long the answer took. Null when there was none.</param>
public sealed record ConnectionTest(string Name, string Target, long? Milliseconds, string? Problem);

public interface INetwork
{
    Task<IReadOnlyList<Endpoint>> GetEndpointsAsync();
    Task<IReadOnlyList<AdapterInfo>> GetAdaptersAsync();

    /// <summary>What all adapters together have transferred since the PC started.</summary>
    Traffic GetTraffic();

    /// <summary>Whether usage per app can be measured without asking for permission.</summary>
    bool CanMeasureApps { get; }

    /// <summary>Usage since the first call.</summary>
    Task<IReadOnlyList<AppUsage>> GetUsageAsync();

    Task EndProcessAsync(int id, string name);
    Task SetDnsAsync(Guid adapter, IReadOnlyList<string> servers);
    Task ClearDnsCacheAsync();
    IAsyncEnumerable<ConnectionTest> TestAsync();
}
