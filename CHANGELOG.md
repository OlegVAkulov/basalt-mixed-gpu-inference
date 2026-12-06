# Changelog

## Unreleased

- Pin the working 370,688-token Inkling Peer deployment and archive the operator-stopped follow-up with three accepted 16K-profile summaries.
- Synchronize consecutive short Inkling prefill windows for a Windows SM86 Peer and propagate short-window CUDA synchronization errors.

- Keep an active generation in the only Inkling slot while overlapping requests queue. The one-slot regression covers request admission and completion.
- Keep continuous-engine requests in their existing slots, with a CUDA control on the SM120/SM86 pair.
- Retry a text chat after the confirmed native watchdog exit before model output. The same HTTP request retains its reply ID and prior history.
- Add the `PeerSingleSlot` source replay with the HTTP recovery and admission patches.

## v0.1.0 · 2026-12-05

- Pin the PR #442 source and publish the four-patch Windows replay for Inkling 2 Mini NVFP4.
- Preserve the Ampere bring-up and the Inkling tool-protocol changes. Fix expert-slot stride, restrict sparse MMQ work to routed rows and join both transfer lanes on an error.
- Include the separate, opt-in HTTP remaining-context budget used after the Aquarium run. Explicit auxiliary budgets still work.
- Release sanitized quality and timing evidence, the first Aquarium benchmark and the local preparation materials for a Hugging Face Dataset and static Space.
- Document the comparison limits, including the visualization quality and unrecorded run-wide memory peaks.
