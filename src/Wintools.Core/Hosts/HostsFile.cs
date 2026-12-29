using System.Net;
using System.Text;
using Wintools.Core.Admin;

namespace Wintools.Core.Hosts;

/// <param name="Line">Its position in the file.</param>
public sealed record HostEntry(int Line, string Address, string Names, string Comment, bool IsEnabled);

/// <summary>
/// The hosts file as text. An entry is turned off by putting a # in front of it, which is what people do by hand, and
/// everything this app does not know stays exactly as it is.
/// </summary>
public sealed class HostsFile
{
    private readonly List<string> _lines;

    private HostsFile(List<string> lines) => _lines = lines;

    public static HostsFile Parse(string text) => new([.. text.ReplaceLineEndings("\n").Split('\n')]);

    public string Text => string.Join("\r\n", _lines);

    public IReadOnlyList<HostEntry> Entries =>
        [.. _lines.Select((text, line) => ParseLine(text, line)).OfType<HostEntry>().Where(e => e.IsEnabled || !IsExample(e))];

    public void SetEnabled(HostEntry entry, bool enabled) => _lines[entry.Line] = Format(entry with { IsEnabled = enabled });

    public void Update(HostEntry entry, string address, string names, string comment) =>
        _lines[entry.Line] = Format(Check(entry with { Address = address.Trim(), Names = names.Trim(), Comment = comment.Trim() }));

    public void Add(string address, string names, string comment)
    {
        var entry = Check(new HostEntry(0, address.Trim(), names.Trim(), comment.Trim(), true));
        // Before the empty line most files end with.
        var at = _lines.Count > 0 && _lines[^1].Length == 0 ? _lines.Count - 1 : _lines.Count;
        _lines.Insert(at, Format(entry));
        if (at == _lines.Count - 1)
            _lines.Add("");
    }

    public void Remove(HostEntry entry) => _lines.RemoveAt(entry.Line);

    public static string? CheckAddress(string address) =>
        IPAddress.TryParse(address.Trim(), out var parsed) && (parsed.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 || address.Count(c => c == '.') == 3)
            ? null : "Enter an IP address, such as 127.0.0.1.";

    public static string? CheckNames(string names)
    {
        var parts = names.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
            return "Enter a name, such as myapp.test.";
        return parts.FirstOrDefault(p => p.Contains('/') || p.Contains(':') || p.Contains('#') || Uri.CheckHostName(p) == UriHostNameType.Unknown) is { } wrong
            ? $"“{wrong}” is not a valid name. Leave out https:// and anything after the name." : null;
    }

    private static HostEntry Check(HostEntry entry) =>
        (CheckAddress(entry.Address) ?? CheckNames(entry.Names)) is { } problem ? throw new WintoolsException(problem) : entry;

    private static HostEntry? ParseLine(string text, int line)
    {
        var rest = text.Trim();
        var enabled = !rest.StartsWith('#');
        rest = rest.TrimStart('#', ' ', '\t');
        var comment = "";
        if (rest.IndexOf('#') is var hash and >= 0)
            (rest, comment) = (rest[..hash], rest[(hash + 1)..].Trim());

        var parts = rest.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2 || CheckAddress(parts[0]) is not null)
            return null;
        var names = string.Join(' ', parts[1..]);
        // A comment can happen to start with an address, but then it goes on with a sentence.
        var isSentence = CheckNames(names) is not null || parts.Length > 3 && !names.Contains('.');
        return !enabled && isSentence ? null : new HostEntry(line, parts[0], names, comment, enabled);
    }

    /// <summary>The samples Windows puts into the comments of every new hosts file.</summary>
    private static bool IsExample(HostEntry entry) => entry.Names is "rhino.acme.com" or "x.acme.com" or "localhost";

    private static string Format(HostEntry entry)
    {
        var comment = entry.Comment.ReplaceLineEndings(" ");
        return $"{(entry.IsEnabled ? "" : "# ")}{entry.Address} {entry.Names}{(comment.Length > 0 ? $" # {comment}" : "")}";
    }
}

public interface IHosts
{
    Task<string> ReadAsync();

    /// <param name="expected">The text the change is based on. Nothing is written if the file is different by now.</param>
    Task WriteAsync(string expected, string text);
}

public sealed class WindowsHostsFile(IAdmin admin, string folder) : IHosts
{
    public static string FilePath { get; } = Path.Combine(Environment.SystemDirectory, @"drivers\etc\hosts");

    public Task<string> ReadAsync() => Task.Run(() => File.Exists(FilePath) ? File.ReadAllText(FilePath) : "");

    public async Task WriteAsync(string expected, string text)
    {
        // The original from before the first change, in case anyone ever wants it back.
        var backup = Path.Combine(folder, "hosts-original.txt");
        if (!File.Exists(backup))
        {
            Directory.CreateDirectory(folder);
            await File.WriteAllTextAsync(backup, expected);
        }
        await admin.RunAsync(new WriteHostsFile(expected, text));
    }

    internal static void WriteAsAdministrator(string expected, string text)
    {
        var current = File.Exists(FilePath) ? File.ReadAllText(FilePath) : "";
        if (current != expected)
            throw new WintoolsException("Another app has changed the hosts file in the meantime. Try again.");
        // Written in place: replacing the file would lose its permissions, and security software watches for that.
        File.WriteAllText(FilePath, text, new UTF8Encoding(false));
    }
}
