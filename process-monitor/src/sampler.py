"""Samples RAM/CPU for a set of targets (root + children) on a timer, in-memory."""

import time
from dataclasses import dataclass, field
from typing import Dict, List, Optional, Tuple

import psutil

from .process_tree import discover_children, resolve_root
from .targets import Target

Sample = Tuple[float, float, float]  # (timestamp, rss_mb, cpu_percent)


@dataclass
class ProcessSeries:
    pid: int
    name: str
    role: str  # "root" or "child"
    samples: List[Sample] = field(default_factory=list)
    exited_at: Optional[float] = None


class Sampler:
    def __init__(self, targets: List[Target], interval_s: float):
        self.interval_s = interval_s
        self.started_at = time.time()
        self._stopped = False

        # label -> pid -> ProcessSeries
        self.data: Dict[str, Dict[int, ProcessSeries]] = {}
        # label -> psutil.Process | None, tracked separately from self.data
        self._roots: Dict[str, object] = {}
        # label -> pid -> psutil.Process — reused across ticks so cpu_percent()'s
        # internal baseline persists (a fresh Process object always reports 0.0%).
        self._procs: Dict[str, Dict[int, object]] = {}

        for target in targets:
            self.data[target.label] = {}
            self._procs[target.label] = {}
            root = resolve_root(target)
            self._roots[target.label] = root
            if root is not None:
                self._track(target.label, root, "root")
                print(f"[sampler] target {target.label!r}: tracking root pid={root.pid}")
            else:
                print(f"[sampler] target {target.label!r}: root not found, will keep other targets running")

    def _track(self, label: str, proc, role: str):
        series_by_pid = self.data[label]
        if proc.pid not in series_by_pid:
            try:
                name = proc.name()
            except (psutil.NoSuchProcess, psutil.AccessDenied):
                name = "?"
            series_by_pid[proc.pid] = ProcessSeries(pid=proc.pid, name=name, role=role)
            self._procs[label][proc.pid] = proc
            # Warm up cpu_percent: first call after process discovery is meaningless.
            try:
                proc.cpu_percent(interval=None)
            except (psutil.NoSuchProcess, psutil.AccessDenied):
                pass

    def _sample_once(self):
        now = time.time()
        for label, root in self._roots.items():
            if root is None:
                continue

            for child in discover_children(root):
                self._track(label, child, "child")

            series_by_pid = self.data[label]
            procs_by_pid = self._procs[label]
            for pid, series in series_by_pid.items():
                if series.exited_at is not None:
                    continue
                proc = procs_by_pid[pid]
                try:
                    rss_mb = proc.memory_info().rss / (1024 * 1024)
                    cpu_percent = proc.cpu_percent(interval=None)
                    series.samples.append((now, rss_mb, cpu_percent))
                except (psutil.NoSuchProcess, psutil.AccessDenied):
                    series.exited_at = now

    def run(self):
        print(f"[sampler] sampling every {self.interval_s}s — press Ctrl+C to stop and generate reports")
        while not self._stopped:
            self._sample_once()
            time.sleep(self.interval_s)

    def stop(self):
        self._stopped = True
