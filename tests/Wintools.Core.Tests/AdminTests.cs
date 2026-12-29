using System.Diagnostics;
using System.IO.Pipes;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Win32;
using Wintools.Core.Admin;
using Wintools.Core.Services;
using Wintools.Core.Variables;
using Xunit;

namespace Wintools.Core.Tests;

public class AdminTests
{
    private static CancellationToken Stop => TestContext.Current.CancellationToken;

    // Runs the helper without administrator rights and only sends commands that cannot change anything.
    [Fact]
    public async Task Helper_answers_every_command_and_ends_with_the_app()
    {
        var name = "wintools-test-" + Guid.NewGuid().ToString("N");
        await using var pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        var helper = AdminConnection.RunHelperAsync(name, Environment.ProcessId);
        await pipe.WaitForConnectionAsync(Stop);
        using var reader = new StreamReader(pipe, leaveOpen: true);
        var writer = new StreamWriter(pipe) { AutoFlush = true };

        AdminCommand wrongName = new EndProcess(Environment.ProcessId, "another-program");
        await writer.WriteLineAsync($$"""{"Id":7,"Command":{{JsonSerializer.Serialize(wrongName)}}}""");
        var refused = JsonDocument.Parse((await reader.ReadLineAsync(Stop))!).RootElement;
        Assert.Equal(7, refused.GetProperty("Id").GetInt32());
        Assert.Equal("The app has already closed.", refused.GetProperty("Error").GetString());

        AdminCommand list = new ListStartupTasks();
        await writer.WriteLineAsync($$"""{"Id":8,"Command":{{JsonSerializer.Serialize(list)}}}""");
        var answered = JsonDocument.Parse((await reader.ReadLineAsync(Stop))!).RootElement;
        Assert.Equal(JsonValueKind.Null, answered.GetProperty("Error").ValueKind);
        Assert.StartsWith("[", answered.GetProperty("Result").GetString());

        pipe.Disconnect();
        Assert.Equal(0, await helper.WaitAsync(TimeSpan.FromSeconds(10), Stop));
    }

    [Fact]
    public async Task Helper_refuses_another_program()
    {
        var name = "wintools-test-" + Guid.NewGuid().ToString("N");
        await using var pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        using var other = Process.GetProcessesByName("explorer").First();
        var helper = AdminConnection.RunHelperAsync(name, other.Id);
        await pipe.WaitForConnectionAsync(Stop);
        Assert.Equal(1, await helper.WaitAsync(TimeSpan.FromSeconds(10), Stop));
    }

    [Fact]
    public void Every_command_survives_the_way_to_the_helper()
    {
        var known = typeof(AdminCommand).GetCustomAttributes(typeof(JsonDerivedTypeAttribute), false).Cast<JsonDerivedTypeAttribute>().Select(a => a.DerivedType).ToHashSet();
        var all = typeof(AdminCommand).Assembly.GetTypes().Where(t => t.IsSubclassOf(typeof(AdminCommand))).ToHashSet();
        Assert.Equal(all, known);

        AdminCommand[] samples =
        [
            new WriteMachineVariable("A", null, true), new SetServiceStart("A", ServiceStart.AutomaticDelayed), new SetDnsServers(Guid.NewGuid(), ["1.1.1.1"]),
            new ConfigureSshServer(new(true, 2222, false)), new SetAutoSignIn("a", "b", "p\"ä\n"), new WriteHostsFile("a\r\nb", "c"),
        ];
        foreach (var sample in samples)
        {
            var line = JsonSerializer.Serialize(sample);
            Assert.DoesNotContain('\n', line);
            var copy = JsonSerializer.Deserialize<AdminCommand>(line);
            Assert.Equal(line, JsonSerializer.Serialize(copy));
        }
    }

    [Fact]
    public async Task Variables_are_written_with_their_kind()
    {
        var path = @"Software\Wintools-test-" + Guid.NewGuid().ToString("N");
        try
        {
            var variables = new RegistryVariables(new AdminConnection(), path);
            await variables.WriteAsync(Scope.User, "Plain", "a;b", false);
            await variables.WriteAsync(Scope.User, "Expandable", @"%TEMP%\x", true);
            await variables.WriteAsync(Scope.User, "Gone", "1", false);
            await variables.WriteAsync(Scope.User, "Gone", null, false);
            var read = variables.Read(Scope.User);
            Assert.Equal(2, read.Count);
            Assert.False(read.Single(v => v.Name == "Plain").Expandable);
            Assert.True(read.Single(v => v.Name == "Expandable") is { Expandable: true, Value: @"%TEMP%\x" });
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(path, false);
        }
    }
}
