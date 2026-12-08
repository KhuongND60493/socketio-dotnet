using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace SocketIoNet.Core;

/// <summary>Called by an event handler to send a Socket.IO ack back to the client that emitted it.</summary>
public delegate Task AckCallback(params object[] data);

/// <summary>
/// Represents a single connected Socket.IO client (session).
/// Supports both long-polling and WebSocket as underlying transport.
/// </summary>
public sealed class SocketIoSocket
{
    public string Id { get; }
    private WebSocket? _ws;
    private readonly ConcurrentDictionary<string, SocketIoSocket> _allSockets;
    private readonly ConcurrentDictionary<string, List<Action<JsonElement[], AckCallback?>>> _eventHandlers = new();
    private readonly ConcurrentQueue<string> _pollingOutbox = new();
    private readonly SemaphoreSlim _pollingSem = new(0);
    private event Action? _onDisconnect;

    internal SocketIoSocket(WebSocket? ws, ConcurrentDictionary<string, SocketIoSocket> all)
    {
        Id = Guid.NewGuid().ToString("N")[..12];
        _ws = ws;
        _allSockets = all;
    }

    public SocketIoSocket On(string eventName, Action<JsonElement[]> handler) =>
        On(eventName, (data, _) => handler(data));

    /// <summary>
    /// Registers a handler that also receives an ack callback when the client
    /// emitted with one (null otherwise — e.g. plain fire-and-forget events).
    /// </summary>
    public SocketIoSocket On(string eventName, Action<JsonElement[], AckCallback?> handler)
    {
        _eventHandlers.AddOrUpdate(eventName,
            _ => new List<Action<JsonElement[], AckCallback?>> { handler },
            (_, list) => { list.Add(handler); return list; });
        return this;
    }

    public SocketIoSocket OnDisconnect(Action handler)
    {
        _onDisconnect += handler;
        return this;
    }

    public async Task Emit(string eventName, params object[] args)
    {
        var payload = new object[] { eventName }.Concat(args).ToArray();
        var pkt = SioPacket.Event(payload);
        await Send(pkt);
    }

    public async Task Broadcast(string eventName, params object[] args)
    {
        var payload = new object[] { eventName }.Concat(args).ToArray();
        var pkt = SioPacket.Event(payload);
        foreach (var other in _allSockets.Values)
            if (other != this)
                await other.Send(pkt);
    }

    // ── WebSocket ────────────────────────────────────────────────────────────

    internal async Task SendWsHandshake()
    {
        await SendWs(EioPacket.Open(Id, Array.Empty<string>()));
        // Small delay to ensure client processes OPEN before CONNECT
        await Task.Delay(5);
        await SendWs(SioPacket.Connect(Id));
    }

    internal async Task UpgradeToWebSocket(WebSocket ws)
    {
        _ws = ws;
        await SendWs(EioPacket.Pong(probe: true));  // 3probe
        await SendWs(EioPacket.Upgrade());          // 5
        await SendWs(SioPacket.Connect(Id));        // 40 + sid JSON
    }

    internal async Task RunWebSocketLoop()
    {
        if (_ws is not { State: WebSocketState.Open }) return;

        var buf = new byte[64 * 1024];
        try
        {
            while (_ws.State == WebSocketState.Open)
            {
                var r = await _ws.ReceiveAsync(buf, CancellationToken.None);
                if (r.MessageType == WebSocketMessageType.Close)
                {
                    await _ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "", CancellationToken.None);
                    break;
                }

                var msg = Encoding.UTF8.GetString(buf, 0, r.Count);
                await ProcessMessage(msg);
            }
        }
        catch { /* client disconnect */ }
        finally { _ws?.Dispose(); }
    }

    private async Task SendWs(string text)
    {
        if (_ws?.State == WebSocketState.Open)
        {
            var bytes = Encoding.UTF8.GetBytes(text);
            await _ws.SendAsync(bytes, WebSocketMessageType.Text, true, CancellationToken.None);
        }
    }

    // ── Polling ──────────────────────────────────────────────────────────────

    internal async Task ReceivePollingData(string body)
    {
        // EIO4 length-prefix framing
        // Parse format: "length:packet" for each packet
        int offset = 0;
        while (offset < body.Length)
        {
            var colonIdx = body.IndexOf(':', offset);
            if (colonIdx < 0) break;

            if (int.TryParse(body.AsSpan(offset, colonIdx - offset), out var len))
            {
                var pktStart = colonIdx + 1;
                if (pktStart + len <= body.Length)
                {
                    var pkt = body.Substring(pktStart, len);
                    await ProcessMessage(pkt);
                    offset = pktStart + len;
                }
                else break;
            }
            else break;
        }
    }

    internal async Task<string> DrainPollingQueue(TimeSpan timeout)
    {
        // Block until data or timeout
        await _pollingSem.WaitAsync(timeout);

        var items = new List<string>();
        while (_pollingOutbox.TryDequeue(out var pkt))
            items.Add(pkt);

        // If nothing, send noop
        if (items.Count == 0)
            items.Add(EioPacket.Noop());

        // EIO4 length-prefix framing
        var sb = new System.Text.StringBuilder();
        foreach (var pkt in items)
            sb.Append($"{pkt.Length}:{pkt}");
        return sb.ToString();
    }

    private async Task Send(string pkt)
    {
        if (_ws?.State == WebSocketState.Open)
            await SendWs(pkt);
        else
        {
            _pollingOutbox.Enqueue(pkt);
            _pollingSem.Release();
        }
    }

    // ── Message processing ───────────────────────────────────────────────────

    private async Task ProcessMessage(string msg)
    {
        if (msg == "2")          { await Send(EioPacket.Pong()); return; }
        if (msg == "2probe")     { await Send(EioPacket.Pong(probe: true)); return; }

        if (msg == "40") // Socket.IO CONNECT — reply with 40 confirm + sid
        {
            await Send(SioPacket.Connect(Id));
            return;
        }

        if (msg.StartsWith("42")) // Socket.IO EVENT — optionally "42<ackId>[...]" when the client wants an ack
        {
            var rest = msg[2..];
            var digitCount = 0;
            while (digitCount < rest.Length && char.IsDigit(rest[digitCount])) digitCount++;

            int? ackId = digitCount > 0 ? int.Parse(rest[..digitCount]) : null;
            var json = rest[digitCount..];

            try
            {
                var arr = JsonSerializer.Deserialize<JsonElement[]>(json);
                if (arr is { Length: > 0 })
                {
                    var evName = arr[0].GetString();
                    var evData = arr.Length > 1 ? arr[1..] : Array.Empty<JsonElement>();

                    AckCallback? ackCallback = ackId is int id
                        ? data => Send(SioPacket.Ack(id, data))
                        : null;

                    if (evName != null && _eventHandlers.TryGetValue(evName, out var handlers))
                    {
                        foreach (var h in handlers)
                            h(evData, ackCallback);  // Sync invoke — handlers may launch tasks
                    }
                }
            }
            catch (Exception ex) { Console.Error.WriteLine($"Event parse error: {ex.Message}"); }
        }
    }

    internal void FireDisconnect() => _onDisconnect?.Invoke();
}
