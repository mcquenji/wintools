using System.Security.Cryptography;

namespace Wintools.Core.Ssh;

/// <summary>The public half of a key, as in a .pub file.</summary>
public sealed record PublicKey(string Type, string Data, string Comment)
{
    public string Fingerprint => "SHA256:" + Convert.ToBase64String(SHA256.HashData(Convert.FromBase64String(Data))).TrimEnd('=');

    public string TypeName => Type switch
    {
        "ssh-ed25519" => "Ed25519",
        "ssh-rsa" => "RSA",
        "ssh-dss" => "DSA, outdated",
        _ when Type.StartsWith("ecdsa") => "ECDSA",
        _ when Type.StartsWith("sk-") => "Security key",
        _ => Type,
    };

    public override string ToString() => $"{Type} {Data} {Comment}".TrimEnd();

    /// <summary>Reads a key from a line. Options in front of it, as authorized_keys allows, are skipped.</summary>
    public static PublicKey? Parse(string line)
    {
        var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i + 1 < parts.Length; i++)
        {
            if (!(parts[i].StartsWith("ssh-") || parts[i].StartsWith("ecdsa-") || parts[i].StartsWith("sk-")))
                continue;
            var bytes = new byte[parts[i + 1].Length];
            return Convert.TryFromBase64String(parts[i + 1], bytes, out var length) && IsComplete(bytes.AsSpan(0, length), parts[i])
                ? new PublicKey(parts[i], parts[i + 1], string.Join(' ', parts[(i + 2)..])) : null;
        }
        return null;
    }

    /// <summary>The data is a row of fields with their length in front, the first of which repeats the type.</summary>
    private static bool IsComplete(ReadOnlySpan<byte> data, string type)
    {
        for (var isFirst = true; data.Length > 0; isFirst = false)
        {
            if (data.Length < 4 || System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(data) is var length && length > data.Length - 4)
                return false;
            if (isFirst && System.Text.Encoding.ASCII.GetString(data.Slice(4, (int)length)) != type)
                return false;
            data = data[(4 + (int)length)..];
        }
        return true;
    }
}

public sealed record AuthorizedKey(int Line, PublicKey Key, bool IsEnabled);

/// <summary>The list of keys that may sign in to this PC. A key is turned off by a # in front of it.</summary>
public sealed class AuthorizedKeys
{
    private readonly List<string> _lines;

    private AuthorizedKeys(List<string> lines) => _lines = lines;

    public static AuthorizedKeys Parse(string text) => new([.. text.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n')]);

    public string Text => string.Join("\n", _lines).TrimStart('\n') + "\n";

    public IReadOnlyList<AuthorizedKey> Keys => [.. _lines.Select((text, line) =>
        PublicKey.Parse(text.TrimStart('#', ' ')) is { } key ? new AuthorizedKey(line, key, !text.TrimStart().StartsWith('#')) : null).OfType<AuthorizedKey>()];

    public void SetEnabled(AuthorizedKey key, bool enabled) =>
        _lines[key.Line] = (enabled ? "" : "# ") + _lines[key.Line].TrimStart('#', ' ');

    public void Add(string line)
    {
        var key = PublicKey.Parse(line) ?? throw new WintoolsException(line.Contains("PRIVATE KEY")
            ? "This is a private key, which must stay secret. Paste the public key, which starts with ssh-."
            : "This is not a complete public key. It starts with ssh-ed25519 or ssh-rsa and is a single long line.");
        if (Keys.Any(k => k.Key.Data == key.Data))
            throw new WintoolsException("This key is already in the list.");
        _lines.Add(key.ToString());
    }

    public void Remove(AuthorizedKey key) => _lines.RemoveAt(key.Line);
}

/// <summary>The settings file of the SSH server.</summary>
public sealed class SshServerConfig
{
    private readonly List<string> _lines;

    private SshServerConfig(List<string> lines) => _lines = lines;

    public static SshServerConfig Parse(string text) => new([.. text.ReplaceLineEndings("\n").Split('\n')]);

    public string Text => string.Join("\r\n", _lines);

    public int Port => int.TryParse(Get("Port"), out var port) ? port : 22;

    public bool AllowsPasswords => !string.Equals(Get("PasswordAuthentication"), "no", StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether administrators have a list of keys of their own, which is the default on Windows.</summary>
    public bool HasAdministratorKeys => _lines.Any(l => l.TrimStart().StartsWith("AuthorizedKeysFile", StringComparison.OrdinalIgnoreCase)
        && l.Contains("administrators_authorized_keys", StringComparison.OrdinalIgnoreCase));

    /// <summary>Sets an option for everyone: before the first Match, since what follows applies only to some.</summary>
    public void Set(string name, string value)
    {
        var line = Find(name, commented: false) is var used and >= 0 ? used : Find(name, commented: true);
        if (line >= 0)
            _lines[line] = $"{name} {value}";
        else
            _lines.Insert(GlobalEnd, $"{name} {value}");
    }

    private string? Get(string name) => Find(name, commented: false) is var line and >= 0
        ? _lines[line].Trim().Split([' ', '\t', '='], 2, StringSplitOptions.RemoveEmptyEntries).ElementAtOrDefault(1)?.Trim() : null;

    private int GlobalEnd => _lines.FindIndex(l => IsOption(l, "Match")) is var match and >= 0 ? match : _lines.Count;

    private int Find(string name, bool commented) =>
        _lines.FindIndex(0, GlobalEnd, l => IsOption(commented && l.StartsWith('#') ? l[1..] : l, name));

    private static bool IsOption(string line, string name)
    {
        line = line.TrimStart();
        return line.StartsWith(name, StringComparison.OrdinalIgnoreCase) && line.Length > name.Length && line[name.Length] is ' ' or '\t' or '=';
    }
}
