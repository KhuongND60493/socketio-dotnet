using SocketIoNet.Core;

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

    socket.On("echo", args =>
    {
        Interlocked.Increment(ref messages);
        Console.WriteLine($"[echo] {socket.Id} args={args.Length}");
        _ = socket.Emit("echo-reply", args.Length > 0 ? (object)args[0] : "");
    });

    socket.On("broadcast", args =>
    {
        Interlocked.Increment(ref messages);
        _ = socket.Broadcast("broadcast-reply", args.Length > 0 ? (object)args[0] : "");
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

Console.WriteLine("[startup] SocketIoNet TestApp on :5002");
app.Run("http://0.0.0.0:5002");
