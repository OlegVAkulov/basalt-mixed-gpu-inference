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

View the Aquarium animation and the reference comparison measured on Windows. The Space serves the original benchmark artifact and numerical evidence as static files.

The experiment table includes a stock Harness one-token failure and a successful final recall after early compaction at 370,688 tokens. The lab selected early compaction for its current working profile. [Profile and test conditions](https://github.com/OlegVAkulov/basalt-mixed-gpu-inference/blob/main/docs/experiments.md#working-harness-profile) · [Basalt KV sizing and layer split](https://github.com/OlegVAkulov/basalt-mixed-gpu-inference/blob/main/docs/architecture.md#split-layer-placement-and-kv-capacity)

See the analysis of tool execution, compaction and prefix reuse for the measured latency and application outcomes. [Agent outcome analysis](https://github.com/OlegVAkulov/basalt-mixed-gpu-inference/blob/main/docs/experiment-history.md#what-changed-agent-outcomes)

[GitHub project](https://github.com/OlegVAkulov/basalt-mixed-gpu-inference) · [Companion Dataset](https://huggingface.co/datasets/__HF_NAMESPACE__/basalt-mixed-gpu-benchmarks)
