using System.Collections.Concurrent;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace SocketIoNet.Core;

/// <summary>
/// Engine.IO v4 + Socket.IO v4 server implemented from scratch on ASP.NET Core.
/// Supports both HTTP long-polling and WebSocket transports.
/// </summary>
public sealed class SocketIoServer
{
    private readonly ConcurrentDictionary<string, SocketIoSocket> _sockets = new();
    private event Action<SocketIoSocket>? _onConnection;

    public int ConnectedCount => _sockets.Count;

    private static string FormatPollingPacket(string packet)
    {
        // EIO4 polling: length-prefix framing (JS engine.io expects this)
        return $"{packet.Length}:{packet}";
    }

    public SocketIoServer OnConnection(Action<SocketIoSocket> handler)
    {
        _onConnection += handler;
        return this;
    }

    /// <summary>
    /// Register the Socket.IO middleware on the given WebApplication.
    /// Call this before app.Run().
    /// </summary>
    public void Attach(WebApplication app, string path = "/socket.io")
    {
        app.UseWebSockets();
        app.Use(async (ctx, next) =>
        {
            if (!ctx.Request.Path.StartsWithSegments(path))
            {
                await next();
                return;
            }
            await HandleRequest(ctx);
        });
    }

    private async Task HandleRequest(HttpContext ctx)
    {
        var eio = ctx.Request.Query["EIO"].ToString();
        var transport = ctx.Request.Query["transport"].ToString();
        var sid = ctx.Request.Query["sid"].ToString();

        if (eio != "4")
        {
            ctx.Response.StatusCode = 400;
            await ctx.Response.WriteAsync("{\"error\":\"EIO 4 only\"}");
            return;
        }

        if (ctx.WebSockets.IsWebSocketRequest && transport == "websocket")
        {
            await HandleWebSocket(ctx, sid);
            return;
        }

        if (transport == "polling")
        {
            await HandlePolling(ctx, sid);
            return;
        }

        ctx.Response.StatusCode = 400;
        await ctx.Response.WriteAsync("{\"error\":\"unknown transport\"}");
    }

    // ── WebSocket transport ──────────────────────────────────────────────────

    private async Task HandleWebSocket(HttpContext ctx, string? sid)
    {
        var ws = await ctx.WebSockets.AcceptWebSocketAsync();
        SocketIoSocket socket;

        if (!string.IsNullOrEmpty(sid) && _sockets.TryGetValue(sid, out var existing))
        {
            // Upgrade from polling — confirm probe
            socket = existing;
            await socket.UpgradeToWebSocket(ws);
        }
        else
        {
            socket = new SocketIoSocket(ws, _sockets);
            _sockets[socket.Id] = socket;
            await socket.SendWsHandshake();
            _onConnection?.Invoke(socket);
        }

        await socket.RunWebSocketLoop();
        _sockets.TryRemove(socket.Id, out _);
        socket.FireDisconnect();
    }

    // ── HTTP long-polling transport ──────────────────────────────────────────

    private async Task HandlePolling(HttpContext ctx, string? sid)
    {
        ctx.Response.Headers["Access-Control-Allow-Origin"] = "*";
        ctx.Response.Headers["Access-Control-Allow-Headers"] = "*";

        if (ctx.Request.Method == "OPTIONS")
        {
            ctx.Response.StatusCode = 200;
            return;
        }

        // POST: client sending data to server
        if (ctx.Request.Method == "POST")
        {
            if (!string.IsNullOrEmpty(sid) && _sockets.TryGetValue(sid, out var sock))
            {
                using var reader = new StreamReader(ctx.Request.Body);
                var body = await reader.ReadToEndAsync();
                await sock.ReceivePollingData(body);
            }
            ctx.Response.ContentType = "text/html";
            await ctx.Response.WriteAsync("ok");
            return;
        }

        // GET: client polling for data
        if (string.IsNullOrEmpty(sid))
        {
            // New connection — respond with EIO OPEN only
            // Client must send 40 (SIO CONNECT) via POST, server confirms via drain
            var socket = new SocketIoSocket(null, _sockets);
            _sockets[socket.Id] = socket;

            var openPkt = EioPacket.Open(socket.Id, new[] { "websocket" });
            ctx.Response.ContentType = "text/plain; charset=UTF-8";
            await ctx.Response.WriteAsync(FormatPollingPacket(openPkt));

            _onConnection?.Invoke(socket);
            return;
        }

        if (_sockets.TryGetValue(sid, out var existing2))
        {
            ctx.Response.ContentType = "text/plain; charset=UTF-8";
            var data = await existing2.DrainPollingQueue(TimeSpan.FromSeconds(20));
            await ctx.Response.WriteAsync(data);
        }
        else
        {
            // Session expired
            ctx.Response.StatusCode = 400;
            await ctx.Response.WriteAsync("{\"code\":1,\"message\":\"Session ID unknown\"}");
        }
    }
}
