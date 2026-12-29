using Microsoft.Win32;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.WindowsAndMessaging;
using Wintools.Core.Admin;

namespace Wintools.Core.Variables;

/// <summary>The variables Windows itself uses.</summary>
public sealed class RegistryVariables(IAdmin admin, string userPath = RegistryVariables.UserKey) : IVariableBackend
{
    private const string UserKey = "Environment";
    private const string MachineKey = @"SYSTEM\CurrentControlSet\Control\Session Manager\Environment";

    public IReadOnlyList<Variable> Read(Scope scope)
    {
        using var key = scope == Scope.User ? Registry.CurrentUser.OpenSubKey(userPath) : Registry.LocalMachine.OpenSubKey(MachineKey);
        if (key is null)
            return [];
        return [.. key.GetValueNames().Where(name => name.Length > 0).Select(name =>
        {
            var kind = key.GetValueKind(name);
            return kind is RegistryValueKind.String or RegistryValueKind.ExpandString
                ? new Variable(scope, name, (string)key.GetValue(name, "", RegistryValueOptions.DoNotExpandEnvironmentNames)!, kind == RegistryValueKind.ExpandString)
                : null;
        }).OfType<Variable>()];
    }

    public async Task WriteAsync(Scope scope, string name, string? value, bool expandable)
    {
        if (scope == Scope.Machine)
        {
            await admin.RunAsync(new WriteMachineVariable(name, value, expandable));
        }
        else
        {
            using var key = Registry.CurrentUser.CreateSubKey(userPath);
            Write(key, name, value, expandable);
        }
        await Task.Run(Announce);
    }

    internal static void WriteMachine(string name, string? value, bool expandable)
    {
        using var key = Registry.LocalMachine.OpenSubKey(MachineKey, writable: true)!;
        Write(key, name, value, expandable);
    }

    private static void Write(RegistryKey key, string name, string? value, bool expandable)
    {
        if (VariableService.CheckName(name) is { } problem)
            throw new WintoolsException(problem);
        if (value is null)
            key.DeleteValue(name, throwOnMissingValue: false);
        else
            key.SetValue(name, value, expandable ? RegistryValueKind.ExpandString : RegistryValueKind.String);
    }

    /// <summary>Tells running programs, above all the taskbar, so that apps started from now on get the change.</summary>
    private static unsafe void Announce()
    {
        fixed (char* area = "Environment")
        {
            PInvoke.SendMessageTimeout(HWND.HWND_BROADCAST, PInvoke.WM_SETTINGCHANGE, 0, (LPARAM)(nint)area,
                SEND_MESSAGE_TIMEOUT_FLAGS.SMTO_ABORTIFHUNG, 1000, null);
        }
    }
}
