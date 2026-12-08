"""Builds the per-app and comparison HTML reports from sampled data."""

import os
from html import escape

from .svg_chart import render_line_chart

COLORS = ["#2563eb", "#dc2626", "#16a34a", "#d97706", "#7c3aed", "#0891b2"]

PAGE_CSS = """
body { font-family: -apple-system, Segoe UI, sans-serif; margin: 24px; color: #1a1a1a; background: #fafafa; }
h1 { margin-bottom: 4px; }
h2 { margin-top: 32px; }
table { border-collapse: collapse; margin-top: 8px; width: 100%; max-width: 900px; }
th, td { border: 1px solid #ddd; padding: 6px 10px; text-align: right; font-size: 13px; }
th:first-child, td:first-child { text-align: left; }
th { background: #f0f0f0; }
.meta { color: #666; font-size: 13px; margin-bottom: 20px; }
.exited { color: #b91c1c; }
.chart-wrap { background: #fff; border: 1px solid #e5e5e5; border-radius: 6px; padding: 8px; display: inline-block; margin-right: 16px; }
"""


def summarize(samples):
    if not samples:
        return {
            "peak_rss_mb": None,
            "avg_rss_mb": None,
            "min_rss_mb": None,
            "peak_cpu": None,
            "avg_cpu": None,
        }
    rss_values = [s[1] for s in samples]
    cpu_values = [s[2] for s in samples]
    return {
        "peak_rss_mb": max(rss_values),
        "avg_rss_mb": sum(rss_values) / len(rss_values),
        "min_rss_mb": min(rss_values),
        "peak_cpu": max(cpu_values),
        "avg_cpu": sum(cpu_values) / len(cpu_values),
    }


def _fmt(value, suffix=""):
    return "n/a" if value is None else f"{value:.1f}{suffix}"


def _summary_table_rows(process_series):
    rows = []
    for pid, series in sorted(process_series.items(), key=lambda kv: (kv[1].role, kv[0])):
        s = summarize(series.samples)
        status = (
            f'<span class="exited">exited</span>' if series.exited_at is not None else "running"
        )
        rows.append(
            "<tr>"
            f"<td>{escape(series.name)} ({series.role}, pid={pid})</td>"
            f"<td>{_fmt(s['peak_rss_mb'], ' MB')}</td>"
            f"<td>{_fmt(s['avg_rss_mb'], ' MB')}</td>"
            f"<td>{_fmt(s['min_rss_mb'], ' MB')}</td>"
            f"<td>{_fmt(s['peak_cpu'], '%')}</td>"
            f"<td>{_fmt(s['avg_cpu'], '%')}</td>"
            f"<td>{status}</td>"
            "</tr>"
        )
    if not rows:
        rows.append('<tr><td colspan="7">no data collected for this target</td></tr>')
    return "".join(rows)


def render_app_report(label, process_series):
    ram_series = []
    cpu_series = []
    for i, (pid, series) in enumerate(sorted(process_series.items())):
        color = COLORS[i % len(COLORS)]
        name = f"{series.name} ({series.role}, pid={pid})"
        ram_series.append({"name": name, "color": color, "points": [(t, v) for t, v, _ in series.samples]})
        cpu_series.append({"name": name, "color": color, "points": [(t, c) for t, _, c in series.samples]})

    ram_chart = render_line_chart(ram_series, y_label="RAM (MB)")
    cpu_chart = render_line_chart(cpu_series, y_label="CPU (%)")

    return f"""<!DOCTYPE html>
<html><head><meta charset="utf-8"><title>Process report — {escape(label)}</title>
<style>{PAGE_CSS}</style></head>
<body>
<h1>{escape(label)}</h1>
<div class="meta">Processes tracked (root + children): {len(process_series)}</div>

<h2>RAM over time</h2>
<div class="chart-wrap">{ram_chart}</div>

<h2>CPU over time</h2>
<div class="chart-wrap">{cpu_chart}</div>

<h2>Summary</h2>
<table>
<tr><th>Process</th><th>Peak RAM</th><th>Avg RAM</th><th>Min RAM</th><th>Peak CPU</th><th>Avg CPU</th><th>Status</th></tr>
{_summary_table_rows(process_series)}
</table>
</body></html>
"""


def _combined_series(process_series):
    """Sums RAM/CPU across all processes of a target, aligned by sample index."""
    max_len = max((len(s.samples) for s in process_series.values()), default=0)
    combined = []
    for i in range(max_len):
        ts = None
        total_rss = 0.0
        total_cpu = 0.0
        for series in process_series.values():
            if i < len(series.samples):
                t, rss, cpu = series.samples[i]
                ts = t if ts is None else ts
                total_rss += rss
                total_cpu += cpu
        if ts is not None:
            combined.append((ts, total_rss, total_cpu))
    return combined


def render_comparison_report(all_targets):
    ram_series = []
    cpu_series = []
    rows = []
    for i, (label, process_series) in enumerate(all_targets.items()):
        color = COLORS[i % len(COLORS)]
        combined = _combined_series(process_series)
        ram_series.append({"name": label, "color": color, "points": [(t, v) for t, v, _ in combined]})
        cpu_series.append({"name": label, "color": color, "points": [(t, c) for t, _, c in combined]})

        s = summarize(combined)
        rows.append(
            "<tr>"
            f"<td>{escape(label)}</td>"
            f"<td>{_fmt(s['peak_rss_mb'], ' MB')}</td>"
            f"<td>{_fmt(s['avg_rss_mb'], ' MB')}</td>"
            f"<td>{_fmt(s['peak_cpu'], '%')}</td>"
            f"<td>{_fmt(s['avg_cpu'], '%')}</td>"
            "</tr>"
        )

    ram_chart = render_line_chart(ram_series, y_label="RAM (MB)")
    cpu_chart = render_line_chart(cpu_series, y_label="CPU (%)")

    return f"""<!DOCTYPE html>
<html><head><meta charset="utf-8"><title>Comparison report</title>
<style>{PAGE_CSS}</style></head>
<body>
<h1>Comparison</h1>
<div class="meta">Total RAM/CPU (root + all children combined) per app, over time</div>

<h2>RAM over time</h2>
<div class="chart-wrap">{ram_chart}</div>

<h2>CPU over time</h2>
<div class="chart-wrap">{cpu_chart}</div>

<h2>Summary</h2>
<table>
<tr><th>App</th><th>Peak RAM</th><th>Avg RAM</th><th>Peak CPU</th><th>Avg CPU</th></tr>
{"".join(rows)}
</table>
</body></html>
"""


def write_reports(output_dir, run_id, data):
    os.makedirs(output_dir, exist_ok=True)
    written = []

    for label, process_series in data.items():
        path = os.path.join(output_dir, f"report-{label}-{run_id}.html")
        with open(path, "w", encoding="utf-8") as f:
            f.write(render_app_report(label, process_series))
        written.append(path)

    comparison_path = os.path.join(output_dir, f"report-comparison-{run_id}.html")
    with open(comparison_path, "w", encoding="utf-8") as f:
        f.write(render_comparison_report(data))
    written.append(comparison_path)

    return written
