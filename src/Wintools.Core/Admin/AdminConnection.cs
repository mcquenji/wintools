using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Windows.Win32;

namespace Wintools.Core.Admin;

/// <summary>Carries out changes that need administrator rights.</summary>
public interface IAdmin
{
    /// <summary>Whether a command would run without Windows asking for permission first.</summary>
    bool IsReady { get; }

    Task<string?> RunAsync(AdminCommand command);
}

/// <summary>
/// The app itself never runs as administrator. The first change that needs it starts a second copy of the program
/// with administrator rights, which Windows asks about once. That copy accepts only the commands in
/// <see cref="AdminCommand"/>, only from the app that started it, and ends together with the app.
/// </summary>
public sealed class AdminConnection : IAdmin, IDisposable
{
    public const string HelperArgument = "--admin-helper";

    private sealed record Request(int Id, AdminCommand Command);

    private sealed record Response(int Id, string? Result, string? Error);

    private readonly SemaphoreSlim _connecting = new(1, 1);
    private readonly SemaphoreSlim _writing = new(1, 1);
    private readonly ConcurrentDictionary<int, TaskCompletionSource<string?>> _waiting = new();
    private NamedPipeServerStream? _pipe;
    private StreamWriter? _writer;
    private int _lastId;

    public bool IsReady => Environment.IsPrivilegedProcess || _pipe is { IsConnected: true };

    public async Task<string?> RunAsync(AdminCommand command)
    {
        if (Environment.IsPrivilegedProcess)
            return await Task.Run(command.ExecuteAsync);

        await ConnectAsync();
        var id = Interlocked.Increment(ref _lastId);
        var answer = _waiting[id] = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            await WriteLineAsync(_writer!, _writing, new Request(id, command));
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException)
        {
            _waiting.TryRemove(id, out _);
            throw new WintoolsException("The connection to the part of Wintools that makes this change was lost. Try again.", e);
        }
        return await answer.Task;
    }

    private async Task ConnectAsync()
    {
        await _connecting.WaitAsync();
        try
        {
            if (_pipe is { IsConnected: true })
                return;
            _pipe?.Dispose();
            _pipe = null;

            var name = "wintools-" + Guid.NewGuid().ToString("N");
            var security = new PipeSecurity();
            security.AddAccessRule(new PipeAccessRule(WindowsIdentity.GetCurrent().User!, PipeAccessRights.FullControl, AccessControlType.Allow));
            // The permission prompt can be answered with another administrator's account.
            security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
                PipeAccessRights.ReadWrite, AccessControlType.Allow));
            var pipe = NamedPipeServerStreamAcl.Create(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous | PipeOptions.FirstPipeInstance, 0, 0, security);

            try
            {
                using var helper = await Task.Run(() => Process.Start(new ProcessStartInfo(Environment.ProcessPath!)
                {
                    UseShellExecute = true,
                    Verb = "runas",
                    WindowStyle = ProcessWindowStyle.Hidden,
                    Arguments = $"{HelperArgument} {name} {Environment.ProcessId}",
                })) ?? throw new WintoolsException("Wintools could not ask Windows for permission.");

                using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                await pipe.WaitForConnectionAsync(limit.Token);
                if (!PInvoke.GetNamedPipeClientProcessId(pipe.SafePipeHandle, out var client) || client != helper.Id)
                    throw new WintoolsException("Another program tried to interfere with this change, so it was stopped.");
            }
            catch (Win32Exception e) when (e.NativeErrorCode == 1223) // The prompt was declined.
            {
                pipe.Dispose();
                throw new PermissionDeclinedException();
            }
            catch (OperationCanceledException)
            {
                pipe.Dispose();
                throw new TimeoutException();
            }
            catch
            {
                pipe.Dispose();
                throw;
            }

            _pipe = pipe;
            _writer = new StreamWriter(pipe, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
            _ = ReceiveAsync(pipe);
        }
        finally
        {
            _connecting.Release();
        }
    }

    private async Task ReceiveAsync(NamedPipeServerStream pipe)
    {
        try
        {
            using var reader = new StreamReader(pipe, Encoding.UTF8, false, leaveOpen: true);
            while (await reader.ReadLineAsync() is { } line)
            {
                var response = JsonSerializer.Deserialize<Response>(line)!;
                if (!_waiting.TryRemove(response.Id, out var answer))
                    continue;
                if (response.Error is null)
                    answer.TrySetResult(response.Result);
                else
                    answer.TrySetException(new WintoolsException(response.Error));
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or JsonException)
        {
            // Handled below, like the helper ending normally.
        }
        pipe.Dispose();
        foreach (var id in _waiting.Keys)
        {
            if (_waiting.TryRemove(id, out var answer))
                answer.TrySetException(new WintoolsException("The change was interrupted. Check whether it was made, and try again."));
        }
    }

    private static async Task WriteLineAsync<T>(StreamWriter writer, SemaphoreSlim gate, T message)
    {
        var line = JsonSerializer.Serialize(message);
        await gate.WaitAsync();
        try
        {
            await writer.WriteLineAsync(line);
        }
        finally
        {
            gate.Release();
        }
    }

    public void Dispose() => _pipe?.Dispose();

    /// <summary>The other end: what the copy with administrator rights does until the app closes.</summary>
    public static async Task<int> RunHelperAsync(string pipeName, int appId)
    {
        await using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous, TokenImpersonationLevel.Anonymous);
        await pipe.ConnectAsync(10_000);

        // Only the app that asked for this helper may use it, and only if it is this very program.
        if (!PInvoke.GetNamedPipeServerProcessId(pipe.SafePipeHandle, out var server) || server != appId)
            return 1;
        using (var app = Process.GetProcessById(appId))
        {
            if (!string.Equals(app.MainModule?.FileName, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase))
                return 1;
        }

        using var reader = new StreamReader(pipe, Encoding.UTF8, false, leaveOpen: true);
        await using var writer = new StreamWriter(pipe, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
        var writing = new SemaphoreSlim(1, 1);
        try
        {
            while (await reader.ReadLineAsync() is { } line)
            {
                var request = JsonSerializer.Deserialize<Request>(line)!;
                _ = Task.Run(() => AnswerAsync(request));
            }
        }
        catch (IOException)
        {
            // The app has closed.
        }
        Network.NetworkTrace.Shared.Dispose();
        return 0;

        async Task AnswerAsync(Request request)
        {
            Response response;
            try
            {
                response = new Response(request.Id, await request.Command.ExecuteAsync(), null);
            }
            catch (Exception e)
            {
                response = new Response(request.Id, null, Errors.Describe(e));
            }
            try
            {
                await WriteLineAsync(writer, writing, response);
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException)
            {
                // Nobody is waiting for the answer any more.
            }
        }
    }
}
