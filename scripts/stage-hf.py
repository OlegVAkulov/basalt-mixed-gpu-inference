"""Prepare a Hugging Face Dataset and static Space in a new local directory."""

import argparse
import csv
import json
import math
from pathlib import Path
import re
import shutil
import statistics


ROOT = Path(__file__).resolve().parents[1]
AQUARIUM = ROOT / "benchmarks/aquarium"
ARTIFACTS = (
    "prompt.md", "aquarium.html", "report.json", "viewport-1440x900-0s.png",
    "viewport-1440x900-1.png", "viewport-1440x900-7s.png", "viewport-1440x900-14s.png",
)
DATASET = "basalt-mixed-gpu-benchmarks"
SPACE = "basalt-mixed-gpu-lab"


def template(kind, filename, destination, namespace):
    original = ROOT / "huggingface" / kind / filename
    text = original.read_text(encoding="utf-8").replace("__HF_NAMESPACE__", namespace)
    (destination / filename).write_text(text, encoding="utf-8", newline="\n")


def write_rows(path, rows):
    with path.open("w", encoding="utf-8", newline="\n") as stream:
        for row in rows:
            stream.write(json.dumps(row) + "\n")


def quality_results():
    comparison = ROOT / "benchmarks/quality"
    for mode in ("single", "peer"):
        with (comparison / f"{mode}.tsv").open(encoding="utf-8", newline="") as stream:
            rows = list(csv.DictReader(stream, delimiter="\t"))
        nll = statistics.fmean(float(row["nll"]) for row in rows)
        ref_nll = statistics.fmean(float(row["reference_nll"]) for row in rows)
        yield {
            "mode": mode, "windows": 100, "scored_rows": len(rows),
            "ppl": math.exp(nll), "reference_ppl": math.exp(ref_nll),
            "mean_kld": statistics.fmean(float(row["kld"]) for row in rows),
            "top1_match_fraction": statistics.fmean(int(row["top1_matches_reference"]) for row in rows),
        }


def performance_results():
    for spec in (1, 16):
        path = ROOT / "benchmarks/performance" / f"spec{spec}.jsonl"
        rows = [json.loads(line) for line in path.read_text(encoding="utf-8").splitlines()]
        for row in rows[:-1]:
            yield {"spec": spec, "dspark": spec > 1, **row}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--namespace", required=True, help="Hugging Face user or organization")
    parser.add_argument("--out", required=True, type=Path)
    args = parser.parse_args()
    if not re.fullmatch(r"[a-zA-Z0-9][a-zA-Z0-9_-]*", args.namespace):
        parser.error("Provide one Hugging Face namespace, without a URL or slash")

    args.out.mkdir(parents=True, exist_ok=False)
    dataset = args.out / DATASET
    space = args.out / SPACE
    artifacts = dataset / "artifacts/aquarium"
    artifacts.mkdir(parents=True)
    space.mkdir()
    for name in ARTIFACTS:
        shutil.copyfile(AQUARIUM / name, artifacts / name)
        shutil.copyfile(AQUARIUM / name, space / name)
    for name in ("execution-journal.md", "requests.json", "engine-timings.json"):
        shutil.copyfile(AQUARIUM / name, artifacts / name)
    for category, names in {
        "quality": ("single.tsv", "peer.tsv", "paired-bootstrap.json"),
        "performance": ("spec1.jsonl", "spec16.jsonl"),
    }.items():
        target = dataset / "artifacts" / category
        target.mkdir()
        for name in names:
            shutil.copyfile(ROOT / "benchmarks" / category / name, target / name)

    template("dataset", "README.md", dataset, args.namespace)
    template("space", "README.md", space, args.namespace)
    template("space", "index.html", space, args.namespace)
    for folder in (space, dataset):
        for name in ("LICENSE", "NOTICE.md"):
            shutil.copyfile(ROOT / name, folder / name)
        shutil.copytree(ROOT / "licenses", folder / "licenses")

    data = dataset / "data"
    data.mkdir()
    report = json.loads((artifacts / "report.json").read_text(encoding="utf-8"))
    row = {
        "id": "aquarium-2026-12-05", "release": "v0.1.0", "task_language": "ru",
        "model": "nathaninline/Inkling-2-Mini-NVFP4-Basalt",
        "prompt_path": "artifacts/aquarium/prompt.md",
        "html_path": "artifacts/aquarium/aquarium.html",
        "report_path": "artifacts/aquarium/report.json",
        "html_sha256": report["sha256"], "browser_status": report["status"],
        "viewport_width": 1440, "viewport_height": 900, "capture_ms": [0, 7014, 14007],
        "client_turns": 2, "agent_steps": 46, "api_requests": 49, "context_window": 131072,
        "max_observed_input": 94567,
    }
    write_rows(data / "aquarium.jsonl", [row])
    write_rows(data / "quality.jsonl", quality_results())
    write_rows(data / "performance.jsonl", performance_results())
    links = (
        f"[Hugging Face Dataset](https://huggingface.co/datasets/{args.namespace}/{DATASET})"
        f" · [Hugging Face Space](https://huggingface.co/spaces/{args.namespace}/{SPACE})\n"
    )
    (args.out / "github-links.md").write_text(links, encoding="utf-8", newline="\n")


if __name__ == "__main__":
    main()
