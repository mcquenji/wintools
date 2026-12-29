using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Wintools.Core.Admin;
using Wintools.Core.Menus;
using Wintools.Core.Network;
using Wintools.Core.Services;
using Wintools.Core.SignIn;
using Wintools.Core.Startup;

namespace Wintools.Core.Tests;

/// <summary>Reads from the real Windows, without changing anything.</summary>
public sealed class WindowsTests
{
    /// <summary>Fails the test if reading should ever ask for permission.</summary>
    private sealed class NoAdmin : IAdmin
    {
        public bool IsReady => false;

        public Task<string?> RunAsync(AdminCommand command) => throw new InvalidOperationException("Reading asked for permission.");
    }

    private static readonly NoAdmin Admin = new();

    [Fact]
    public async Task Services_are_listed()
    {
        var services = await new WindowsServices(Admin).LoadAsync();
        var rpc = Assert.Single(services, s => s.Name == "RpcSs");
        Assert.True(rpc is { IsRunning: true, IsEssential: true, IsPartOfWindows: true, Start: ServiceStart.Automatic });
        Assert.False(string.IsNullOrEmpty(rpc.Description));
    }

    [Fact]
    public async Task All_startup_sources_can_be_read()
    {
        var list = await new WindowsStartup(Admin, new WindowsServices(Admin), Path.GetTempPath()).LoadAsync();
        Assert.Empty(list.Problems);
        Assert.NotEmpty(list.Items);
    }

    [Fact]
    public async Task Menu_entries_and_sign_in_can_be_read()
    {
        Assert.NotEmpty(await new MenuRegistry(Admin).LoadAsync());
        Assert.Equal(Environment.UserName, (await new WindowsSignIn(Admin).LoadAsync()).User);
    }

    [Theory]
    [InlineData("127.0.0.1", true)]
    [InlineData("::1", true)]
    public async Task An_open_port_is_found_with_its_program(string address, bool localOnly)
    {
        using var listener = new TcpListener(IPAddress.Parse(address), 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var network = new WindowsNetwork(Admin);

        var endpoint = Assert.Single(await network.GetEndpointsAsync(), e => e.IsListening && e.IsTcp && e.Port == port);
        Assert.Equal((Environment.ProcessId, localOnly, Environment.ProcessPath), (endpoint.ProcessId, endpoint.IsLocalOnly, endpoint.Program));

        using var client = new TcpClient(listener.LocalEndpoint.AddressFamily);
        await client.ConnectAsync(IPAddress.Parse(address), port);
        Assert.Contains(await network.GetEndpointsAsync(), e => e.RemotePort == port && address == e.Remote?.ToString());
    }

    [Fact]
    public void Commands_survive_the_way_to_the_helper()
    {
        AdminCommand[] commands = [new WriteMachineVariable("A", null, true), new SetServiceStart("x", ServiceStart.Disabled), new SetDnsServers(Guid.NewGuid(), []), new SetAutoSignIn("me", "PC", "secret")];
        foreach (var command in commands)
        {
            var json = JsonSerializer.Serialize(command);
            Assert.Equal(json, JsonSerializer.Serialize(JsonSerializer.Deserialize<AdminCommand>(json)));
        }
        Assert.DoesNotContain("secret", commands[^1].ToString());
    }

    [Fact]
    public void Every_command_can_be_sent()
    {
        var known = typeof(AdminCommand).GetCustomAttributes(typeof(System.Text.Json.Serialization.JsonDerivedTypeAttribute), false)
            .Cast<System.Text.Json.Serialization.JsonDerivedTypeAttribute>().Select(a => a.DerivedType);
        Assert.Empty(typeof(AdminCommand).Assembly.GetTypes().Where(t => t.IsSubclassOf(typeof(AdminCommand))).Except(known));
    }

    [Fact]
    public void Dns_providers_are_recognised()
    {
        var adapter = new AdapterInfo(Guid.Empty, "Ethernet", "", AdapterKind.Ethernet, true) { DnsServers = [IPAddress.Parse("1.1.1.1")] };
        Assert.Equal("automatic", DnsProvider.Match(adapter)?.Id);
        Assert.Equal("cloudflare", DnsProvider.Match(adapter with { HasOwnDns = true })?.Id);
        Assert.Null(DnsProvider.Match(adapter with { HasOwnDns = true, DnsServers = [IPAddress.Parse("10.0.0.1")] }));
    }
}
