# Stock Harness output-cap control at a 370,688-token context

This repeat used the same A, B and C messages as the [published synthetic dialogue](../20261206t034932z-harness-auto-compaction-peer-370688/). The desktop session started fresh with the stock Inkling Basalt route and High reasoning effort. The Basalt process and GPU configuration were shared with the pilot.

A and B returned their acknowledgements. At C the server read 329,927 prompt tokens, including 224,925 cached tokens. Prefill took 124.913 seconds. It returned HTTP 200 with a `length` finish and a single generated token. The live `/status` endpoint reported `max_tokens: 1` from the first observed busy sample through the last prefill sample. The client recorded `max-tokens`, and no compaction ran before or during C. The final question was left for the separate pilot.

## Root cause

The installed Harness adapter recreates earlier assistant messages with empty provider usage when it builds history for pi-ai. As a result, pi-ai estimates the whole transcript for this request. The heuristic prices text and serialized tool definitions at 3.5 UTF-16 code units per token and reserves another 4,096 tokens. The estimator replay from redacted lengths returned **368,646** tokens for C, 38,719 above the measured Basalt count. The client ceiling calculation, `max(1, 370688 - 368646 - 4096)`, returned one. The OpenAI client serializes that value in `max_tokens`. The Basalt remaining-context opt-in header matches only the configured value of 32,768, so the one-token request cap was preserved. The runtime left 40,753 nominal output positions after subtracting the prompt and eight positions of server slack.

The [client replay](replay_client_budget.py) executes the installed pi-ai normalizer, estimator and cap calculation against [redacted lengths](control-budget-inputs.json). Its [result](control-budget-replay.json) predicts wire caps of 32,768, 32,768 and 1 for A, B and C. The API timings and the captured server cap are listed in [request metrics](request-metrics.json) and [verification](verification.json).
