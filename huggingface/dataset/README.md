---
pretty_name: Basalt Mixed-GPU Benchmarks
license: mit
language:
- ru
- en
tags:
- benchmark
- inference
- cuda
- mixture-of-experts
configs:
- config_name: default
  data_files:
  - split: test
    path: data/*.jsonl
---

# Basalt Mixed-GPU Benchmarks

One application result from Inkling 2 Mini NVFP4 on Basalt Peer with an RTX 5060 Ti and RTX 3060. The structured test split indexes the Aquarium task, its exact prompt, HTML, render report and numerical execution exports. Supporting files include the control quality comparison and the short DSpark timing samples.

The live task used two turns after a client output limit and passed Edge Canvas motion at 1440 × 900. The result remains stylized. The quality rows describe a separate teacher-forced WikiText-2 gate. Artifacts have the attribution listed in NOTICE.md.

[GitHub project](https://github.com/OlegVAkulov/basalt-mixed-gpu-inference) · [Interactive lab](https://huggingface.co/spaces/__HF_NAMESPACE__/basalt-mixed-gpu-lab)
