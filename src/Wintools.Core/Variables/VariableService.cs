using System.Text.Json;

namespace Wintools.Core.Variables;

/// <param name="Id">Set for a variable that is turned off and only exists in Wintools.</param>
public sealed record Variable(Scope Scope, string Name, string Value, bool Expandable, string? Id = null)
{
    public bool IsEnabled => Id is null;

    /// <summary>Windows or most programs stop working without these, so they can be edited but not turned off.</summary>
    public bool IsEssential => Essential.Contains(Name);

    private static readonly HashSet<string> Essential = new(StringComparer.OrdinalIgnoreCase)
    {
        "Path", "PATHEXT", "ComSpec", "windir", "SystemRoot", "TEMP", "TMP", "OS", "DriverData", "PSModulePath",
        "NUMBER_OF_PROCESSORS", "PROCESSOR_ARCHITECTURE", "PROCESSOR_IDENTIFIER", "PROCESSOR_LEVEL", "PROCESSOR_REVISION",
    };

    /// <summary>Whether the value looks like something that should not be readable over someone's shoulder.</summary>
    public bool IsSecret => SecretWords.Any(word => Name.Contains(word, StringComparison.OrdinalIgnoreCase));

    private static readonly string[] SecretWords = ["TOKEN", "SECRET", "PASSWORD", "PASSWD", "API_KEY", "APIKEY", "ACCESS_KEY", "PRIVATE_KEY", "CREDENTIAL"];

    public bool IsList => EntryList.IsList(Name, Value);
}

/// <summary>One folder of a variable that holds several, such as Path.</summary>
public sealed record ListEntry(string Text, bool IsEnabled);

public interface IVariableBackend
{
    IReadOnlyList<Variable> Read(Scope scope);

    /// <summary>Creates or changes a variable, or deletes it when there is no value.</summary>
    Task WriteAsync(Scope scope, string name, string? value, bool expandable);
}

/// <summary>Variables that are on live in Windows, and those that are off in the store of this app.</summary>
public sealed class VariableService(IVariableBackend windows, VariableStore store)
{
    public Task<IReadOnlyList<Variable>> LoadAsync() => Task.Run<IReadOnlyList<Variable>>(() =>
        [.. windows.Read(Scope.User)
            .Concat(windows.Read(Scope.Machine))
            .Concat(store.Data.Variables.Select(v => new Variable(v.Scope, v.Name, v.Value, v.Expandable, v.Id)))
            .OrderBy(v => v.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(v => v.Scope)
            .ThenByDescending(v => v.IsEnabled)]);

    /// <summary>The variable that is on and has this name, if any.</summary>
    public Variable? FindActive(Scope scope, string name) =>
        windows.Read(scope).FirstOrDefault(v => Same(v.Name, name));

    public async Task TurnOffAsync(Variable variable)
    {
        // Kept first and deleted second, so that a failure in between cannot lose the value.
        var kept = Keep(variable);
        try
        {
            await windows.WriteAsync(variable.Scope, variable.Name, null, false);
        }
        catch
        {
            Forget(kept.Id);
            throw;
        }
    }

    /// <summary>Turns a variable back on. One with the same name that is on right now is turned off in exchange.</summary>
    /// <returns>The variable that was turned off, if any.</returns>
    public async Task<Variable?> TurnOnAsync(Variable variable)
    {
        var replaced = await ActivateAsync(variable.Scope, variable.Name, variable.Value, variable.Expandable, keepReplaced: true);
        Forget(variable.Id);
        return replaced;
    }

    /// <summary>Saves a new or edited variable.</summary>
    public async Task SaveAsync(Variable? original, Scope scope, string name, string value)
    {
        name = name.Trim();
        if (CheckName(name) is { } problem)
            throw new WintoolsException(problem);
        var expandable = original?.Expandable == true || HasReference(value);

        if (original is { IsEnabled: false })
        {
            Forget(original.Id);
            store.Data.Variables.Add(new StoredVariable { Id = original.Id!, Scope = scope, Name = name, Value = value, Expandable = expandable });
            store.Save();
            return;
        }

        var sameVariable = original is not null && original.Scope == scope && Same(original.Name, name);
        await ActivateAsync(scope, name, value, expandable, keepReplaced: !sameVariable);
        if (original is null || sameVariable)
            return;

        await windows.WriteAsync(original.Scope, original.Name, null, false);
        foreach (var entry in store.Data.Entries.Where(e => e.Scope == original.Scope && Same(e.Variable, original.Name)))
        {
            entry.Scope = scope;
            entry.Variable = name;
        }
        store.Save();
    }

    public async Task DeleteAsync(Variable variable)
    {
        if (variable.IsEnabled)
            await windows.WriteAsync(variable.Scope, variable.Name, null, false);
        else
            Forget(variable.Id);

        var others = store.Data.Variables.Any(v => v.Scope == variable.Scope && Same(v.Name, variable.Name));
        if (!others && store.Data.Entries.RemoveAll(e => e.Scope == variable.Scope && Same(e.Variable, variable.Name)) > 0)
            store.Save();
    }

    /// <summary>All entries of a list, with those that are off in the place they were in.</summary>
    public IReadOnlyList<ListEntry> GetEntries(Variable variable)
    {
        var entries = EntryList.Split(variable.Value).Select(text => new ListEntry(text, true)).ToList();
        foreach (var off in store.Data.Entries.Where(e => e.Scope == variable.Scope && Same(e.Variable, variable.Name)).OrderBy(e => e.Position))
            entries.Insert(Math.Clamp(off.Position, 0, entries.Count), new ListEntry(off.Text, false));
        return entries;
    }

    public int CountDisabledEntries(Variable variable) =>
        store.Data.Entries.Count(e => e.Scope == variable.Scope && Same(e.Variable, variable.Name));

    public async Task SaveEntriesAsync(Variable variable, IReadOnlyList<ListEntry> entries)
    {
        var off = entries.Select((entry, position) => (entry, position)).Where(e => !e.entry.IsEnabled)
            .Select(e => new StoredEntry { Scope = variable.Scope, Variable = variable.Name, Text = e.entry.Text, Position = e.position }).ToList();
        var before = store.Data.Entries.ToList();

        store.Data.Entries.RemoveAll(e => e.Scope == variable.Scope && Same(e.Variable, variable.Name));
        store.Data.Entries.AddRange(off);
        store.Save();
        try
        {
            var value = string.Join(';', entries.Where(e => e.IsEnabled).Select(e => e.Text));
            if (value != variable.Value)
                await SaveAsync(variable, variable.Scope, variable.Name, value);
        }
        catch
        {
            store.Data.Entries = before;
            store.Save();
            throw;
        }
    }

    public static string? CheckName(string name) => name.Trim() switch
    {
        "" => "Enter a name.",
        var n when n.Contains('=') => "The name cannot contain an equals sign.",
        { Length: > 255 } => "The name is too long.",
        var n when n.Any(char.IsControl) => "The name contains a character that Windows does not allow.",
        _ => null,
    };

    private async Task<Variable?> ActivateAsync(Scope scope, string name, string value, bool expandable, bool keepReplaced)
    {
        var active = FindActive(scope, name);
        var kept = keepReplaced && active is not null && active.Value != value ? Keep(active) : null;
        try
        {
            await windows.WriteAsync(scope, name, value, expandable);
        }
        catch
        {
            if (kept is not null)
                Forget(kept.Id);
            throw;
        }
        return kept is null ? null : active;
    }

    private StoredVariable Keep(Variable variable)
    {
        var kept = new StoredVariable
        {
            Id = Guid.NewGuid().ToString("N"),
            Scope = variable.Scope,
            Name = variable.Name,
            Value = variable.Value,
            Expandable = variable.Expandable,
        };
        store.Data.Variables.Add(kept);
        store.Save();
        return kept;
    }

    private void Forget(string? id)
    {
        if (store.Data.Variables.RemoveAll(v => v.Id == id) > 0)
            store.Save();
    }

    /// <summary>Whether the value refers to another variable, as in <c>%USERPROFILE%\bin</c>.</summary>
    private static bool HasReference(string value)
    {
        var start = value.IndexOf('%');
        return start >= 0 && value.IndexOf('%', start + 1) > start + 1;
    }

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}

public static class EntryList
{
    private static readonly HashSet<string> Known = new(StringComparer.OrdinalIgnoreCase) { "Path", "PATHEXT", "PSModulePath", "CLASSPATH", "INCLUDE", "LIB", "LIBPATH" };

    public static bool IsList(string name, string value) => Known.Contains(name) || Split(value).Count > 1;

    public static IReadOnlyList<string> Split(string value) =>
        value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>Whether an entry names a folder that does not exist. False for anything that is not a folder.</summary>
    public static bool IsMissing(string entry)
    {
        var path = Environment.ExpandEnvironmentVariables(entry).Trim('"');
        // A network folder can take many seconds to answer, so it gets the benefit of the doubt.
        return Path.IsPathFullyQualified(path) && !path.StartsWith(@"\\") && !path.Contains('%') && !Path.Exists(path);
    }
}

public sealed class StoredVariable
{
    public required string Id { get; set; }
    public Scope Scope { get; set; }
    public required string Name { get; set; }
    public required string Value { get; set; }
    public bool Expandable { get; set; }
}

public sealed class StoredEntry
{
    public Scope Scope { get; set; }
    public required string Variable { get; set; }
    public required string Text { get; set; }
    public int Position { get; set; }
}

public sealed class StoredVariables
{
    public List<StoredVariable> Variables { get; set; } = [];
    public List<StoredEntry> Entries { get; set; } = [];
}

/// <summary>Holds what is turned off. This is the only copy, so the version before the last change is kept too.</summary>
public sealed class VariableStore
{
    public const string FileName = "turned-off-variables.json";

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };
    private readonly string _path;

    public VariableStore(string folder)
    {
        _path = Path.Combine(folder, FileName);
        Data = Read(_path) ?? Read(_path + ".bak") ?? new StoredVariables();
    }

    public StoredVariables Data { get; }

    public void Save()
    {
        if (Read(_path) is not null)
            File.Copy(_path, _path + ".bak", overwrite: true);
        SafeFile.Write(_path, JsonSerializer.Serialize(Data, Options));
    }

    private static StoredVariables? Read(string path)
    {
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<StoredVariables>(File.ReadAllText(path), Options) : null;
        }
        catch (JsonException)
        {
            File.Copy(path, path + ".damaged", overwrite: true);
            return null;
        }
    }
}
