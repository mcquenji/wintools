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
    Task CreateKeyAsync(string name, string comment, string passphrase);
    Task DeleteKeyAsync(SshKey key);
    Task StartAgentAsync();

    /// <summary>Unlocks a key in the agent, or removes it from there.</summary>
    Task SetLoadedAsync(SshKey key, bool loaded);

    /// <summary>Whether something answers at the address, without signing in.</summary>
    Task<bool> CanReachAsync(SshHost host);
    void Connect(SshHost host);

    /// <summary>
    /// Opens a terminal that adds the public key to the server, so that it accepts the key from then on. The key file in
    /// <paramref name="host"/> can be the one that worked until now, for servers that do not take passwords.
    /// </summary>
    void SendKey(SshHost host, SshKey key);

    /// <summary>Forgets how the server identified itself, for when it was set up again and SSH refuses to connect.</summary>
    Task ForgetServerAsync(SshHost host);

    Task<SshServerState> GetServerAsync();
    Task InstallServerAsync();
    Task ApplyServerAsync(SshServerSettings settings);
    Task<string> ReadAllowedKeysAsync(bool administrator);
    Task WriteAllowedKeysAsync(bool administrator, string text);
}

/// <param name="sshFolder">Another folder than the user's own, for tests.</param>
public sealed class WindowsSsh(IAdmin admin, IServices services, string dataFolder, string? sshFolder = null) : ISsh
{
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

    public async Task CreateKeyAsync(string name, string comment, string passphrase)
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
    }

    public async Task DeleteKeyAsync(SshKey key)
    {
        if (key.IsLoaded)
            await SetLoadedAsync(key, false);
        foreach (var path in new[] { key.Path, key.Path + ".pub" }.Where(File.Exists))
        {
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

    public void SendKey(SshHost host, SshKey key)
    {
        var alias = CheckedAlias(host);
        // SSH stops trying the usual keys once a connection has its own, but one of them can be the only way in so far.
        var others = new[] { Path.GetFileName(host.KeyFile), "id_ed25519", "id_ecdsa", "id_rsa" }
            .Where(n => n.Length > 0 && n != key.Name).Distinct().Select(n => Path.Combine(Folder, n)).Where(File.Exists);

        // A script instead of a long command, since the terminal and cmd would each want it quoted their own way.
        // Every connection has its own, because cmd reads the file while it runs.
        var script = Path.Combine(dataFolder, $"send-key-{alias}.cmd");
        var publicKey = Path.ChangeExtension(script, ".pub");
        Directory.CreateDirectory(dataFolder);
        File.WriteAllText(publicKey, key.Public + "\n");
        File.WriteAllText(script, SendKeyScript(alias, publicKey, others));
        OpenTerminal(script);
    }

    /// <summary>Does what ssh-copy-id does, which Windows does not have. The files delete themselves at the end.</summary>
    internal static string SendKeyScript(string alias, string publicKey, IEnumerable<string> otherKeys)
    {
        // No double quotes or backslashes, since cmd, ssh and the shell on the server all read them differently.
        const string Add = "umask 077; cd && mkdir -p .ssh && cat > .ssh/wintools-new && touch .ssh/authorized_keys && "
            + "(grep -qxFf .ssh/wintools-new .ssh/authorized_keys || "
            + "(tail -c1 .ssh/authorized_keys | grep -q . && echo >> .ssh/authorized_keys; cat .ssh/wintools-new >> .ssh/authorized_keys)); "
            + "result=$?; rm -f .ssh/wintools-new; exit $result";
        var identities = string.Concat(otherKeys.Select(k => $"-i {Quote(k)} "));
        return $"""
            @echo off
            chcp 65001 >nul
            echo Sending your key to {alias}.
            echo If SSH asks whether you trust the server, type yes. Then enter the password of the server.
            echo.
            ssh {identities}{alias} "exec sh -c '{Add}'" < {Quote(publicKey)}
            if errorlevel 1 (
                echo.
                echo That did not work. To try again, choose "Send a key to the server" in the menu of the connection in Wintools.
            ) else (
                echo.
                echo Done. From now on, "ssh {alias}" signs you in with your key.
            )
            echo.
            pause
            del {Quote(publicKey)} & (goto) 2>nul & del "%~f0"
            """.ReplaceLineEndings("\r\n");

        static string Quote(string path) => $"\"{path.Replace("%", "%%")}\"";
    }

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
