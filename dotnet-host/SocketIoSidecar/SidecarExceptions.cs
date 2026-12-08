namespace SkyAgent.SocketIoSidecar;

/// <summary>
/// Thrown when an outbound command is rejected because the queue held while
/// the control channel is down (sidecar restarting) is already at
/// <see cref="SidecarOptions.MaxQueuedCommands"/>.
/// </summary>
public sealed class SidecarQueueFullException : Exception
{
    public SidecarQueueFullException(string message) : base(message) { }
}
