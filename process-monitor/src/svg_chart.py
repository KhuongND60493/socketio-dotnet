"""Renders a simple multi-series line chart as a self-contained SVG string.

No external charting library / CDN script is used, so the generated HTML
reports stay fully offline-readable.
"""

from html import escape

PADDING_LEFT = 50
PADDING_RIGHT = 20
PADDING_TOP = 20
PADDING_BOTTOM = 30
GRID_LINES = 4


def render_line_chart(series, width=760, height=260, y_label=""):
    """series: list of {"name": str, "color": str, "points": [(ts, value), ...]}"""
    plot_w = width - PADDING_LEFT - PADDING_RIGHT
    plot_h = height - PADDING_TOP - PADDING_BOTTOM

    all_points = [p for s in series for p in s["points"]]
    if not all_points:
        return (
            f'<svg width="{width}" height="{height}" xmlns="http://www.w3.org/2000/svg">'
            f'<text x="{width/2}" y="{height/2}" text-anchor="middle" fill="#888">no data</text></svg>'
        )

    t0 = min(p[0] for p in all_points)
    t_max = max(p[0] for p in all_points)
    t_span = max(t_max - t0, 1e-9)

    v_min = 0.0
    v_max = max(p[1] for p in all_points)
    if v_max <= 0:
        v_max = 1.0
    v_span = v_max - v_min

    def x_of(t):
        return PADDING_LEFT + ((t - t0) / t_span) * plot_w

    def y_of(v):
        return PADDING_TOP + plot_h - ((v - v_min) / v_span) * plot_h

    parts = [f'<svg width="{width}" height="{height}" xmlns="http://www.w3.org/2000/svg" font-family="sans-serif" font-size="11">']
    parts.append(f'<rect x="0" y="0" width="{width}" height="{height}" fill="#ffffff"/>')

    # Grid lines + Y axis labels
    for i in range(GRID_LINES + 1):
        frac = i / GRID_LINES
        y = PADDING_TOP + plot_h - frac * plot_h
        value = v_min + frac * v_span
        parts.append(
            f'<line x1="{PADDING_LEFT}" y1="{y:.1f}" x2="{width - PADDING_RIGHT}" y2="{y:.1f}" '
            f'stroke="#e5e5e5" stroke-width="1"/>'
        )
        parts.append(f'<text x="{PADDING_LEFT - 6}" y="{y + 3:.1f}" text-anchor="end" fill="#555">{value:.0f}</text>')

    # X axis labels (elapsed seconds, start/mid/end)
    for frac, t in [(0.0, t0), (0.5, t0 + t_span / 2), (1.0, t_max)]:
        x = PADDING_LEFT + frac * plot_w
        elapsed_s = int(t - t0)
        parts.append(
            f'<text x="{x:.1f}" y="{height - PADDING_BOTTOM + 15}" text-anchor="middle" fill="#555">{elapsed_s}s</text>'
        )

    if y_label:
        parts.append(
            f'<text x="12" y="{PADDING_TOP + 4}" fill="#555" transform="rotate(-90 12 {PADDING_TOP + 4})">'
            f'{escape(y_label)}</text>'
        )

    # Series lines
    for s in series:
        pts = sorted(s["points"], key=lambda p: p[0])
        if not pts:
            continue
        poly = " ".join(f"{x_of(t):.1f},{y_of(v):.1f}" for t, v in pts)
        parts.append(f'<polyline points="{poly}" fill="none" stroke="{s["color"]}" stroke-width="2"/>')

    # Legend
    legend_x = PADDING_LEFT
    legend_y = height - 6
    for i, s in enumerate(series):
        lx = legend_x + i * 140
        parts.append(f'<rect x="{lx}" y="{legend_y - 9}" width="10" height="10" fill="{s["color"]}"/>')
        parts.append(f'<text x="{lx + 14}" y="{legend_y}" fill="#333">{escape(s["name"])}</text>')

    parts.append("</svg>")
    return "".join(parts)
