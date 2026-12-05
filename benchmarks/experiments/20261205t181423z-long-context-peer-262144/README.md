# Long-context Peer recall at 262,144 tokens

Inkling 2 Mini NVFP4 processed 245,093 input tokens, including one JPEG, on an RTX 5060 Ti 16 GB as main and RTX 3060 12 GB as expert peer. The operational profile used one slot, FP8 KV, DSpark 16, dynamic GPU Vision and the same pinned GPU and HTTP builds as the financial comparison. Basalt reported a 5,350 MiB KV pool on the main GPU. The initial plan placed 1,036 experts on the main GPU and 2,036 on the peer, with no CPU expert placement before elastic copies.

The operator ran one uncached localhost Chat Completions request, with greedy sampling and reasoning disabled for the retrieval check. The model reproduced the exact codes near the beginning, midpoint and end of the document and identified the red circle. The answer met the four independent fields and finished with `stop`. The run took 190.969 s, with 187.497 s spent in prefill at 1,307.2 tokens/s and engine decode at 114.8 tokens/s. API monitor TTFT was 188.783 s. DSpark accepted 39 of 51 draft tokens. No CUDA illegal-access or out-of-memory indication was found in the interval checked.

Device-wide sampled peaks were 14,888 MiB and 11,695 MiB. The OS reported peak system use of 38,991.28 MiB during the observed window. The number of samples was 62 at a nominal three-second cadence. CUDA allocations and workload competition can change the memory margin.

The loaded working Windows profile was raised to 262,144 after this pass. This run measures input capacity, exact recall at three positions and GPU Vision in one request. Harness compaction and long-context agent behavior require a separate application test.

## Reproduction

Use the pinned Windows build and model from the lab. For this probe, set `Context = 262144` in a scratch copy of `configs/peer.psd1`, launch `scripts/run-peer.ps1` with `-Port 18126`, and load the model through `POST http://127.0.0.1:18126/load`. Preserve the other Peer settings. Copy `probe.py`, `fixture.json`, `prompt.txt` and `vision-jpeg.txt` to a new directory. Decode the JPEG and run the probe with the Basalt Python environment, including Pillow.

```powershell
[IO.File]::WriteAllBytes((Join-Path $PWD 'vision.jpg'), [Convert]::FromBase64String((Get-Content 'vision-jpeg.txt' -Raw)))
python -B ./probe.py
```

[Verified answer](result.json) · [Request timing](request-metrics.json) · [Memory samples summary](memory-summary.json)
