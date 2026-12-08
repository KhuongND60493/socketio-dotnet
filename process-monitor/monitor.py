#!/usr/bin/env python3
"""Standalone RAM/CPU monitor for one or more console apps (e.g. SampleApp /
SampleApp2), including their child processes. Run alongside a stress test;
press Ctrl+C to stop and generate HTML reports.

Example:
    python monitor.py \\
        --target "label=SampleApp;pattern=SampleApp" \\
        --target "label=SampleApp2;pattern=SampleApp2"
"""

import argparse
import datetime
import signal
import sys

from src.targets import parse_targets
from src.sampler import Sampler
from src.report import write_reports


def parse_args():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument(
        "--target",
        action="append",
        required=True,
        dest="targets",
        metavar="label=NAME;pid=PID|pattern=PATTERN",
        help="Process to monitor. Repeatable. Either 'pid=<n>' or 'pattern=<substring>'.",
    )
    parser.add_argument("--interval", type=float, default=3.0, help="Sampling interval in seconds (default: 3.0)")
    parser.add_argument("--output-dir", default="process-monitor/output", help="Directory to write HTML reports into")
    return parser.parse_args()


def main():
    args = parse_args()

    try:
        targets = parse_targets(args.targets)
    except ValueError as exc:
        print(f"[monitor] invalid --target: {exc}")
        sys.exit(1)

    sampler = Sampler(targets, args.interval)

    def handle_sigint(signum, frame):
        print("\n[monitor] stopping (SIGINT)...")
        sampler.stop()

    signal.signal(signal.SIGINT, handle_sigint)

    sampler.run()

    run_id = datetime.datetime.now().strftime("%Y%m%d-%H%M%S")
    paths = write_reports(args.output_dir, run_id, sampler.data)

    print("[monitor] reports written:")
    for p in paths:
        print(f"  - {p}")


if __name__ == "__main__":
    main()
