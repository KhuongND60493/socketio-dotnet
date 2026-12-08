# SampleApp Stress Test

Standalone Node.js tool that simulates 100 concurrent Socket.IO clients
against the `SampleApp` + `node-sidecar` stack, to stress the
`order:create` → ack → `order:status` flow and exercise a few stability
scenarios (random disconnect/reconnect, abnormal payloads, long-running
soak test), while sampling RAM/CPU of both the `SampleApp` (.NET) and
`node-sidecar` (Node) processes.

Does **not** modify `dotnet-host/` or `node-sidecar/` in any way — it's a
pure external client.

## Prerequisites

1. Start `node-sidecar`:
   ```bash
   cd node-sidecar
   npm install
   npm start
   ```
2. Start `SampleApp` (e.g. via Rider, using the `launchSettings.json` profile,
   or `dotnet run --project dotnet-host/SampleApp`).

## Run

```bash
cd stress-test
npm install
cp .env.example .env   # then edit .env to point at your target
npm start
```

Runs with defaults: 100 connections, ~5 messages/sec/connection, 5 minute
duration, metrics sampled every 5s.

## Configuration

Edit `stress-test/.env` (git-ignored, so each machine/run can point at a
different target without touching tracked files — see `.env.example` for
the full list with comments). Env vars passed on the command line always
override whatever is in `.env`.

| Var | Default | Meaning |
|---|---|---|
| `SOCKETIO_HOST` | `localhost` | IP/hostname of the target `node-sidecar` |
| `SOCKETIO_PORT` | `4000` | Port of the target `node-sidecar` |
| `SOCKETIO_URL` | built from host+port | Set directly to override host/port entirely (e.g. for a non-default path/protocol) |
| `SEND_INTERVAL_MS` | `200` | Delay between `order:create` emits per connection |
| `DURATION_MINUTES` | `5` | Total test duration (use a larger value for a soak test) |
| `SAMPLE_INTERVAL_MS` | `5000` | RAM/CPU sampling interval |
| `CHAOS_DISCONNECT_INTERVAL_MS` | `10000` | How often a batch of connections is force-disconnected/reconnected |
| `CHAOS_DISCONNECT_RATIO` | `0.05` | Fraction of connected sockets disconnected per chaos tick |
| `CHAOS_PAYLOAD_INTERVAL_MS` | `15000` | How often an abnormal payload is sent |
| `EVENT_NAME` | `order:create` | Event emitted to stress the target |
| `REPLY_EVENT_NAME` | `order:status` | Event listened for to measure round-trip latency |
| `ACK_MODE` | `true` | Whether emits are sent with an ack callback. Set `false` for targets with no ack support (e.g. `SocketIoNet.TestApp`'s `echo`/`echo-reply`) |
| `MONITOR_TARGETS` | `dotnet:SampleApp/bin,node:node-sidecar/server.js` | `name:pattern,name:pattern` list of local processes to sample RAM/CPU for (matched via `pgrep -f`) |
| `DOTNET_PID` / `NODE_SIDECAR_PID` | auto-detected via `pgrep -f` | Override the `dotnet`/`node` entries above if auto-detection picks the wrong process. **Only works when the target runs on this same machine** — RAM/CPU can't be sampled for a remote target. |
| `MONITOR_LOCAL` | auto-detected from `SOCKETIO_HOST` | RAM/CPU monitoring is automatically skipped (no PID detection, no CSV output) whenever `SOCKETIO_HOST` isn't `localhost`/`127.0.0.1`/`::1`, since `pgrep`/`ps` can only see local processes — latency/throughput/error metrics are still measured normally. Set to `true`/`false` to force the behavior either way. |

Quick override without touching `.env` — e.g. a one-off soak test against a
different host:

```bash
SOCKETIO_HOST=192.168.2.104 DURATION_MINUTES=60 npm start
```

### Comparing against SocketIoNet.TestApp

`socketionet/test/SocketIoNet.TestApp` is a from-scratch Engine.IO v4 /
Socket.IO v4 server (no Node sidecar — a single ASP.NET Core process,
listening on `:5002`). It doesn't support acks, and uses `echo`/`echo-reply`
instead of `order:create`/`order:status`. To stress it with this same tool,
uncomment the "SocketIoNet.TestApp" block in `.env.example` (or set
directly):

```bash
SOCKETIO_PORT=5002 EVENT_NAME=echo REPLY_EVENT_NAME=echo-reply \
  ACK_MODE=false MONITOR_TARGETS=dotnet:SocketIoNet.TestApp/bin npm start
```

Run this, then run the default profile against `SampleApp`, and compare the
two `summary-*.json` files by hand (throughput, latency, error counts, peak
RAM/CPU) — there's no automatic side-by-side report.

## Output

Written to `stress-test/output/` (git-ignored):

- `metrics-<timestamp>.csv` — `timestamp,process,pid,rssKB,cpuPercent` rows for both processes.
- `summary-<timestamp>.json` — final report (also printed to console on exit): total sent/ack/status, average latencies, error counts by type, chaos event counts, peak RAM/CPU per process.

Stop early any time with `Ctrl+C` — the summary is still written.
