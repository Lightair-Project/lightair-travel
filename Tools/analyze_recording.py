#!/usr/bin/env python3
"""Measure a recording of Lightair Travel's test overlay (run it with --overlay or --scene sync).

Reads the barcode on every recorded frame and the beeps in the audio, and reports:
  - frames: how many game frames each recorded frame advanced; dropped, repeated and
    out-of-order frames, and where;
  - sync: for each flash, the audio beep's offset from the video flash (positive: audio late),
    with mean, spread and drift over the recording;
  - delay, when the recording's start time is known: how long after the game drew a frame it
    was recorded (frame time in the recording against the wall clock in the barcode).

Needs ffmpeg and ffprobe on PATH. Python 3.8+, standard library only.

  analyze_recording.py recording.mp4
  analyze_recording.py recording.mkv --crop 1920:1080:0:0     # the game's area, if the recording is bigger
  analyze_recording.py recording.mp4 --start-utc 14:03:22.250 # when the recording's first frame was taken
  analyze_recording.py recording.mp4 --json report.json

The barcode (see TestOverlay.cs): two rows across the top 2/22 of the game's picture, 32
equal cells each, lit = 1. Row 1: cells 0 and 31 lit, 1 and 30 dark (markers); 2-25 the frame
number, 24 bits, most significant first; 26 the frame number's lowest bit; 27-29 lit while a
flash is on. Row 2: same markers; 2-28 the wall clock (ms since midnight UTC), 27 bits; 29 its
lowest bit.

bench.py uses the functions here; this file can also be run on its own.
"""

import argparse
import array
import json
import math
import re
import statistics
import subprocess
import sys

BLOCKS = 32
STRIP = 22
BEEP_HZ = 1000.0
RATE = 48000
DAY_MS = 86_400_000


def video_frames(path, crop):
    """Yields (pts seconds, row 1 levels, row 2 levels) for every frame."""
    pre = f"crop={crop}," if crop else ""
    vf = f"{pre}crop=iw:ih*2/{STRIP}:0:0,scale={BLOCKS}:2:flags=area,format=gray,showinfo"
    proc = subprocess.Popen(
        ["ffmpeg", "-v", "info", "-nostats", "-i", path, "-an", "-vf", vf, "-f", "rawvideo", "-"],
        stdout=subprocess.PIPE, stderr=subprocess.PIPE)
    out, err = proc.communicate()
    if proc.returncode != 0:
        sys.exit("ffmpeg failed reading the video:\n" + err.decode(errors="replace")[-2000:])
    times = [float(m) for m in re.findall(rb"pts_time:\s*([-0-9.e]+)", err)]
    size = BLOCKS * 2
    for i in range(len(out) // size):
        chunk = out[i * size:(i + 1) * size]
        yield (times[i] if i < len(times) else float("nan")), chunk[:BLOCKS], chunk[BLOCKS:]


def _bits(row):
    bits = [b >= 128 for b in row]
    if not (bits[0] and not bits[1] and not bits[30] and bits[31]):
        return None
    return bits


def decode(row1, row2=None):
    """(frame number, flash, wall ms or None) from the barcode rows, or None if unreadable."""
    bits = _bits(row1)
    if bits is None:
        return None
    number = 0
    for b in bits[2:26]:
        number = (number << 1) | int(b)
    if (number & 1) != int(bits[26]):
        return None
    flash = sum(bits[27:30]) >= 2
    wall = None
    if row2 is not None:
        cbits = _bits(row2)
        if cbits is not None:
            ms = 0
            for b in cbits[2:29]:
                ms = (ms << 1) | int(b)
            if (ms & 1) == int(cbits[29]) and ms < DAY_MS:
                wall = ms
    return number, flash, wall


def audio_samples(path):
    proc = subprocess.run(
        ["ffmpeg", "-v", "error", "-i", path, "-vn", "-ac", "1", "-ar", str(RATE), "-f", "s16le", "-"],
        capture_output=True)
    if proc.returncode != 0 or not proc.stdout:
        return None
    samples = array.array("h")
    samples.frombytes(proc.stdout[: len(proc.stdout) // 2 * 2])
    return samples


def beep_onsets(samples):
    """Start times of 1 kHz beeps: Goertzel power in 2.5 ms windows, onset after quiet."""
    win = RATE // 400
    k = 2.0 * math.cos(2.0 * math.pi * BEEP_HZ / RATE)
    powers = []
    for start in range(0, len(samples) - win, win):
        s1 = s2 = 0.0
        for x in samples[start:start + win]:
            s0 = x + k * s1 - s2
            s2 = s1
            s1 = s0
        powers.append(s1 * s1 + s2 * s2 - k * s1 * s2)
    if not powers:
        return []
    peak = max(powers)
    if peak <= 0:
        return []
    threshold = peak * 0.1
    onsets, quiet = [], 0
    for i, p in enumerate(powers):
        if p >= threshold:
            if quiet >= 40:   # at least 100 ms of quiet before
                level = math.sqrt(p) / (win / 2.0) * 0.25
                start = i * win
                lead = next((j for j in range(win) if abs(samples[start + j]) >= level), 0)
                onsets.append((start + lead) / RATE)
            quiet = 0
        else:
            quiet += 1
    return onsets


def creation_time_ms(path):
    """The recording's creation time (ms since midnight UTC) from its metadata, if it has one."""
    proc = subprocess.run(["ffprobe", "-v", "error", "-show_entries", "format_tags=creation_time",
                           "-of", "default=nw=1:nk=1", path], capture_output=True, text=True)
    m = re.search(r"T(\d\d):(\d\d):(\d\d)(?:\.(\d+))?", proc.stdout or "")
    if not m:
        return None
    frac = float("0." + m.group(4)) if m.group(4) else 0.0
    return ((int(m.group(1)) * 60 + int(m.group(2))) * 60 + int(m.group(3)) + frac) * 1000.0


def parse_utc(text):
    h, m, s = text.split(":")
    return ((int(h) * 60 + int(m)) * 60 + float(s)) * 1000.0


def analyze(path, crop=None, start_utc_ms=None):
    """Everything measurable from one recording, as a dict (see the module docs)."""
    frames, unreadable = [], 0
    for pts, row1, row2 in video_frames(path, crop):
        d = decode(row1, row2)
        if d is None:
            unreadable += 1
            continue
        frames.append({"pts": pts, "frame": d[0], "flash": d[1], "wall": d[2]})
    if len(frames) < 2:
        return {"error": "no readable barcode (was the game run with --overlay or --scene sync? use --crop if the "
                         "recording shows more than the game)", "recorded_frames": len(frames) + unreadable}

    steps = [frames[i]["frame"] - frames[i - 1]["frame"] for i in range(1, len(frames))]
    forward = [s for s in steps if s > 0]
    usual = statistics.mode(forward) if forward else 1
    repeated = [{"at": frames[i]["pts"], "frame": frames[i]["frame"]} for i in range(1, len(frames)) if steps[i - 1] == 0]
    dropped = [{"at": frames[i]["pts"], "from": frames[i - 1]["frame"], "to": frames[i]["frame"], "missing": steps[i - 1] - usual}
               for i in range(1, len(frames)) if steps[i - 1] > usual]
    backwards = [{"at": frames[i]["pts"], "from": frames[i - 1]["frame"], "to": frames[i]["frame"]}
                 for i in range(1, len(frames)) if steps[i - 1] < 0]

    flashes = [frames[i]["pts"] for i in range(1, len(frames)) if frames[i]["flash"] and not frames[i - 1]["flash"]]
    samples = audio_samples(path)
    beeps = beep_onsets(samples) if samples else []
    offsets = []
    for v in flashes:
        near = min(beeps, key=lambda a: abs(a - v), default=None)
        if near is not None and abs(near - v) < 0.5:
            offsets.append((v, (near - v) * 1000.0))

    report = {
        "recorded_frames": len(frames) + unreadable,
        "unreadable_frames": unreadable,
        "game_frames": [frames[0]["frame"], frames[-1]["frame"]],
        "game_frames_per_recorded_frame": usual,
        "repeated": repeated,
        "dropped": dropped,
        "game_frames_lost": sum(d["missing"] for d in dropped),
        "out_of_order": backwards,
        "flashes": len(flashes),
        "beeps": len(beeps),
        "offsets_ms": [{"at": t, "offset": o} for t, o in offsets],
        "frames": frames,
    }
    if offsets:
        values = [o for _, o in offsets]
        mean = statistics.fmean(values)
        drift = 0.0
        if len(offsets) > 2:
            xs = [t for t, _ in offsets]
            mx = statistics.fmean(xs)
            den = sum((x - mx) ** 2 for x in xs)
            if den > 0:
                drift = sum((x - mx) * (y - mean) for x, y in offsets) / den * 60.0
        report["sync"] = {"mean_ms": mean, "min_ms": min(values), "max_ms": max(values),
                          "spread_ms": statistics.pstdev(values) if len(values) > 1 else 0.0,
                          "drift_ms_per_min": drift}

    # Delay: when each frame was recorded (recording start + its time in the recording) against
    # when the game drew it (the barcode's wall clock).
    if start_utc_ms is None:
        start_utc_ms = creation_time_ms(path)
    if start_utc_ms is not None:
        delays = []
        for f in frames:
            if f["wall"] is None:
                continue
            d = (start_utc_ms + f["pts"] * 1000.0 - f["wall"]) % DAY_MS
            if d > DAY_MS / 2:
                d -= DAY_MS
            delays.append(d)
        if delays:
            delays.sort()
            report["delay"] = {"median_ms": delays[len(delays) // 2], "p95_ms": delays[int(len(delays) * 0.95)],
                               "min_ms": delays[0], "max_ms": delays[-1], "start_utc_ms": start_utc_ms}
    return report


def print_report(r):
    if "error" in r:
        print(r["error"])
        return
    print(f"Recorded frames: {r['recorded_frames']} ({r['unreadable_frames']} unreadable)")
    print(f"Game frames {r['game_frames'][0]}..{r['game_frames'][1]}, {r['game_frames_per_recorded_frame']} per recorded frame as a rule")
    print(f"Repeated (same game frame twice): {len(r['repeated'])}")
    print(f"Dropped: {len(r['dropped'])} times, {r['game_frames_lost']} game frames lost")
    for d in r["dropped"][:20]:
        print(f"  at {d['at']:8.3f} s: frame {d['from']} -> {d['to']} ({d['missing']} missing)")
    if len(r["dropped"]) > 20:
        print(f"  ... and {len(r['dropped']) - 20} more")
    for x in r["repeated"][:10]:
        print(f"  repeat at {x['at']:8.3f} s: frame {x['frame']}")
    if r["out_of_order"]:
        print(f"Out of order: {len(r['out_of_order'])}")
    print(f"Flashes: {r['flashes']}, beeps: {r['beeps']}, paired: {len(r['offsets_ms'])}")
    if "sync" in r:
        s = r["sync"]
        print(f"Audio vs video: mean {s['mean_ms']:+.1f} ms (positive: audio late), min {s['min_ms']:+.1f}, "
              f"max {s['max_ms']:+.1f}, spread {s['spread_ms']:.1f} ms, drift {s['drift_ms_per_min']:+.2f} ms/min")
    elif r["flashes"] and not r["beeps"]:
        print("No beeps found in the audio (was the game silent, or the audio not recorded?)")
    if "delay" in r:
        d = r["delay"]
        print(f"Delay from the game drawing a frame to its recording: median {d['median_ms']:.0f} ms, "
              f"95% {d['p95_ms']:.0f} ms, range {d['min_ms']:.0f}..{d['max_ms']:.0f} ms")


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("recording")
    ap.add_argument("--crop", help="w:h:x:y of the game's picture inside the recording (ffmpeg crop syntax)")
    ap.add_argument("--start-utc", help="HH:MM:SS.mmm (UTC) when the recording's first frame was taken")
    ap.add_argument("--json", help="also write the report here")
    args = ap.parse_args()
    r = analyze(args.recording, args.crop, parse_utc(args.start_utc) if args.start_utc else None)
    print_report(r)
    if args.json:
        r = {k: v for k, v in r.items() if k != "frames"}
        with open(args.json, "w") as f:
            json.dump(r, f, indent=2)
    if "error" in r:
        sys.exit(1)


if __name__ == "__main__":
    main()
