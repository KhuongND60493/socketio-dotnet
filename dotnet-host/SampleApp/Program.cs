using SkyAgent.SocketIoSidecar;

// Minimal stand-in for how SkyAgent would wire this up. In SkyAgent itself,
// construct SocketIoSidecarHost once at startup (e.g. as a singleton /
// IHostedService), subscribe to its events near your existing business
// logic, and call StopAsync during shutdown.

var repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
var serverJs = Path.Combine(repoRoot, "node-sidecar", "server.js");

var options = new SidecarOptions
{
    ServerScriptPath = serverJs,
    SocketIoHost = "0.0.0.0",
    SocketIoPort = 4000,
    ControlHost = "127.0.0.1",
    ControlPort = 4001,
};

await using var sidecar = new SocketIoSidecarHost(options, log: Console.WriteLine);

sidecar.ClientConnected += (_, e) =>
    Console.WriteLine($"[app] client connected: {e.SocketId} ns={e.Namespace}");

sidecar.ClientDisconnected += (_, e) =>
    Console.WriteLine($"[app] client disconnected: {e.SocketId} reason={e.Reason}");

sidecar.ClientEvent += async (_, e) =>
{
    Console.WriteLine($"[app] event '{e.EventName}' from {e.SocketId}: {e.Data}");

    if (e.EventName == "order:create")
    {
        // ... real SkyAgent business logic would go here (PaymentHub call,
        // SQLite write, etc.) ...

        if (e.AckId is not null)
            await sidecar.AckAsync(e.AckId, new { status = "accepted" });

        await sidecar.EmitToSocketAsync(e.SocketId, "order:status", new { status = "cooking" });
    }
};

sidecar.SidecarErrorReceived += (_, e) =>
    Console.WriteLine($"[app] sidecar error: {e.Message}");

sidecar.Restarting += (_, e) =>
    Console.WriteLine($"[app] sidecar restarting (attempt {e.RestartAttempt})");

await sidecar.StartAsync();

Console.WriteLine("Sidecar running. Press Ctrl+C to stop.");
var tcs = new TaskCompletionSource();
Console.CancelKeyPress += (_, ev) => { ev.Cancel = true; tcs.TrySetResult(); };
await tcs.Task;

await sidecar.StopAsync();
