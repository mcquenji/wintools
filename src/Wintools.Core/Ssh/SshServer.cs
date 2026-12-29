using System.Security.AccessControl;
using System.Security.Principal;
using System.ServiceProcess;
using Wintools.Core.Services;

namespace Wintools.Core.Ssh;

public sealed record SshServerSettings(bool IsOn, int Port, bool AllowsPasswords);

/// <param name="Settings">Null when the server is not installed.</param>
/// <param name="UsesAdministratorKeys">The account is an administrator, and those have a list of keys of their own.</param>
public sealed record SshServerState(SshServerSettings? Settings, bool UsesAdministratorKeys);

/// <summary>The SSH server of Windows, which lets other devices sign in to this PC. Changes need administrator rights.</summary>
internal static class SshServer
{
    private const string Service = "sshd";
    private const string FirewallRule = "Wintools-SSH-Server";
    private static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "ssh");
    private static readonly string ConfigPath = Path.Combine(Folder, "sshd_config");
    private static readonly string AdministratorKeysPath = Path.Combine(Folder, "administrators_authorized_keys");
    private static readonly string Program = Path.Combine(Environment.SystemDirectory, @"OpenSSH\sshd.exe");

    public static SshServerState Read()
    {
        using var service = ServiceController.GetServices().FirstOrDefault(s => s.ServiceName == Service);
        if (service is null)
            return new SshServerState(null, false);
        // The file is created when the server starts for the first time.
        var config = SshServerConfig.Parse(File.Exists(ConfigPath) ? File.ReadAllText(ConfigPath) : "");
        return new SshServerState(
            new SshServerSettings(service.Status is ServiceControllerStatus.Running or ServiceControllerStatus.StartPending, config.Port, config.AllowsPasswords),
            IsAdministrator() && (config.HasAdministratorKeys || !File.Exists(ConfigPath)));
    }

    public static async Task InstallAsync()
    {
        var (code, output) = await Tool.RunAsync("dism.exe",
            ["/Online", "/Add-Capability", "/CapabilityName:OpenSSH.Server~~~~0.0.1.0", "/NoRestart", "/English"], TimeSpan.FromMinutes(15));
        const int restartNeeded = 3010;
        if (code is not (0 or restartNeeded))
            throw new WintoolsException("Windows could not install the SSH server. Check the internet connection and try again.", new InvalidOperationException(output));
    }

    public static async Task ApplyAsync(SshServerSettings settings)
    {
        if (settings.Port is < 1 or > 65535)
            throw new WintoolsException("The port is a number from 1 to 65535.");

        if (!File.Exists(ConfigPath) && settings.IsOn)
            ServiceControl.Run(Service, ServiceAction.Start);

        if (File.Exists(ConfigPath))
        {
            var before = await File.ReadAllTextAsync(ConfigPath);
            var config = SshServerConfig.Parse(before);
            if (config.Port != settings.Port)
                config.Set("Port", settings.Port.ToString());
            if (config.AllowsPasswords != settings.AllowsPasswords)
                config.Set("PasswordAuthentication", settings.AllowsPasswords ? "yes" : "no");
            if (config.Text != before.ReplaceLineEndings("\r\n"))
            {
                await File.WriteAllTextAsync(ConfigPath, config.Text);
                // A server that does not start again could lock the user out, so let it check the file first.
                var (code, output) = await Tool.RunAsync(Program, ["-t"]);
                if (code != 0)
                {
                    await File.WriteAllTextAsync(ConfigPath, before);
                    throw new WintoolsException("The SSH server did not accept the settings, so they were not changed.", new InvalidOperationException(output));
                }
            }
        }

        await OpenFirewallAsync(settings);
        ServiceControl.SetStart(Service, settings.IsOn ? ServiceStart.Automatic : ServiceStart.Manual);
        ServiceControl.Run(Service, settings.IsOn ? ServiceAction.Restart : ServiceAction.Stop);
    }

    public static string ReadAdministratorKeys() => File.Exists(AdministratorKeysPath) ? File.ReadAllText(AdministratorKeysPath) : "";

    public static void WriteAdministratorKeys(string text)
    {
        // Only real keys, since this file decides who gets in as an administrator.
        if (text.Split('\n').Any(l => l.Trim().Length > 0 && !l.TrimStart().StartsWith('#') && PublicKey.Parse(l) is null))
            throw new WintoolsException("The list contains something that is not a key.");
        File.WriteAllText(AdministratorKeysPath, text);

        // The server ignores the file when anyone else may write to it.
        var security = new FileSecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        foreach (var account in new[] { WellKnownSidType.LocalSystemSid, WellKnownSidType.BuiltinAdministratorsSid })
            security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(account, null), FileSystemRights.FullControl, AccessControlType.Allow));
        new FileInfo(AdministratorKeysPath).SetAccessControl(security);
    }

    /// <summary>Windows opens port 22 when it installs the server. Any other port needs a rule of its own.</summary>
    private static async Task OpenFirewallAsync(SshServerSettings settings)
    {
        await Tool.RunAsync("netsh.exe", ["advfirewall", "firewall", "delete", "rule", $"name={FirewallRule}"]);
        if (!settings.IsOn)
            return;
        var (code, _) = await Tool.RunAsync("netsh.exe", ["advfirewall", "firewall", "add", "rule", $"name={FirewallRule}",
            "dir=in", "action=allow", "protocol=TCP", $"localport={settings.Port}", $"program={Program}", "profile=private,domain"]);
        if (code != 0)
            throw new WintoolsException("The firewall could not be opened for the SSH server.");
    }

    /// <summary>Whether the account belongs to the administrators, even though the app runs without their rights.</summary>
    private static bool IsAdministrator()
    {
        using var identity = WindowsIdentity.GetCurrent();
        var administrators = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        return identity.Claims.Any(c => c.Value == administrators.Value);
    }
}
