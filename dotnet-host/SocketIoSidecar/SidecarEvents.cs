using System.Text.Json;

namespace SkyAgent.SocketIoSidecar;

public sealed class ClientConnectedEventArgs : EventArgs
{
    public required string SocketId { get; init; }
    public required string Namespace { get; init; }
    public JsonElement? Handshake { get; init; }
}

public sealed class ClientDisconnectedEventArgs : EventArgs
{
    public required string SocketId { get; init; }
    public required string Namespace { get; init; }
    public string? Reason { get; init; }
}

public sealed class ClientEventArgs : EventArgs
{
    public required string SocketId { get; init; }
    public required string Namespace { get; init; }
    public required string EventName { get; init; }

    /// <summary>Raw args array the client emitted, as JSON — typically one payload object.</summary>
    public required JsonElement Data { get; init; }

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
    public required string Message { get; init; }
}

public sealed class SidecarProcessEventArgs : EventArgs
{
    public required int RestartAttempt { get; init; }
    public Exception? Cause { get; init; }
}
