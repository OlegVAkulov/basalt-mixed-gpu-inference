"""Sample a local Basalt run without submitting a request. Requires psutil."""

import argparse
from datetime import datetime
import json
from pathlib import Path
import subprocess
import time
from urllib.request import build_opener, ProxyHandler

import psutil


def timestamp(value):
    return float(value) if isinstance(value, (float, int)) else datetime.fromisoformat(value).timestamp()


def request_metadata(item):
    usage = item.get("usage") or {}
    return {
        "start": item["started_at"],
        "state": item["state"],
        "duration": item.get("wallclock_s"),
        "error": bool(item.get("error")),
        "status": item.get("http_status"),
        "ttft": item.get("first_token_s"),
        "input": usage.get("prompt_tokens"),
        "output": usage.get("completion_tokens"),
        "cached": (usage.get("prompt_tokens_details") or {}).get("cached_tokens"),
    }


def gpu_samples():
    result = subprocess.check_output(
        ["nvidia-smi", "--query-gpu=index,memory.used,utilization.gpu,power.draw",
         "--format=csv,noheader,nounits"], text=True, timeout=4)
    for row in result.splitlines():
        device, memory, load, power = (value.strip() for value in row.split(","))
        yield {
            "index": int(device), "memory_mib": int(memory),
            "util_pct": int(load), "power_w": None if power == "[N/A]" else float(power),
        }


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--out", type=Path, required=True, help="New local JSONL destination outside the public archive")
    parser.add_argument("--port", type=int, default=18096)
    parser.add_argument("--server-pid", type=int, required=True)
    parser.add_argument("--engine-pid", type=int, required=True)
    parser.add_argument("--interval", type=float, default=3)
    parser.add_argument("--duration", type=int, default=1800)
    parser.add_argument("--since", help="ISO 8601 start time, including timezone for a run already in progress")
    parser.add_argument("--output-budget", action="store_true", help="Sample the reported cap on a single-slot server")
    args = parser.parse_args()
    if args.interval <= 0 or args.duration <= 0:
        parser.error("interval and duration must be positive")
    start = datetime.now().astimezone() if not args.since else datetime.fromisoformat(args.since)
    if start.utcoffset() is None:
        parser.error("--since must include a timezone")
    server = psutil.Process(args.server_pid)
    engine = psutil.Process(args.engine_pid)
    client = build_opener(ProxyHandler({}))
    stop = time.monotonic() + args.duration
    base_url = f"http://127.0.0.1:{args.port}"
    with args.out.open("x", encoding="utf-8") as output:
        try:
            while time.monotonic() < stop:
                sample = {"time": datetime.now().astimezone().isoformat()}
                try:
                    with client.open(f"{base_url}/api/monitor", timeout=4) as response:
                        monitor = json.load(response)
                    if args.output_budget:
                        with client.open(f"{base_url}/status", timeout=4) as response:
                            status = json.load(response)
                        sample["output_budget"] = {
                            key: status.get(key) for key in ("busy", "prompt_tokens", "max_tokens", "generated")
                        }
                    engine_memory, server_memory = engine.memory_info(), server.memory_info()
                    sample.update(
                        in_flight=monitor["in_flight"],
                        requests=[request_metadata(item) for item in monitor["requests"]
                                  if timestamp(item["started_at"]) >= start.timestamp()],
                        gpu=list(gpu_samples()),
                        engine_rss=engine_memory.rss,
                        engine_peak_wset=getattr(engine_memory, "peak_wset", None),
                        engine_private=getattr(engine_memory, "private", None),
                        server_rss=server_memory.rss,
                        system_used=psutil.virtual_memory().used,
                    )
                except (OSError, ValueError, psutil.Error, subprocess.SubprocessError) as error:
                    sample["sampling_error"] = type(error).__name__
                output.write(json.dumps(sample) + "\n")
                output.flush()
                time.sleep(min(args.interval, max(0, stop - time.monotonic())))
        except KeyboardInterrupt:
            pass


if __name__ == "__main__":
    main()
