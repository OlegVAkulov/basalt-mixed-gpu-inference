# Financial reconciliation paired control

The same Inkling 2 Mini NVFP4 weights and patched Basalt binaries were used in two fresh Harness Desktop sessions. The Single runtime used the RTX 5060 Ti and CPU fallback for experts. The Peer runtime used the RTX 5060 Ti and RTX 3060, with 1,673 and 1,399 initial expert placements respectively. Both used the same synthetic prompt, FP8 KV, 131,072 tokens, DSpark 16, dynamic GPU Vision and High reasoning. Workspace paths were distinct. Sampling and stochastic generation remained on the existing settings. The aborted workspace-mismatch attempt is archived separately and left out of the comparison. The Peer engine was unloaded and reloaded before the measured turn.

| Observation | 5060 Ti Single | 5060 Ti + 3060 Peer |
|---|---:|---:|
| Agent wall time | 1,257.704 s | 1,226.214 s |
| API requests (HTTP 200) | 106 | 95 |
| Agent steps | 100 | 92 |
| Tool calls | 99 | 91 |
| Median prefill | 2,813.0 tok/s | 2,412.5 tok/s |
| Median decode | 134.9 tok/s | 135.1 tok/s |
| Median TTFT | 0.622 s | 0.458 s |
| Baseline accounting identities | 4/4 | 4/4 |
| Model-authored tests under Python UTF-8 | 29/29 | 39/39 |
| Amount posted for the malformed duplicate | 50 RUB | 0 RUB |
| Same-ID conflict recorded | No | Yes |

Both baseline replays matched the expected separate RUB and EUR totals. The Peer artifact recorded the 10,000 RUB overpayment in its CSV reconciliation, JSON summary and narrative, while the exception CSV had no separate overpayment row. The Single artifact also had two test errors under the native Windows code page. They cleared with Python UTF-8 mode.

The `oops` probe passes the same two payment records to each generated Python program in an independent temporary workspace. Single drops the invalid amount row before testing repeated IDs, so it posts the surviving 50 RUB. Peer compares the repeated records before excluding invalid amounts. It quarantines the ID and posts 0 RUB. The earlier Peer benchmark also posted 50 RUB. These observations identify the failure mechanism in generated code and leave open whether the inference configuration affects how often the model chooses it. The two traces contain different agent actions and prefix lengths. Their rate medians describe these turns.

The reproducibility script checks the exact delivered inputs, totals and both CSV outputs, then replays the malformed duplicate. Run it from this directory.

```powershell
python -X utf8 ./score-finance.py .
python -X utf8 ./score-finance.py ../20261205t094916z-finance-reconciliation-single
```

[Single control](../20261205t094916z-finance-reconciliation-single/) · [Earlier Peer benchmark](../20261205t073155z-finance-reconciliation-peer/) · [Cancelled attempt](../20261205t101501z-finance-peer-cancelled/) · [Independent replay](verification.json)
