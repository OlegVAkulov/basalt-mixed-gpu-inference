# Qwen4-35B-A3B NVFP4 on mixed GPUs

The December 9 follow-up moved the working service to Basalt 0.7.2 and the updated MTP pack. The [0.7.2 report](../benchmarks/experiments/20261209t132717z-qwen4-basalt-072-peer-500k/report.md) covers two live turns, dynamic Vision, the 418,851-token archive input and 3/3 exact recall after full summary compaction. [Windows release](https://github.com/OlegVAkulov/basalt-mixed-gpu-inference/releases/tag/v0.7.2-peer.1)

We launched Qwen4 locally on Windows on December 6–7, 2026. The working Basalt 0.7.1 build runs on an RTX 5060 Ti 16 GB (SM120) with an RTX 3060 12 GB (SM86) as an expert peer. It serves one slot with a 500,000-token window, int8 KV, dynamic Vision and strict MTP at `spec 8`. The work uses the pinned [Qwen4 NVFP4 pack](https://huggingface.co/jesdga/Qwen4-35B-A3B-Basalt/tree/6c7102b35b5ab96076652f771ad25fb6df8d5062) and the [four lab patches](../patches/qwen4-peer-sm86/). The earlier Single and Peer runs remain in the [experiment history](experiment-history.md).

## Verified results

| Test | Observation |
| --- | --- |
| Near-window text and Vision | The exclusive Peer build read 490,015 input tokens in a direct API trial. Vision and an ordinary tool round-trip passed as separate requests in that session. [Protocol and report](../benchmarks/experiments/20261207t075524z-qwen4-peer-exclusive-500000/report.md) |
| Live Harness compaction | A request reached 399,456 input tokens. Harness compacted the history, resumed at 106,139 input tokens and completed 11 further requests and 13 tool calls in the same turn. [Trace-derived report](../benchmarks/experiments/20261207t100602z-qwen4-peer-500000-live-harness-compaction/report.md) |
| Basalt 0.7.0 versus 0.7.1 | Patched builds measured 6,598 versus 6,600 tok/s for cold prefill and 166.00 versus 164.15 tok/s for a fixed 512-token decode. Both passed Vision and ordinary tool dispatch. Both failed the forced string argument with a union schema. [Matched ABBA comparison](../benchmarks/experiments/20261207t070050z-qwen4-peer-500000-basalt-071-abba/report.md) |
| Follow-up MTP stop investigation | Both `spec 8` and `spec 0` completed a 338,648-token cold request and a continuation with 339,031 cached tokens on the same 0.7.1 build. Decode on that continuation was 113.4 versus 73.6 tok/s. The original watchdog stall did not reproduce in either mode during these controlled requests. |

The earlier 490K inference and Vision results establish the model launch and capabilities on the tested build. The later Launcher candidate passed an isolated A → B → A switch and a failed-start rollback. On December 8, that exact candidate passed cold text recall at 490,015 tokens and a warm continuation with 490,074 cached tokens in two isolated runs. Both cold responses returned all three expected fields. Cold TTFT was 83.388 s and 81.334 s. Warm TTFT was 0.213 s and 0.197 s. Dynamic Vision returned HTTP 400 before decoding the 768×768 PNG because the encoder path was split at a space. The retry setting a whitespace-free temporary and working directory produced the same failure. Two extra startup checks using whitespace-free isolated profile paths stopped with Windows access denied while creating the model cache. Those attempts partially passed. [First run](../benchmarks/experiments/20261208t043112z-qwen4-peer-071-candidate-490k-vision/report.md) · [Repeat](../benchmarks/experiments/20261208t043451z-qwen4-peer-071-candidate-490k-vision/report.md)

## Windows Vision fix and final API acceptance

The first patch let the dynamic encoder open the PNG. The image-generation command still split the resulting embedding path, so the remaining path component was rejected as a token ID. The follow-up quotes the paths on both commands and reads quoted arguments on the engine side. [Intermediate run](../benchmarks/experiments/20261208t044714z-qwen4-peer-071-candidate-490k-vision/report.md) · [Patch](../patches/qwen4-vision-windows/0001-quote-vision-paths.patch)

The rebuilt candidate on RTX 5060 Ti + RTX 3060 passed the 490,015-token cold request with all three expected fields, reused 490,074 tokens on the warm continuation, and identified the green background, red square and yellow circle in a new 768×768 Vision request. TTFT was 80.954 s, 0.216 s and 1.228 s, respectively. The test used port 18132 with a private cache. Automatic activation and video input are outside this acceptance. [Final report](../benchmarks/experiments/20261208t045244z-qwen4-peer-071-candidate-490k-vision/report.md)

## Relation to Basalt PR #442

[Basalt PR #442](https://github.com/jesdga95/basalt/pull/442) proposes Ampere as an expert tier with Blackwell as the main GPU. In our Qwen4 build the RTX 5060 Ti holds the dense path and KV, and the RTX 3060 handles peer experts. The cold-input comparison and CUDA MMQ parity checks on each card provide evidence for the pinned lab build. The [upstream contribution rules](https://github.com/jesdga95/basalt/blob/main/CONTRIBUTING.md) call for kernel parity on actual geometry, kernel profiling, decode-window timing and applicable quality checks.

The maintainer requested a rebase of PR #442 to current upstream, green lint and CI, mixed-architecture parity and serving checks, and current-base A/B performance evidence. Our 0.7.0/0.7.1 comparison is on pinned lab revisions. It does not cover the rebased PR or resolve the reported three-GPU hang. The Windows short-prefill synchronization change and HTTP retry after a watchdog apply to their documented cases. The two-GPU MTP stall and the three-GPU verifier stall require separate reproduction before any shared cause or fix can be claimed.

[Hugging Face Dataset](https://huggingface.co/datasets/OlegAkulov/basalt-mixed-gpu-benchmarks) · [Hugging Face Space](https://huggingface.co/spaces/OlegAkulov/basalt-mixed-gpu-lab)
