# Experiment history

## Earlier failures

Some earlier runs could not dispatch valid code on SM86. The Ampere bring-up addressed the missing image for expert ID remapping and selected supported expert kernels on the active CUDA device. It also kept staged transfers and the Inkling server/tool fixes. Its deployed baseline binary was SHA-256 `4b9dd4f7c4a009b2dbb0e1e97714eb421ad4faadaa46c3f1ed85f953d6b8ec5c`. With the original service messages in order, even a short greeting could loop in the API replay. It was possible to perturb the symptom by changing the order, but that left the inference error intact.

With identical model bytes, the original Peer build reached KLD 0.45300, PPL 8.9598 and 74.90% Top-1 agreement over the first three reference windows (765 rows). The native quant-block stride error was confirmed in the expert-cache remap. A stride-only build still hit CUDA illegal memory access in the first gate window. The exception surfaced in `mix_norm` at a synchronization point, which does not identify the kernel that originally accessed invalid memory.

## Working combination

The sparse MMQ patch uses the valid routed-row bounds and drains both transfer lanes on an error. Clean recompilation was necessary after a localized MSVC `/showIncludes` audit showed a missing dependency under Ninja. The final GPU binary collected all 25,500 reference rows, passed the agent scenario without a CUDA error and reached median 88.99 tok/s in the short API benchmark with DSpark enabled. The first three windows on corrected Peer reached KLD 0.00576, PPL 5.9963 and 96.86% Top-1 agreement. The Single control reached KLD 0.00538 and 96.73% Top-1 on those windows.

CUDA sparse parity on both cards included nonzero poison in unused rows. The sparse versus dense MMQ check measured a maximum absolute error of 3.815e-6 and relative error of 7.008e-8. A separate 765-row check gave identical rows after reversing the visibility order and explicitly preserving the logical primary GPU. A same-build Single check also matched the original Single control bit for bit over 765 rows. The primary 100-window Single and Peer runs used different binaries, which makes the short same-build check important. The distribution tails and the limited comparison are documented with the [quality data](../benchmarks/quality/README.md).

The selected base contains parser fixes `54650f2`, `f0d3d06`, and `0162223`. The Quality Suite code in `6035661e` and `d1fd4ff9` matched in the local comparison. Server-side recovery can repair recognized tool call syntax. Repeated outputs that never form a call are a separate failure mode. [Basalt issue #577](https://github.com/jesdga95/basalt/issues/577) · [PR #1094](https://github.com/jesdga95/basalt/pull/1094) · [PR #1092](https://github.com/jesdga95/basalt/pull/1092).

## Remaining measurements

Collect sampled GPU and host-memory traces during future reruns, repeat the agent task from clean sessions and add tasks other than Aquarium. Rerun the agent test with the opt-in HTTP budget and establish whether the two-turn interruption disappears. The greeting, long text recall and one application test cover distinct paths. They cannot establish stability across all prompts, hardware or contexts.
