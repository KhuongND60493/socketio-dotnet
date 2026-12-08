using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace SkyAgent.SocketIoSidecar;

/// <summary>
/// Owns the Node.js socket.io sidecar process: spawns it, keeps a control
/// connection to it, restarts it on crash, and exposes its traffic as plain
/// .NET events/methods. SkyAgent's business logic never talks socket.io or
/// Node directly — it only ever talks to this class.
/// </summary>
public sealed class SocketIoSidecarHost : IAsyncDisposable
{
    private readonly SidecarOptions _options;
    private readonly Action<string> _log;

    private Process? _process;
    private TcpClient? _controlClient;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private CancellationTokenSource? _lifetimeCts;
    private Task? _supervisorTask;
    private volatile bool _stopRequested;

    // Windows-only: a job object every spawned node process gets assigned
    // to, configured to auto-kill its members the moment this handle is
    // closed — including when this .NET process itself dies unexpectedly
    // (crash, Task Manager "End Task"), since Windows closes all of a
    // process's handles on exit. Without this, an abnormally-terminated
    // host leaves node.exe running as an orphan, still holding the control
    // port, so the next launch fails with EADDRINUSE.
    private readonly IntPtr _jobHandle;

    // Outbound commands accepted while the control channel is down (sidecar
    // restarting), flushed in order once it reconnects.
    private readonly OutboundQueue _outboundQueue;

    // socketId -> namespace, for clients the sidecar told us are connected.
    // Used to fire synthetic ClientDisconnected events if the sidecar dies
    // without ever telling us those clients disconnected.
    private readonly ConcurrentDictionary<string, string> _knownClients = new();

    public event EventHandler<ClientConnectedEventArgs>? ClientConnected;
    public event EventHandler<ClientDisconnectedEventArgs>? ClientDisconnected;
    public event EventHandler<ClientEventArgs>? ClientEvent;
    public event EventHandler<SidecarErrorEventArgs>? SidecarErrorReceived;
    public event EventHandler<SidecarProcessEventArgs>? Restarting;

    public SocketIoSidecarHost(SidecarOptions options, Action<string>? log = null)
    {
        _options = options;
        _log = log ?? (_ => { });
        _outboundQueue = new OutboundQueue(options.MaxQueuedCommands);

        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            _jobHandle = Win32JobObject.CreateKillOnCloseJob();
            if (_jobHandle == IntPtr.Zero)
                _log("[sidecar] warning: could not create job object — an abnormally-terminated host may leave node.exe orphaned.");
        }
    }

    /// <summary>Starts the sidecar and the supervisor loop that keeps it alive.</summary>
    public Task StartAsync(CancellationToken cancellationToken = default)
    {
        _stopRequested = false;
        _lifetimeCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _supervisorTask = RunSupervisorAsync(_lifetimeCts.Token);
        return Task.CompletedTask;
    }

    private async Task RunSupervisorAsync(CancellationToken ct)
    {
        var attempt = 0;
        while (!ct.IsCancellationRequested && !_stopRequested)
        {
            try
            {
                await LaunchOnceAsync(ct).ConfigureAwait(false);
                // LaunchOnceAsync only returns once the process has exited
                // (or the control connection died) — treat that as a crash
                // unless we were the ones asking it to stop.
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                _log($"[sidecar] launch attempt failed: {ex.Message}");
            }

            if (_stopRequested || ct.IsCancellationRequested) break;

            var backoff = _options.RestartBackoff[Math.Min(attempt, _options.RestartBackoff.Length - 1)];
            attempt++;
            Restarting?.Invoke(this, new SidecarProcessEventArgs { RestartAttempt = attempt });
            _log($"[sidecar] restarting in {backoff.TotalSeconds}s (attempt {attempt})");
            try { await Task.Delay(backoff, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
        }
    }

    private async Task LaunchOnceAsync(CancellationToken ct)
    {
        var psi = new ProcessStartInfo
        {
            FileName = _options.NodeExecutable,
            Arguments = $"\"{_options.ServerScriptPath}\"",
            WorkingDirectory = _options.WorkingDirectory
                ?? Path.GetDirectoryName(_options.ServerScriptPath),
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        psi.Environment["SOCKETIO_HOST"] = _options.SocketIoHost;
        psi.Environment["SOCKETIO_PORT"] = _options.SocketIoPort.ToString();
        psi.Environment["CONTROL_HOST"] = _options.ControlHost;
        psi.Environment["CONTROL_PORT"] = _options.ControlPort.ToString();

        using var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
        var readyTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var exitedTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        process.OutputDataReceived += (_, e) =>
        {
            if (e.Data is null) return;
            _log($"[sidecar:stdout] {e.Data}");
            if (!readyTcs.Task.IsCompleted && e.Data.Contains("\"type\":\"ready\""))
                readyTcs.TrySetResult();
        };
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is not null) _log($"[sidecar:stderr] {e.Data}");
        };
        process.Exited += (_, _) => exitedTcs.TrySetResult();

        if (!process.Start())
            throw new InvalidOperationException("Failed to start sidecar process.");
        _process = process;

        if (_jobHandle != IntPtr.Zero && !Win32JobObject.TryAssign(_jobHandle, process))
            _log("[sidecar] warning: failed to assign node process to job object — orphan risk on abnormal host exit.");

        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        using var startupCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        startupCts.CancelAfter(_options.StartupTimeout);
        try
        {
            await readyTcs.Task.WaitAsync(startupCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            TryKill(process);
            throw new TimeoutException("Sidecar did not report ready in time.");
        }

        using var controlClient = await ConnectControlChannelAsync(ct).ConfigureAwait(false);
        _controlClient = controlClient;
        await FlushQueueAsync(controlClient, ct).ConfigureAwait(false);

        var readLoop = RunControlReadLoopAsync(controlClient, ct);

        // Block here until either the node process exits or the control
        // connection drops — whichever happens first means this instance
        // is no longer usable and the supervisor should restart it.
        var completed = await Task.WhenAny(exitedTcs.Task, readLoop).ConfigureAwait(false);
        if (completed == readLoop)
        {
            // Control channel died (e.g. node crashed mid-flight); make sure
            // the process is really gone before we loop back and relaunch.
            TryKill(process);
        }

        FireSyntheticDisconnectsAndClear();
        _process = null;
        _controlClient = null;
    }

    private async Task<TcpClient> ConnectControlChannelAsync(CancellationToken ct)
    {
        // The control TCP server starts listening before "ready" is printed,
        // but give it a couple of retries in case of a slow scheduler tick.
        Exception? last = null;
        for (var i = 0; i < 20; i++)
        {
            try
            {
                var client = new TcpClient();
                await client.ConnectAsync(_options.ControlHost, _options.ControlPort, ct).ConfigureAwait(false);
                return client;
            }
            catch (Exception ex)
            {
                last = ex;
                await Task.Delay(100, ct).ConfigureAwait(false);
            }
        }
        throw new IOException("Could not connect to sidecar control channel.", last);
    }

    private async Task RunControlReadLoopAsync(TcpClient client, CancellationToken ct)
    {
        using var reader = new StreamReader(client.GetStream(), Encoding.UTF8);
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var line = await reader.ReadLineAsync().ConfigureAwait(false);
                if (line is null) break; // remote closed
                if (string.IsNullOrWhiteSpace(line)) continue;
                DispatchControlLine(line);
            }
        }
        catch (OperationCanceledException)
        {
            // normal on shutdown
        }
        catch (IOException)
        {
            // connection reset — supervisor will relaunch
        }
    }

    private void DispatchControlLine(string line)
    {
        JsonDocument doc;
        try { doc = JsonDocument.Parse(line); }
        catch (JsonException) { _log($"[sidecar] malformed control line: {line}"); return; }

        using (doc)
        {
            var root = doc.RootElement;
            var type = root.GetProperty("type").GetString();
            switch (type)
            {
                case "connect":
                {
                    var socketId = root.GetProperty("socketId").GetString()!;
                    var ns = root.GetProperty("namespace").GetString()!;
                    _knownClients[socketId] = ns;
                    ClientConnected?.Invoke(this, new ClientConnectedEventArgs
                    {
                        SocketId = socketId,
                        Namespace = ns,
                        Handshake = root.TryGetProperty("handshake", out var hs) ? hs.Clone() : null,
                    });
                    break;
                }

                case "disconnect":
                {
                    var socketId = root.GetProperty("socketId").GetString()!;
                    _knownClients.TryRemove(socketId, out _);
                    ClientDisconnected?.Invoke(this, new ClientDisconnectedEventArgs
                    {
                        SocketId = socketId,
                        Namespace = root.GetProperty("namespace").GetString()!,
                        Reason = root.TryGetProperty("reason", out var r) ? r.GetString() : null,
                    });
                    break;
                }

                case "event":
                    ClientEvent?.Invoke(this, new ClientEventArgs
                    {
                        SocketId = root.GetProperty("socketId").GetString()!,
                        Namespace = root.GetProperty("namespace").GetString()!,
                        EventName = root.GetProperty("event").GetString()!,
                        Data = root.GetProperty("data").Clone(),
                        AckId = root.TryGetProperty("ackId", out var a) && a.ValueKind != JsonValueKind.Null
                            ? a.GetString() : null,
                    });
                    break;

                case "error":
                    SidecarErrorReceived?.Invoke(this, new SidecarErrorEventArgs
                    {
                        SocketId = root.TryGetProperty("socketId", out var sid) ? sid.GetString() : null,
                        Message = root.GetProperty("message").GetString()!,
                    });
                    break;

                case "pong":
                    break; // health-check response, nothing to do

                default:
                    _log($"[sidecar] unrecognized control message type: {type}");
                    break;
            }
        }
    }

    // --- Outbound commands -------------------------------------------------

    public Task EmitToSocketAsync(string socketId, string eventName, object? data, CancellationToken ct = default) =>
        SendAsync(new { type = "emit", target = new { kind = "socket", id = socketId }, @event = eventName, data }, ct);

    public Task EmitToRoomAsync(string room, string eventName, object? data, CancellationToken ct = default) =>
        SendAsync(new { type = "emit", target = new { kind = "room", room }, @event = eventName, data }, ct);

    public Task BroadcastAsync(string eventName, object? data, CancellationToken ct = default) =>
        SendAsync(new { type = "emit", target = new { kind = "broadcast" }, @event = eventName, data }, ct);

    /// <summary>Resolves a pending client ack previously surfaced via <see cref="ClientEvent"/>.</summary>
    public Task AckAsync(string ackId, object? data, CancellationToken ct = default) =>
        SendAsync(new { type = "ack", ackId, data }, ct);

    public Task JoinRoomAsync(string socketId, string room, CancellationToken ct = default) =>
        SendAsync(new { type = "join", socketId, room }, ct);

    public Task LeaveRoomAsync(string socketId, string room, CancellationToken ct = default) =>
        SendAsync(new { type = "leave", socketId, room }, ct);

    public Task DisconnectClientAsync(string socketId, bool close = true, CancellationToken ct = default) =>
        SendAsync(new { type = "disconnect", socketId, close }, ct);

    /// <summary>
    /// Sends immediately if the control channel is up; otherwise queues the
    /// command (bounded by <see cref="SidecarOptions.MaxQueuedCommands"/>) to
    /// be flushed once the sidecar reconnects, instead of losing it.
    /// </summary>
    private async Task SendAsync(object message, CancellationToken ct)
    {
        var client = _controlClient;
        if (client is null)
        {
            if (!_outboundQueue.TryEnqueue(message))
                throw new SidecarQueueFullException(
                    $"Sidecar outbound queue is full (max={_options.MaxQueuedCommands}); command rejected.");
            return;
        }

        await WriteMessageAsync(client, message, ct).ConfigureAwait(false);
    }

    private async Task WriteMessageAsync(TcpClient client, object message, CancellationToken ct)
    {
        var json = JsonSerializer.Serialize(message);
        var bytes = Encoding.UTF8.GetBytes(json + "\n");

        await _writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await client.GetStream().WriteAsync(bytes, ct).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    /// <summary>Flushes queued commands in FIFO order once the control channel reconnects.</summary>
    private async Task FlushQueueAsync(TcpClient client, CancellationToken ct)
    {
        while (_outboundQueue.TryPeek(out var message))
        {
            try
            {
                await WriteMessageAsync(client, message!, ct).ConfigureAwait(false);
                _outboundQueue.TryDequeue(out _); // remove only after a successful send
            }
            catch (Exception ex)
            {
                _log($"[sidecar] queue flush interrupted, command left queued: {ex.Message}");
                break; // leave remaining items for the next reconnect
            }
        }
    }

    /// <summary>
    /// Called whenever a sidecar instance has just ended (crash or planned
    /// stop) — tells the business layer every client it still thought was
    /// connected is now gone, since the next sidecar instance starts with no
    /// memory of them.
    /// </summary>
    private void FireSyntheticDisconnectsAndClear()
    {
        var reason = _stopRequested ? "sidecar_stopped" : "sidecar_restart";
        foreach (var kvp in _knownClients)
        {
            ClientDisconnected?.Invoke(this, new ClientDisconnectedEventArgs
            {
                SocketId = kvp.Key,
                Namespace = kvp.Value,
                Reason = reason,
            });
        }
        _knownClients.Clear();
    }

    private sealed class OutboundQueue
    {
        private readonly ConcurrentQueue<object> _items = new();
        private readonly int _capacity;
        private int _count;

        public OutboundQueue(int capacity) => _capacity = capacity;

        public bool TryEnqueue(object message)
        {
            if (Interlocked.Increment(ref _count) > _capacity)
            {
                Interlocked.Decrement(ref _count);
                return false;
            }
            _items.Enqueue(message);
            return true;
        }

        public bool TryPeek(out object? message) => _items.TryPeek(out message);

        public bool TryDequeue(out object? message)
        {
            if (_items.TryDequeue(out message))
            {
                Interlocked.Decrement(ref _count);
                return true;
            }
            return false;
        }
    }

    // --- Shutdown ------------------------------------------------------------

    public async Task StopAsync()
    {
        _stopRequested = true;
        _lifetimeCts?.Cancel();

        var process = _process;
        if (process is not null) TrySendSigTerm(process);

        if (_supervisorTask is not null)
        {
            try { await _supervisorTask.ConfigureAwait(false); }
            catch { /* already logged inside the loop */ }
        }
    }

    private static void TrySendSigTerm(Process process)
    {
        if (process.HasExited) return;
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux) || RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
        {
            if (NativeMethods.kill(process.Id, NativeMethods.SIGTERM) == 0)
            {
                if (process.WaitForExit(2000)) return;
            }
        }
        TryKill(process);
    }

    private static void TryKill(Process process)
    {
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        catch { /* already gone */ }
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        _controlClient?.Dispose();
        _writeLock.Dispose();
        _lifetimeCts?.Dispose();
        Win32JobObject.Close(_jobHandle);
    }
}

internal static class NativeMethods
{
    public const int SIGTERM = 15;

    [DllImport("libc", SetLastError = true)]
    public static extern int kill(int pid, int sig);
}

/// <summary>
/// Minimal Win32 Job Object wrapper. A job created here is configured with
/// JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE: Windows kills every process still
/// assigned to it the instant the job's last handle closes — which happens
/// automatically when the owning process exits for any reason, including a
/// crash or being force-closed, since the OS closes all of a process's
/// handles on exit. This is what ties the node sidecar's lifetime to the
/// .NET host's at the OS level, instead of relying on graceful shutdown code
/// that an abnormal exit would never get to run.
/// </summary>
internal static class Win32JobObject
{
    private const int JobObjectExtendedLimitInformation = 9;
    private const uint JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x2000;

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize;
        public UIntPtr MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IO_COUNTERS
    {
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    {
        public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
        public IO_COUNTERS IoInfo;
        public UIntPtr ProcessMemoryLimit;
        public UIntPtr JobMemoryLimit;
        public UIntPtr PeakProcessMemoryUsed;
        public UIntPtr PeakJobMemoryUsed;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateJobObject(IntPtr lpJobAttributes, string? lpName);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetInformationJobObject(
        IntPtr hJob, int infoType, ref JOBOBJECT_EXTENDED_LIMIT_INFORMATION lpJobObjectInfo, uint cbJobObjectInfoLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AssignProcessToJobObject(IntPtr hJob, IntPtr hProcess);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    /// <summary>Creates a kill-on-close job object, or IntPtr.Zero if creation/configuration failed.</summary>
    public static IntPtr CreateKillOnCloseJob()
    {
        var handle = CreateJobObject(IntPtr.Zero, null);
        if (handle == IntPtr.Zero) return IntPtr.Zero;

        var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION
        {
            BasicLimitInformation = new JOBOBJECT_BASIC_LIMIT_INFORMATION
            {
                LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE,
            },
        };

        var length = (uint)Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>();
        if (!SetInformationJobObject(handle, JobObjectExtendedLimitInformation, ref info, length))
        {
            CloseHandle(handle);
            return IntPtr.Zero;
        }

        return handle;
    }

    public static bool TryAssign(IntPtr jobHandle, Process process)
    {
        if (jobHandle == IntPtr.Zero) return false;
        try { return AssignProcessToJobObject(jobHandle, process.Handle); }
        catch { return false; }
    }

    public static void Close(IntPtr jobHandle)
    {
        if (jobHandle != IntPtr.Zero) CloseHandle(jobHandle);
    }
}
