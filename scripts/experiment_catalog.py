"""Validate and load append-only public experiment records."""

import hashlib
import json
from datetime import datetime
import math
from pathlib import Path
import re


ROOT = Path(__file__).resolve().parents[1]
EXPERIMENTS = ROOT / "benchmarks/experiments"
ID = re.compile(r"[0-9]{8}t[0-9]{6}z-[a-z0-9]+(?:-[a-z0-9]+)*")
STATES = {"passed", "partial", "failed", "cancelled"}
PUBLIC_EXT = {".md", ".txt", ".json", ".jsonl", ".tsv", ".png", ".html", ".py", ".csv"}


def sha256(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def validate_file(folder, file_ref):
    name = file_ref["path"]
    path = folder / name
    if Path(name).name != name or path.is_symlink() or path.suffix not in PUBLIC_EXT:
        raise ValueError(f"{folder.name}: unsafe artifact path {name}")
    if not path.is_file() or sha256(path) != file_ref["sha256"]:
        raise ValueError(f"{folder.name}: missing artifact or checksum mismatch for {name}")
    return name


def required_keys(actual, reference):
    return reference.keys() <= actual.keys()


def validate_record(folder, record, reference):
    stamp = datetime.fromisoformat(record["started_at"])
    end = datetime.fromisoformat(record["finished_at"])
    if stamp.utcoffset() is None or end.utcoffset() is None or end < stamp:
        raise ValueError(f"{folder.name}: invalid time interval")
    if not ID.fullmatch(record["id"]) or record["id"] != folder.name:
        raise ValueError(f"{folder.name}: invalid experiment ID")
    if record["id"].partition("-")[0] != stamp.strftime("%Y%m%dt%H%M%Sz") or stamp.utcoffset().total_seconds() != 0:
        raise ValueError(f"{folder.name}: ID must start with the UTC start time")
    if record["schema_version"] != 1 or record["status"] not in STATES:
        raise ValueError(f"{folder.name}: unsupported record version or status")
    for section in ("runtime", "metrics"):
        if not required_keys(record[section], reference[section]):
            raise ValueError(f"{folder.name}: missing {section} fields")
    for section in ("model", "inference", "expert_placement"):
        if not required_keys(record["runtime"][section], reference["runtime"][section]):
            raise ValueError(f"{folder.name}: missing {section} fields")
    for section in ("errors", "unfinished", "visual_limitations", "notes", "checks"):
        if not isinstance(record[section], list):
            raise ValueError(f"{folder.name}: {section} must be a list")
    for key, value in record["metrics"].items():
        if isinstance(value, (int, float)) and (not math.isfinite(value) or value < 0):
            raise ValueError(f"{folder.name}: invalid metric {key}")
    refs = [record["prompt"], record["artifact"], *(check.get("evidence") for check in record["checks"])]
    else_files = record.get("supporting_files", [])
    filenames = {validate_file(folder, ref) for ref in (*refs, *else_files) if ref is not None}
    if set(p.name for p in folder.iterdir()) != filenames | {"record.json"}:
        raise ValueError(f"{folder.name}: unlisted or missing experiment files")
    if record["status"] == "passed" and any(check.get("status") == "fail" for check in record["checks"]):
        raise ValueError(f"{folder.name}: failed check conflicts with a passed record")


def load_experiments():
    reference = json.loads((ROOT / "benchmarks/experiment-template.json").read_text(encoding="utf-8"))
    experiments = []
    for path in sorted(EXPERIMENTS.glob("*/record.json")):
        record = json.loads(path.read_text(encoding="utf-8"))
        if not required_keys(record, reference):
            raise ValueError(f"{path.parent.name}: missing mandatory record fields")
        validate_record(path.parent, record, reference)
        experiments.append((path.parent, record))
    return experiments


if __name__ == "__main__":
    for _, record in load_experiments():
        print(f'{record["id"]} {record["status"]} {record["task"]}')
