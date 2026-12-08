# Process Monitor

Standalone, cross-platform RAM/CPU monitor for console apps running on this
machine (e.g. `SampleApp` and `SampleApp2`), including their child processes
(e.g. the `node` process spawned by `SampleApp`'s `node-sidecar`). Runs
alongside a stress test; press Ctrl+C to stop and generate HTML reports.

Independent of `stress-test/` — does not modify `dotnet-host/`,
`node-sidecar/`, `socketionet/`, or `stress-test/` in any way.

## Install

```bash
cd process-monitor
pip install -r requirements.txt
```

## Run

Auto-detect both apps by process name (works once `SampleApp`/`SampleApp2`
are already running):

```bash
python monitor.py \
  --target "label=SampleApp;pattern=SampleApp" \
  --target "label=SampleApp2;pattern=SampleApp2"
```

Or pin to a known PID instead of name matching (useful if auto-detection
picks the wrong process):

```bash
python monitor.py --target "label=SampleApp;pid=12345"
```

Press `Ctrl+C` to stop. Reports are written to `process-monitor/output/` by
default (override with `--output-dir`):

- `report-<label>-<timestamp>.html` — one per target, RAM/CPU over time for
  the root process and each child process shown separately, plus a
  peak/avg/min summary table.
- `report-comparison-<timestamp>.html` — RAM/CPU combined (root + children)
  per app, side by side.

## Options

| Flag | Default | Meaning |
|---|---|---|
| `--target label=NAME;pid=PID` or `label=NAME;pattern=SUBSTRING` | required, repeatable | One monitored app. `pid` is tried first if given; otherwise auto-detects by case-insensitive substring match on the process name. |
| `--interval` | `3.0` | Seconds between samples |
| `--output-dir` | `process-monitor/output` | Where HTML reports are written |

## Notes

- Only `psutil` is required — no `pgrep`/`ps`/`tasklist` shell-outs, so this
  works the same on Windows, macOS, and Linux.
- If a target's root process isn't found (wrong PID, name not running yet),
  a warning is logged and the other targets keep being monitored.
- If a process exits mid-run, its data up to that point is kept and shown in
  the report; monitoring continues for the remaining processes.
- If Ctrl+C is pressed before any sample is collected, reports are still
  written (with an "no data collected" note) instead of erroring.
