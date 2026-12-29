using System.Text.RegularExpressions;

namespace Wintools.Core.Ssh;

public sealed record SshHost(string Alias)
{
    public string HostName { get; init; } = "";
    public string User { get; init; } = "";
    public int Port { get; init; } = 22;
    public string KeyFile { get; init; } = "";

    /// <summary>Another saved connection to go through.</summary>
    public string Via { get; init; } = "";

    /// <summary>Applies to several connections at once, or uses settings that depend on others.</summary>
    public bool IsPattern { get; init; }

    public string Address => $"{(User.Length > 0 ? User + "@" : "")}{(HostName.Length > 0 ? HostName : Alias)}{(Port != 22 ? $":{Port}" : "")}";
}

/// <summary>
/// The SSH config file as text. Changing a connection only touches the lines this app knows; comments, other options
/// and the order stay as they are.
/// </summary>
public sealed partial class SshConfig
{
    private readonly List<string> _lines;

    private SshConfig(List<string> lines) => _lines = lines;

    public static SshConfig Parse(string text) => new([.. text.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n')]);

    public string Text => string.Join("\n", _lines).Trim('\n') is { Length: > 0 } text ? text + "\n" : "";

    public IReadOnlyList<SshHost> Hosts
    {
        get
        {
            var hosts = new List<SshHost>();
            for (var line = 0; line < _lines.Count; line++)
            {
                if (Split(_lines[line]) is not ("host", { } names))
                    continue;
                var host = new SshHost(names) { IsPattern = names.IndexOfAny(['*', '?', '!', ' ', '\t', '"']) >= 0 };
                foreach (var (_, key, value) in Options(line))
                {
                    host = key switch
                    {
                        "hostname" => host with { HostName = value },
                        "user" => host with { User = value },
                        "port" when int.TryParse(value, out var port) => host with { Port = port },
                        "identityfile" when host.KeyFile.Length == 0 => host with { KeyFile = value },
                        "proxyjump" => host with { Via = value },
                        _ => host,
                    };
                }
                hosts.Add(host);
            }
            return hosts;
        }
    }

    /// <summary>Adds a connection, or changes the one that had the given name.</summary>
    public void Save(string? originalAlias, SshHost host)
    {
        if (Check(host) is { } problem)
            throw new WintoolsException(problem);
        if (!string.Equals(originalAlias, host.Alias, StringComparison.Ordinal) && Find(host.Alias) >= 0)
            throw new WintoolsException($"There already is a connection called “{host.Alias}”.");

        var start = originalAlias is null ? -1 : Find(originalAlias);
        if (start < 0)
        {
            // Before the first pattern: SSH uses the first value it finds, so "Host *" has to come last.
            start = Enumerable.Range(0, _lines.Count).FirstOrDefault(i => Split(_lines[i]) is ("host", { } n) && n.Contains('*') || Split(_lines[i]) is ("match", _), _lines.Count);
            if (start == _lines.Count && _lines.Count > 0 && _lines[^1].Trim().Length > 0)
                _lines.Insert(start++, "");
            _lines.InsertRange(start, [$"Host {host.Alias}", ""]);
        }
        _lines[start] = $"Host {host.Alias}";
        Set(start, "HostName", host.HostName);
        Set(start, "User", host.User);
        Set(start, "Port", host.Port == 22 ? "" : host.Port.ToString());
        Set(start, "IdentityFile", host.KeyFile);
        Set(start, "ProxyJump", host.Via);
    }

    public void Remove(string alias)
    {
        var start = Find(alias);
        if (start < 0)
            return;
        var end = End(start);
        // Comments right above the next connection belong to that one.
        while (end > start + 1 && end < _lines.Count && _lines[end - 1].TrimStart().StartsWith('#'))
            end--;
        _lines.RemoveRange(start, end - start);
    }

    public static string? Check(SshHost host)
    {
        if (!AliasPattern().IsMatch(host.Alias))
            return "Enter a name without spaces, made of letters, digits, dots, dashes and underscores.";
        if (!ValuePattern().IsMatch(host.HostName))
            return "Enter the address of the server, such as 192.168.1.10 or example.com.";
        if (host.User.Length > 0 && !ValuePattern().IsMatch(host.User))
            return "The user name cannot contain spaces.";
        if (host.Port is < 1 or > 65535)
            return "The port is a number from 1 to 65535.";
        return new[] { host.KeyFile, host.Via }.Any(v => v.Any(char.IsControl) || v.Contains('"')) ? "The key or the connection to go through is not valid." : null;
    }

    private void Set(int start, string name, string value)
    {
        var existing = Options(start).Where(o => o.Key == name.ToLowerInvariant()).Select(o => o.Line).ToList();
        var text = value.Length == 0 ? null : $"    {name} {(value.Contains(' ') ? $"\"{value}\"" : value)}";
        if (existing.Count > 0)
        {
            if (text is null)
                _lines.RemoveAt(existing[0]);
            else
                _lines[existing[0]] = text;
        }
        else if (text is not null)
        {
            var last = Options(start).Select(o => o.Line).DefaultIfEmpty(start).Max();
            _lines.Insert(last + 1, text);
        }
    }

    private int Find(string alias) => _lines.FindIndex(l => Split(l) is ("host", { } names) && names == alias);

    private int End(int start)
    {
        var end = start + 1;
        while (end < _lines.Count && Split(_lines[end]) is not ("host" or "match", _))
            end++;
        return end;
    }

    private IEnumerable<(int Line, string Key, string Value)> Options(int start)
    {
        for (int line = start + 1, end = End(start); line < end; line++)
        {
            if (Split(_lines[line]) is ({ } key, { } value))
                yield return (line, key, value);
        }
    }

    private static (string? Key, string? Value) Split(string line)
    {
        line = line.Trim();
        if (line.Length == 0 || line[0] == '#')
            return default;
        var end = line.IndexOfAny([' ', '\t', '=']);
        if (end < 0)
            return (line.ToLowerInvariant(), "");
        var value = line[end..].TrimStart(' ', '\t', '=').TrimEnd();
        if (value.Length > 1 && value[0] == '"' && value[^1] == '"' && value.Count(c => c == '"') == 2)
            value = value[1..^1];
        return (line[..end].ToLowerInvariant(), value);
    }

    // Both end up on a command line, so nothing that could be read as an option or a second command.
    [GeneratedRegex(@"^[\p{L}\p{N}_][\p{L}\p{N}_.\-]*$")]
    private static partial Regex AliasPattern();

    [GeneratedRegex(@"^[\p{L}\p{N}_\[:][\p{L}\p{N}_.\-:@%\\\]]*$")]
    private static partial Regex ValuePattern();
}
