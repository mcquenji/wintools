using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Security;
using Windows.Win32.Security.Authentication.Identity;
using Windows.Win32.System.Power;
using Wintools.Core.Admin;

namespace Wintools.Core.SignIn;

/// <param name="IsAutomatic">Windows signs in by itself when the PC starts.</param>
/// <param name="AutomaticUser">The account it signs in to.</param>
/// <param name="HasReadablePassword">Another tool saved the password where every program can read it.</param>
/// <param name="AsksAfterSleep">Null when this PC does not have the setting.</param>
public sealed record SignInState(bool IsAutomatic, string? AutomaticUser, bool HasReadablePassword, bool? AsksAfterSleep, bool ShowsLockScreen, bool ReopensApps)
{
    /// <summary>The name of the signed-in account.</summary>
    public string User { get; init; } = Environment.UserName;

    /// <summary>The address of the Microsoft account it belongs to, if any.</summary>
    public string? MicrosoftAccount { get; init; }
}

public interface ISignIn
{
    Task<SignInState> LoadAsync();

    /// <summary>Checks the password and turns automatic sign-in on for the current account.</summary>
    Task EnableAsync(string password);
    Task DisableAsync();
    Task SetAsksAfterSleepAsync(bool ask);
    Task SetLockScreenAsync(bool show);
    Task SetReopensAppsAsync(bool reopen);
}

public sealed class WindowsSignIn(IAdmin admin) : ISignIn
{
    private const string UserWinlogon = @"Software\Microsoft\Windows NT\CurrentVersion\Winlogon";

    public Task<SignInState> LoadAsync() => Task.Run(() =>
    {
        using var winlogon = Registry.LocalMachine.OpenSubKey(AutoSignIn.Winlogon);
        using var policy = Registry.LocalMachine.OpenSubKey(AutoSignIn.LockScreenPolicy);
        using var user = Registry.CurrentUser.OpenSubKey(UserWinlogon);
        return new SignInState(
            winlogon?.GetValue("AutoAdminLogon")?.ToString() == "1",
            winlogon?.GetValue("DefaultUserName") as string,
            winlogon?.GetValue("DefaultPassword") is string { Length: > 0 },
            SleepLock.Read(),
            policy?.GetValue("NoLockScreen") is not 1,
            user?.GetValue("RestartApps") is 1)
        { MicrosoftAccount = FindMicrosoftAccount() };
    });

    public async Task EnableAsync(string password)
    {
        var (user, domain) = await Task.Run(() => FindAccount(password));
        await admin.RunAsync(new SetAutoSignIn(user, domain, password));
    }

    public Task DisableAsync() => admin.RunAsync(new ClearAutoSignIn());

    public Task SetAsksAfterSleepAsync(bool ask) => SleepLock.IsPerUser
        ? Task.Run(() => SleepLock.Write(ask))
        : admin.RunAsync(new SetAskAfterSleep(ask));

    public Task SetLockScreenAsync(bool show) => admin.RunAsync(new SetLockScreen(show));

    public Task SetReopensAppsAsync(bool reopen) => Task.Run(() =>
    {
        using var key = Registry.CurrentUser.CreateSubKey(UserWinlogon);
        key.SetValue("RestartApps", reopen ? 1 : 0, RegistryValueKind.DWord);
    });

    /// <summary>
    /// Finds the spelling of the account the password works with. A Microsoft account can be known by its local name
    /// or by its address. Saving a wrong password would leave the PC stuck with an error at every start.
    /// </summary>
    private static (string User, string Domain) FindAccount(string password)
    {
        var candidates = new List<(string, string)> { (Environment.UserName, Environment.UserDomainName) };
        if (FindMicrosoftAccount() is { } address)
            candidates.Add((address, "MicrosoftAccount"));

        var error = WIN32_ERROR.NO_ERROR;
        foreach (var (user, domain) in candidates)
        {
            if (PInvoke.LogonUser(user, domain, password, LOGON32_LOGON.LOGON32_LOGON_INTERACTIVE, LOGON32_PROVIDER.LOGON32_PROVIDER_DEFAULT, out var token))
            {
                token.Dispose();
                return (user, domain);
            }
            error = (WIN32_ERROR)Marshal.GetLastPInvokeError();
            // Windows refuses to check an empty password like this, but only if it is right.
            if (error == WIN32_ERROR.ERROR_ACCOUNT_RESTRICTION && password.Length == 0)
                return (user, domain);
        }
        throw new WintoolsException(error switch
        {
            WIN32_ERROR.ERROR_ACCOUNT_LOCKED_OUT => "Windows has locked the account after too many wrong passwords. Wait a few minutes.",
            WIN32_ERROR.ERROR_LOGON_FAILURE => "The password is not correct. Use the password of the account, not the PIN.",
            _ => new Win32Exception((int)error).Message,
        });
    }

    private static string? FindMicrosoftAccount()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\IdentityCRL\UserExtendedProperties");
        return key?.GetSubKeyNames().FirstOrDefault(name => name.Contains('@'));
    }
}

/// <summary>What Winlogon reads when the PC starts. Changes need administrator rights.</summary>
internal static class AutoSignIn
{
    public const string Winlogon = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon";
    public const string LockScreenPolicy = @"SOFTWARE\Policies\Microsoft\Windows\Personalization";

    public static void Enable(string user, string domain, string password)
    {
        // The protected storage of Windows, which only administrators can read. The plain DefaultPassword value that
        // most guides recommend is readable for every program.
        StorePassword(password);
        using var key = Registry.LocalMachine.OpenSubKey(Winlogon, writable: true)!;
        key.SetValue("DefaultUserName", user);
        key.SetValue("DefaultDomainName", domain);
        key.DeleteValue("DefaultPassword", throwOnMissingValue: false);
        key.DeleteValue("AutoLogonCount", throwOnMissingValue: false);
        key.SetValue("AutoAdminLogon", "1");
    }

    public static void Disable()
    {
        using var key = Registry.LocalMachine.OpenSubKey(Winlogon, writable: true)!;
        key.SetValue("AutoAdminLogon", "0");
        key.DeleteValue("DefaultPassword", throwOnMissingValue: false);
        StorePassword(null);
    }

    public static void SetLockScreen(bool show)
    {
        using var key = Registry.LocalMachine.CreateSubKey(LockScreenPolicy);
        if (show)
            key.DeleteValue("NoLockScreen", throwOnMissingValue: false);
        else
            key.SetValue("NoLockScreen", 1, RegistryValueKind.DWord);
    }

    private static unsafe void StorePassword(string? password)
    {
        const uint createSecret = 0x20;
        var attributes = new LSA_OBJECT_ATTRIBUTES { Length = (uint)sizeof(LSA_OBJECT_ATTRIBUTES) };
        LSA_HANDLE policy;
        Check(PInvoke.LsaOpenPolicy(null, &attributes, createSecret, &policy));
        try
        {
            fixed (char* name = "DefaultPassword", value = password ?? "")
            {
                var key = Text(name, "DefaultPassword".Length);
                var data = Text(value, password?.Length ?? 0);
                var status = PInvoke.LsaStorePrivateData(policy, &key, password is null ? null : &data);
                const int notFound = unchecked((int)0xC0000034);
                if (password is not null || status.Value != notFound)
                    Check(status);
            }
        }
        finally
        {
            PInvoke.LsaClose(policy);
        }

        static LSA_UNICODE_STRING Text(char* text, int length) =>
            new() { Buffer = text, Length = (ushort)(length * 2), MaximumLength = (ushort)(length * 2 + 2) };

        static void Check(NTSTATUS status)
        {
            if (status.Value != 0)
                throw new Win32Exception((int)PInvoke.LsaNtStatusToWinError(status));
        }
    }
}

/// <summary>Whether Windows asks for the password after sleep. Where that is stored depends on how the PC sleeps.</summary>
internal static class SleepLock
{
    private const string Desktop = @"Control Panel\Desktop";
    private static readonly Guid NoSubgroup = new("fea3413e-7e05-4911-9a71-700331f1c294");
    private static readonly Guid ConsoleLock = new("0e796bdb-100d-47d6-a2d5-f7d2daa51f51");

    /// <summary>Modern Standby, where the screen turns off and the PC keeps running, has a setting for each user.</summary>
    public static unsafe bool IsPerUser
    {
        get
        {
            SYSTEM_POWER_CAPABILITIES capabilities;
            return PInvoke.CallNtPowerInformation(POWER_INFORMATION_LEVEL.SystemPowerCapabilities, null, 0, &capabilities, (uint)sizeof(SYSTEM_POWER_CAPABILITIES)).Value == 0
                && capabilities.AoAc;
        }
    }

    public static unsafe bool? Read()
    {
        if (IsPerUser)
        {
            using var key = Registry.CurrentUser.OpenSubKey(Desktop);
            return key?.GetValue("DelayLockInterval") is not int delay || delay != -1;
        }
        using var scheme = Scheme.Active();
        if (scheme is null)
            return null;
        return PInvoke.PowerReadACValueIndex(null, *scheme.Id, NoSubgroup, ConsoleLock, out var value) == WIN32_ERROR.NO_ERROR ? value != 0 : null;
    }

    public static unsafe void Write(bool ask)
    {
        if (IsPerUser)
        {
            using var key = Registry.CurrentUser.CreateSubKey(Desktop);
            key.SetValue("DelayLockInterval", ask ? 0 : -1, RegistryValueKind.DWord);
            return;
        }
        using var scheme = Scheme.Active() ?? throw new WintoolsException("Windows has no active power plan.");
        var value = ask ? 1u : 0u;
        Check((uint)PInvoke.PowerWriteACValueIndex(null, *scheme.Id, NoSubgroup, ConsoleLock, value));
        Check(PInvoke.PowerWriteDCValueIndex(null, *scheme.Id, NoSubgroup, ConsoleLock, value));
        Check((uint)PInvoke.PowerSetActiveScheme(null, *scheme.Id));
    }

    private static void Check(uint error)
    {
        if (error != 0)
            throw new Win32Exception((int)error);
    }

    private sealed unsafe class Scheme(Guid* id) : IDisposable
    {
        public Guid* Id => id;

        public static Scheme? Active()
        {
            return PInvoke.PowerGetActiveScheme(null, out var id) == WIN32_ERROR.NO_ERROR ? new Scheme(id) : null;
        }

        public void Dispose() => PInvoke.LocalFree((HLOCAL)id);
    }
}
