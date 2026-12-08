---
title: Basalt Mixed-GPU Inference Lab
emoji: 🐠
colorFrom: blue
colorTo: indigo
sdk: static
app_file: index.html
license: mit
tags:
- basalt
- inkling
- qwen4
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
---

# Basalt Mixed-GPU Inference Lab

*Blackwell + Ampere. One model. Two different GPUs.*

Qwen4-35B-A3B NVFP4 runs in patched Basalt 0.7.1 on RTX 5060 Ti + RTX 3060 with a 500,000-token window. [Qwen4 results](https://github.com/OlegVAkulov/basalt-mixed-gpu-inference/blob/main/docs/qwen4-peer-500k.md)

View the Aquarium animation and the reference comparison measured on Windows. The Space serves the original benchmark artifact and numerical evidence as static files.

The experiment table includes a stock Harness one-token failure and a successful final recall after early compaction at 370,688 tokens. The lab selected early compaction for that Inkling profile. [Profile and test conditions](https://github.com/OlegVAkulov/basalt-mixed-gpu-inference/blob/main/docs/experiments.md#working-harness-profile) · [Basalt KV sizing and layer split](https://github.com/OlegVAkulov/basalt-mixed-gpu-inference/blob/main/docs/architecture.md#split-layer-placement-and-kv-capacity)

See the analysis of tool execution, compaction and prefix reuse for the measured latency and application outcomes. [Agent outcome analysis](https://github.com/OlegVAkulov/basalt-mixed-gpu-inference/blob/main/docs/experiment-history.md#what-changed-agent-outcomes)

[GitHub project](https://github.com/OlegVAkulov/basalt-mixed-gpu-inference) · [Companion Dataset](https://huggingface.co/datasets/__HF_NAMESPACE__/basalt-mixed-gpu-benchmarks)
