"""Run the installed client's budget calculation using redacted text lengths."""

import argparse
import json
from pathlib import Path
import struct
import subprocess


def load_modules(path, names):
    with path.open("rb") as stream:
        _, header_size, _, json_size = struct.unpack("<4I", stream.read(16))
        header = json.loads(stream.read(json_size))
        for name in names:
            item = header
            for part in f"dsh/node_modules/@earendil-works/pi-ai/dist/{name}".split("/"):
                item = item["files"][part]
            stream.seek(8 + header_size + int(item["offset"]))
            yield stream.read(item["size"]).decode("utf-8")


def scripts(*modules):
    return "\n".join(line.removeprefix("export ") for module in modules for line in module.splitlines()
                     if not line.startswith(("import ", "//# sourceMappingURL=")))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--app-asar", required=True, type=Path)
    parser.add_argument("--inputs", required=True, type=Path)
    args = parser.parse_args()
    estimate, simple, transcript = load_modules(args.app_asar, [
        "utils/estimate.js", "api/simple-options.js", "utils/transcript.js",
    ])
    assert 'estimateContextTokens(context).tokens' in simple
    assert 'const MIN_MAX_TOKENS = 1;' in simple
    inputs = json.loads(args.inputs.read_text(encoding="utf-8"))
    code = scripts(estimate, simple.split("export function resolveSamplingParams", 1)[0],
                   transcript.split("export function getInitialSystemMessage", 1)[0])
    code += f"\nconst input = {json.dumps(inputs)};\n" + """
function getSystemMessageText(message) { return message.content; }
const systemPrompt = "x".repeat(input.system);
const tools = ["x".repeat(input.tools - 4)];
const previous = [];
const results = [];
for (const item of input.history) {
  if (item.role === "assistant") {
    const ctx = normalizeContext({systemPrompt, tools, messages: previous});
    results.push({
      estimate: estimateContextTokens(ctx),
      wireMaxTokens: clampMaxTokensToContext({contextWindow: input.context_window}, ctx,
        input.configured_output_cap),
    });
    previous.push({role: "assistant", timestamp: 0, content: [{type: "text", text: "x".repeat(item.chars)}],
      usage: {totalTokens: 0, input: 0, output: 0, cacheRead: 0, cacheWrite: 0}, stopReason: "stop"});
  } else {
    previous.push({role: "user", timestamp: 0, content: "x".repeat(item.chars)});
  }
}
console.log(JSON.stringify(results, null, 2));
"""
    result = subprocess.run(["node", "-"], input=code, encoding="utf-8", capture_output=True,
                            check=True, timeout=15)
    decoded = json.loads(result.stdout)
    assert [turn["wireMaxTokens"] for turn in decoded] == [32768, 32768, 1]
    print(result.stdout.strip())


if __name__ == "__main__":
    main()
