'use strict';

/**
 * Socket.IO sidecar server.
 *
 * Runs the ORIGINAL socket.io (npm) server engine, unmodified. This process
 * owns the real HTTP/WebSocket listener that POS terminals / client apps
 * connect to. It never embeds any business logic itself — every inbound
 * event is forwarded to the .NET host over a local control channel, and the
 * .NET host tells it what to emit back.
 *
 * Two independent listeners:
 *   - SOCKETIO_HOST:SOCKETIO_PORT  -> real socket.io endpoint, reachable from
 *     the LAN (POS terminals, printers, KDS...).
 *   - CONTROL_HOST:CONTROL_PORT    -> NDJSON control channel, loopback-only,
 *     talked to only by the .NET host process that spawned this one.
 *
 * Protocol: see README.md in this repo for the full message reference.
 */

const http = require('http');
const net = require('net');
const { Server } = require('socket.io');

const SOCKETIO_HOST = process.env.SOCKETIO_HOST || '0.0.0.0';
const SOCKETIO_PORT = parseInt(process.env.SOCKETIO_PORT || '4000', 10);
const CONTROL_HOST = process.env.CONTROL_HOST || '127.0.0.1';
const CONTROL_PORT = parseInt(process.env.CONTROL_PORT || '4001', 10);
const ACK_TIMEOUT_MS = parseInt(process.env.ACK_TIMEOUT_MS || '15000', 10);

// ---------------------------------------------------------------------------
// socket.io server (the "original lib", untouched business-logic-wise)
// ---------------------------------------------------------------------------

const httpServer = http.createServer((req, res) => {
  if (req.url === '/healthz') {
    res.writeHead(200, { 'Content-Type': 'text/plain' });
    res.end('ok');
    return;
  }
  res.writeHead(404);
  res.end();
});

const io = new Server(httpServer, {
  cors: { origin: '*' }, // tighten to the real client origins in production
});

// socketId -> socket, kept only so the control channel can address a
// specific connection by id without walking io.sockets each time.
const sockets = new Map();

// ackId -> the real ack callback socket.io gave us, until .NET answers it
// (or it times out and we auto-reject so the client isn't left hanging).
const pendingAcks = new Map();
let ackSeq = 0;

function nextAckId() {
  ackSeq += 1;
  return `ack-${process.pid}-${ackSeq}`;
}

function registerAck(ackFn) {
  const id = nextAckId();
  const timer = setTimeout(() => {
    pendingAcks.delete(id);
    // Let the caller know we gave up, instead of hanging forever.
    try { ackFn({ error: 'ack_timeout' }); } catch (_) { /* socket gone */ }
  }, ACK_TIMEOUT_MS);
  pendingAcks.set(id, { ackFn, timer });
  return id;
}

function resolveAck(ackId, data) {
  const entry = pendingAcks.get(ackId);
  if (!entry) return false;
  clearTimeout(entry.timer);
  pendingAcks.delete(ackId);
  try { entry.ackFn(...(Array.isArray(data) ? data : [data])); } catch (_) { /* socket gone */ }
  return true;
}

io.on('connection', (socket) => {
  sockets.set(socket.id, socket);

  sendToControl({
    type: 'connect',
    socketId: socket.id,
    namespace: socket.nsp.name,
    handshake: {
      address: socket.handshake.address,
      query: socket.handshake.query,
      // deliberately NOT forwarding raw headers (cookies, auth) here —
      // pick out only what the .NET side's auth logic actually needs.
    },
  });

  socket.onAny((event, ...args) => {
    let ackId = null;
    if (args.length && typeof args[args.length - 1] === 'function') {
      const ackFn = args.pop();
      ackId = registerAck(ackFn);
    }
    sendToControl({
      type: 'event',
      socketId: socket.id,
      namespace: socket.nsp.name,
      event,
      data: args,
      ackId,
    });
  });

  socket.on('disconnect', (reason) => {
    sockets.delete(socket.id);
    sendToControl({
      type: 'disconnect',
      socketId: socket.id,
      namespace: socket.nsp.name,
      reason,
    });
  });

  socket.on('error', (err) => {
    sendToControl({
      type: 'error',
      socketId: socket.id,
      message: err && err.message ? err.message : String(err),
    });
  });
});

// ---------------------------------------------------------------------------
// Control channel (NDJSON over loopback TCP) — this is the entire surface
// the .NET host talks to. One line in, one JSON object; one JSON object out,
// one line.
// ---------------------------------------------------------------------------

let activeControlSocket = null;
let controlBuffer = '';

function sendToControl(obj) {
  if (!activeControlSocket || activeControlSocket.destroyed) return;
  activeControlSocket.write(JSON.stringify(obj) + '\n');
}

function handleControlLine(line) {
  if (!line.trim()) return;
  let msg;
  try {
    msg = JSON.parse(line);
  } catch (e) {
    sendToControl({ type: 'error', message: `bad_json: ${e.message}` });
    return;
  }

  switch (msg.type) {
    case 'ping':
      sendToControl({ type: 'pong', ts: Date.now() });
      break;

    case 'emit': {
      const { target, event, data } = msg;
      const args = Array.isArray(data) ? data : [data];
      if (!target || target.kind === 'broadcast') {
        io.emit(event, ...args);
      } else if (target.kind === 'socket') {
        const s = sockets.get(target.id);
        if (s) s.emit(event, ...args);
      } else if (target.kind === 'room') {
        io.to(target.room).emit(event, ...args);
      }
      break;
    }

    case 'ack': {
      resolveAck(msg.ackId, msg.data);
      break;
    }

    case 'join': {
      const s = sockets.get(msg.socketId);
      if (s) s.join(msg.room);
      break;
    }

    case 'leave': {
      const s = sockets.get(msg.socketId);
      if (s) s.leave(msg.room);
      break;
    }

    case 'disconnect': {
      const s = sockets.get(msg.socketId);
      if (s) s.disconnect(msg.close !== false);
      break;
    }

    default:
      sendToControl({ type: 'error', message: `unknown_command: ${msg.type}` });
  }
}

const controlServer = net.createServer((socket) => {
  // Only one .NET host is expected; if a new connection comes in (host
  // restarted), replace the old one rather than running two.
  if (activeControlSocket && !activeControlSocket.destroyed) {
    activeControlSocket.destroy();
  }
  activeControlSocket = socket;
  controlBuffer = '';

  socket.on('data', (chunk) => {
    controlBuffer += chunk.toString('utf8');
    let idx;
    while ((idx = controlBuffer.indexOf('\n')) >= 0) {
      const line = controlBuffer.slice(0, idx);
      controlBuffer = controlBuffer.slice(idx + 1);
      handleControlLine(line);
    }
  });

  socket.on('close', () => {
    if (activeControlSocket === socket) activeControlSocket = null;
  });

  socket.on('error', () => {
    // swallow — 'close' will still fire and clean up
  });
});

controlServer.listen(CONTROL_PORT, CONTROL_HOST, () => {
  httpServer.listen(SOCKETIO_PORT, SOCKETIO_HOST, () => {
    // Emitted on stdout (not the control channel) so the .NET host can
    // confirm readiness even before it has connected the control socket.
    console.log(JSON.stringify({
      type: 'ready',
      socketio: `${SOCKETIO_HOST}:${SOCKETIO_PORT}`,
      control: `${CONTROL_HOST}:${CONTROL_PORT}`,
      pid: process.pid,
    }));
  });
});

process.on('SIGTERM', () => {
  io.close(() => process.exit(0));
  setTimeout(() => process.exit(0), 2000).unref();
});
process.on('SIGINT', () => process.emit('SIGTERM'));
