using Wintools.Core.Hosts;
using Wintools.Core.Ssh;

namespace Wintools.Core.Tests;

public sealed class HostsFileTests
{
    private const string Sample = """
        # Copyright (c) 1993-2009 Microsoft Corp.
        #      102.54.94.97     rhino.acme.com          # source server
        #	127.0.0.1       localhost
        # 10.0.0.1 is the router in the office

        127.0.0.1 app.test api.app.test # work
        #192.168.1.5	nas

        """;

    [Fact]
    public void Entries_are_found_and_samples_and_sentences_are_not() =>
        Assert.Equal([("127.0.0.1", "app.test api.app.test", "work", true), ("192.168.1.5", "nas", "", false)],
            HostsFile.Parse(Sample).Entries.Select(e => (e.Address, e.Names, e.Comment, e.IsEnabled)));

    [Fact]
    public void Turning_an_entry_off_and_on_leaves_the_rest_alone()
    {
        var hosts = HostsFile.Parse(Sample);
        hosts.SetEnabled(hosts.Entries[0], false);
        Assert.Contains("\r\n# 127.0.0.1 app.test api.app.test # work\r\n", hosts.Text);
        hosts.SetEnabled(hosts.Entries[0], true);
        Assert.Equal(Sample.ReplaceLineEndings("\r\n"), hosts.Text);
    }

    [Fact]
    public void New_entries_go_to_the_end()
    {
        var hosts = HostsFile.Parse("127.0.0.1 a");
        hosts.Add("::1", "b.test", "");
        Assert.Equal("127.0.0.1 a\r\n::1 b.test\r\n", hosts.Text);
        hosts.Remove(hosts.Entries[0]);
        Assert.Equal("::1 b.test\r\n", hosts.Text);
    }

    [Theory]
    [InlineData("127.0.0.1", "https://app.test")]
    [InlineData("127.0.0.1", "")]
    [InlineData("127", "app.test")]
    [InlineData("app.test", "127.0.0.1")]
    public void Wrong_entries_are_refused(string address, string names) =>
        Assert.Throws<WintoolsException>(() => HostsFile.Parse("").Add(address, names, ""));
}

public sealed class SshConfigTests
{
    private const string Sample = """
        # My servers
        Host web
            HostName 10.0.0.5
            User root
            IdentityFile ~/.ssh/id_ed25519
            ServerAliveInterval 30

        # The one in the cellar
        Host nas
          Port=2222
          HostName nas.local

        Host *
            ForwardAgent no

        """;

    [Fact]
    public void Connections_are_read()
    {
        var hosts = SshConfig.Parse(Sample).Hosts;
        Assert.Equal(["web", "nas", "*"], hosts.Select(h => h.Alias));
        Assert.Equal(new SshHost("web") { HostName = "10.0.0.5", User = "root", KeyFile = "~/.ssh/id_ed25519" }, hosts[0]);
        Assert.Equal("nas.local:2222", hosts[1].Address);
        Assert.True(hosts[2].IsPattern);
    }

    [Fact]
    public void Saving_without_a_change_changes_nothing_important()
    {
        var config = SshConfig.Parse(Sample);
        config.Save("web", config.Hosts[0]);
        Assert.Equal(Sample.ReplaceLineEndings("\n"), config.Text);
    }

    [Fact]
    public void Editing_keeps_options_the_app_does_not_know()
    {
        var config = SshConfig.Parse(Sample);
        config.Save("web", new SshHost("website") { HostName = "example.com", Port = 2200 });
        Assert.Equal(new SshHost("website") { HostName = "example.com", Port = 2200 }, config.Hosts[0]);
        Assert.Contains("ServerAliveInterval 30", config.Text);
        Assert.DoesNotContain("root", config.Text);
    }

    [Fact]
    public void New_connections_come_before_the_one_for_all()
    {
        var config = SshConfig.Parse(Sample);
        config.Save(null, new SshHost("git") { HostName = "git.example.com" });
        Assert.Equal(["web", "nas", "git", "*"], config.Hosts.Select(h => h.Alias));
    }

    [Fact]
    public void The_first_connection_creates_the_file()
    {
        var config = SshConfig.Parse("");
        config.Save(null, new SshHost("a") { HostName = "a.example.com" });
        config.Save(null, new SshHost("b") { HostName = "b.example.com", KeyFile = @"C:\my keys\b" });
        Assert.Equal("Host a\n    HostName a.example.com\n\nHost b\n    HostName b.example.com\n    IdentityFile \"C:\\my keys\\b\"\n", config.Text);
        Assert.Equal(@"C:\my keys\b", config.Hosts[1].KeyFile);
    }

    [Fact]
    public void Removing_keeps_the_comment_of_the_next_one()
    {
        var config = SshConfig.Parse(Sample);
        config.Remove("web");
        Assert.Equal(["nas", "*"], config.Hosts.Select(h => h.Alias));
        Assert.Contains("# The one in the cellar\nHost nas", config.Text);
    }

    [Theory]
    [InlineData("-oProxyCommand=calc", "x")]
    [InlineData("a b", "x")]
    [InlineData("a;b", "x")]
    [InlineData("web", "x")]
    [InlineData("ok", "")]
    [InlineData("ok", "-x")]
    public void Names_that_do_not_work_are_refused(string alias, string address) =>
        Assert.Throws<WintoolsException>(() => SshConfig.Parse(Sample).Save(null, new SshHost(alias) { HostName = address }));
}

public sealed class SshKeyTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("wintools-ssh").FullName;

    public void Dispose() => Directory.Delete(_folder, true);

    [Theory]
    [InlineData("")]
    [InlineData("correct horse \"battery\"")]
    public async Task A_key_is_created_and_found(string passphrase)
    {
        var ssh = new WindowsSsh(null!, null!, _folder);
        await ssh.CreateKeyAsync("id_web", "alex@laptop", passphrase);
        var key = Assert.Single((await ssh.GetKeysAsync()).Keys);
        Assert.Equal(("id_web", "ssh-ed25519", "alex@laptop", true), (key.Name, key.Public.Type, key.Public.Comment, key.HasPrivatePart));
        Assert.Equal(0, (await Tool.RunAsync("ssh-keygen.exe", ["-y", "-P", passphrase, "-f", key.Path])).Code);
        await Assert.ThrowsAsync<WintoolsException>(() => ssh.CreateKeyAsync("id_web", "", ""));
    }

    [Fact]
    public async Task A_key_that_was_never_used_is_deleted_for_good()
    {
        var ssh = new WindowsSsh(null!, null!, _folder);
        await ssh.DeleteKeyAsync(await ssh.CreateKeyAsync("id_web", "", ""), forever: true);
        Assert.Empty(Directory.GetFiles(_folder));
    }
}

public sealed class SshPromptTests
{
    private const string First = "The authenticity of host 'web (10.0.0.5)' can't be established.\nED25519 key fingerprint is SHA256:abc+/1.\nAre you sure you want to continue connecting (yes/no/[fingerprint])? ";

    private static readonly SshHost Web = new("web") { HostName = "10.0.0.5", User = "alex" };

    [Fact]
    public void Only_the_server_the_user_agreed_to_is_trusted()
    {
        using var unknown = new SshPrompts(Web, "secret", null);
        Assert.Equal("no", unknown.Answer(First));
        Assert.Equal("SHA256:abc+/1", unknown.UnknownServer);
        using var other = new SshPrompts(Web, "secret", "SHA256:other");
        Assert.Equal("no", other.Answer(First));
        using var known = new SshPrompts(Web, "secret", "SHA256:abc+/1");
        Assert.Equal("yes", known.Answer(First));
    }

    [Fact]
    public void The_password_is_given_once_and_never_for_a_key()
    {
        using var prompts = new SshPrompts(Web, "secret", null);
        Assert.Null(prompts.Answer("Enter passphrase for key 'C:\\Users\\alex/.ssh/id_ed25519': "));
        Assert.Equal("secret", prompts.Answer("alex@10.0.0.5's password: "));
        Assert.Null(prompts.Answer("(alex@10.0.0.5) Verification code: "));
        Assert.True(prompts.HasAskedCode);
    }

    [Fact]
    public void The_password_does_not_go_to_the_server_in_between()
    {
        using var prompts = new SshPrompts(Web with { Via = "gate" }, "secret", null);
        Assert.Null(prompts.Answer("root@gate.example.com's password: "));
        Assert.True(prompts.HasViaAsked);
        Assert.Equal("secret", prompts.Answer("alex@10.0.0.5's password: "));
    }

    [Theory]
    [InlineData("ssh: connect to host 10.0.0.5 port 22: Connection timed out", true, "blocks SSH")]
    [InlineData("ssh: connect to host 10.0.0.5 port 22: Connection timed out", false, "does not answer")]
    [InlineData("ssh: connect to host 10.0.0.5 port 22: Connection refused", false, "nothing answers on port 22")]
    [InlineData("alex@10.0.0.5: Permission denied (publickey).", false, "does not accept passwords")]
    [InlineData("Connection closed by 10.0.0.5 port 22", false, "wait a few minutes")]
    public void Failures_say_what_to_check(string output, bool answersPing, string expected)
    {
        using var prompts = new SshPrompts(Web, "secret", null);
        Assert.Contains(expected, WindowsSsh.DescribeFailure(Web, prompts, true, output, answersPing));
    }
}

public sealed class SshServerFileTests
{
    private const string Key = "ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIOMqqnkVzrm0SdG6UOoqKLsabgH5C9okWi0dh2l9GKJl";

    [Fact]
    public void A_key_shows_its_fingerprint() =>
        Assert.Equal("SHA256:+DiY3wvvV6TuJJhbpZisF/zLDA0zPMSvHdkr4UvCOqU", PublicKey.Parse(Key + " test key")!.Fingerprint);

    [Fact]
    public void Keys_are_added_turned_off_and_removed()
    {
        var keys = AuthorizedKeys.Parse("# Laptop below\nrestrict,pty ssh-rsa AAAAB3NzaC1yc2EAAAADAQAB old\n");
        keys.Add(Key + " laptop");
        Assert.Equal(["old", "laptop"], keys.Keys.Select(k => k.Key.Comment));

        keys.SetEnabled(keys.Keys[0], false);
        Assert.False(AuthorizedKeys.Parse(keys.Text).Keys[0].IsEnabled);
        keys.SetEnabled(keys.Keys[0], true);
        Assert.Contains("\nrestrict,pty ssh-rsa ", keys.Text);

        Assert.Throws<WintoolsException>(() => keys.Add(Key));
        keys.Remove(keys.Keys[1]);
        Assert.Equal("old", Assert.Single(keys.Keys).Key.Comment);
    }

    [Theory]
    [InlineData("-----BEGIN OPENSSH PRIVATE KEY-----")]
    [InlineData("ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIOMqqnkVzrm0SdG6")]
    [InlineData("hello")]
    public void Anything_else_is_not_a_key(string text) =>
        Assert.Throws<WintoolsException>(() => AuthorizedKeys.Parse("").Add(text));

    [Fact]
    public void Server_settings_replace_the_commented_default_before_any_match()
    {
        var config = SshServerConfig.Parse("#Port 22\r\n#PasswordAuthentication yes\r\nMatch Group administrators\r\n       AuthorizedKeysFile __PROGRAMDATA__/ssh/administrators_authorized_keys\r\n");
        Assert.Equal((22, true, true), (config.Port, config.AllowsPasswords, config.HasAdministratorKeys));
        config.Set("Port", "2200");
        config.Set("PasswordAuthentication", "no");
        config.Set("MaxAuthTries", "3");
        Assert.Equal((2200, false), (config.Port, config.AllowsPasswords));
        Assert.StartsWith("Port 2200\r\nPasswordAuthentication no\r\nMaxAuthTries 3\r\nMatch", config.Text);
    }
}
