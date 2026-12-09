# Basalt Mixed-GPU Inference Lab

*Blackwell + Ampere. One model. Two different GPUs.*

[Русская версия](README.ru.md)

## Qwen4-35B-A3B NVFP4 on two GPUs

The same Windows build ran **Qwen4 Unbound v1.1** on the original loopback endpoint. Two Harness turns completed with eight HTTP 200 responses. [Live Unbound test](benchmarks/experiments/20261209t172457z-qwen4-unbound-peer-500k-live/report.md)

The December 9 Windows release runs Basalt **0.7.2 Peer** with RTX 5060 Ti + RTX 3060, 500,000 tokens and the updated NVFP4 MTP pack. The live Harness test passed Vision. Full compaction replaced the synthetic archive with a summary and the follow-up recovered **3/3 exact values**. [Download the Windows release](https://github.com/OlegVAkulov/basalt-mixed-gpu-inference/releases/tag/v0.7.2-peer.1) · [Tests and build instructions](benchmarks/experiments/20261209t132717z-qwen4-basalt-072-peer-500k/report.md)

We launched Qwen4 on Windows with patched Basalt 0.7.1, an RTX 5060 Ti and an RTX 3060. The 500,000-token Peer profile uses int8 KV and strict MTP. A direct API trial processed 490,015 input tokens and passed separate Vision and tool checks. Harness then completed a live turn after compaction. [Qwen4 results and scope](docs/qwen4-peer-500k.md) · [490K and Vision evidence](benchmarks/experiments/20261207t075524z-qwen4-peer-exclusive-500000/report.md) · [Live Harness evidence](benchmarks/experiments/20261207t100602z-qwen4-peer-500000-live-harness-compaction/report.md) · [Basalt 0.7.1 candidate retest](benchmarks/experiments/20261208t043451z-qwen4-peer-071-candidate-490k-vision/report.md) · [Vision fix and final acceptance](benchmarks/experiments/20261208t045244z-qwen4-peer-071-candidate-490k-vision/report.md)

The original Inkling experiment records a reproducible Windows setup for Inkling 2 Mini NVFP4 in Basalt Peer on a GeForce RTX 5060 Ti 16 GB (SM120) and RTX 3060 12 GB (SM86). The measured profile uses one 131,072-token slot, FP8 KV, DSpark and dynamic GPU Vision. This is an independent project. The upstream engine is [Basalt by Jesús Gulfo and contributors](https://github.com/jesdga95/basalt), the Ampere foundation comes from [cooperdk’s PR #442](https://github.com/jesdga95/basalt/pull/442), and the [pinned NVFP4 package](https://huggingface.co/nathaninline/Inkling-2-Mini-NVFP4-Basalt/tree/362d4b0db92b8f934cf0d0e317f4cb2180c035f2) was prepared by nathaninline from [Inkling 2 Mini by Thinking Machines Lab](https://huggingface.co/thinkingmachines/Inkling-2-Mini).

I wrote up how I traced a numerical error on the two GPUs, what the patches changed, and how I checked the result against BF16. The article includes an aquarium scene you can run in your browser. [Engineering article in Russian](https://akumail.ru/ai/basalt-mixed-gpu-inference/) · [Discussion on LinkedIn](https://www.linkedin.com/feed/update/urn:li:activity:7534878253870796800/)

I run this local inference lab on my own hardware. For a company that uses 1C, I suggest taking one recurring task and agreeing with the team on how to measure time and check the result. My pilot guide uses a timesheet and two Word documents to make those checks concrete. [Planning an AI pilot in a company that uses 1C (Russian)](https://akumail.ru/vnedrenie-ii-v-kompanii-s-1c/) · [Oleg Akulov’s experience (Russian)](https://akumail.ru/experience/)

## Qwen Launcher

Local Qwen developed and tested a Windows app for model startup, stop, progress and update checks. [Launcher](launcher) · [Report](benchmarks/experiments/20261207t120850z-qwen-launcher-124-agent-work/report.md)

## Measured results

| Test | Result |
| --- | --- |
| WikiText-2 KLD, 100 windows, 25,500 matched rows, Single vs Peer | 0.00593 vs 0.00589. Paired 95% interval for Peer minus Single [−0.000286, +0.000226] |
| PPL and Top-1 agreement with the BF16 reference | 7.0770 / 96.71% Single, 7.0799 / 96.66% Peer |
| Short API decode, DSpark on vs off | Median 88.99 vs 65.82 tok/s across six calls per mode |
| Near-window-limit text recall | 129,447 input tokens, 67.60 s prefill, 68.86 s end to end |
| Aquarium agent test | User continued after the client's 32,768-output cap. Agent delivered a self-contained HTML and Edge verified animation at 1440 × 900. |

The KLD comparison covers a fixed set of teacher-forced tokens against one reference. Its paired 95% confidence interval includes zero. The [Aquarium benchmark](benchmarks/aquarium/README.md) includes the exact Russian prompt, HTML, report, screenshots and a reduced execution journal. Its result is visibly stylized. The [hardware notes](docs/hardware.md) document allocation and the limits of the memory measurements.

## Run it

1. Follow the [Windows build](docs/build-windows.md) for the exact upstream and patch sequence, toolchain, model checksum and KLD reference.
2. Start the loopback server with [run-peer.ps1](scripts/run-peer.ps1). Reproduce the Single/Peer KLD gate with [quality.ps1](scripts/quality.ps1) after freeing GPU resources.
3. Check artifacts without a GPU with `python scripts/verify-release.py`. See [the benchmarks](benchmarks/README.md) for timing and quality evidence.

Read [architecture](docs/architecture.md), [hardware](docs/hardware.md), [troubleshooting](docs/troubleshooting.md) and [experiment history](docs/experiment-history.md) for the causes of the early failures, the fixes and the scope of the tests.

## Experiment archive

The Inkling follow-up used the [370,688-token Windows Peer profile](configs/inkling-peer-370688.json) with the SM86 warm-prefill fence. The [December 6 follow-up](benchmarks/experiments/20261206t110314z-aquarium5d-fenced-peer-compaction) records three accepted live Harness summaries and the HTML present when the operator stopped the task.

[Append-only experiment records](benchmarks/experiments/README.md) include all outcomes and link to measurements, checks and artifacts. [Recording and publication procedure](docs/experiments.md).

The December 8 follow-up uses fresh upstream commit da5506e6 and tests Inkling NVFP4 on one GPU and two mixed GPUs with matched settings. [A/B/C measurements, the initial KV load failure, and reproducible patches](docs/inkling-sm86-da5506e6.md).

## Release and Hugging Face

[GitHub Release v0.1.0](https://github.com/OlegVAkulov/basalt-mixed-gpu-inference/releases/tag/v0.1.0) · [Hugging Face Dataset](https://huggingface.co/datasets/OlegAkulov/basalt-mixed-gpu-benchmarks) · [Hugging Face Space](https://huggingface.co/spaces/OlegAkulov/basalt-mixed-gpu-lab)

See the [changelog](CHANGELOG.md), [release verification](docs/release-verification.md), [Hugging Face payloads](huggingface/README.md) and [license and third-party notices](NOTICE.md).
