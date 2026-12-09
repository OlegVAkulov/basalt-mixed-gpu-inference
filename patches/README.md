# Patch series

The [Qwen4 v0.7.2 Peer build](../benchmarks/experiments/20261209t132717z-qwen4-basalt-072-peer-500k/build.md) uses [four separate patches](qwen4-peer-072/) replayed on the upstream v0.7.2 tag. Their combined tree is `d7d639a1692741adef4770f3e0eeef6e2b52655a`.

Apply in this order on Basalt PR #442 head `3b1d7c11a6ff7faebeed6d60bbcc8f4ef8b47bb7`. The files are Git diffs extracted from the measured source chain. The original source commit IDs below are provenance; the replay uses the same tree content after applying the diffs to the pinned base.

| Patch | Local commit | Change |
| --- | --- | --- |
| [0001](0001-ampere-bringup-and-tools.patch) | `5bad5661162094177ffe982338f578e4103dbd0a` | Exact tracked baseline from the two locally applied Ampere and read-followup patches. SM86 kernel coverage and dispatch, staged peer transfers, parser and tool-result handling, grammar and monitor improvements. |
| [0002](0002-native-expert-block-stride.patch) | `4b7192069a3966248f183ec32dc2f5a1a5fc5204` | Align cache slots to whole native quantization blocks. |
| [0003](0003-sparse-peer-mmq-bounds.patch) | `483000eaea7bbf30ed1da5b19725ec4847559ef9` | Bound sparse MMQ work, join transfer lanes, cover sparse-versus-dense parity. |
| [0004](0004-remaining-context-opt-in.patch) | `912e809c26f72b4475a8d75c817196c696dbbe05` | Optional per-request HTTP delegation to the remaining context, with server tests. |
| [0005](0005-openai-prefill-watchdog-recovery.patch) | `7a1e99e48b455f3e25c6b23b62e353ab6f363765` | Retry a multimodal OpenAI chat once if the engine watchdog exits before any model output. |
| [0006](0006-single-slot-admission.patch) | `257cc0f3f05328f63e4812757bc610cd87bacda7` | Queue overlapping requests behind the running generation when the engine reports one slot. |
| [0007](0007-text-watchdog-recovery.patch) | `c2d0cc339954b7db4ce46bf20b60913a04fb3ce6` | Extend the pre-output watchdog recovery to text chat. The retry requires the matching engine error and confirmed exit code 70. |
| [0008](0008-continuous-slot-admission.patch) | `0b93c6b2b64159296f030f7df7c1f8e4df2b50d3` | Keep a continuous-engine request in its existing slot, adapting upstream commit `791026b26`. |
| [0009](0009-windows-sm86-short-prefill-fence.patch) | `373e39b1e7fd2aa283238da9442481d6b995f444` | Fence consecutive short prefill windows on Windows SM86 Peer and propagate CUDA sync errors. |

Patches 1–3 reconstruct the Aquarium tree. Patches 1–4 reconstruct the v0.1.0 server tree. Use `scripts/prepare-source.ps1 -Profile PeerSingleSlot` to replay patches 1–8, and `-Profile PeerShortPrefill` for patches 1–9. The optional [diagnostic patch](diagnostics/inkling-peer-warm-prefill.patch) applies to PeerSingleSlot as a separate experiment. The published baseline is pinned to PR #442. The nathaninline single-card memory patch is a separate upstream comparison outside this chain.

For the December 6 recovery experiment, first reconstruct the `Server` profile. From that Basalt source directory, apply patch 0005 with `git apply --index` and the path to the patch file. Restart the Python HTTP server so it imports the edited modules. The CUDA engine executable used for this experiment was built from the same GPU source as before. See the [experiment history](../docs/experiment-history.md#multimodal-prefill-watchdog-at-151k).
