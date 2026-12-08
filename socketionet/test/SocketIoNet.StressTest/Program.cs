using System.Net.WebSockets;
using System.Text;

int clients = 20;
int msgsPerClient = 50;

var tasks = new List<Task>();
int success = 0;
int fail = 0;
var lat = new System.Collections.Concurrent.ConcurrentBag<double>();

Console.WriteLine($"[stress] {clients} clients × {msgsPerClient} echos");

for (int i = 0; i < clients; i++)
{
    int cid = i;
    tasks.Add(Task.Run(async () =>
    {
        try
        {
            using var ws = new ClientWebSocket();
            await ws.ConnectAsync(new Uri("ws://127.0.0.1:5002/socket.io/?EIO=4&transport=websocket"), CancellationToken.None);

            var buf = new byte[16 * 1024];

            // Expect handshake: 0{...} then 40
            var r = await ws.ReceiveAsync(buf, CancellationToken.None);
            r = await ws.ReceiveAsync(buf, CancellationToken.None);

            for (int m = 0; m < msgsPerClient; m++)
            {
                var msg = $"42[\"echo\",\"msg-{cid}-{m}\"]";
                var sw = System.Diagnostics.Stopwatch.StartNew();
                await ws.SendAsync(Encoding.UTF8.GetBytes(msg), WebSocketMessageType.Text, true, CancellationToken.None);

                r = await ws.ReceiveAsync(buf, CancellationToken.None);
                sw.Stop();
                var reply = Encoding.UTF8.GetString(buf, 0, r.Count);

                if (reply.StartsWith("42") && reply.Contains("echo-reply"))
                {
                    Interlocked.Increment(ref success);
                    lat.Add(sw.Elapsed.TotalMilliseconds);
                }
                else Interlocked.Increment(ref fail);
            }

            await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "", CancellationToken.None);
        }
        catch (Exception ex)
        {
            Interlocked.Increment(ref fail);
            Console.WriteLine($"[c{cid}] err: {ex.Message}");
        }
    }));
}

await Task.WhenAll(tasks);

Console.WriteLine("\n=== STABILITY REPORT ===");
var total = clients * msgsPerClient;
Console.WriteLine($"Clients:      {clients}");
Console.WriteLine($"Total msgs:   {total}");
Console.WriteLine($"Received:     {success}");
Console.WriteLine($"Failed:       {fail}");
Console.WriteLine($"Success:      {(success * 100.0 / total):F1}%");

if (lat.Count > 0)
{
    var s = lat.OrderBy(x => x).ToList();
    Console.WriteLine($"Latency p50:  {s[(int)(s.Count * 0.50)]:F1}ms");
    Console.WriteLine($"Latency p95:  {s[(int)(s.Count * 0.95)]:F1}ms");
    Console.WriteLine($"Latency p99:  {s[(int)(s.Count * 0.99)]:F1}ms");
}

var hc = await new HttpClient().GetStringAsync("http://localhost:5002/health");
Console.WriteLine($"\nServer: {hc}");
