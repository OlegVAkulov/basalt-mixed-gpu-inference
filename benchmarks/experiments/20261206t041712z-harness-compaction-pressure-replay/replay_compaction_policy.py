"""Replay the published pressure inputs against the installed Harness and Basalt code."""

import argparse
import hashlib
import json
from pathlib import Path
import struct
import subprocess
import sys


PACKAGE = "dsh/node_modules/@deepseek-ai"


def asar_modules(path, names):
    with path.open("rb") as stream:
        _, header_size, _, json_size = struct.unpack("<4I", stream.read(16))
        header = json.loads(stream.read(json_size))
        modules = []
        for name in names:
            item = header
            for part in f"{PACKAGE}/{name}/lib/index.js".split("/"):
                item = item["files"][part]
            stream.seek(8 + header_size + int(item["offset"]))
            modules.append(stream.read(item["size"]).decode("utf-8"))
    return modules


def check_order(agent, compaction):
    pre_step = agent.split("async preStep(", 1)[1].split("toolsChanged(", 1)[0]
    turn = agent.split("async turn()", 1)[1].split("async step(", 1)[0]
    step = agent.split("async step(", 1)[1]
    assert 'waterfall("agent/pre-step"' in pre_step and "messages: claimed" in pre_step
    assert turn.index("await this.preStep(") < turn.index("await this.step(decision)")
    assert step.index('this.session.append("user/message"') < step.index("this.buildRequest(")
    listener = compaction.split('ctx.on("agent/pre-step"', 1)[1].split('ctx.on("agent/status"', 1)[0]
    assert "({ agent, signal }, next)" in listener and 'compactIfNeeded(agent, "pressure", signal)' in listener
    assert "meter.measure(agent.session, header)" in compaction
    assert "measurement.totalTokens < spec.thresholdTokens" in compaction


def resolve_specs(compaction, inputs):
    section = compaction.split("//#region lib/types/config.js", 1)[1].split("//#endregion", 1)[0]
    javascript = "const deepFreeze = Object.freeze;\n" + section + f"\nconst input = {json.dumps(inputs)};\n" + """
const target = {provider: "inkling-local-basalt", model: "inkling-local-basalt"};
const pilot = {...target, provider: "inkling-local-basalt-early-compaction"};
const policy = {...target, headroomTokens: 4096, maxTokens: 8192};
const conf = resolveConfig({auto: true, modelPolicies: [
  policy, {...policy, ...pilot, thresholdRatio: 0.60}
]});
const configs = [target, pilot].map(item => resolveCompactSpec(resolveTargetPolicy(conf, item),
  input.context_window, input.client_output_reservation));
console.log(JSON.stringify(configs));
"""
    result = subprocess.run(["node", "-"], input=javascript, encoding="utf-8",
                            capture_output=True, check=True, timeout=15)
    return json.loads(result.stdout)


def main():
    cli = argparse.ArgumentParser(description=__doc__)
    cli.add_argument("--app-asar", required=True, type=Path)
    cli.add_argument("--basalt-source", required=True, type=Path)
    cli.add_argument("--request-metrics", required=True, type=Path)
    args = cli.parse_args()
    compaction, agent = asar_modules(args.app_asar, ["dsh-compaction-basic", "dsh-agent-loop"])
    check_order(agent, compaction)
    requests = json.loads(args.request_metrics.read_text(encoding="utf-8"))
    a, b, c, summary, final = [item["usage"] for item in requests]
    assert c["completion_tokens"] == 1
    inputs = {
        "context_window": 370688, "client_output_reservation": 32768,
        "a_total_tokens": a["total_tokens"], "b_total_tokens": b["total_tokens"],
        "c_prompt_tokens": c["prompt_tokens"], "c_output_tokens": c["completion_tokens"],
        "next_prompt_tokens_after_summary": final["prompt_tokens"],
        "summary_output_tokens": summary["completion_tokens"],
    }
    stock, pilot = resolve_specs(compaction, inputs)
    sys.path.insert(0, str(args.basalt_source.resolve()))
    from serve.prompt import CTX_SLACK, PromptText

    prompt = PromptText(None, "", clip=True)
    room = prompt.settle(c["prompt_tokens"], inputs["context_window"] - CTX_SLACK, inputs["context_window"])
    decisions = {
        "stock_after_b_with_saved_history": b["total_tokens"] >= stock["thresholdTokens"],
        "pilot_after_a_with_saved_history": a["total_tokens"] >= pilot["thresholdTokens"],
        "pilot_after_b_with_saved_history": b["total_tokens"] >= pilot["thresholdTokens"],
        "stock_if_full_c_prompt_were_measured": c["prompt_tokens"] >= stock["thresholdTokens"],
    }
    assert list(decisions.values()) == [False, False, True, True]
    assert room == 30762 and stock["retainTokens"] == pilot["retainTokens"] == 54067
    with args.app_asar.open("rb") as file:
        app_digest = hashlib.file_digest(file, "sha256").hexdigest()
    print(json.dumps({
        "method": "Offline source and measured-count replay. No inference request was sent.",
        "harness_app_asar_sha256": app_digest, "inputs": inputs,
        "stock": stock, "pilot": pilot, "pressure_decisions": decisions,
        "basalt_nominal_room_with_slack": room, "original_effective_output_cap": None,
    }, indent=2))


if __name__ == "__main__":
    main()
