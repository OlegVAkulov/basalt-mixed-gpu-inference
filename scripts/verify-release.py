"""Verify the published benchmark evidence without model weights or a GPU."""

import csv
import hashlib
import json
import math
from pathlib import Path
import statistics
import struct


ROOT = Path(__file__).resolve().parents[1]
AQUARIUM = ROOT / "benchmarks/aquarium"
QUALITY = ROOT / "benchmarks/quality"
PERFORMANCE = ROOT / "benchmarks/performance"


def check(ok, message):
    if not ok:
        raise ValueError(message)


def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def read_json(path):
    return json.loads(path.read_text(encoding="utf-8"))


def aquarium():
    report = read_json(AQUARIUM / "report.json")
    html = AQUARIUM / "aquarium.html"
    check(html.stat().st_size == 40382, "Unexpected HTML size")
    check(digest(html) == report["sha256"] ==
          "897ea4dbea33af0ea065f5efb43fa7ab77fea4e6a3dbacd75d538b1df3b0b51f",
          "HTML checksum does not match the recorded test")
    check(digest(AQUARIUM / "prompt.md") ==
          "a1b4e7e9fffabfff589119daf77fe082eb0a1a7d7d61afb6033e994c762325ab",
          "Prompt bytes changed")
    check(report["status"] == "pass" and report["file_path"] == html.name and
          report["report_path"] == "report.json", "Unexpected final report metadata")
    capture = report["checks"][0]
    check(capture["assertions"]["canvas-motion"] == "pass" and not capture["failures"],
          "Edge did not pass the motion check")
    check(capture["capturedAtMs"] == {"0": 0, "7": 7014, "14": 14007}, "Wrong timestamps")
    check(capture["viewport"] == [1440, 900], "Wrong viewport")
    pictures = (*capture["screenshots"], *capture["timeline"].values())
    for name in pictures:
        check(Path(name).name == name, f"Unexpected screenshot path: {name}")
        header = (AQUARIUM / name).read_bytes()[:24]
        check(header.startswith(b"\x89PNG\r\n\x1a\n") and header[12:16] == b"IHDR",
              f"Invalid PNG header: {name}")
        check(struct.unpack(">II", header[16:24]) == (1440, 900), f"Invalid image dimensions: {name}")
    check(len({digest(AQUARIUM / name) for name in capture["timeline"].values()}) == 3,
          "The timed frames are identical")
    requests = read_json(AQUARIUM / "requests.json")
    timings = read_json(AQUARIUM / "engine-timings.json")
    check(len(requests) == len(timings) == 49, "Incorrect request count")
    check(max(row["prompt_tokens"] for row in requests) == 94567, "Wrong peak prompt length")
    check(sum(row["finish_reason"] == "length" for row in timings) == 1, "Wrong cap event count")
    print("Aquarium PASS: exact prompt, final HTML, report, four 1440 x 900 screenshots and 49 requests")


def quality_rows(mode):
    with (QUALITY / f"{mode}.tsv").open(encoding="utf-8", newline="") as stream:
        return list(csv.DictReader(stream, delimiter="\t"))


def quality():
    expected = {"single": ("7.0770", "0.00593", "96.71"), "peer": ("7.0799", "0.00589", "96.66")}
    modes = {}
    for mode, targets in expected.items():
        rows = quality_rows(mode)
        coordinates = [(int(r["window"]), int(r["position"])) for r in rows]
        check(len(rows) == len(set(coordinates)) == 25500, f"Wrong row count: {mode}")
        check(set(window for window, _ in coordinates) == set(range(100)), f"Wrong windows: {mode}")
        nll = statistics.fmean(float(r["nll"]) for r in rows)
        ref_nll = statistics.fmean(float(r["reference_nll"]) for r in rows)
        kld = statistics.fmean(float(r["kld"]) for r in rows)
        top1 = statistics.fmean(int(r["top1_matches_reference"]) for r in rows)
        metrics = (f"{math.exp(nll):.4f}", f"{kld:.5f}", f"{top1 * 100:.2f}")
        check(metrics == targets, f"Score drift in {mode}: {metrics}")
        check(f"{math.exp(ref_nll):.4f}" == "7.0633", f"Reference drift in {mode}")
        modes[mode] = (coordinates, nll, kld, top1)
        print(f"{mode.title()} PASS: PPL {metrics[0]}, KLD {metrics[1]}, Top-1 {metrics[2]}%")
    single, peer = modes["single"], modes["peer"]
    check(single[0] == peer[0], "Quality rows are in different order")
    paired = read_json(QUALITY / "paired-bootstrap.json")
    for field, ix in (("log_ppl_ratio", 1), ("kld", 2), ("top1_fraction", 3)):
        estimate = paired["peer_minus_single"][field]["estimate"]
        check(math.isclose(peer[ix] - single[ix], estimate, abs_tol=1e-10),
              f"Incorrect paired estimate: {field}")


def performance():
    for spec in (1, 16):
        lines = (PERFORMANCE / f"spec{spec}.jsonl").read_text(encoding="utf-8").splitlines()
        *samples, summary = [json.loads(line) for line in lines]
        check(len(samples) == 6 and all(r["usage"]["completion_tokens"] == 400 for r in samples),
              f"Wrong short benchmark sample count or length: spec{spec}")
        for field in ("ttft_s", "decode_tps"):
            actual = statistics.median(row[field] for row in samples)
            check(math.isclose(actual, summary[f"median_{field}"]), f"Wrong median: spec{spec}, {field}")
        print(f"Spec {spec} PASS: short benchmark medians")


if __name__ == "__main__":
    aquarium()
    quality()
    performance()
