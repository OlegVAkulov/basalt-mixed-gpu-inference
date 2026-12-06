# Final recall after early Harness compaction

This entry continues the [early-compaction pilot](../20261206t043531z-harness-early-compaction-pilot/) in the same Desktop session. The pilot had recorded the first summary and the acknowledgement for C. This entry covers the final question only. The operator submitted the exact [published final prompt](../20261206t034932z-harness-auto-compaction-peer-370688/turn-4.txt).

Harness performed a second automatic compaction before the final request. It summarized B and retained C. That summary took 89.798 seconds and generated 1,745 tokens over 119,919 input tokens, of which 13,429 were cached. The final request had 121,226 input tokens, 13,429 cached tokens, and 201 output tokens. Its API wall time was 76.638 seconds. The complete turn took 166.479 seconds, including the second summary.

The [actual JSON answer](recall.json) matched all four reference fields verbatim. It retained the corrected deadline from B. The [checks](verification.json) and [per-request timings](request-metrics.json) distinguish the summary from the main response.

This completes the tested fixture at 370,688 with a 0.60 pressure threshold. It also exposed the latency cost of a second summary and of recomputing the changed conversation prefix. The [stock control](../20261206t042508z-harness-stock-compaction-control/) remains the evidence for the original one-token failure.
