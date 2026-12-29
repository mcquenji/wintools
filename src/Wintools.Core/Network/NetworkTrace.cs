using System.Collections.Concurrent;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.System.Diagnostics.Etw;

namespace Wintools.Core.Network;

/// <summary>
/// Adds up the network traffic of each program from the events the Windows kernel reports. Needs administrator
/// rights. It sees how much is sent, never what.
/// </summary>
internal sealed unsafe class NetworkTrace : IDisposable
{
    public static NetworkTrace Shared { get; } = new();

    private const string SessionName = "Wintools network usage";
    private static readonly Guid KernelNetwork = new("7DD42A49-5329-4832-8DFD-43D979153A88");

    private sealed class Counter
    {
        public long Received;
        public long Sent;
        public (string Name, string? Path)? Program;
    }

    private static readonly ConcurrentDictionary<int, Counter> Counters = new();
    private readonly Lock _gate = new();
    private bool _running;

    public List<AppUsage> Sample()
    {
        lock (_gate)
        {
            if (!_running)
                Start();
        }
        return [.. Counters.Select(pair =>
        {
            // Asked once and remembered, so that a program keeps its name after it has closed.
            var program = pair.Value.Program ??= Processes.Describe(pair.Key);
            return new AppUsage(pair.Key, program.Name, program.Path, Interlocked.Read(ref pair.Value.Received), Interlocked.Read(ref pair.Value.Sent));
        })];
    }

    private void Start()
    {
        // A session outlives a program that crashed, so one may be left over.
        Stop();

        var buffer = Properties(out var properties);
        ulong session;
        try
        {
            properties->Wnode.Flags = PInvoke.WNODE_FLAG_TRACED_GUID;
            properties->Wnode.ClientContext = 1;
            properties->LogFileMode = PInvoke.EVENT_TRACE_REAL_TIME_MODE;
            Check(PInvoke.StartTrace(out session, SessionName, ref *properties));
            _running = true;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }

        const byte informational = 4;
        const ulong ipv4AndIpv6 = 0x30;
        Check(PInvoke.EnableTraceEx2(session, KernelNetwork, (uint)ENABLECALLBACK_ENABLED_STATE.EVENT_CONTROL_CODE_ENABLE_PROVIDER,
            informational, ipv4AndIpv6, 0, 0, null));

        new Thread(Listen) { IsBackground = true, Name = "Network usage" }.Start();
    }

    private static void Listen()
    {
        fixed (char* name = SessionName)
        {
            var log = new EVENT_TRACE_LOGFILEW { LoggerName = name };
            log.Anonymous1.ProcessTraceMode = PInvoke.PROCESS_TRACE_MODE_REAL_TIME | PInvoke.PROCESS_TRACE_MODE_EVENT_RECORD;
            log.Anonymous2.EventRecordCallback = &OnEvent;
            var trace = PInvoke.OpenTrace(ref log);
            // Returns when the session is stopped.
            PInvoke.ProcessTrace(&trace, 1, null, null);
            PInvoke.CloseTrace(trace);
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void OnEvent(EVENT_RECORD* record)
    {
        // 10/11 and 26/27 are TCP over IPv4 and IPv6, 42/43 and 58/59 the same for UDP: first sent, then received.
        var id = record->EventHeader.EventDescriptor.Id;
        var isIpv6 = id is 26 or 27 or 58 or 59;
        if (!isIpv6 && id is not (10 or 11 or 42 or 43) || record->UserDataLength < (isIpv6 ? 24 : 12))
            return;

        // All of them start with the process, the size and the remote address.
        var data = (byte*)record->UserData;
        if (isIpv6 ? *(ulong*)(data + 8) == 0 && *(ulong*)(data + 16) == 0x0100000000000000 : data[8] == 127)
            return; // Stays on this PC.
        var process = *(int*)data;
        var size = *(uint*)(data + 4);

        var counter = Counters.GetOrAdd(process, static _ => new Counter());
        if (id is 10 or 26 or 42 or 58)
            Interlocked.Add(ref counter.Sent, size);
        else
            Interlocked.Add(ref counter.Received, size);
    }

    private static void Stop()
    {
        var buffer = Properties(out var properties);
        PInvoke.ControlTrace(0, SessionName, ref *properties, EVENT_TRACE_CONTROL.EVENT_TRACE_CONTROL_STOP);
        Marshal.FreeHGlobal(buffer);
    }

    private static nint Properties(out EVENT_TRACE_PROPERTIES* properties)
    {
        // Windows writes the name of the session behind the structure.
        var size = sizeof(EVENT_TRACE_PROPERTIES) + 2 * 1024;
        var buffer = Marshal.AllocHGlobal(size);
        new Span<byte>((void*)buffer, size).Clear();
        properties = (EVENT_TRACE_PROPERTIES*)buffer;
        properties->Wnode.BufferSize = (uint)size;
        properties->LoggerNameOffset = (uint)sizeof(EVENT_TRACE_PROPERTIES);
        return buffer;
    }

    private static void Check(WIN32_ERROR error)
    {
        if (error != WIN32_ERROR.NO_ERROR)
            throw new WintoolsException("Windows did not allow measuring the network usage.", new Win32Exception((int)error));
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_running)
                Stop();
            _running = false;
        }
    }
}
