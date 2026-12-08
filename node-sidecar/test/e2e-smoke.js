'use strict';
/**
 * Smoke test standing in for the .NET host: spawns server.js, plays both
 * sides of the control channel (the part .NET would normally own), and a
 * real socket.io-client acting as a POS terminal. Verifies:
 *   1. sidecar -> host: 'connect' event forwarded
 *   2. sidecar -> host: client event + ack forwarded, host resolves the ack
 *   3. host -> sidecar: 'emit' command delivered to the real client
 *   4. sidecar -> host: 'disconnect' forwarded
 */
const path = require('path');
const net = require('net');
const { spawn } = require('child_process');
const { io: ioClient } = require('socket.io-client');

const CONTROL_PORT = 4101;
const SOCKETIO_PORT = 4100;

let failed = false;
function assert(cond, msg) {
  if (!cond) {
    failed = true;
    console.error('FAIL:', msg);
  } else {
    console.log('ok:', msg);
  }
}

const child = spawn(process.execPath, [path.join(__dirname, '..', 'server.js')], {
  env: {
    ...process.env,
    SOCKETIO_PORT: String(SOCKETIO_PORT),
    SOCKETIO_HOST: '127.0.0.1',
    CONTROL_PORT: String(CONTROL_PORT),
    CONTROL_HOST: '127.0.0.1',
  },
  stdio: ['ignore', 'pipe', 'inherit'],
});

let ready = false;
child.stdout.on('data', (chunk) => {
  const line = chunk.toString('utf8').trim();
  if (!ready && line.startsWith('{')) {
    ready = true;
    runTest();
  }
});

function runTest() {
  const control = net.createConnection(CONTROL_PORT, '127.0.0.1');
  let buf = '';
  let sawConnect = false;
  let sawEvent = false;
  let sawDisconnect = false;

  control.on('data', (chunk) => {
    buf += chunk.toString('utf8');
    let idx;
    while ((idx = buf.indexOf('\n')) >= 0) {
      const line = buf.slice(0, idx);
      buf = buf.slice(idx + 1);
      if (!line.trim()) continue;
      const msg = JSON.parse(line);

      if (msg.type === 'connect') {
        sawConnect = true;
        assert(!!msg.socketId, 'control channel reported client connect with a socketId');
      }

      if (msg.type === 'event' && msg.event === 'order:create') {
        sawEvent = true;
        assert(JSON.stringify(msg.data) === JSON.stringify([{ sku: 'ABC123', qty: 2 }]),
          'event payload forwarded intact: ' + JSON.stringify(msg.data));
        // Business logic would run here; we just ack it straight back.
        control.write(JSON.stringify({ type: 'ack', ackId: msg.ackId, data: { status: 'accepted' } }) + '\n');
        // Also push an unsolicited server->client message, as PaymentHub would.
        control.write(JSON.stringify({
          type: 'emit', target: { kind: 'socket', id: msg.socketId }, event: 'order:status', data: { status: 'cooking' },
        }) + '\n');
      }

      if (msg.type === 'disconnect') {
        sawDisconnect = true;
      }
    }
  });

  const client = ioClient(`http://127.0.0.1:${SOCKETIO_PORT}`, { transports: ['websocket'] });

  client.on('connect', () => {
    client.emit('order:create', { sku: 'ABC123', qty: 2 }, (ackResponse) => {
      assert(ackResponse && ackResponse.status === 'accepted', 'client received ack resolved via .NET-side: ' + JSON.stringify(ackResponse));
    });
  });

  client.on('order:status', (payload) => {
    assert(payload && payload.status === 'cooking', 'client received server-initiated emit: ' + JSON.stringify(payload));
    client.close();
  });

  client.on('disconnect', () => {
    setTimeout(() => {
      assert(sawConnect, 'saw connect on control channel');
      assert(sawEvent, 'saw client event on control channel');
      assert(sawDisconnect, 'saw disconnect on control channel');
      control.destroy();
      child.kill('SIGTERM');
      setTimeout(() => process.exit(failed ? 1 : 0), 300);
    }, 300);
  });

  setTimeout(() => {
    if (!failed) return;
  }, 5000);
}

setTimeout(() => {
  if (!ready) {
    console.error('FAIL: server never became ready');
    child.kill('SIGKILL');
    process.exit(1);
  }
}, 5000);
