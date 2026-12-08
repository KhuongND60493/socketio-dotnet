# SocketIoNet — Socket.IO server from scratch on .NET 6

Implements Engine.IO v4 + Socket.IO v4 protocol directly on ASP.NET Core.
No third-party Socket.IO library. Supports both WebSocket and HTTP long-polling transports.

## Structure

```
src/
  SocketIoNet.Core/        # Library — SocketIoServer, SocketIoSocket, Packets
test/
  SocketIoNet.TestApp/     # Echo/broadcast server on :5002
  SocketIoNet.StressTest/  # Raw WebSocket load test: 20 clients × 50 echos
```

## Quick start

```bash
# Run test server
cd test/SocketIoNet.TestApp && dotnet run

# Run stress test (in another terminal)
cd test/SocketIoNet.StressTest && dotnet run
```

## API

```csharp
var io = new SocketIoServer();

io.OnConnection(socket =>
{
    socket.On("event-name", args => { ... });
    socket.OnDisconnect(() => { ... });
    await socket.Emit("event-name", data);
    await socket.Broadcast("event-name", data);
});

io.Attach(app);              // registers middleware on /socket.io
io.Attach(app, "/custom");   // custom path
```

## Stability results (20 clients × 50 echos)

| Metric       | Result  |
|-------------|---------|
| Success rate | 100%    |
| Latency p50  | ~0.5 ms |
| Latency p95  | ~0.6 ms |
| Latency p99  | ~10 ms  |

## Transport compatibility

| Transport      | Status  |
|----------------|---------|
| WebSocket       | ✅ Full |
| HTTP polling    | ✅ Full (EIO4 `\x1e` framing, long-poll drain) |
| WS upgrade from polling | ✅ probe/upgrade handshake |

Compatible with any EIO4 client (JS `socket.io-client` v4.x, raw WebSocket).
