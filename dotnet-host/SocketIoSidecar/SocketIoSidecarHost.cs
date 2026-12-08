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

    public event EventHandler<ClientConnectedEventArgs>? ClientConnected;
    public event EventHandler<ClientDisconnectedEventArgs>? ClientDisconnected;
    public event EventHandler<ClientEventArgs>? ClientEvent;
    public event EventHandler<SidecarErrorEventArgs>? SidecarErrorReceived;
    public event EventHandler<SidecarProcessEventArgs>? Restarting;

    public SocketIoSidecarHost(SidecarOptions options, Action<string>? log = null)
    {
        _options = options;
        _log = log ?? (_ => { });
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
                var line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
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
                    ClientConnected?.Invoke(this, new ClientConnectedEventArgs
                    {
                        SocketId = root.GetProperty("socketId").GetString()!,
                        Namespace = root.GetProperty("namespace").GetString()!,
                        Handshake = root.TryGetProperty("handshake", out var hs) ? hs.Clone() : null,
                    });
                    break;

                case "disconnect":
                    ClientDisconnected?.Invoke(this, new ClientDisconnectedEventArgs
                    {
                        SocketId = root.GetProperty("socketId").GetString()!,
                        Namespace = root.GetProperty("namespace").GetString()!,
                        Reason = root.TryGetProperty("reason", out var r) ? r.GetString() : null,
                    });
                    break;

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

    private async Task SendAsync(object message, CancellationToken ct)
    {
        var client = _controlClient
            ?? throw new InvalidOperationException("Sidecar control channel is not connected right now.");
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
    }
}

internal static class NativeMethods
{
    public const int SIGTERM = 15;

    [DllImport("libc", SetLastError = true)]
    public static extern int kill(int pid, int sig);
}
