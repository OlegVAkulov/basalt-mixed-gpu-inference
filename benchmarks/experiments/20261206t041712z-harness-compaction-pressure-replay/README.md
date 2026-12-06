# Harness compaction before a large user turn

This offline follow-up uses the [original Harness Desktop run](../20261206t034932z-harness-auto-compaction-peer-370688/). The original run record remains intact. No inference request was sent for this replay.

## Why the first summary ran late

In the tested Harness build, the agent loop claims the new message and passes it to `agent/pre-step`. The automatic compaction listener measures only the durable session and request header. The agent adds the new user message to that session after the listener returns, before building the API request.

After B, the last measured provider usage was 234,917 tokens including its reply. The stock threshold was 296,550. C added roughly 105,000 tokens to the request. The API counted 339,918 input tokens. The next turn started a summary. It replaced A and B, and the next main request had 121,238 input tokens. Final recall scored 4/4 in the original run.

| Policy | Trigger | After A, before B | After B, before C |
| --- | ---: | --- | --- |
| Stock, `thresholdRatio=0.80` | 296,550 | Below | Below |
| Pilot, `thresholdRatio=0.60` | 222,412 | Below | Above |

The pilot keeps the 370,688-token context, 32,768-token client output reservation, 4,096-token headroom, 54,067-token retention target and 8,192-token summary cap. The pressure check predicts a summary before C for this fixture. A fresh live session must verify summary placement, the acknowledgement for C and final recall. The pilot may summarize more often, and a single sufficiently large paste can still jump over a fixed threshold. A general fix would include the pending user message in projected request pressure before selecting history to summarize.

## The one-token finish

C reached the server and completed HTTP 200 with a `length` finish and one generated token. It read 105,002 new tokens, reused 234,916 and logged no KV allocation failure or CUDA error in the checked interval. The native text clipping calculation leaves `370688 - 339918 - 8 = 30762` output positions if the request delegates the cap to remaining context. The old monitor snapshot truncated the request before the raw output fields. The effective cap for C and the exact decode stop branch are unknown.

A stock repeat should capture `/status` while C is reading, including `prompt_tokens`, `max_tokens` and `generated`. The archive observer can collect those fields on a single-slot server with `--output-budget`. Early samples may contain a provisional cap. Match samples to the final prompt count and check the API and engine logs alongside them.

## Desktop pilot settings

Duplicate the stock provider under `inkling-local-basalt-early-compaction`, keeping its upstream model ID `inkling-local-basalt`. Add this exact policy to the `compaction-basic` plugin's `modelPolicies` and select the duplicated provider in a fresh session. Use the same synthetic messages and refrain from running manual compaction between them.

```yaml
- provider: inkling-local-basalt-early-compaction
  model: inkling-local-basalt
  thresholdRatio: 0.60
  headroomTokens: 4096
  maxTokens: 8192
```

## Offline replay

Run the [replay script](replay_compaction_policy.py) with Node.js available and supply the installed `app.asar`, the Basalt source from the runtime revisions in `record.json`, and the [original request metrics](../20261206t034932z-harness-auto-compaction-peer-370688/request-metrics.json). The script checks the installed event order, runs the installed policy calculator, and calls the Basalt text-cap calculation. It sends no API requests. [Replay result](pressure-replay.json)

```powershell
python -B replay_compaction_policy.py --app-asar PATH_TO_APP_ASAR `
  --basalt-source PATH_TO_BASALT_SOURCE `
  --request-metrics ../20261206t034932z-harness-auto-compaction-peer-370688/request-metrics.json
```
