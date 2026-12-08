'use strict';

const { io } = require('socket.io-client');

/**
 * Creates `size` independent socket.io-client connections to `url`.
 * Each entry tracks its own counters and the timestamp of its last stress
 * emit, so trafficGenerator/reporter can compute round-trip latency when
 * `replyEventName` comes back.
 */
function createPool(size, url, reporter, replyEventName) {
  const pool = [];

  for (let i = 0; i < size; i += 1) {
    const socket = io(url, { reconnection: true, transports: ['websocket', 'polling'] });

    const entry = {
      id: i,
      socket,
      connected: false,
      lastSendAt: null,
    };

    socket.on('connect', () => {
      entry.connected = true;
    });

    socket.on('disconnect', (reason) => {
      entry.connected = false;
      if (reason !== 'io client disconnect') {
        // Anything other than our own deliberate chaos-disconnect counts as
        // an unexpected drop.
        reporter.recordError('unexpectedDisconnect');
      }
    });

    socket.on('connect_error', () => {
      reporter.recordError('connectError');
    });

    socket.on(replyEventName, () => {
      if (entry.lastSendAt) {
        reporter.recordStatus(Date.now() - entry.lastSendAt);
      } else {
        reporter.recordStatus(null);
      }
    });

    pool.push(entry);
  }

  return pool;
}

function closePool(pool) {
  for (const entry of pool) {
    try {
      entry.socket.removeAllListeners();
      entry.socket.disconnect();
    } catch (_) {
      // ignore — socket already gone
    }
  }
}

module.exports = { createPool, closePool };
