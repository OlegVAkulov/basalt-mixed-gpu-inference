"""Synthetic warm-prefix Peer reproduction at about 151K input tokens."""

import json
import time
import urllib.request
from datetime import datetime, timezone
from pathlib import Path

from smoke import BASE, ask, get, image


def token_count(text):
    body = json.dumps({"content": text, "parse_special": False}).encode()
    req = urllib.request.Request(BASE + "/tokenize", body, {"Content-Type": "application/json"})
    with urllib.request.urlopen(req, timeout=30) as response:
        return len(json.load(response)["tokens"])


def main():
    assert not get("/api/monitor")["in_flight"]
    started = datetime.now(timezone.utc).isoformat()
    records = [f"Record {i}: Station {i % 41} checked equipment on shelf {i*73 % 30011}.\n" for i in range(12000)]
    prefix = "Synthetic archive. The next message may contain an image to identify.\n"
    suffix = "\nFor now respond with only the word READY."
    lo, hi = 1, len(records)
    while lo < hi:
        mid = (lo + hi) // 2
        if token_count(prefix + "".join(records[:mid]) + suffix) < 150700:
            lo = mid + 1
        else:
            hi = mid
    text = prefix + "".join(records[:lo]) + suffix
    base = {"role": "user", "content": text}
    first = ask([base])
    print(json.dumps({"initial": first}), flush=True)
    history = [base, {"role": "assistant", "content": first["content"]}]
    results = []
    sizes = ((1280, 720), (960, 960), (1536, 864))
    colors = (((230, 15, 15), "red"), ((15, 20, 230), "blue"), ((15, 185, 15), "green"))
    for (width, height), (rgb, name) in zip(sizes, colors):
        followup = {"role": "user", "content": [image(rgb, width, height), {"type": "text", "text":
            ("The earlier synthetic archive is still part of the chat. I am asking a different question about the current "
             "attached picture. Its fill is one uniform color. Please use the visual input to determine that color. "
             "Return just one English word naming the color. Do not copy the station records or discuss past results.")}]}
        begin = time.monotonic()
        result = ask(history + [followup])
        result.update(width=width, height=height, expected=name, captured_s=round(time.monotonic() - begin, 3))
        results.append(result)
        print(json.dumps(result), flush=True)
    report = {"started_at": started, "finished_at": datetime.now(timezone.utc).isoformat(),
              "initial": first, "followups": results}
    Path(__file__).with_name("long-probe-result.json").write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
    assert first["content"].lower().rstrip(".!") == "ready", first
    for result in results:
        assert result["content"].lower().rstrip(".!") == result["expected"] and result["finish"] == "stop", result
        assert result["usage"]["prompt_tokens_details"]["cached_tokens"] >= 150000, result


if __name__ == "__main__":
    main()
