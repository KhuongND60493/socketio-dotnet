using SocketIoNet.Core;

// Mirrors dotnet-host/SampleApp/Program.cs's protocol (order:create -> ack ->
// order:status), but hosted on SocketIoNet.Core instead of the node-sidecar,
// so the two can be stress-tested side by side with the same client traffic.

var builder = WebApplication.CreateBuilder(args);
var app = builder.Build();

var io = new SocketIoServer();

long connected = 0;
long messages = 0;
var start = DateTime.UtcNow;

io.OnConnection(socket =>
{
    Interlocked.Increment(ref connected);
    Console.WriteLine($"[+] {socket.Id}  total={connected}");

    socket.On("order:create", (args, ack) =>
    {
        Interlocked.Increment(ref messages);

        if (ack != null)
            _ = ack(new { status = "accepted" });

        _ = socket.Emit("order:status", new { status = "cooking" });
    });

    socket.OnDisconnect(() =>
    {
        Interlocked.Decrement(ref connected);
        Console.WriteLine($"[-] {socket.Id}  total={connected}");
    });
});

io.Attach(app);

app.MapGet("/health", () => Results.Ok(new
{
    status    = "ok",
    uptime    = (DateTime.UtcNow - start).TotalSeconds,
    connected,
    messages,
    clients   = io.ConnectedCount
}));

Console.WriteLine("[startup] SampleApp2 (SocketIoNet) on :5002");
app.Run("http://0.0.0.0:5002");
