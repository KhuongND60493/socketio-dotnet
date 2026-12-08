'use strict';

const { execSync } = require('child_process');
const fs = require('fs');

/**
 * Finds a running process's PID by matching its full command line.
 * Returns null if none found; logs a warning if more than one matches
 * (picks the first, since that's almost certainly a stale/duplicate process).
 */
function findPid(pattern) {
  try {
    const out = execSync(`pgrep -f "${pattern}"`, { encoding: 'utf8' }).trim();
    if (!out) return null;
    const pids = out.split('\n').filter(Boolean);
    if (pids.length > 1) {
      console.warn(`[processMonitor] pattern "${pattern}" matched ${pids.length} processes (${pids.join(', ')}) — using ${pids[0]}`);
    }
    return parseInt(pids[0], 10);
  } catch (_) {
    // pgrep exits with status 1 when nothing matches.
    return null;
  }
}

/**
 * Samples RSS (KB) and %CPU for a single PID via `ps`. Returns null if the
 * process is no longer alive.
 */
function sampleProcess(pid) {
  try {
    const out = execSync(`ps -o rss=,pcpu= -p ${pid}`, { encoding: 'utf8' }).trim();
    if (!out) return null;
    const [rss, cpu] = out.split(/\s+/).map(Number);
    if (Number.isNaN(rss) || Number.isNaN(cpu)) return null;
    return { rssKB: rss, cpuPercent: cpu };
  } catch (_) {
    return null;
  }
}

/**
 * Starts periodic RAM/CPU sampling for up to two named processes, appending
 * each sample as a CSV row and forwarding it to onSample(name, rssKB, cpuPercent)
 * so the caller (reporter) can track peaks.
 */
function startMonitoring({ targets, intervalMs, csvPath, onSample, log = console.log }) {
  fs.writeFileSync(csvPath, 'timestamp,process,pid,rssKB,cpuPercent\n');

  const alive = { ...targets };

  const timer = setInterval(() => {
    const ts = new Date().toISOString();
    for (const [name, pid] of Object.entries(alive)) {
      if (!pid) continue;
      const sample = sampleProcess(pid);
      if (!sample) {
        log(`[processMonitor] process "${name}" (pid ${pid}) no longer reachable — stopping samples for it`);
        alive[name] = null;
        continue;
      }
      fs.appendFileSync(csvPath, `${ts},${name},${pid},${sample.rssKB},${sample.cpuPercent}\n`);
      onSample(name, sample.rssKB, sample.cpuPercent);
    }
  }, intervalMs);

  return () => clearInterval(timer);
}

module.exports = { findPid, sampleProcess, startMonitoring };
