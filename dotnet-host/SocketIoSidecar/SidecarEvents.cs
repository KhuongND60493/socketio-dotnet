using System.Text.Json;

namespace SkyAgent.SocketIoSidecar;

public sealed class ClientConnectedEventArgs : EventArgs
{
    public string SocketId { get; init; } = string.Empty;
    public string Namespace { get; init; } = string.Empty;
    public JsonElement? Handshake { get; init; }
}

public sealed class ClientDisconnectedEventArgs : EventArgs
{
    public string SocketId { get; init; } = string.Empty;
    public string Namespace { get; init; } = string.Empty;
    public string? Reason { get; init; }
}

public sealed class ClientEventArgs : EventArgs
{
    public string SocketId { get; init; } = string.Empty;
    public string Namespace { get; init; } = string.Empty;
    public string EventName { get; init; } = string.Empty;

    /// <summary>Raw args array the client emitted, as JSON — typically one payload object.</summary>
    public JsonElement Data { get; init; }

    /// <summary>
    /// Set when the client emitted with an ack callback. Call
    /// <see cref="SocketIoSidecarHost.AckAsync"/> with this id to resolve it —
    /// the sidecar auto-rejects it after its ack timeout if nobody answers.
    /// </summary>
    public string? AckId { get; init; }
}

public sealed class SidecarErrorEventArgs : EventArgs
{
    public string? SocketId { get; init; }
    public string Message { get; init; } = string.Empty;
}

public sealed class SidecarProcessEventArgs : EventArgs
{
    public int RestartAttempt { get; init; }
    public Exception? Cause { get; init; }
}
