# Qwen4 single-card Basalt release comparison

Official Windows builds 0.7.0 and 0.7.1, order A1–B1–B2–A2, one RTX 5060 Ti 16 GiB. Both used the same older Qwen4 NVFP4 pack with SHA-256 `bf3508be2b110236fe6142182821ef774a7dce3fa18f0c5dc94cd7c49d2531fb`, 32,768 context, int8 KV, `PLE direct`, dynamic Vision, one slot and strict DFlash 2 `spec 8` with suffix lookup disabled. Temperature 0. The repeated prompt runs reuse a measured part of the prefix. Each speed request emits 512 tokens. The structured speed sample is intentionally capped and is not scored as a complete JSON document.

| Engine decode workload | 0.7.0 tok/s | 0.7.1 tok/s | Change |
| --- | ---: | ---: | ---: |
| Prose, first | 121.05 | 124.95 | +3.2% |
| Prose, repeat | 133.95 | 123.40 | -7.9% |
| Code, first | 195.40 | 178.60 | -8.6% |
| Code, repeat | 237.45 | 231.95 | -2.3% |
| Structured, first | 364.95 | 367.45 | +0.7% |
| Structured, repeat | 420.65 | 426.20 | +1.3% |

Cold recall at 29,332 input tokens with no reused tokens: prefill 8113.6 → 8381.2 tok/s (+3.3%), full request 3.972 → 3.844 s. Each table cell is a median of two samples. Process-ready times in A and B were [21.7672, 18.3057] and [26.8215, 18.9904] seconds. Initial total weight placement was approximately 13.2 GiB VRAM and 6.4 GiB RAM. Peak sampled total device memory was 15,178 and 15,150 MiB. Minimum sampled available system RAM was 13,779 and 11,587 MiB. The monitoring sums process-tree working sets, which can count shared pages more than once. The console reports TTFT to 0.1 s.

| Functional check | 0.7.0 | 0.7.1 |
| --- | ---: | ---: |
| warmup | 2/2 | 2/2 |
| long recall | 2/2 | 2/2 |
| structured quality | 2/2 | 2/2 |
| tool call | 2/2 | 2/2 |
| tool result | 0/2 | 0/2 |
| vision | 2/2 | 2/2 |

Exact answer bytes were stable across the four arms in 8/13 cases. `comparison.json` preserves per-arm digests and the 64-token score probe. Both versions returned the correct fixture value with an extra sentence and Markdown, so the exact-format check failed in all four arms. The strict 64-token probe diverged after token 33 in both paired DFlash 2 comparisons. In a separate A/B check with `--probe-without-draft` (`spec 0`) the 64 generated tokens matched between versions, and top-five order matched on 64/64 rows. Maximum selected log-probability difference was 0.000000. Disabling drafting also changes expert residency and verify-window execution. This is a distinction between the two tested modes, with no causal isolation of the drafter alone. This experiment supplies a functional comparison and a top-five scoring probe on one prompt. It does not estimate PPL/KLD against BF16, or test SM86, the 500K context, a Harness turn or multi-request batching. The working Peer endpoint was unloaded throughout. The test did not submit requests to it or change the Harness profile. Basalt's runtime appends engine messages to the common per-model log, while the per-arm test console logs are separate.

[Basalt 0.7.0](https://github.com/jesdga95/basalt/releases/tag/v0.7.0) · [Basalt 0.7.1](https://github.com/jesdga95/basalt/releases/tag/v0.7.1)
