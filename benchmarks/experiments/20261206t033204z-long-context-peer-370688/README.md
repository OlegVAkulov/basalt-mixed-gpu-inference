# Long-context Peer recall at 370,688 tokens

Inkling 2 Mini NVFP4 processed 368,714 input tokens in one uncached localhost Chat Completions request, including a JPEG. The configuration was RTX 5060 Ti 16 GB + RTX 3060 12 GB in Peer mode, FP8 KV, DSpark 16, dynamic GPU Vision and one slot. Basalt reported a 7,478 MiB KV pool. Initial placement was 533 experts on the main GPU, 2,152 on the peer and 387 on CPU, before elastic copies.

The model returned the three exact audit codes and the correct red color. The API returned HTTP 200 and `stop`. Total client time was 353.703 s, with 349.350 s of prefill at 1,055.4 tokens/s, API monitor TTFT of 350.765 s and engine decode of 83.3 tokens/s. DSpark accepted 38 of 46 draft tokens. The inspected engine log interval had no CUDA illegal-access, out-of-memory or GPU-engine failure lines.

Peak observed device-wide VRAM was 14,900 MiB on the 5060 Ti and 11,876 MiB on the 3060. Peak system RAM use was 42,965.88 MiB across 115 samples at a nominal three-second interval. The load sweep passed 370,688 and refused 371,712 at a pinned-host allocation on the 1,024-token grid. That bracket reflects the measured Windows and driver memory state. This request tests exact recall, capacity and image interpretation. Harness compaction and general agent reliability at this depth require application-level tests.

## Reproduction

Use the pinned Windows build and model. Set `Context = 370688` in a scratch copy of `configs/peer.psd1`, launch `scripts/run-peer.ps1` with `-Port 18126`, and load through `POST http://127.0.0.1:18126/load`. Preserve the other Peer settings. Copy `probe.py`, `fixture.json`, `prompt.txt` and `vision-jpeg.txt` to a new directory. Decode the JPEG and run the probe with the Basalt Python environment, including Pillow.

```powershell
[IO.File]::WriteAllBytes((Join-Path $PWD 'vision.jpg'), [Convert]::FromBase64String((Get-Content 'vision-jpeg.txt' -Raw)))
python -B ./probe.py --context 370688
```

[Startup sweep](../20261206t032447z-peer-context-load-boundary/) · [Verified answer](result.json) · [Request timing](request-metrics.json) · [Memory summary](memory-summary.json)
