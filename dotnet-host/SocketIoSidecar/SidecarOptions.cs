namespace SkyAgent.SocketIoSidecar;

/// <summary>
/// Everything needed to spawn and reach the Node.js socket.io sidecar process.
/// </summary>
public sealed class SidecarOptions
{
    /// <summary>Path to the node executable. Defaults to "node" (resolved via PATH).</summary>
    public string NodeExecutable { get; init; } = "node";

    /// <summary>Absolute path to server.js. Must be set by the caller.</summary>
    public string ServerScriptPath { get; init; } = string.Empty;

    /// <summary>Working directory for the node process (so it finds node_modules).</summary>
    public string? WorkingDirectory { get; init; }

    /// <summary>Interface the real socket.io endpoint binds to. "0.0.0.0" to accept LAN clients.</summary>
    public string SocketIoHost { get; init; } = "0.0.0.0";

    public int SocketIoPort { get; init; } = 4000;

    /// <summary>Control channel always binds loopback-only — do not expose this port on the LAN.</summary>
    public string ControlHost { get; init; } = "127.0.0.1";

    public int ControlPort { get; init; } = 4001;

    /// <summary>How long to wait for the "ready" line on stdout before giving up on one start attempt.</summary>
    public TimeSpan StartupTimeout { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>Backoff between restart attempts after an unexpected exit.</summary>
    public TimeSpan[] RestartBackoff { get; init; } =
    {
        TimeSpan.FromSeconds(1),
        TimeSpan.FromSeconds(2),
        TimeSpan.FromSeconds(5),
        TimeSpan.FromSeconds(10),
        TimeSpan.FromSeconds(30),
    };

    /// <summary>
    /// Max outbound commands held in memory while the control channel is down
    /// (e.g. sidecar restarting). Once full, the newest command is rejected
    /// with <see cref="SidecarQueueFullException"/> instead of silently
    /// dropping whatever was already queued.
    /// </summary>
    public int MaxQueuedCommands { get; init; } = 1000;
}
