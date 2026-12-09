# Basalt 0.7.2 Peer on Windows with Qwen4 NVFP4

On December 9, 2026, the lab moved its Windows Qwen4 service to Basalt v0.7.2 plus four Qwen4 SM86 Peer patches. The RTX 5060 Ti 16 GiB hosted the main path and KV cache. The RTX 3060 12 GiB hosted peer experts. Staging and working startups reported a 500,000-token ceiling and dynamic Vision. The working load placed 10.1 GiB of weights on the 5060 Ti, 8.8 GiB on the 3060 and 1.0 GiB in system RAM.

[Windows release](https://github.com/OlegVAkulov/basalt-mixed-gpu-inference/releases/tag/v0.7.2-peer.1) · [Build and replay](build.md) · [Measurements](measurements.json) · [Hugging Face Dataset](https://huggingface.co/datasets/OlegAkulov/basalt-mixed-gpu-benchmarks/tree/main/artifacts/experiments/20261209t132717z-qwen4-basalt-072-peer-500k) · [Hugging Face Space](https://huggingface.co/spaces/OlegAkulov/basalt-mixed-gpu-lab/tree/main/experiments/20261209t132717z-qwen4-basalt-072-peer-500k) · [Russian engineering journal](https://akumail.ru/ai/qwen4-basalt-500k/#basalt-072-peer)

## Build and settings

- Upstream Basalt v0.7.2 at `c696074a`, tested lab revision `07b2bb08`, MSVC and CUDA 13.2. The startup checks and `gpu_select_test` passed.
- Qwen4-35B-A3B NVFP4 revision `9d50f2fa` with updated MTP weights. The whole pack matched the publisher's SHA-256.
- One slot, int8 KV, MTP spec 8, suffix drafting off, expert-cache 4600, resident experts, peer exclusive and dynamic Vision.

## Live Harness results

| Measure | First turn | Continuation |
| --- | ---: | ---: |
| Completed API requests | 46 | 22 |
| Weighted decode, tok/s | 122.4 | 133.9 |
| Fastest completed request, tok/s | 179.6 | 215.5 |
| Largest prompt, tokens | 149,280 | 216,556 |
| Peak VRAM, RTX 5060 Ti | 13.96 GiB | 14.08 GiB |
| Peak VRAM, RTX 3060 | 11.42 GiB | 11.40 GiB |
| Minimum available system RAM | 8.04 GiB | 5.04 GiB |

Harness completed both turns. One search tool reported an error in the first turn and the agent continued. The continuation took 44 min 41 s, including 37 min 08 s of approval waits. Decode rates are weighted by generation time for each completed request. Sampled VRAM is whole-device usage.

On the continuation, Harness returned one image through `read_image`. Basalt processed it in two successful requests. Both carried 1,260 image tokens, with media handling times of 438 ms and 16 ms.

## Long context and recall after compaction

The same chat received the [199,954-token synthetic archive](long-recall-200k.txt). Basalt read 418,851 input tokens. On the next turn Harness pruned 11 older tool results. The request dropped to 371,443 input tokens. The archive stayed visible and the model returned two exact strings and all three values by meaning.

On a later turn Harness emitted `compaction/start`, `compaction/summary` and `compaction/end`. It generated a 4,841-token summary in 45.4 seconds. The shadowed history included the original archive message. The summary kept all three reference values, and the following recall turn returned **3/3 exact strings**. The summary request read 372,389 input tokens. The first ordinary request after it read 213,566. Basalt reported available RAM near its 4 GiB guard during summarization and completed the request.

The earlier 490K direct API trial used Basalt 0.7.1. A matched 0.7.1/0.7.2 speed comparison, quality validation of the current PR #442 head and the reported three-GPU stall remain open.

[Reference values](expected.json) · [Exact-match output](measurements.json) · [Experiment record](record.json)
