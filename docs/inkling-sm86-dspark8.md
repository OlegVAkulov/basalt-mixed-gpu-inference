# Inkling 2 Mini with DSpark spec 8

The follow-up uses the A and C binaries from the [fresh-main experiment](inkling-sm86-da5506e6.md). A uses one RTX 5060 Ti. C uses the same primary GPU plus RTX 3060 in Peer mode.
Both arms ran sequentially under Windows with the same model package, 131,072-token context, FP8 KV, seed 28037, and the same two repetitions of the upstream Inkling benchmark fixtures. DSpark was configured with spec 8.

## Load at 2,000 primary experts

- [A](../benchmarks/experiments/20261208t161708z-inkling-dspark8-cache2000-a/record.json). Load refused before READY. The planner needed 2,668 MiB for the KV pool and found 2,142 MiB. The engine recognized the DSpark drafter.
- [C](../benchmarks/experiments/20261208t161714z-inkling-dspark8-cache2000-c/record.json). Load refused before READY. The planner needed 2,668 MiB for the KV pool and found 2,396 MiB. The engine recognized the DSpark drafter.

## Follow-up at 1,750 primary experts

Both arms use this lower cap to preserve the FP8 cache format, all six fixtures, and the full context window.

| Arm | Completed requests | Weighted decode, tok/s | DSpark acceptance | 110,568-token prefill, tok/s | Mean TTFT at 110,568, s | Lowest available RAM, MiB |
|---|---:|---:|---:|---:|---:|---:|
| [A](../benchmarks/experiments/20261208t161739z-inkling-dspark8-cache1750-a/record.json) | 12/12 | 121.2 | 84.4% | 2,208 | 50.15 | 12,384 |
| [C](../benchmarks/experiments/20261208t162325z-inkling-dspark8-cache1750-c/record.json) | 12/12 | 174.1 | 84.5% | 1,871 | 59.16 | 12,226 |

| Arm | Conversation, tok/s | Structured, tok/s | Prose, tok/s | Drafts accepted / offered | Peak 5060 Ti MiB | Peak 3060 MiB |
|---|---:|---:|---:|---:|---:|---:|
| A | 81.2 | 139.3 | 82.7 | 15,563 / 18,443 | 13,464 | 4,571 |
| C | 90.3 | 226.9 | 87.2 | 16,035 / 18,984 | 13,464 | 10,616 |

**A** at READY. 1,750 experts on RTX 5060 Ti, 0 on RTX 3060, and 1,322 in host RAM.

**C** at READY. 1,750 experts on RTX 5060 Ti, 1,322 on RTX 3060, and 0 in host RAM.

C's weighted decode was 43.7% higher than A. C's longest-input prefill throughput was 15.2% lower.

The structured fixture produced 8,192 tokens in both repetitions in each arm. A and C respectively averaged 41.7 and 30.9 ms per logged decode window, and 5.81 and 7.02 emitted tokens per window. These figures describe the observed decode behavior on this fixture.

The earlier spec 0 results used 2,000 main-GPU experts and provide context for the deployment tradeoff. The matched A/C rows above measure the effect of using the C Peer setup at spec 8. The six decode-only requests determine weighted decode and acceptance. Device telemetry is sampled about every three seconds.

To repeat, use the commands from the previous report with --spec 8 and --expert-cache 1750. Keep --gpu 0 for A and --gpu 0,1 --gpu-mode peer for C.
