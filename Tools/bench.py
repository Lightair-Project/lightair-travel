#!/usr/bin/env python3
"""Run a Lightair Travel benchmark scenario and judge a recording of it.

  bench.py list
  bench.py run storm                      # start recording first; the game starts after a countdown
  bench.py run storm --recording ~/Movies/rec.mp4   # also analyze once that file is finished
  bench.py analyze runs/20261127-1530-storm ~/Movies/rec.mp4

A run writes a folder under runs/: run.json (scenario, settings, build, machine, times), the
game's own frame log (frames.csv: every frame it showed, when, how long it took) and its
summary (summary.json: frame pacing, and whether the game itself kept up). Analyzing a
recording against it writes report.md and report.json with a verdict:

  PASS     the recording met every threshold;
  FAIL     the capture dropped or repeated frames, or audio and video were out of sync;
  INVALID  the game itself missed its frame rate, so the run doesn't measure the capture.

Dropped and repeated frames are blamed on the game when the game's log shows it was late
there, and on the capture otherwise. Thresholds are in scenarios.json. Python 3.8+, standard
library only; needs ffmpeg and ffprobe for analyzing.
"""

import argparse
import csv
import datetime
import json
import os
import platform
import subprocess
import sys
import time

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(HERE)
sys.path.insert(0, HERE)
import analyze_recording as rec  # noqa: E402


def load_scenarios():
    with open(os.path.join(HERE, "scenarios.json")) as f:
        return json.load(f)


def find_app(explicit):
    if explicit:
        return explicit
    candidates = [
        os.path.join(ROOT, "Builds", "macOS", "Lightair Travel.app", "Contents", "MacOS", "Lightair Travel"),
        os.path.join(ROOT, "Builds", "Windows", "Lightair Travel.exe"),
    ]
    for c in candidates:
        if os.path.exists(c):
            return c
    sys.exit("No build found in Builds/. Build it first (./build.sh) or pass --app.")


def build_info():
    try:
        commit = subprocess.run(["git", "-C", ROOT, "rev-parse", "--short=12", "HEAD"], capture_output=True, text=True).stdout.strip()
        dirty = subprocess.run(["git", "-C", ROOT, "status", "--porcelain"], capture_output=True, text=True).stdout.strip() != ""
        return commit + ("-dirty" if dirty else "")
    except OSError:
        return "unknown"


def utc_now():
    return datetime.datetime.now(datetime.timezone.utc)


def cmd_list(_args):
    data = load_scenarios()
    for name, s in data["scenarios"].items():
        print(f"{name:8} {s['duration']:5d} s  {s['about']}")


def cmd_run(args):
    data = load_scenarios()
    if args.scenario not in data["scenarios"]:
        sys.exit(f"Unknown scenario {args.scenario}. Try: bench.py list")
    d = data["defaults"]
    s = data["scenarios"][args.scenario]
    seed = args.seed if args.seed is not None else s.get("seed", d["seed"])
    fps = s.get("fps", d["fps"])
    quality = args.quality or s.get("quality", d["quality"])
    width, height = (map(int, args.res.split("x")) if args.res else (s.get("width", d["width"]), s.get("height", d["height"])))
    duration = args.duration or s["duration"]
    fullscreen = args.fullscreen or s.get("fullscreen", d["fullscreen"])

    stamp = utc_now().strftime("%Y%m%d-%H%M%S")
    run_dir = os.path.abspath(os.path.join(args.out, f"{stamp}-{args.scenario}"))
    os.makedirs(run_dir, exist_ok=True)
    app = find_app(args.app)
    game_args = [
        "-screen-width", str(width), "-screen-height", str(height), "-screen-fullscreen", "1" if fullscreen else "0",
        "-logFile", os.path.join(run_dir, "player.log"),
        "--seed", str(seed), "--fps", str(fps), "--quality", quality, "--duration", str(duration), "--overlay",
        "--frames-log", os.path.join(run_dir, "frames.csv"), "--summary", os.path.join(run_dir, "summary.json"),
    ] + s["args"] + (args.extra or [])

    run = {
        "scenario": args.scenario, "about": s["about"], "seed": seed, "fps": fps, "quality": quality,
        "resolution": f"{width}x{height}", "fullscreen": fullscreen, "duration_s": duration, "build": build_info(),
        "app": app, "args": game_args, "host": platform.platform(), "machine": platform.machine(),
        "thresholds": {**d["thresholds"], **s.get("thresholds", {})},
    }
    print(f"Scenario {args.scenario}: {s['about']}")
    print(f"Run folder: {run_dir}")
    print(f"Start recording in Lightair now. The game starts in {args.countdown} s and runs {duration} s.")
    for k in range(args.countdown, 0, -1):
        print(f"  {k}...", flush=True)
        time.sleep(1)
    run["started_utc"] = utc_now().isoformat()
    result = subprocess.run([app] + game_args)
    run["ended_utc"] = utc_now().isoformat()
    run["exit_code"] = result.returncode
    with open(os.path.join(run_dir, "run.json"), "w") as f:
        json.dump(run, f, indent=2)

    summary = read_json(os.path.join(run_dir, "summary.json"))
    if summary:
        print(f"Game: {summary['frames']} frames, median {summary['median_ms']:.1f} ms, 99% {summary['p99_ms']:.1f} ms, "
              f"late {summary['late_frames']} -> {'kept up' if summary['valid'] else 'DID NOT keep up (run invalid)'}")
    print("Stop recording now.")
    if args.recording:
        wait_for_file(args.recording)
        analyze(run_dir, args.recording, args.crop, args.start_utc)
    else:
        print(f"Then: {os.path.relpath(__file__)} analyze {run_dir} <recording>")


def wait_for_file(path, quiet_s=3.0, timeout_s=600.0):
    """Waits until the recording exists and has stopped growing."""
    print(f"Waiting for {path} to be finished...")
    start = time.time()
    last = -1
    stable_since = None
    while time.time() - start < timeout_s:
        size = os.path.getsize(path) if os.path.exists(path) else -1
        if size > 0 and size == last:
            stable_since = stable_since or time.time()
            if time.time() - stable_since >= quiet_s:
                return
        else:
            stable_since = None
        last = size
        time.sleep(0.5)
    sys.exit(f"{path} didn't appear or never stopped growing.")


def read_json(path):
    try:
        with open(path) as f:
            return json.load(f)
    except (OSError, ValueError):
        return None


def read_frames(path):
    """The game's frame log: frame -> (game time, wall ms, frame ms)."""
    out = {}
    try:
        with open(path, newline="") as f:
            for row in csv.DictReader(f):
                out[int(row["frame"])] = (float(row["game_time_s"]), int(row["wall_ms_of_day"]), float(row["frame_ms"]))
    except OSError:
        pass
    return out


def analyze(run_dir, recording, crop=None, start_utc=None):
    run = read_json(os.path.join(run_dir, "run.json")) or {}
    summary = read_json(os.path.join(run_dir, "summary.json"))
    game = read_frames(os.path.join(run_dir, "frames.csv"))
    thresholds = run.get("thresholds") or load_scenarios()["defaults"]["thresholds"]
    target_ms = summary["target_ms"] if summary else 1000.0 / 60.0

    r = rec.analyze(recording, crop, rec.parse_utc(start_utc) if start_utc else None)
    if "error" in r:
        sys.exit(r["error"])

    def late(frame):
        g = game.get(frame)
        return g is not None and g[2] > target_ms * 1.5

    # Blame: the game, where its own log shows it was late; the capture otherwise.
    drops = []
    for d in r["dropped"]:
        game_late = any(late(f) for f in range(d["from"] + 1, d["to"] + 1))
        drops.append({**d, "cause": "game" if game_late else "capture"})
    repeats = []
    for x in r["repeated"]:
        game_late = late(x["frame"] + 1) or late(x["frame"])
        repeats.append({**x, "cause": "game" if game_late else "capture"})

    minutes = max(1e-6, (r["frames"][-1]["pts"] - r["frames"][0]["pts"]) / 60.0)
    capture_drops = sum(d["missing"] for d in drops if d["cause"] == "capture")
    capture_repeats = sum(1 for x in repeats if x["cause"] == "capture")
    checks = []

    def check(name, value, limit, ok, unit=""):
        checks.append({"check": name, "value": value, "limit": limit, "ok": ok, "unit": unit})

    check("Game frames dropped by the capture, per minute", round(capture_drops / minutes, 2), thresholds["dropped_per_min"],
          capture_drops / minutes <= thresholds["dropped_per_min"])
    check("Game frames repeated by the capture, per minute", round(capture_repeats / minutes, 2), thresholds["repeated_per_min"],
          capture_repeats / minutes <= thresholds["repeated_per_min"])
    check("Out-of-order frames", len(r["out_of_order"]), 0, len(r["out_of_order"]) == 0)
    if "sync" in r:
        s = r["sync"]
        check("Audio vs video, mean (ms, + = audio late)", round(s["mean_ms"], 1),
              f"-{thresholds['audio_early_ms']}..+{thresholds['audio_late_ms']}",
              -thresholds["audio_early_ms"] <= s["mean_ms"] <= thresholds["audio_late_ms"])
        check("Audio vs video, spread (ms)", round(s["spread_ms"], 1), thresholds["sync_spread_ms"], s["spread_ms"] <= thresholds["sync_spread_ms"])
        check("Audio vs video, drift (ms/min)", round(s["drift_ms_per_min"], 2), thresholds["sync_drift_ms_per_min"],
              abs(s["drift_ms_per_min"]) <= thresholds["sync_drift_ms_per_min"])

    valid = summary is None or summary.get("valid", True)
    verdict = "INVALID" if not valid else ("PASS" if all(c["ok"] for c in checks) else "FAIL")

    report = {"verdict": verdict, "run": run, "game": summary, "recording": recording, "checks": checks,
              "drops": drops, "repeats": repeats, "sync": r.get("sync"), "delay": r.get("delay"),
              "recorded_frames": r["recorded_frames"], "unreadable_frames": r["unreadable_frames"],
              "game_frames_per_recorded_frame": r["game_frames_per_recorded_frame"]}
    with open(os.path.join(run_dir, "report.json"), "w") as f:
        json.dump(report, f, indent=2)
    md = render_markdown(report)
    with open(os.path.join(run_dir, "report.md"), "w") as f:
        f.write(md)
    print(md)
    return report


def render_markdown(r):
    run, game = r["run"], r["game"]
    lines = [f"# {run.get('scenario', '?')}: {r['verdict']}", ""]
    if r["verdict"] == "INVALID":
        lines += ["The game itself didn't keep its frame rate, so this run doesn't measure the capture. "
                  "Use a lower `--quality` or resolution, or a faster machine.", ""]
    lines += [f"- Build {run.get('build', '?')}, seed {run.get('seed', '?')}, {run.get('resolution', '?')} at {run.get('fps', '?')} fps, "
              f"quality {run.get('quality', '?')}, {run.get('duration_s', '?')} s",
              f"- Machine: {run.get('host', '?')}" + (f", {game['gpu']} ({game['graphics']})" if game else ""),
              f"- Recording: `{r['recording']}`, {r['recorded_frames']} frames ({r['unreadable_frames']} unreadable), "
              f"{r['game_frames_per_recorded_frame']} game frame(s) per recorded frame", ""]
    if game:
        lines += [f"Game pacing: median {game['median_ms']:.1f} ms, 95% {game['p95_ms']:.1f} ms, 99% {game['p99_ms']:.1f} ms, "
                  f"max {game['max_ms']:.1f} ms; {game['late_frames']} late frames ({game['late_share'] * 100:.2f}%) "
                  f"-> {'kept up' if game['valid'] else 'did not keep up'}.", ""]
    lines += ["| Check | Value | Limit | |", "|---|---|---|---|"]
    for c in r["checks"]:
        lines.append(f"| {c['check']} | {c['value']} | {c['limit']} | {'ok' if c['ok'] else '**fail**'} |")
    lines.append("")
    if r["delay"]:
        d = r["delay"]
        lines += [f"Delay from the game drawing a frame to its recording: median {d['median_ms']:.0f} ms, "
                  f"95% {d['p95_ms']:.0f} ms (range {d['min_ms']:.0f}..{d['max_ms']:.0f}).", ""]
    if r["drops"]:
        lines += ["Dropped frames:", ""]
        lines += [f"- {d['at']:.3f} s: frame {d['from']} -> {d['to']}, {d['missing']} missing ({d['cause']})" for d in r["drops"][:30]]
        lines.append("")
    if r["repeats"]:
        lines += ["Repeated frames:", ""]
        lines += [f"- {x['at']:.3f} s: frame {x['frame']} ({x['cause']})" for x in r["repeats"][:30]]
        lines.append("")
    return "\n".join(lines)


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    sub = ap.add_subparsers(dest="cmd", required=True)
    sub.add_parser("list", help="the scenarios")
    p = sub.add_parser("run", help="run a scenario (record it meanwhile)")
    p.add_argument("scenario")
    p.add_argument("--seed", type=int)
    p.add_argument("--quality", choices=["low", "medium", "high"])
    p.add_argument("--res", help="WIDTHxHEIGHT")
    p.add_argument("--duration", type=int, help="seconds (overrides the scenario's)")
    p.add_argument("--fullscreen", action="store_true")
    p.add_argument("--app", help="path to the game's executable")
    p.add_argument("--out", default=os.path.join(ROOT, "runs"))
    p.add_argument("--countdown", type=int, default=5)
    p.add_argument("--recording", help="the recording file; analyzed once it's finished")
    p.add_argument("--crop", help="w:h:x:y of the game inside the recording")
    p.add_argument("--start-utc", help="HH:MM:SS.mmm UTC when the recording's first frame was taken")
    p.add_argument("extra", nargs="*", help="more options for the game, after --")
    a = sub.add_parser("analyze", help="judge a recording of a run")
    a.add_argument("run_dir")
    a.add_argument("recording")
    a.add_argument("--crop")
    a.add_argument("--start-utc")
    args = ap.parse_args()
    if args.cmd == "list":
        cmd_list(args)
    elif args.cmd == "run":
        cmd_run(args)
    else:
        analyze(args.run_dir, args.recording, args.crop, args.start_utc)


if __name__ == "__main__":
    main()
