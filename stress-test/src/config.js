'use strict';

const fs = require('fs');
const path = require('path');

/**
 * Loads KEY=VALUE pairs from a .env-style file at the project root, without
 * pulling in a dependency. Only fills in vars that aren't already set in
 * the real environment, so `FOO=bar npm start` always wins over .env.
 */
function loadDotEnv(filePath) {
  if (!fs.existsSync(filePath)) return;
  const lines = fs.readFileSync(filePath, 'utf8').split('\n');
  for (const line of lines) {
    const trimmed = line.trim();
    if (!trimmed || trimmed.startsWith('#')) continue;
    const idx = trimmed.indexOf('=');
    if (idx === -1) continue;
    const key = trimmed.slice(0, idx).trim();
    const value = trimmed.slice(idx + 1).trim();
    if (process.env[key] === undefined) {
      process.env[key] = value;
    }
  }
}

loadDotEnv(path.join(__dirname, '..', '.env'));

function int(name, fallback) {
  const v = process.env[name];
  if (v === undefined || v === '') return fallback;
  const n = parseInt(v, 10);
  return Number.isNaN(n) ? fallback : n;
}

function float(name, fallback) {
  const v = process.env[name];
  if (v === undefined || v === '') return fallback;
  const n = parseFloat(v);
  return Number.isNaN(n) ? fallback : n;
}

function bool(name, fallback) {
  const v = process.env[name];
  if (v === undefined || v === '') return fallback;
  return v.trim().toLowerCase() === 'true';
}

/**
 * Parses "name:pattern,name:pattern" into [{name, pattern}], for the set of
 * local processes to sample RAM/CPU for via `pgrep -f <pattern>`.
 */
function parseMonitorTargets(raw) {
  return raw
    .split(',')
    .map((pair) => pair.trim())
    .filter(Boolean)
    .map((pair) => {
      const idx = pair.indexOf(':');
      return { name: pair.slice(0, idx), pattern: pair.slice(idx + 1) };
    });
}

// Target server to stress: either set SOCKETIO_URL directly, or set
// SOCKETIO_HOST/SOCKETIO_PORT separately (e.g. in .env) and the URL is
// built from those. SOCKETIO_URL (if set) always wins.
const SOCKETIO_HOST = process.env.SOCKETIO_HOST || 'localhost';
const SOCKETIO_PORT = int('SOCKETIO_PORT', 4000);
const SOCKETIO_URL = process.env.SOCKETIO_URL || `http://${SOCKETIO_HOST}:${SOCKETIO_PORT}`;

// RAM/CPU monitoring only makes sense when the target runs on this same
// machine (pgrep/ps only ever see local processes). Auto-detected from
// SOCKETIO_HOST; MONITOR_LOCAL overrides it either way if ever needed.
const LOCAL_HOSTS = ['localhost', '127.0.0.1', '::1'];
const IS_LOCAL_TARGET = process.env.MONITOR_LOCAL
  ? bool('MONITOR_LOCAL', true)
  : LOCAL_HOSTS.includes(SOCKETIO_HOST.toLowerCase());

module.exports = {
  SOCKETIO_HOST,
  SOCKETIO_PORT,
  SOCKETIO_URL,
  IS_LOCAL_TARGET,

  // Fixed by SPEC BR-1 — not read from env on purpose.
  CONNECTIONS: 200,

  SEND_INTERVAL_MS: int('SEND_INTERVAL_MS', 200),
  DURATION_MINUTES: float('DURATION_MINUTES', 5),
  SAMPLE_INTERVAL_MS: int('SAMPLE_INTERVAL_MS', 5000),

  CHAOS_DISCONNECT_INTERVAL_MS: int('CHAOS_DISCONNECT_INTERVAL_MS', 10000),
  CHAOS_DISCONNECT_RATIO: float('CHAOS_DISCONNECT_RATIO', 0.05),

  CHAOS_PAYLOAD_INTERVAL_MS: int('CHAOS_PAYLOAD_INTERVAL_MS', 15000),

  // Event to stress with, the event listened for to measure round-trip
  // latency, and whether emits are sent with an ack callback. Defaults
  // match SampleApp's protocol; override to target a different server
  // (e.g. SocketIoNet.TestApp's echo/echo-reply, which has no ack support).
  EVENT_NAME: process.env.EVENT_NAME || 'order:create',
  REPLY_EVENT_NAME: process.env.REPLY_EVENT_NAME || 'order:status',
  ACK_MODE: bool('ACK_MODE', true),

  // Local processes to sample RAM/CPU for, as "name:pattern,name:pattern"
  // matched via `pgrep -f`. Default matches SampleApp + node-sidecar.
  MONITOR_TARGETS: parseMonitorTargets(
    process.env.MONITOR_TARGETS || 'dotnet:SampleApp/bin,node:node-sidecar/server.js',
  ),

  // Optional manual override for the "dotnet"/"node" default targets above;
  // undefined -> auto-detect via pgrep -f. Only meaningful when the target
  // server runs on this same machine, and only applies to targets literally
  // named "dotnet"/"node" in MONITOR_TARGETS.
  DOTNET_PID: process.env.DOTNET_PID ? int('DOTNET_PID', undefined) : undefined,
  NODE_SIDECAR_PID: process.env.NODE_SIDECAR_PID ? int('NODE_SIDECAR_PID', undefined) : undefined,

  OUTPUT_DIR: process.env.OUTPUT_DIR || path.join(__dirname, '..', 'output'),
};
