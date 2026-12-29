using Wintools.Core.Variables;

namespace Wintools.Core.Tests;

public sealed class VariableServiceTests : IDisposable
{
    /// <summary>Stands in for Windows.</summary>
    private sealed class Backend : IVariableBackend
    {
        public List<Variable> Variables { get; } = [];
        public bool Refuses { get; set; }

        public IReadOnlyList<Variable> Read(Scope scope) => [.. Variables.Where(v => v.Scope == scope)];

        public Task WriteAsync(Scope scope, string name, string? value, bool expandable)
        {
            if (Refuses)
                throw new PermissionDeclinedException();
            Variables.RemoveAll(v => v.Scope == scope && v.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (value is not null)
                Variables.Add(new Variable(scope, name, value, expandable));
            return Task.CompletedTask;
        }
    }

    private readonly string _folder = Directory.CreateTempSubdirectory("wintools-test").FullName;
    private readonly Backend _windows = new();

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    /// <summary>What starting the app does, with everything read from disk again.</summary>
    private VariableService Start() => new(_windows, new VariableStore(_folder));

    private async Task<Variable> Single(string name) => Assert.Single(await Start().LoadAsync(), v => v.Name == name);

    [Fact]
    public async Task A_variable_that_is_turned_off_leaves_Windows_and_comes_back_unchanged()
    {
        var original = new Variable(Scope.User, "TOOLS", @"%USERPROFILE%\tools", true);
        _windows.Variables.Add(original);

        await Start().TurnOffAsync(original);
        Assert.Empty(_windows.Variables);
        var off = await Single("TOOLS");
        Assert.False(off.IsEnabled);
        Assert.Equal(original.Value, off.Value);

        await Start().TurnOnAsync(off);
        Assert.Equal(original, Assert.Single(_windows.Variables));
        Assert.True((await Single("TOOLS")).IsEnabled);
    }

    [Fact]
    public async Task Turning_one_of_two_values_on_turns_the_other_off()
    {
        var service = Start();
        await service.SaveAsync(null, Scope.User, "JAVA_HOME", @"C:\java17");
        await service.TurnOffAsync(await Single("JAVA_HOME"));
        service = Start();
        await service.SaveAsync(null, Scope.User, "JAVA_HOME", @"C:\java21");

        var off = (await service.LoadAsync()).Single(v => !v.IsEnabled);
        var replaced = await service.TurnOnAsync(off);

        Assert.Equal(@"C:\java21", replaced?.Value);
        Assert.Equal(@"C:\java17", Assert.Single(_windows.Variables).Value);
        Assert.Equal(@"C:\java21", (await Start().LoadAsync()).Single(v => !v.IsEnabled).Value);
    }

    [Fact]
    public async Task Adding_a_name_that_exists_keeps_the_old_value_turned_off()
    {
        var service = Start();
        await service.SaveAsync(null, Scope.User, "API_URL", "one");
        await service.SaveAsync(null, Scope.User, "api_url", "two");
        Assert.Equal(["two", "one"], (await Start().LoadAsync()).OrderByDescending(v => v.IsEnabled).Select(v => v.Value));
    }

    [Fact]
    public async Task Nothing_is_kept_or_lost_when_permission_is_declined()
    {
        var variable = new Variable(Scope.Machine, "SHARED", "1", false);
        _windows.Variables.Add(variable);
        _windows.Refuses = true;

        await Assert.ThrowsAsync<PermissionDeclinedException>(() => Start().TurnOffAsync(variable));

        Assert.True((await Single("SHARED")).IsEnabled);
    }

    [Fact]
    public async Task A_variable_can_be_renamed_and_moved_to_all_users()
    {
        var service = Start();
        await service.SaveAsync(null, Scope.User, "OLD", "1");
        await service.SaveAsync(await Single("OLD"), Scope.Machine, "NEW", "2");
        Assert.Equal(new Variable(Scope.Machine, "NEW", "2", false), Assert.Single(_windows.Variables));
        Assert.Single(await Start().LoadAsync());
    }

    [Fact]
    public async Task Editing_the_value_of_a_variable_does_not_keep_the_old_one()
    {
        var service = Start();
        await service.SaveAsync(null, Scope.User, "A", "1");
        await service.SaveAsync(await Single("A"), Scope.User, "A", "2");
        Assert.Equal("2", (await Single("A")).Value);
    }

    [Fact]
    public async Task A_folder_of_a_list_can_be_turned_off_and_keeps_its_place()
    {
        var path = new Variable(Scope.User, "Path", @"C:\a;C:\b;C:\c;", true);
        _windows.Variables.Add(path);

        await Start().SaveEntriesAsync(path, [new(@"C:\a", true), new(@"C:\b", false), new(@"C:\c", true)]);
        Assert.Equal(@"C:\a;C:\c", _windows.Variables[0].Value);
        Assert.True(_windows.Variables[0].Expandable);

        var entries = Start().GetEntries(_windows.Variables[0]);
        Assert.Equal([new(@"C:\a", true), new(@"C:\b", false), new(@"C:\c", true)], entries);

        await Start().SaveEntriesAsync(_windows.Variables[0], [.. entries.Select(e => e with { IsEnabled = true })]);
        Assert.Equal(@"C:\a;C:\b;C:\c", _windows.Variables[0].Value);
        Assert.Equal(0, Start().CountDisabledEntries(_windows.Variables[0]));
    }

    [Fact]
    public async Task A_damaged_store_falls_back_to_the_version_before()
    {
        var service = Start();
        await service.SaveAsync(null, Scope.User, "ONE", "1");
        await service.SaveAsync(null, Scope.User, "TWO", "2");
        await service.TurnOffAsync(await Single("ONE"));
        await service.TurnOffAsync(await Single("TWO"));
        await File.WriteAllTextAsync(Path.Combine(_folder, VariableStore.FileName), "{ damaged");
        Assert.Equal("ONE", Assert.Single((await Start().LoadAsync()), v => !v.IsEnabled).Name);
    }

    [Theory]
    [InlineData("", false)]
    [InlineData("A=B", false)]
    [InlineData("MY VAR", true)]
    public void Names_are_checked(string name, bool valid) => Assert.Equal(valid, VariableService.CheckName(name) is null);
}
