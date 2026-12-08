"""Parses --target CLI strings into Target objects."""

from dataclasses import dataclass
from typing import Optional


@dataclass
class Target:
    label: str
    pid: Optional[int] = None
    pattern: Optional[str] = None


def parse_target(raw: str) -> Target:
    fields = {}
    for part in raw.split(";"):
        part = part.strip()
        if not part:
            continue
        if "=" not in part:
            raise ValueError(f"invalid target field (expected key=value): {part!r} in {raw!r}")
        key, value = part.split("=", 1)
        fields[key.strip().lower()] = value.strip()

    label = fields.get("label")
    if not label:
        raise ValueError(f"target is missing required field 'label': {raw!r}")

    pid_raw = fields.get("pid")
    pattern = fields.get("pattern")

    if pid_raw and pattern:
        raise ValueError(f"target {label!r} must set only one of 'pid' or 'pattern', not both")
    if not pid_raw and not pattern:
        raise ValueError(f"target {label!r} must set one of 'pid' or 'pattern'")

    pid = None
    if pid_raw:
        try:
            pid = int(pid_raw)
        except ValueError:
            raise ValueError(f"target {label!r} has non-numeric pid: {pid_raw!r}")

    return Target(label=label, pid=pid, pattern=pattern)


def parse_targets(raw_list: list) -> list:
    targets = [parse_target(raw) for raw in raw_list]

    seen = set()
    for t in targets:
        key = t.label.lower()
        if key in seen:
            raise ValueError(f"duplicate target label: {t.label!r}")
        seen.add(key)

    return targets
