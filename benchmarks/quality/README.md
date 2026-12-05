# Reference quality

The upstream [Basalt precision procedure](https://github.com/jesdga95/basalt/blob/main/docs/precision/quality.md) and `tools/ppl_gate.py` were used with the dequantized BF16 `inkling2-bf16-base.kld` pin in [Build Windows](../../docs/build-windows.md). This is a WikiText-2 teacher-forced gate with fixed context, FP8 KV, `T=3`, DSpark `--spec 16`, and the first 100 windows. It measures the published weight file against its BF16 reference, not an unrestricted chat benchmark or an independent full-precision base-model evaluation.

| Mode | Scored rows | PPL | Reference PPL | Mean KLD | KLD p99 | Top-1 vs reference | Gate execution |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| Single 5060 Ti | 25,500 | 7.0770 | 7.0633 | 0.00593 | 0.0504 | 96.71% | 219.0 s |
| Peer 5060 Ti + 3060 | 25,500 | 7.0799 | 7.0633 | 0.00589 | 0.0505 | 96.66% | 184.4 s |

The main Single result used the baseline binary. The same-build 765-row Single replay matched it bitwise. The full Peer result used the patched GPU binary. Both modes used identical input tokens and row positions. With 5,000 resamples of the 100 paired windows, the Peer minus Single mean KLD estimate was −0.00004008 with 95% interval [−0.0002859, +0.0002261]. Top-1 agreement changed −0.047 percentage points [−0.239, +0.149], and PPL changed about +0.041%. Some individual rows changed appreciably. The largest absolute KLD difference was 1.597189. A single gate does not establish parity for arbitrary prompts.

[single.tsv](single.tsv) and [peer.tsv](peer.tsv) contain numerical score rows with a header. The export removes token IDs and retains the original positions, NLLs, KLD, Top-1 match indicator and base Top-1 absolute delta log-probability. Use the project verifier for the stripped exports. Run Basalt's upstream report and diff against raw local outputs from a new gate. [paired-bootstrap.json](paired-bootstrap.json) preserves the paired result directly from the experiment and uses Top-1 fractions.
