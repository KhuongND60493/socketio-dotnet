'use strict';

const fs = require('fs');
const path = require('path');

const config = require('./config');
const { createReporter } = require('./reporter');
const { createPool, closePool } = require('./connectionPool');
const trafficGenerator = require('./trafficGenerator');
const chaos = require('./chaosScenarios');
const { findPid, startMonitoring } = require('./processMonitor');

async function detectPid(label, override, pattern, { retries = 5, delayMs = 2000 } = {}) {
  if (override) return override;
  for (let attempt = 1; attempt <= retries; attempt += 1) {
    const pid = findPid(pattern);
    if (pid) return pid;
    console.warn(`[index] could not find ${label} process yet (pattern "${pattern}"), retry ${attempt}/${retries}...`);
    await new Promise((r) => setTimeout(r, delayMs));
  }
  console.warn(`[index] giving up on finding ${label} process — RAM/CPU for it won't be sampled.`);
  return null;
}

// Legacy per-name PID overrides (DOTNET_PID/NODE_SIDECAR_PID) only apply to
// MONITOR_TARGETS entries literally named "dotnet"/"node", for backward
// compatibility with the SampleApp + node-sidecar default setup.
function overrideFor(name) {
  if (name === 'dotnet') return config.DOTNET_PID;
  if (name === 'node') return config.NODE_SIDECAR_PID;
  return undefined;
}

async function main() {
  fs.mkdirSync(config.OUTPUT_DIR, { recursive: true });
  const runId = new Date().toISOString().replace(/[:.]/g, '-');
  const csvPath = path.join(config.OUTPUT_DIR, `metrics-${runId}.csv`);
  const summaryPath = path.join(config.OUTPUT_DIR, `summary-${runId}.json`);

  console.log(`[index] target: ${config.SOCKETIO_URL}, connections: ${config.CONNECTIONS}, duration: ${config.DURATION_MINUTES}m`);

  const reporter = createReporter();

  const monitorTargets = {};
  if (config.IS_LOCAL_TARGET) {
    for (const { name, pattern } of config.MONITOR_TARGETS) {
      monitorTargets[name] = await detectPid(name, overrideFor(name), pattern);
    }
    console.log(
      `[index] monitoring pids -> ${Object.entries(monitorTargets)
        .map(([name, pid]) => `${name}: ${pid || 'n/a'}`)
        .join(', ')}`,
    );
  } else {
    console.log(`[index] target host "${config.SOCKETIO_HOST}" is not local — skipping RAM/CPU monitoring, latency/error metrics only.`);
  }

  const pool = createPool(config.CONNECTIONS, config.SOCKETIO_URL, reporter, config.REPLY_EVENT_NAME);

  // Give connections a moment to establish before counting successes.
  await new Promise((r) => setTimeout(r, 2000));
  const connectedCount = pool.filter((e) => e.connected).length;
  console.log(`[index] ${connectedCount}/${config.CONNECTIONS} connections established`);

  const stopTraffic = trafficGenerator.start(pool, config.SEND_INTERVAL_MS, reporter, {
    eventName: config.EVENT_NAME,
    ackMode: config.ACK_MODE,
  });
  const stopDisconnectChaos = chaos.startRandomDisconnect(
    pool,
    { intervalMs: config.CHAOS_DISCONNECT_INTERVAL_MS, ratio: config.CHAOS_DISCONNECT_RATIO },
    reporter,
  );
  const stopPayloadChaos = chaos.startAbnormalPayload(
    pool,
    { intervalMs: config.CHAOS_PAYLOAD_INTERVAL_MS, eventName: config.EVENT_NAME, ackMode: config.ACK_MODE },
    reporter,
  );
  const stopMonitoring = config.IS_LOCAL_TARGET
    ? startMonitoring({
        targets: monitorTargets,
        intervalMs: config.SAMPLE_INTERVAL_MS,
        csvPath,
        onSample: (name, rssKB, cpuPercent) => reporter.recordSample(name, rssKB, cpuPercent),
      })
    : () => {};

  let shuttingDown = false;
  function shutdown(reason) {
    if (shuttingDown) return;
    shuttingDown = true;
    console.log(`\n[index] shutting down (${reason})...`);

    stopTraffic();
    stopDisconnectChaos();
    stopPayloadChaos();
    stopMonitoring();
    closePool(pool);

    reporter.printSummary();
    reporter.writeSummaryFile(summaryPath);
    if (config.IS_LOCAL_TARGET) console.log(`[index] metrics CSV: ${csvPath}`);
    console.log(`[index] summary JSON: ${summaryPath}`);

    process.exit(0);
  }

  process.on('SIGINT', () => shutdown('SIGINT'));
  process.on('SIGTERM', () => shutdown('SIGTERM'));

  const durationMs = config.DURATION_MINUTES * 60 * 1000;
  setTimeout(() => shutdown('duration elapsed'), durationMs);
}

main().catch((err) => {
  console.error('[index] fatal error:', err);
  process.exit(1);
});
