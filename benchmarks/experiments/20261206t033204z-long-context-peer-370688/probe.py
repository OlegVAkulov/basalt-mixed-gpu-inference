"""Prepare and run the local Inkling Peer long-context acceptance probe."""

import argparse
import base64
from datetime import datetime
import hashlib
import io
import json
from pathlib import Path
import re
import time
from urllib.request import ProxyHandler, Request, build_opener

from PIL import Image, ImageDraw


MODEL = "inkling-local-basalt"
EXPECTED = {"start": "LYRA-73192-QV", "middle": "MICA-40617-ZK", "end": "NOVA-95284-TX", "image": "red"}
PLACES = ("north library", "east depot", "river station", "central archive", "public gallery")
ITEMS = ("inventory ledger", "blueprint", "field notebook", "equipment checklist", "weather register")
CLIENT = build_opener(ProxyHandler({}))


def request(port, path, body=None, timeout=30):
    raw = None if body is None else json.dumps(body).encode("utf-8")
    headers = {} if raw is None else {"Content-Type": "application/json"}
    with CLIENT.open(Request(f"http://127.0.0.1:{port}{path}", data=raw, headers=headers), timeout=timeout) as response:
        return json.load(response)


def document(rows):
    lines = ["Synthetic district archive. Extract the three audit codes and identify the image at the end.\n"]
    markers = {rows // 40: "start", rows // 2: "middle", rows - rows // 40: "end"}
    for i in range(rows):
        if i in markers:
            key = markers[i]
            lines.append(f"Audit marker {key}: the retrieval code is {EXPECTED[key]}.\n")
        place = PLACES[(i * 13 + i // 7) % len(PLACES)]
        item = ITEMS[(i * 11 + i // 3) % len(ITEMS)]
        number = (i * 73 + 19) % 10000
        lines.append(f"Record {i:05d}: staff at the {place} checked the {item}; shelf batch {number:04d} was returned.\n")
    lines.append("\nRead the three audit markers from this archive. Report the color of the circle in the attached image. "
                 "Return one JSON object with exactly four keys: start, middle, end, image. "
                 "Use the exact codes and an English color. Do not copy the log.\n")
    return "".join(lines)


def token_count(port, text):
    return len(request(port, "/tokenize", {"content": text, "parse_special": False})["tokens"])


def sha256(data):
    return hashlib.sha256(data).hexdigest()


def save_json(path, data):
    temporary = path.with_suffix(".tmp")
    temporary.write_text(json.dumps(data, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    temporary.replace(path)


def prepare(root, port, context):
    target = context - 2000
    rows = 10000
    for _ in range(5):
        text = document(rows)
        tokens = token_count(port, text)
        if abs(tokens - target) < 500:
            break
        rows = round(rows * target / tokens)
    else:
        raise RuntimeError(f"Tokenizer calibration failed: {tokens} tokens")
    image = Image.new("RGB", (320, 320), "white")
    ImageDraw.Draw(image).ellipse((64, 64, 256, 256), fill="#de2030")
    buffer = io.BytesIO()
    image.save(buffer, format="JPEG", quality=95)
    prompt = text.encode("utf-8")
    jpeg = buffer.getvalue()
    (root / "prompt.txt").write_bytes(prompt)
    (root / "vision.jpg").write_bytes(jpeg)
    fixture = {"text_tokens": tokens, "rows": rows, "text_sha256": sha256(prompt), "image_sha256": sha256(jpeg)}
    save_json(root / "fixture.json", fixture)
    print(json.dumps(fixture), flush=True)


def run(root, port, context):
    fixture = json.loads((root / "fixture.json").read_text(encoding="utf-8"))
    prompt, jpeg = (root / "prompt.txt").read_bytes(), (root / "vision.jpg").read_bytes()
    if sha256(prompt) != fixture["text_sha256"] or sha256(jpeg) != fixture["image_sha256"]:
        raise RuntimeError("The prepared prompt or image changed")
    health = request(port, "/health")
    if not (health["loaded"] and health["max_context"] == context and health["images"] and health["model"] == MODEL):
        raise RuntimeError(f"Start the isolated {context}-token Basalt Peer before running this probe")
    if request(port, "/api/monitor")["in_flight"]:
        raise RuntimeError("The isolated Basalt port already has an active request")
    now = datetime.now().astimezone()
    report_path = root / "result.json"
    if report_path.exists():
        raise RuntimeError("This fixture already has a recorded attempt")
    with (root / "started.json").open("x", encoding="utf-8") as marker:
        json.dump({"started_at": now.isoformat(), "fixture": fixture}, marker)
    started = time.monotonic()
    report = {"started_at": now.isoformat(), "fixture": fixture, "port": port, "context": context, "passed": False}
    print(f"Sending {fixture['text_tokens']} text tokens plus one JPEG to local Basalt. Please wait.", flush=True)
    try:
        content = [{"type": "text", "text": prompt.decode("utf-8")},
                   {"type": "image_url", "image_url": {"url": "data:image/jpeg;base64," + base64.b64encode(jpeg).decode("ascii")}}]
        response = request(port, "/v1/chat/completions", {"model": MODEL, "messages": [{"role": "user", "content": content}],
                           "max_tokens": 384, "temperature": 0, "reasoning_effort": "none"}, timeout=1200)
        exhausted = response["choices"][0]
        usage = response["usage"]
        body = (exhausted["message"].get("content") or "").strip()
        match = re.fullmatch(r"```(?:json)?\s*(.*?)\s*```", body, re.DOTALL)
        finished = request(port, "/api/monitor")["requests"]
        matches = [item for item in finished if item["id"] == response.get("id") or
                   (item["state"] == "completed" and item["started_at"] >= now.timestamp() and item.get("usage") == usage)]
        measured = matches[0] if len(matches) == 1 else {}
        report.update(usage=usage, finish_reason=exhausted.get("finish_reason"), answer=body,
                      ttft_s=measured.get("first_token_s"), timings=measured.get("timings"))
        answer = json.loads(match[1] if match else body)
        report["recall"] = {key: isinstance(answer, dict) and answer.get(key) == target for key, target in EXPECTED.items()}
        report["passed"] = (context - 3500 <= usage["prompt_tokens"] <= context - 512 and
                            report["finish_reason"] == "stop" and all(report["recall"].values()))
    except Exception as error:
        report["error"] = f"{type(error).__name__}: {error}"
    finally:
        report["elapsed_s"] = round(time.monotonic() - started, 3)
        report["finished_at"] = datetime.now().astimezone().isoformat()
        save_json(report_path, report)
        print(json.dumps(report, ensure_ascii=False, indent=2), flush=True)
    return 0 if report["passed"] else 1


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--prepare", action="store_true", help="Calibrate the fixture without running inference")
    parser.add_argument("--context", type=int, default=400000)
    parser.add_argument("--port", type=int, default=18126)
    parser.add_argument("--dir", type=Path, default=Path(__file__).resolve().parent)
    args = parser.parse_args()
    if args.prepare:
        prepare(args.dir, args.port, args.context)
    else:
        raise SystemExit(run(args.dir, args.port, args.context))
