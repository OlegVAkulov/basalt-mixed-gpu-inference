"""Measure streaming latency and decode speed against a dedicated local Basalt server."""

import argparse
import json
import statistics
import time
from urllib.request import ProxyHandler, Request, build_opener


PROMPTS = {
    "story": "Write an atmospheric English short story about a mechanic in a remote railway station. Develop the scene and dialogue in at least 600 words.",
    "code": "Implement a Python class for a bounded LRU cache with get, put and delete methods. Include type hints, edge case handling and a full set of pytest tests.",
    "explain": "Explain how the operating system implements virtual memory, covering page tables, the TLB, page faults and copy-on-write. Use a detailed example.",
}


def measure(opener, base, model, prompt):
    body = {
        "model": model,
        "messages": [{"role": "user", "content": prompt}],
        "max_tokens": 400,
        "temperature": 0.7,
        "reasoning_effort": "none",
        "stream": True,
        "stream_options": {"include_usage": True},
    }
    request = Request(
        base + "/v1/chat/completions",
        data=json.dumps(body).encode("utf-8"),
        headers={"Content-Type": "application/json"},
    )
    started = time.monotonic()
    first = last = None
    usage = {}
    with opener.open(request, timeout=300) as response:
        for line in response:
            if not line.startswith(b"data:"):
                continue
            payload = line[5:].strip()
            if payload == b"[DONE]":
                break
            entry = json.loads(payload)
            if entry.get("error"):
                raise RuntimeError(entry["error"])
            if entry.get("usage"):
                usage = entry["usage"]
            for choice in entry.get("choices", []):
                delta = choice.get("delta", {})
                if delta.get("content") or delta.get("reasoning_content"):
                    last = time.monotonic()
                    if first is None:
                        first = last
    if first is None or last <= first or usage.get("completion_tokens", 0) <= 1:
        raise RuntimeError("The response did not contain usable SSE timing or token counts")
    generation = last - first
    return {
        "ttft_s": round(first - started, 3),
        "generation_s": round(generation, 3),
        "decode_tps": round((usage["completion_tokens"] - 1) / generation, 2),
        "usage": usage,
    }


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--port", type=int, default=18096)
    parser.add_argument("--model", default="inkling-local-basalt")
    args = parser.parse_args()
    base = f"http://127.0.0.1:{args.port}"
    opener = build_opener(ProxyHandler({}))
    rows = []
    for run in (1, 2):
        for name, prompt in PROMPTS.items():
            row = {"run": run, "prompt": name, **measure(opener, base, args.model, prompt)}
            rows.append(row)
            print(json.dumps(row), flush=True)
    print(json.dumps({
        "median_decode_tps": statistics.median(row["decode_tps"] for row in rows),
        "median_ttft_s": statistics.median(row["ttft_s"] for row in rows),
    }))


if __name__ == "__main__":
    main()
