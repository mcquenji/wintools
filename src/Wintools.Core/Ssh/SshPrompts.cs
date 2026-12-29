using System.IO.Pipes;
using System.Text;
using System.Text.RegularExpressions;

namespace Wintools.Core.Ssh;

/// <summary>The first contact with a server. SSH wants to know whether it is the right one.</summary>
public sealed class UnknownServerException(string fingerprint) : WintoolsException($"This PC has not connected to this server before. The server identifies itself as {fingerprint}.")
{
    public string Fingerprint => fingerprint;
}

/// <summary>
/// Answers the questions of SSH without a terminal. SSH starts a program for each question and reads the answer from
/// its output. That program is a second copy of this app, which gets the answer from here over a pipe, so that the
/// password is never on a command line, in an environment variable or in a file.
/// </summary>
public sealed partial class SshPrompts : IDisposable
{
    private const string PipeVariable = "WINTOOLS_SSH_PROMPT";

    private readonly string _pipe = "wintools-ssh-" + Guid.NewGuid().ToString("N");
    private readonly CancellationTokenSource _end = new();
    private readonly SshHost _host;
    private readonly string _password;
    private readonly string? _trusted;

    /// <param name="trusted">The fingerprint of the server the user has agreed to.</param>
    public SshPrompts(SshHost host, string password, string? trusted)
    {
        (_host, _password, _trusted) = (host, password, trusted);
        _ = ListenAsync();
    }

    /// <summary>The fingerprint of a server that nobody has agreed to yet.</summary>
    public string? UnknownServer { get; private set; }

    /// <summary>The server asked for a password.</summary>
    public bool HasAskedPassword { get; private set; }

    /// <summary>The server asked for something else after the password, such as a code from an app.</summary>
    public bool HasAskedCode { get; private set; }

    /// <summary>The connection in between asked for something.</summary>
    public bool HasViaAsked { get; private set; }

    public IReadOnlyDictionary<string, string> GetEnvironment(string program) => new Dictionary<string, string>
    {
        ["SSH_ASKPASS"] = program,
        ["SSH_ASKPASS_REQUIRE"] = "force",
        ["DISPLAY"] = "wintools", // Older versions only ask a program when this is set.
        [PipeVariable] = _pipe,
    };

    internal string? Answer(string question)
    {
        if (question.Contains("authenticity of host"))
        {
            var fingerprint = FingerprintPattern().Match(question).Value;
            if (fingerprint.Length > 0 && fingerprint == _trusted)
                return "yes";
            UnknownServer ??= fingerprint;
            return "no";
        }
        // For one of the other keys that could open the server. There is still the password.
        if (question.Contains("passphrase", StringComparison.OrdinalIgnoreCase) || question.StartsWith("Enter PIN"))
            return null;
        // The password must not go to the server in between.
        if (_host.Via.Length > 0 && !question.Contains($"@{_host.HostName}", StringComparison.OrdinalIgnoreCase))
        {
            HasViaAsked = true;
            return null;
        }
        if (HasAskedPassword)
        {
            HasAskedCode |= CodePattern().IsMatch(question);
            return null;
        }
        HasAskedPassword = true;
        return _password.Length > 0 ? _password : null;
    }

    private async Task ListenAsync()
    {
        try
        {
            while (true)
            {
                await using var pipe = new NamedPipeServerStream(_pipe, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(_end.Token);
                try
                {
                    using var reader = new StreamReader(pipe, Encoding.UTF8, leaveOpen: true);
                    var question = await reader.ReadLineAsync(_end.Token);
                    var answer = question is null ? null : Answer(Encoding.UTF8.GetString(Convert.FromBase64String(question)));
                    await using var writer = new StreamWriter(pipe, new UTF8Encoding(false), leaveOpen: true);
                    await writer.WriteLineAsync(answer is null ? "" : "=" + answer);
                }
                catch (Exception e) when (e is IOException or FormatException)
                {
                    // SSH ended before it got the answer.
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    public void Dispose() => _end.Cancel();

    /// <summary>In the copy that SSH starts: passes the question on and prints the answer. Null in any other copy.</summary>
    public static int? AnswerIfAsked(string[] args)
    {
        if (Environment.GetEnvironmentVariable(PipeVariable) is not { Length: > 0 } name)
            return null;
        try
        {
            using var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.CurrentUserOnly);
            pipe.Connect(5000);
            using var writer = new StreamWriter(pipe, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
            writer.WriteLine(Convert.ToBase64String(Encoding.UTF8.GetBytes(string.Join(' ', args))));
            using var reader = new StreamReader(pipe, Encoding.UTF8, leaveOpen: true);
            if (reader.ReadLine() is not ['=', .. var answer])
                return 1;
            using var output = Console.OpenStandardOutput();
            output.Write(Encoding.UTF8.GetBytes(answer + "\n"));
            return 0;
        }
        catch (Exception e) when (e is IOException or TimeoutException or UnauthorizedAccessException)
        {
            return 1;
        }
    }

    [GeneratedRegex(@"SHA256:[A-Za-z0-9+/=]+")]
    private static partial Regex FingerprintPattern();

    [GeneratedRegex("code|token|otp|factor", RegexOptions.IgnoreCase)]
    private static partial Regex CodePattern();
}
