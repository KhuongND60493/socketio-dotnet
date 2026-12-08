'use strict';

function pickRandom(array, count) {
  const copy = [...array];
  const picked = [];
  while (picked.length < count && copy.length > 0) {
    const idx = Math.floor(Math.random() * copy.length);
    picked.push(copy.splice(idx, 1)[0]);
  }
  return picked;
}

/**
 * Periodically disconnects a random slice of currently-connected sockets and
 * reconnects them shortly after, to exercise reconnect behavior under load.
 */
function startRandomDisconnect(pool, { intervalMs, ratio }, reporter, log = console.log) {
  const timer = setInterval(() => {
    const connected = pool.filter((e) => e.connected);
    const count = Math.max(1, Math.round(connected.length * ratio));
    const targets = pickRandom(connected, count);

    for (const entry of targets) {
      entry.socket.disconnect();
      reporter.recordChaosEvent('disconnects');
      setTimeout(() => {
        entry.socket.connect();
      }, 500);
    }

    if (targets.length > 0) {
      log(`[chaos] disconnected ${targets.length} connection(s) for reconnect test`);
    }
  }, intervalMs);

  return () => clearInterval(timer);
}

function makeAbnormalPayload() {
  const kind = Math.floor(Math.random() * 3);
  if (kind === 0) {
    // Oversized string payload.
    return { orderId: 'stress-abnormal-huge', items: 'x'.repeat(1024 * 1024) };
  }
  if (kind === 1) {
    // Wrong field type.
    return { orderId: 12345, items: 'not-an-array' };
  }
  // Deeply nested object.
  let node = { value: 'leaf' };
  for (let i = 0; i < 500; i += 1) node = { child: node };
  return { orderId: 'stress-abnormal-nested', items: node };
}

/**
 * Periodically sends an intentionally malformed/oversized payload to a
 * random connection, to confirm the target system stays up under bad input.
 *
 * When ackMode is true, any ack error or timeout is expected behavior, not
 * a bug in this tool — recorded under "payloadReject". When ackMode is
 * false (no ack support on the target), there's nothing to time out on; a
 * server-side problem would instead show up as an "unexpectedDisconnect"
 * via connectionPool's own disconnect listener, so no extra bookkeeping is
 * needed here.
 */
function startAbnormalPayload(pool, { intervalMs, eventName, ackMode }, reporter, log = console.log) {
  const timer = setInterval(() => {
    const connected = pool.filter((e) => e.connected);
    if (connected.length === 0) return;
    const entry = connected[Math.floor(Math.random() * connected.length)];

    try {
      if (!ackMode) {
        entry.socket.emit(eventName, makeAbnormalPayload());
        reporter.recordChaosEvent('abnormalPayloads');
        log(`[chaos] sent abnormal payload (no-ack) to connection #${entry.id}`);
        return;
      }

      const ackTimer = setTimeout(() => {
        reporter.recordError('payloadReject');
        log('[chaos] abnormal payload got no ack within 20s (recorded as payloadReject)');
      }, 20000);

      entry.socket.emit(eventName, makeAbnormalPayload(), (ackData) => {
        clearTimeout(ackTimer);
        if (ackData && ackData.error) {
          reporter.recordError('payloadReject');
        }
      });

      reporter.recordChaosEvent('abnormalPayloads');
      log(`[chaos] sent abnormal payload to connection #${entry.id}`);
    } catch (err) {
      reporter.recordError('payloadReject');
      log(`[chaos] abnormal payload send threw (caught): ${err.message}`);
    }
  }, intervalMs);

  return () => clearInterval(timer);
}

module.exports = { startRandomDisconnect, startAbnormalPayload };
