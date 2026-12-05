# Patch series

Apply in this order on Basalt PR #442 head `3b1d7c11a6ff7faebeed6d60bbcc8f4ef8b47bb7`. The files are Git diffs extracted from the measured source chain. The original source commit IDs below are provenance; the replay uses the same tree content after applying the diffs to the pinned base.

| Patch | Local commit | Change |
| --- | --- | --- |
| [0001](0001-ampere-bringup-and-tools.patch) | `5bad5661162094177ffe982338f578e4103dbd0a` | Exact tracked baseline from the two locally applied Ampere and read-followup patches. SM86 kernel coverage and dispatch, staged peer transfers, parser and tool-result handling, grammar and monitor improvements. |
| [0002](0002-native-expert-block-stride.patch) | `4b7192069a3966248f183ec32dc2f5a1a5fc5204` | Align cache slots to whole native quantization blocks. |
| [0003](0003-sparse-peer-mmq-bounds.patch) | `483000eaea7bbf30ed1da5b19725ec4847559ef9` | Bound sparse MMQ work, join transfer lanes, cover sparse-versus-dense parity. |
| [0004](0004-remaining-context-opt-in.patch) | `912e809c26f72b4475a8d75c817196c696dbbe05` | Optional per-request HTTP delegation to the remaining context, with server tests. |

Patches 1–3 reconstruct the Aquarium tree. Patches 1–4 reconstruct the later server tree. The published baseline is pinned to PR #442 rather than the changing default branch. The nathaninline single-card memory patch is a separate upstream comparison and is outside this chain.
