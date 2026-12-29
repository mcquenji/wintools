using System.Diagnostics;
using System.Net.Sockets;
using System.ServiceProcess;
using Wintools.Core.Admin;
using Wintools.Core.Services;

namespace Wintools.Core.Ssh;

/// <param name="Path">The private key file. The public key has the same name with .pub.</param>
/// <param name="IsLoaded">The key is unlocked in the SSH agent, so it works without its passphrase.</param>
public sealed record SshKey(string Path, PublicKey Public, DateTime Created, bool IsLoaded, bool HasPrivatePart)
{
    public string Name => System.IO.Path.GetFileName(Path);
}

public sealed record SshKeyList(IReadOnlyList<SshKey> Keys, bool IsAgentRunning);

public interface ISsh
{
    Task<string> ReadConfigAsync();
    Task WriteConfigAsync(string text);
    Task<SshKeyList> GetKeysAsync();
    Task<SshKey> CreateKeyAsync(string name, string comment, string passphrase);

    /// <param name="forever">Not to the recycle bin, for a key that was never used.</param>
    Task DeleteKeyAsync(SshKey key, bool forever = false);
    Task StartAgentAsync();

    /// <summary>Unlocks a key in the agent, or removes it from there.</summary>
    Task SetLoadedAsync(SshKey key, bool loaded);

    /// <summary>Whether something answers at the address, without signing in.</summary>
    Task<bool> CanReachAsync(SshHost host);
    void Connect(SshHost host);

    /// <summary>
    /// Adds the public key to the server, so that it accepts the key from then on. The connection does not have to be
    /// saved yet. Its key file can be the one that worked until now, for servers that do not take passwords.
    /// </summary>
    /// <param name="trusted">The fingerprint of the server, once the user agreed to it.</param>
    /// <exception cref="UnknownServerException">The user has to agree to the server first.</exception>
    Task SendKeyAsync(SshHost host, SshKey key, string password, string? trusted);

    /// <summary>Forgets how the server identified itself, for when it was set up again and SSH refuses to connect.</summary>
    Task ForgetServerAsync(SshHost host);

    Task<SshServerState> GetServerAsync();
    Task InstallServerAsync();
    Task ApplyServerAsync(SshServerSettings settings);
    Task<string> ReadAllowedKeysAsync(bool administrator);
    Task WriteAllowedKeysAsync(bool administrator, string text);
}

/// <param name="sshFolder">Another folder than the user's own, for tests.</param>
public sealed class WindowsSsh(IAdmin admin, IServices services, string? sshFolder = null) : ISsh
{
    /// <summary>The program SSH starts to ask for a password. It has to call <see cref="SshPrompts.AnswerIfAsked"/>.</summary>
    public string PromptProgram { get; init; } = Environment.ProcessPath!;

    /// <summary>More arguments for SSH, for tests.</summary>
    public IReadOnlyList<string> MoreArguments { get; init; } = [];

    private string Folder { get; } = sshFolder ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ssh");
    private string ConfigPath => Path.Combine(Folder, "config");
    private string AllowedKeysPath => Path.Combine(Folder, "authorized_keys");

    public Task<string> ReadConfigAsync() => Read(ConfigPath);

    public Task WriteConfigAsync(string text) => Task.Run(() => SafeFile.Write(ConfigPath, text));

    public async Task<SshKeyList> GetKeysAsync()
    {
        var (code, loaded) = await Tool.RunAsync("ssh-add.exe", ["-l"]);
        const int noAgent = 2;
        return new SshKeyList(await Task.Run(() => List(code == 0 ? loaded : "")), code != noAgent);
    }

    private List<SshKey> List(string loaded)
    {
        if (!Directory.Exists(Folder))
            return [];
        return [.. new DirectoryInfo(Folder).EnumerateFiles("*.pub").Select(file =>
        {
            var path = Path.ChangeExtension(file.FullName, null);
            return PublicKey.Parse(File.ReadLines(file.FullName).FirstOrDefault() ?? "") is { } key
                ? new SshKey(path, key, file.CreationTime, loaded.Contains(key.Fingerprint), File.Exists(path)) : null;
        }).OfType<SshKey>().OrderBy(k => k.Name)];
    }

    public async Task<SshKey> CreateKeyAsync(string name, string comment, string passphrase)
    {
        name = name.Trim();
        if (name.Length == 0 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.Contains(' '))
            throw new WintoolsException("Enter a file name without spaces, such as id_ed25519.");
        var path = Path.Combine(Folder, name);
        if (File.Exists(path) || File.Exists(path + ".pub"))
            throw new WintoolsException($"There already is a key called “{name}”.");
        if (passphrase.Length is > 0 and < 5)
            throw new WintoolsException("The passphrase needs at least 5 characters.");

        Directory.CreateDirectory(Folder);
        var (code, output) = await Tool.RunAsync("ssh-keygen.exe", ["-q", "-t", "ed25519", "-f", path, "-C", comment.Trim(), "-N", passphrase]);
        if (code != 0)
            throw new WintoolsException("The key could not be created.", new InvalidOperationException(output));
        return List("").First(k => k.Name == name);
    }

    public async Task DeleteKeyAsync(SshKey key, bool forever)
    {
        if (key.IsLoaded)
            await SetLoadedAsync(key, false);
        foreach (var path in new[] { key.Path, key.Path + ".pub" }.Where(File.Exists))
        {
            if (forever)
            {
                File.Delete(path);
                continue;
            }
            var file = await Windows.Storage.StorageFile.GetFileFromPathAsync(path);
            await file.DeleteAsync(Windows.Storage.StorageDeleteOption.Default); // To the recycle bin.
        }
    }

    public async Task StartAgentAsync()
    {
        await services.SetStartAsync("ssh-agent", ServiceStart.Automatic);
        await services.RunAsync("ssh-agent", ServiceAction.Start);
    }

    public async Task SetLoadedAsync(SshKey key, bool loaded)
    {
        if (!loaded)
        {
            await Tool.RunAsync("ssh-add.exe", ["-d", key.Path + ".pub"]);
            return;
        }

        // Without a passphrase this just works. Otherwise ssh-add needs a terminal to ask for it.
        var (code, _) = await Tool.RunAsync("ssh-add.exe", [key.Path], TimeSpan.FromSeconds(5)).ContinueWith(t => t.IsCompletedSuccessfully ? t.Result : (1, ""));
        if (code != 0)
            OpenTerminal("ssh-add.exe", key.Path);
    }

    public async Task<bool> CanReachAsync(SshHost host)
    {
        using var client = new TcpClient();
        using var limit = new CancellationTokenSource(4000);
        try
        {
            await client.ConnectAsync(host.HostName.Length > 0 ? host.HostName : host.Alias, host.Port, limit.Token);
            return true;
        }
        catch (Exception e) when (e is SocketException or OperationCanceledException)
        {
            return false;
        }
    }

    public void Connect(SshHost host) => OpenTerminal("ssh.exe", CheckedAlias(host));

    public async Task SendKeyAsync(SshHost host, SshKey key, string password, string? trusted)
    {
        if (SshConfig.Check(host) is { } problem)
            throw new WintoolsException(problem);

        // What ssh-copy-id does, which Windows does not have.
        // No double quotes or backslashes, since the shells on servers read them differently.
        const string Add = "umask 077; cd && mkdir -p .ssh && cat > .ssh/wintools-new && touch .ssh/authorized_keys && "
            + "(grep -qxFf .ssh/wintools-new .ssh/authorized_keys || "
            + "(tail -c1 .ssh/authorized_keys | grep -q . && echo >> .ssh/authorized_keys; cat .ssh/wintools-new >> .ssh/authorized_keys)); "
            + "result=$?; rm -f .ssh/wintools-new; exit $result";
        List<string> arguments = [.. MoreArguments, "-T", "-o", "ConnectTimeout=10", "-o", "NumberOfPasswordPrompts=1", "-o", $"HostName={host.HostName}", "-p", host.Port.ToString()];
        if (host.User.Length > 0)
            arguments.AddRange(["-l", host.User]);
        if (host.Via.Length > 0)
            arguments.AddRange(["-o", $"ProxyJump={host.Via}"]);
        // SSH stops trying the usual keys once a connection has its own, but one of them can be the only way in so far.
        foreach (var other in new[] { Path.GetFileName(host.KeyFile), "id_ed25519", "id_ecdsa", "id_rsa" }.Where(n => n.Length > 0 && n != key.Name).Distinct())
        {
            if (File.Exists(Path.Combine(Folder, other)))
                arguments.AddRange(["-i", Path.Combine(Folder, other)]);
        }
        arguments.AddRange([host.Alias, $"exec sh -c '{Add}'"]);

        using var prompts = new SshPrompts(host, password, trusted);
        int code;
        string output;
        try
        {
            (code, output) = await Tool.RunAsync(Program, arguments, TimeSpan.FromSeconds(45), key.Public + "\n", prompts.GetEnvironment(PromptProgram));
        }
        catch (System.TimeoutException e)
        {
            throw new WintoolsException("The server took too long to answer. Try again.", e);
        }
        if (code == 0)
            return;
        if (prompts.UnknownServer is { Length: > 0 } fingerprint)
            throw new UnknownServerException(fingerprint);
        var answersPing = host.Via.Length == 0 && output.Contains("timed out") && await AnswersPingAsync(host.HostName);
        throw new WintoolsException(DescribeFailure(host, prompts, password.Length > 0, output, answersPing), new InvalidOperationException(output));
    }

    internal static string DescribeFailure(SshHost host, SshPrompts prompts, bool hasPassword, string output, bool answersPing) => output switch
    {
        _ when output.Contains("Could not resolve") => "There is no server with this address. Check it for typing mistakes.",
        _ when output.Contains("timed out") && answersPing =>
            $"{host.HostName} is on, but does not answer on port {host.Port}. Its firewall probably blocks SSH, or SSH uses another port.",
        _ when output.Contains("timed out") || output.Contains("unreachable") || output.Contains("No route") =>
            $"{host.HostName} does not answer. Check the address, and that the server is on and in a network this PC can reach.",
        _ when output.Contains("refused") => $"{host.HostName} is on, but nothing answers on port {host.Port}. Check the port, and that SSH is installed and running there.",
        _ when output.Contains("IDENTIFICATION HAS CHANGED") =>
            "The server identifies itself differently than before. That is normal after you set it up again. If so, choose “Accept a changed server” in the menu of the saved connection.",
        _ when prompts.HasViaAsked => $"“{host.Via}” asks for a password itself. Send a key to that connection first.",
        _ when prompts.HasAskedCode => "The server also asks for a code, which Wintools cannot enter. Add the public key on the server yourself.",
        _ when prompts.HasAskedPassword && !hasPassword => "Enter the password of the server.",
        _ when prompts.HasAskedPassword => "The server did not accept this user name and password."
            + (host.User is "root" ? " Many servers never accept a password for root, so try another user." : ""),
        _ when output.Contains("Permission denied") => "The server does not accept passwords, and none of your keys either. Add the public key on the server yourself.",
        _ when output.Contains("not recognized") => "This looks like a Windows server. Wintools can only send keys to Linux and macOS servers.",
        _ when output.Contains("UNKNOWN port") => $"The way through “{host.Via}” does not work. Check that connection first.",
        _ when output.Contains("Connection closed") || output.Contains("Connection reset") || output.Contains("Not allowed at this time") =>
            "The server ended the connection. Many do that for a while after wrong passwords, so wait a few minutes and try again.",
        _ => "The key could not be sent. " + output.Split('\n')[^1].Trim(),
    };

    private static async Task<bool> AnswersPingAsync(string address)
    {
        try
        {
            using var ping = new System.Net.NetworkInformation.Ping();
            return (await ping.SendPingAsync(address, 1500)).Status == System.Net.NetworkInformation.IPStatus.Success;
        }
        catch (Exception e) when (e is System.Net.NetworkInformation.PingException or SocketException)
        {
            return false;
        }
    }

    /// <summary>The one that is part of Windows, since others can come first in Path.</summary>
    private static string Program => Path.Combine(Environment.SystemDirectory, @"OpenSSH\ssh.exe") is var path && File.Exists(path) ? path : "ssh.exe";

    public async Task ForgetServerAsync(SshHost host)
    {
        var name = host.HostName.Length > 0 ? host.HostName : host.Alias;
        foreach (var known in new[] { name, $"[{name}]:{host.Port}" })
            await Tool.RunAsync("ssh-keygen.exe", ["-R", known]);
    }

    public Task<SshServerState> GetServerAsync() => Task.Run(SshServer.Read);

    public Task InstallServerAsync() => admin.RunAsync(new InstallSshServer());

    public Task ApplyServerAsync(SshServerSettings settings) => admin.RunAsync(new ConfigureSshServer(settings));

    public async Task<string> ReadAllowedKeysAsync(bool administrator) =>
        administrator ? await admin.RunAsync(new ReadAdministratorKeys()) ?? "" : await Read(AllowedKeysPath);

    public Task WriteAllowedKeysAsync(bool administrator, string text) =>
        administrator ? admin.RunAsync(new WriteAdministratorKeys(text)) : Task.Run(() => SafeFile.Write(AllowedKeysPath, text));

    private static Task<string> Read(string path) => Task.Run(() => File.Exists(path) ? File.ReadAllText(path) : "");

    /// <summary>The name goes on a command line. One that was not written by this app could be read as an option there.</summary>
    private static string CheckedAlias(SshHost host) =>
        SshConfig.Check(host with { HostName = "x", User = "", KeyFile = "", Via = "", Port = 22 }) is null ? host.Alias
            : throw new WintoolsException("The name of this connection has characters that do not work here. Rename it first.");

    private static void OpenTerminal(params string[] command)
    {
        var terminal = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\WindowsApps\wt.exe");
        var start = new ProcessStartInfo { UseShellExecute = true };
        IEnumerable<string> arguments = command;
        if (File.Exists(terminal))
        {
            start.FileName = terminal;
            // Without this the window could open as a tab in a terminal that is busy with something else.
            arguments = ["-w", "new", .. command];
        }
        else
        {
            start.FileName = command[0];
            arguments = command.Skip(1);
        }
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);
        Process.Start(start)?.Dispose();
    }
}
