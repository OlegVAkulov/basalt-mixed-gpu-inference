# Financial reconciliation control on a single RTX 5060 Ti

This Harness Desktop run repeated the exact synthetic finance prompt from the earlier Peer experiment in a fresh workspace. Basalt used only the RTX 5060 Ti while eligible experts that did not fit in VRAM ran on CPU. The model, quantization, patched binaries, context and Harness profile matched the paired protocol.

The turn completed in 1,257.704 seconds. The nine requested files were produced. The independent replay matched both input tables, the RUB and EUR totals, four accounting identities, eight expected exception categories and both generated CSV files. The 29 model-authored tests passed under Python UTF-8 mode. Under the Windows default encoding, two tests errored while the harness captured subprocess output as locale-encoded text.

The same-ID probe used a valid payment of 50 RUB and a second payment with the same ID and an `oops` amount. Expected applied amount was 0 RUB with a conflict. The generated program applied 50 RUB and produced no conflict. The verifier reproduced the behavior by running Python independently of the inference runtime. The generated code validates payment amounts before deduplicating the remaining rows. This run establishes that Peer is unnecessary for this failure mode to occur.

The median prefill rate was 2,813 tokens/s, median decode 134.9 tokens/s and median request TTFT 0.622 s across the measured request mix. The turn made 106 HTTP 200 requests, took 100 agent steps and used five context compactions. Device-wide VRAM peaks include other desktop processes. In particular, observed RTX 3060 VRAM use came from outside this Basalt instance.

[Original Peer experiment](../20261205t073155z-finance-reconciliation-peer/) · [Independent verification](verification.json) · [Experiment record](record.json)
