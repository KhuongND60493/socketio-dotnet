'use strict';

let nextOrderId = 0;

function makeOrderPayload() {
  nextOrderId += 1;
  return { orderId: `stress-${process.pid}-${nextOrderId}`, items: ['burger', 'fries'] };
}

/**
 * Starts one send loop per connection, each on its own setInterval so a slow
 * ack on one connection never blocks the others. Start times are staggered
 * across SEND_INTERVAL_MS so all 100 connections don't fire on the exact
 * same event-loop tick.
 *
 * When ackMode is false (target has no ack support, e.g. SocketIoNet's
 * echo/echo-reply), emits fire without a callback — only the round-trip via
 * REPLY_EVENT_NAME (handled in connectionPool) measures latency, since
 * there's no ack to time or time out.
 */
function start(pool, intervalMs, reporter, { eventName, ackMode }) {
  const timers = [];

  pool.forEach((entry, idx) => {
    const staggerMs = Math.floor((idx / pool.length) * intervalMs);

    const startTimer = setTimeout(() => {
      const timer = setInterval(() => {
        if (!entry.connected) return;

        entry.lastSendAt = Date.now();
        reporter.recordSend();

        if (!ackMode) {
          entry.socket.emit(eventName, makeOrderPayload());
          return;
        }

        const sendStart = Date.now();
        entry.socket.emit(eventName, makeOrderPayload(), (ackData) => {
          const ackLatency = Date.now() - sendStart;
          if (ackData && ackData.error === 'ack_timeout') {
            reporter.recordError('timeout');
          } else {
            reporter.recordAck(ackLatency);
          }
        });
      }, intervalMs);
      timers.push(timer);
    }, staggerMs);

    timers.push(startTimer);
  });

  return () => timers.forEach((t) => clearInterval(t));
}

module.exports = { start };
