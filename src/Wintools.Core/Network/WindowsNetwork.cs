using System.ComponentModel;
using System.Diagnostics;
using System.Management;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.NetworkManagement.IpHelper;
using Wintools.Core.Admin;

namespace Wintools.Core.Network;

public sealed class WindowsNetwork(IAdmin admin) : INetwork
{
    private bool _measuring;

    public bool CanMeasureApps => admin.IsReady;

    public Task<IReadOnlyList<Endpoint>> GetEndpointsAsync() => Task.Run<IReadOnlyList<Endpoint>>(() =>
    {
        var names = ReadDnsCache();
        var programs = new Dictionary<int, (string Name, string? Path)>();
        return [.. EndpointTable.Read().Select(endpoint =>
        {
            if (!programs.TryGetValue(endpoint.ProcessId, out var program))
                programs[endpoint.ProcessId] = program = Processes.Describe(endpoint.ProcessId);
            return endpoint with
            {
                ProcessName = program.Name,
                Program = program.Path,
                RemoteName = endpoint.Remote is not null && names.TryGetValue(endpoint.Remote.ToString(), out var name) ? name : null,
            };
        })];
    });

    public Task<IReadOnlyList<AdapterInfo>> GetAdaptersAsync() => Task.Run<IReadOnlyList<AdapterInfo>>(() =>
        [.. NetworkInterface.GetAllNetworkInterfaces()
            .Where(a => a.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) || IsVpn(a))
            // Helpers Windows creates for hotspots and Wi-Fi Direct.
            .Where(a => !(a.Description.Contains("Wi-Fi Direct Virtual") || a.Description.StartsWith("WAN Miniport") || a.Description.Contains("Kernel Debug")))
            .Select(Read)
            .OrderByDescending(a => a.IsConnected).ThenByDescending(a => a.Gateways.Count > 0).ThenBy(a => a.Name)]);

    public Traffic GetTraffic()
    {
        long received = 0, sent = 0;
        foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
        {
            // Traffic through a VPN or a virtual switch passes a real adapter as well and would count twice.
            if (adapter.OperationalStatus != OperationalStatus.Up || Kind(adapter) is AdapterKind.Vpn or AdapterKind.Other || IsVirtual(adapter))
                continue;
            var statistics = adapter.GetIPStatistics();
            received += statistics.BytesReceived;
            sent += statistics.BytesSent;
        }
        return new Traffic(received, sent);
    }

    public async Task<IReadOnlyList<AppUsage>> GetUsageAsync()
    {
        if (_measuring && !admin.IsReady)
        {
            // The measuring part was closed. Do not open a permission prompt out of nowhere.
            _measuring = false;
            throw new WintoolsException("Measuring stopped. Start it again to continue.");
        }
        var json = await admin.RunAsync(new SampleNetworkUsage());
        _measuring = true;
        return JsonSerializer.Deserialize<List<AppUsage>>(json!)!;
    }

    public async Task EndProcessAsync(int id, string name)
    {
        try
        {
            await new EndProcess(id, name).ExecuteAsync();
        }
        catch (Win32Exception)
        {
            await admin.RunAsync(new EndProcess(id, name));
        }
        catch (ArgumentException)
        {
            // It has already closed.
        }
    }

    public async Task SetDnsAsync(Guid adapter, IReadOnlyList<string> servers)
    {
        await admin.RunAsync(new SetDnsServers(adapter, [.. servers]));
        await ClearDnsCacheAsync();
    }

    public async Task ClearDnsCacheAsync()
    {
        var (code, _) = await Tool.RunAsync("ipconfig.exe", ["/flushdns"]);
        if (code != 0)
            throw new WintoolsException("Windows could not clear the saved addresses.");
    }

    public async IAsyncEnumerable<ConnectionTest> TestAsync()
    {
        var gateway = (await GetAdaptersAsync()).Where(a => a.IsConnected).SelectMany(a => a.Gateways)
            .FirstOrDefault(g => g.AddressFamily == AddressFamily.InterNetwork);
        if (gateway is null)
        {
            yield return new ConnectionTest("Router", "", null, "This PC is not connected to a network");
            yield break;
        }
        yield return await PingAsync("Router", gateway, "The router does not answer. Some routers never do.");
        yield return await PingAsync("Internet", IPAddress.Parse("1.1.1.1"), "The internet cannot be reached");
        yield return await LookUpAsync();
    }

    private static async Task<ConnectionTest> PingAsync(string name, IPAddress target, string problem)
    {
        using var ping = new Ping();
        var best = long.MaxValue;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                if (await ping.SendPingAsync(target, 1500) is { Status: IPStatus.Success } reply)
                    best = Math.Min(best, reply.RoundtripTime);
            }
            catch (PingException)
            {
                // Counts as no answer.
            }
        }
        return best == long.MaxValue ? new ConnectionTest(name, target.ToString(), null, problem) : new ConnectionTest(name, target.ToString(), best, null);
    }

    private static async Task<ConnectionTest> LookUpAsync()
    {
        const string site = "www.microsoft.com";
        var watch = Stopwatch.StartNew();
        try
        {
            using var limit = new CancellationTokenSource(5000);
            await Dns.GetHostAddressesAsync(site, limit.Token);
            return new ConnectionTest("Website names (DNS)", site, watch.ElapsedMilliseconds, null);
        }
        catch (Exception e) when (e is SocketException or OperationCanceledException)
        {
            return new ConnectionTest("Website names (DNS)", site, null, "Names cannot be looked up. Try another DNS provider.");
        }
    }

    private static AdapterInfo Read(NetworkInterface adapter)
    {
        var id = Guid.TryParse(adapter.Id, out var parsed) ? parsed : Guid.Empty;
        var properties = adapter.GetIPProperties();
        return new AdapterInfo(id, adapter.Name, adapter.Description, Kind(adapter), adapter.OperationalStatus == OperationalStatus.Up)
        {
            Addresses = [.. properties.UnicastAddresses.Select(a => a.Address)
                .OrderBy(a => a.AddressFamily).ThenBy(a => a.IsIPv6LinkLocal)],
            Gateways = [.. properties.GatewayAddresses.Select(g => g.Address).Where(g => !g.Equals(IPAddress.Any))],
            DnsServers = [.. properties.DnsAddresses.Where(a => !a.IsIPv6SiteLocal)],
            HasOwnDns = DnsSettings.IsManual(id),
            BitsPerSecond = adapter.OperationalStatus == OperationalStatus.Up ? adapter.Speed : 0,
            HardwareAddress = string.Join(':', adapter.GetPhysicalAddress().GetAddressBytes().Select(b => b.ToString("X2"))),
        };
    }

    private static AdapterKind Kind(NetworkInterface adapter) => adapter.NetworkInterfaceType switch
    {
        _ when IsVpn(adapter) => AdapterKind.Vpn,
        NetworkInterfaceType.Wireless80211 => AdapterKind.WiFi,
        NetworkInterfaceType.Wwanpp or NetworkInterfaceType.Wwanpp2 => AdapterKind.Mobile,
        NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet or NetworkInterfaceType.FastEthernetT => AdapterKind.Ethernet,
        _ => AdapterKind.Other,
    };

    private static bool IsVpn(NetworkInterface adapter) => adapter.NetworkInterfaceType == NetworkInterfaceType.Ppp
        || new[] { "WireGuard", "TAP-", "Tailscale", "OpenVPN", "VPN", "ZeroTier" }.Any(w => adapter.Description.Contains(w, StringComparison.OrdinalIgnoreCase));

    private static bool IsVirtual(NetworkInterface adapter) =>
        new[] { "Hyper-V", "Virtual", "VMware", "VirtualBox" }.Any(w => adapter.Description.Contains(w, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The names apps looked up recently, by address. That names the site an app wanted, while asking the address
    /// itself would mostly give the name of a data centre, and would tell others which addresses are being looked at.
    /// </summary>
    private static Dictionary<string, string> ReadDnsCache()
    {
        var names = new Dictionary<string, string>();
        try
        {
            using var search = new ManagementObjectSearcher(@"root\StandardCimv2", "SELECT Entry, Data, Type FROM MSFT_DNSClientCache WHERE Type = 1 OR Type = 28");
            foreach (var entry in search.Get())
            {
                using (entry)
                {
                    if (entry["Data"] is string address && entry["Entry"] is string name && IPAddress.TryParse(address, out var parsed))
                        names.TryAdd(parsed.ToString(), name.TrimEnd('.'));
                }
            }
        }
        catch (Exception e) when (e is ManagementException or COMException or UnauthorizedAccessException)
        {
            // Addresses without names are still useful.
        }
        return names;
    }
}

public static class Processes
{
    public static unsafe (string Name, string? Path) Describe(int id)
    {
        if (id is 0 or 4)
            return ("Windows", null);
        try
        {
            using var process = Process.GetProcessById(id);
            using var handle = PInvoke.OpenProcess_SafeHandle(Windows.Win32.System.Threading.PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION, false, (uint)id);
            var buffer = new char[1024];
            var length = (uint)buffer.Length;
            fixed (char* text = buffer)
            {
                var known = !handle.IsInvalid && PInvoke.QueryFullProcessImageName((HANDLE)handle.DangerousGetHandle(),
                    Windows.Win32.System.Threading.PROCESS_NAME_FORMAT.PROCESS_NAME_WIN32, text, &length);
                return (process.ProcessName, known ? new string(text, 0, (int)length) : null);
            }
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException)
        {
            return ("Closed app", null);
        }
    }
}

/// <summary>The open ports and connections of all programs.</summary>
internal static class EndpointTable
{
    private const int Listening = 2;
    private const int Established = 5;

    public static List<Endpoint> Read()
    {
        var endpoints = new List<Endpoint>();
        const int ipv4 = 2, ipv6 = 23;

        // The rows are plain structures. Ports are in network byte order in the lower half of a number.
        Read(Tcp(ipv4), 24, row =>
            Add(endpoints, true, Int(row, 0), Address(row, 4, 4), Port(row, 8), Address(row, 12, 4), Port(row, 16), Int(row, 20)));
        Read(Tcp(ipv6), 56, row =>
            Add(endpoints, true, Int(row, 48), Address(row, 0, 16), Port(row, 20), Address(row, 24, 16), Port(row, 44), Int(row, 52)));
        Read(Udp(ipv4), 12, row => Add(endpoints, false, Listening, Address(row, 0, 4), Port(row, 4), IPAddress.Any, 0, Int(row, 8)));
        Read(Udp(ipv6), 28, row => Add(endpoints, false, Listening, Address(row, 0, 16), Port(row, 20), IPAddress.Any, 0, Int(row, 24)));
        return endpoints;
    }

    private static void Add(List<Endpoint> endpoints, bool tcp, int state, IPAddress local, int port, IPAddress remote, int remotePort, int process)
    {
        if (state == Listening)
            endpoints.Add(new Endpoint(tcp, local, port, null, 0, process));
        else if (state == Established)
            endpoints.Add(new Endpoint(tcp, local, port, remote.IsIPv4MappedToIPv6 ? remote.MapToIPv4() : remote, remotePort, process));
    }

    private delegate WIN32_ERROR Query(Span<byte> buffer, ref uint size);

    private static Query Tcp(uint family) => (Span<byte> buffer, ref uint size) =>
        (WIN32_ERROR)PInvoke.GetExtendedTcpTable(buffer, ref size, false, family, TCP_TABLE_CLASS.TCP_TABLE_OWNER_PID_ALL, 0);

    private static Query Udp(uint family) => (Span<byte> buffer, ref uint size) =>
        (WIN32_ERROR)PInvoke.GetExtendedUdpTable(buffer, ref size, false, family, UDP_TABLE_CLASS.UDP_TABLE_OWNER_PID, 0);

    private delegate void RowReader(ReadOnlySpan<byte> row);

    private static void Read(Query query, int rowSize, RowReader read)
    {
        uint size = 0;
        query(default, ref size);
        // The table can grow between the two calls.
        for (var attempt = 0; attempt < 5; attempt++)
        {
            size += 4096;
            var buffer = new byte[size];
            var result = query(buffer, ref size);
            if (result == WIN32_ERROR.ERROR_INSUFFICIENT_BUFFER)
                continue;
            if (result != WIN32_ERROR.NO_ERROR)
                throw new Win32Exception((int)result);

            var count = BitConverter.ToInt32(buffer);
            for (var i = 0; i < count; i++)
                read(buffer.AsSpan(4 + i * rowSize, rowSize));
            return;
        }
    }

    private static int Int(ReadOnlySpan<byte> row, int at) => BitConverter.ToInt32(row[at..]);

    private static int Port(ReadOnlySpan<byte> row, int at) => (row[at] << 8) | row[at + 1];

    private static IPAddress Address(ReadOnlySpan<byte> row, int at, int length) => new(row.Slice(at, length));
}

internal static class DnsSettings
{
    public static bool IsManual(Guid adapter) => new[] { "Tcpip", "Tcpip6" }.Any(protocol =>
    {
        using var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{protocol}\Parameters\Interfaces\{adapter:B}");
        return key?.GetValue("NameServer") is string { Length: > 0 };
    });

    /// <summary>Sets the servers of an adapter. None means that the network decides again.</summary>
    public static void Set(Guid adapter, string[] servers)
    {
        var addresses = servers.Select(s => IPAddress.TryParse(s, out var address) ? address
            : throw new WintoolsException($"“{s}” is not an address. An address looks like 1.1.1.1.")).ToList();
        Set(adapter, addresses.Where(a => a.AddressFamily == AddressFamily.InterNetwork), 0);
        Set(adapter, addresses.Where(a => a.AddressFamily == AddressFamily.InterNetworkV6), 1 /* DNS_SETTING_IPV6 */);
    }

    private static unsafe void Set(Guid adapter, IEnumerable<IPAddress> servers, ulong family)
    {
        fixed (char* list = string.Join(',', servers))
        {
            var settings = new DNS_INTERFACE_SETTINGS { Version = 1, Flags = family | 2 /* DNS_SETTING_NAMESERVER */, NameServer = list };
            var result = PInvoke.SetInterfaceDnsSettings(adapter, &settings);
            if (result != WIN32_ERROR.NO_ERROR && family == 0)
                throw new Win32Exception((int)result);
        }
    }
}
