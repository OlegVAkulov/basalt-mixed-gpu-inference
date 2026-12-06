---
pretty_name: Basalt Mixed-GPU Benchmarks
license: mit
language:
- ru
- en
tags:
- basalt
- inkling
- nvfp4
- blackwell
- ampere
- multi-gpu
- heterogeneous-computing
- local-llm
- llm-inference
- cuda
- moe
- benchmarks
- agentic-ai
configs:
- config_name: default
  data_files:
  - split: test
    path: data/aquarium.jsonl
- config_name: quality
  data_files:
  - split: test
    path: data/quality.jsonl
- config_name: performance
  data_files:
  - split: test
    path: data/performance.jsonl
---

# Basalt Mixed-GPU Benchmarks

*Blackwell + Ampere. One model. Two different GPUs.*

One application result from Inkling 2 Mini NVFP4 on Basalt Peer with an RTX 5060 Ti and RTX 3060. The structured test split indexes the Aquarium task, its exact prompt, HTML, render report and numerical execution exports. The `quality` viewer has the Single and Peer summaries, and `performance` has the 12 short DSpark timing samples. Supporting files include all 25,500 matched rows per mode and the paired bootstrap result.

When present, the `experiments` viewer indexes subsequent independent runs, including partial, failed and cancelled attempts. It links to each full record and its hashed evidence. The Aquarium, quality and performance splits retain the v0.1.0 data.

The lab's current Harness Desktop profile uses early compaction on a 370,688-token Basalt Peer context. It retained all four reference facts in the synthetic dialogue. The archive includes the stock one-token failure, the early-compaction pilot, and the final recall. [Profile and test conditions](https://github.com/OlegVAkulov/basalt-mixed-gpu-inference/blob/main/docs/experiments.md#working-harness-profile) · [Basalt KV sizing and layer split](https://github.com/OlegVAkulov/basalt-mixed-gpu-inference/blob/main/docs/architecture.md#split-layer-placement-and-kv-capacity)

The experiment analysis covers tool dispatch, application checks, compaction timing and measured prefix reuse. [Agent outcome analysis](https://github.com/OlegVAkulov/basalt-mixed-gpu-inference/blob/main/docs/experiment-history.md#what-changed-agent-outcomes)

The [current working profile](profiles/inkling-peer-370688.json) pins the Windows Peer build with the SM86 short-prefill fence and Harness summary settings. Its application record includes three accepted live summaries and the artifact captured at operator stop.

The [Qwen4 Single profile](profiles/qwen4-single-65536.json) documents the separate RTX 5060 Ti startup controls at 65,536 tokens. See the `experiments` split for both the failed and successful load. Application metrics are recorded separately.

The [262,144-token Qwen4 Single profile](profiles/qwen4-single-262144.json) records the verified startup and elastic KV settings. Sustained long-context prefill is a separate test.

The live task used two turns after a client output limit and passed Edge Canvas motion at 1440 × 900. The result remains stylized. The quality rows describe a separate teacher-forced WikiText-2 gate. Artifacts have the attribution listed in NOTICE.md.

On this Windows SM120 + SM86 setup, mean KLD was 0.00593 on the RTX 5060 Ti alone and 0.00589 with the RTX 3060 peer. The paired 95% confidence interval includes zero. Short-request median decode was 88.99 tokens/s with DSpark across six calls.

[GitHub project](https://github.com/OlegVAkulov/basalt-mixed-gpu-inference) · [Interactive lab](https://huggingface.co/spaces/__HF_NAMESPACE__/basalt-mixed-gpu-lab)
