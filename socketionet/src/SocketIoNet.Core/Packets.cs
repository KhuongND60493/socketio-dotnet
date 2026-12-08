using System.Text.Json;

namespace SocketIoNet.Core;

/// <summary>Engine.IO v4 packet framing helpers.</summary>
internal static class EioPacket
{
    // 0 = OPEN
    public static string Open(string sid, string[] upgrades) =>
        "0" + JsonSerializer.Serialize(new
        {
            sid,
            upgrades,
            pingInterval = 25000,
            pingTimeout  = 5000,
            maxPayload   = 1_000_000
        });

    // 1 = CLOSE
    public static string Close() => "1";

    // 2 = PING
    public static string Ping(bool probe = false) => probe ? "2probe" : "2";

    // 3 = PONG
    public static string Pong(bool probe = false) => probe ? "3probe" : "3";

    // 4 = MESSAGE (data follows immediately)
    public static string Message(string data) => "4" + data;

    // 5 = UPGRADE
    public static string Upgrade() => "5";

    // 6 = NOOP
    public static string Noop() => "6";
}

/// <summary>Socket.IO v4 packet helpers (runs inside EIO MESSAGE packets).</summary>
internal static class SioPacket
{
    // 0 = CONNECT — v4 ack carries {"sid":"..."}
    public static string Connect(string sid)
    {
        return "40" + JsonSerializer.Serialize(new { sid });
    }

    // 2 = EVENT
    public static string Event(object[] payload) =>
        "42" + JsonSerializer.Serialize(payload);

    // 3 = ACK
    public static string Ack(int id, object[] payload) =>
        "43" + id + JsonSerializer.Serialize(payload);
}
