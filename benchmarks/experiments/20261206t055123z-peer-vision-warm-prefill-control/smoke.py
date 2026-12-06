"""Loopback-only text and warm multimodal checks against the working Peer endpoint."""

import base64
import json
import struct
import time
import urllib.request
import zlib
from pathlib import Path


BASE = "http://127.0.0.1:18096"


def get(path):
    with urllib.request.urlopen(BASE + path, timeout=5) as response:
        return json.load(response)


def image(rgb, width=320, height=240):
    def chunk(name, data):
        return struct.pack(">I", len(data)) + name + data + struct.pack(">I", zlib.crc32(name + data))

    header = struct.pack(">IIBBBBB", width, height, 8, 2, 0, 0, 0)
    rows = (b"\0" + bytes(rgb) * width) * height
    png = b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", header) + chunk(b"IDAT", zlib.compress(rows)) + chunk(b"IEND", b"")
    return {"type": "image_url", "image_url": {"url": "data:image/png;base64," + base64.b64encode(png).decode()}}


def picture(rgb):
    return {"role": "user", "content": [image(rgb), {"type": "text", "text": "What is the color? One English word."}]}


def ask(messages):
    payload = {"model": "inkling-local-basalt", "messages": messages, "stream": True, "temperature": 0,
               "chat_template_kwargs": {"enable_thinking": False}, "max_completion_tokens": 32}
    request = urllib.request.Request(BASE + "/v1/chat/completions", json.dumps(payload).encode(),
                                     {"Content-Type": "application/json"})
    started = time.monotonic()
    first = None
    answer, ids, last = [], set(), None
    with urllib.request.urlopen(request, timeout=240) as response:
        for line in response:
            if not line.startswith(b"data: "):
                continue
            data = line[6:].strip()
            if data == b"[DONE]":
                break
            chunk = json.loads(data)
            if "error" in chunk:
                raise RuntimeError(chunk["error"])
            ids.add(chunk["id"])
            delta = chunk["choices"][0]["delta"]
            if delta.get("content"):
                if first is None:
                    first = time.monotonic() - started
                answer.append(delta["content"])
            if "usage" in chunk:
                last = chunk
    assert last is not None and len(ids) == 1, (last, ids)
    return {"content": "".join(answer).strip(), "seconds": round(time.monotonic() - started, 3),
            "first_content_s": round(first, 3), "finish": last["choices"][0]["finish_reason"],
            "usage": last["usage"], "timings": last.get("timings")}


def main():
    health = get("/health")
    assert health["loaded"] and health["images"] and health["max_context"] == 370688, health
    assert not get("/api/monitor")["in_flight"]
    text = ask([{"role": "user", "content": "Respond with only the English word HELLO."}])
    red = picture((230, 15, 15))
    first = ask([red])
    second = ask([red, {"role": "assistant", "content": first["content"]}, picture((15, 15, 230))])
    results = {"text": text, "first_image": first, "cached_image_followup": second}
    Path(__file__).with_name("smoke-result.json").write_text(json.dumps(results, indent=2) + "\n", encoding="utf-8")
    print(json.dumps(results))
    for result, word in ((text, "hello"), (first, "red"), (second, "blue")):
        assert result["content"].lower().rstrip(".!") == word and result["finish"] == "stop", result
    assert second["usage"]["prompt_tokens_details"]["cached_tokens"] > 0, second


if __name__ == "__main__":
    main()
