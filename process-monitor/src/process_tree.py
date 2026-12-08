"""Resolves target processes (by pid or name pattern) and discovers their children."""

import psutil

from .targets import Target


def _strip_exe_suffix(name: str) -> str:
    if name.lower().endswith(".exe"):
        return name[: -len(".exe")]
    return name


def resolve_root(target: Target):
    """Returns a psutil.Process for the target's root, or None if not found."""
    if target.pid is not None:
        try:
            return psutil.Process(target.pid)
        except psutil.NoSuchProcess:
            print(f"[process-tree] target {target.label!r}: no process with pid={target.pid}")
            return None

    pattern = target.pattern.lower()
    for proc in psutil.process_iter(["pid", "name"]):
        try:
            name = _strip_exe_suffix(proc.info["name"] or "").lower()
        except (psutil.NoSuchProcess, psutil.AccessDenied):
            continue
        if pattern in name:
            try:
                return psutil.Process(proc.info["pid"])
            except psutil.NoSuchProcess:
                continue

    print(f"[process-tree] target {target.label!r}: no process matching pattern {target.pattern!r}")
    return None


def discover_children(root):
    """Returns the live list of descendant processes for root, skipping any that errored."""
    if root is None:
        return []
    try:
        children = root.children(recursive=True)
    except (psutil.NoSuchProcess, psutil.AccessDenied):
        return []

    alive = []
    for child in children:
        try:
            if child.is_running():
                alive.append(child)
        except (psutil.NoSuchProcess, psutil.AccessDenied):
            continue
    return alive
