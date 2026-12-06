# Experiment archive

Each completed experimental run has an independent record in [benchmarks/experiments](../benchmarks/experiments), including failed, cancelled and partial attempts. Use its UTC start time plus a descriptive suffix as the ID, for example `20261205t070022z-car-peer-nvfp4`. Start times come from the client trace or a named fallback. A second attempt gets a separate ID. Keep original results and assets under their existing IDs. Add a linked correction record if a published measurement needs correction.

## Record and evidence

Copy [experiment-template.json](../benchmarks/experiment-template.json) into the run directory as `record.json`. Fill all required fields. Use JSON null for values that could not be measured and explain why in `notes`. Counts of zero mean a verified absence. Include the pinned upstream, GPU and server revisions, patches, weight and executable SHA-256, KV and context configuration, DSpark, Vision, and expert placement. Distinguish initial placement from later routing and measured residency.

Save the exact prompt if cleared for publication and the last artifact actually produced. Every attached file has a relative filename and SHA-256. Include the browser report for the matching artifact, screenshots where permitted, and sanitized numerical logs. Mark incomplete tasks and failed or skipped checks explicitly. Document any visible deficiencies with the relevant frame or test conditions. If a failed run did not create an artifact, use null and describe the last confirmed step.

Record time to first streamed content or reasoning per request and name which value was chosen for the summary. Keep client wall time separate from engine prefill and decode. Report contiguous request timings, thread/tool counts from the client and cache counters from the API. Token totals across calls include reused prompt tokens. Record per-GPU sampled peak VRAM and RSS/system RAM with the sampling interval and first/last observation times. Distinguish process-lifetime peak working set and device-wide samples from run-wide peaks. For Windows, [observe-run.py](../scripts/observe-run.py) samples a local Basalt instance using the upstream Python environment with psutil. It does not submit requests.

## Validate and publish

1. Run `python scripts/experiment_catalog.py` and `python scripts/verify-release.py`. Review the prompt, artifact, screenshots and text for private data and rights, and scan the exact outgoing Git changes and stage tree for secrets. Exclude raw request bodies, system prompts, private traces, API keys, weights and engine binaries.
2. Commit new records and related changes to `main`. The [v0.1.0 tag](https://github.com/OlegVAkulov/basalt-mixed-gpu-inference/releases/tag/v0.1.0) is an immutable reference. Create a new release only for a material technical change.
3. Run `python scripts/stage-hf.py --namespace OlegAkulov --out staging` with a new output directory. The script keeps all original benchmark files and adds one structured Dataset file per experiment plus the Space comparison view. Upload both folders to the existing repositories, without deletion options. Check public commit IDs, files and checksums, Dataset view, Space render and cross-links.
4. Send a separate upstream PR #442 report only for a meaningful new technical finding. Individual run status belongs in the lab archive.

The live Basalt process is outside this publishing workflow.

## Working Harness profile

On 2026-12-06 the lab selected the early-compaction provider `inkling-local-basalt-early-compaction` as its Harness Desktop default. The [working profile](../configs/inkling-peer-370688.json) uses model ID `inkling-local-basalt`, a 370,688-token context, FP8 KV, DSpark 16, dynamic GPU Vision and one Basalt Peer slot. Its 0.60 compaction threshold is 222,412 tokens, with a client output reservation of 32,768. The December 6 follow-up uses a 16,384-token summary cap and a separate 1,024-token summary reasoning budget. The earlier 8,192-token pilot and stock provider remain available for comparisons.

In the matched test the stock provider stopped at one output token on Part C. The early-compaction profile summarized the preceding history before C, completed C and recovered all four reference facts. The final question took 166.479 seconds, including the second summary and rereading the updated prefix. This result applies to the tested dialogue and hardware. [Stock control](../benchmarks/experiments/20261206t042508z-harness-stock-compaction-control/) · [Early compaction pilot](../benchmarks/experiments/20261206t043531z-harness-early-compaction-pilot/) · [Final recall](../benchmarks/experiments/20261206t044554z-harness-early-compaction-final-recall/)
