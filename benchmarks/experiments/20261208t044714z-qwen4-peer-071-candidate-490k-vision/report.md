# Basalt 0.7.1 candidate · 490K, prefix reuse and Vision

December 8, 2026 · **PARTIAL**. Qwen4-35B-A3B NVFP4 on RTX 5060 Ti 16 GB + RTX 3060 12 GB. Candidate binary SHA-256 `a1e984cb7e4bc6ea20cb5f09e908e79bdb35af3a6cd2d90dcdd08bff8fdfb16d`, source `4442c2110b31d28b4889e4f824318b639ce30f32`. The previous 0.7.1 installation has a different binary hash.

| Request | Input tokens | Reused | Output | TTFT (s) | Wall (s) | Result |
| --- | ---: | ---: | ---: | ---: | ---: | --- |
| Cold 490K | 490,015 | 0 | 60 | 83.973 | 84.563 | PASS |
| Warm continuation | 490,104 | 490,074 | 11 | 0.204 | 0.406 | PASS |
| Vision 768×768 | — | — | — | — | 0.297 | FAIL |

Cold prefill was 5895.300 tok/s. Exact JSON fields matched 3/3. Text recall uses the published fixture and checks both codes and the rule phrase. The warm request replays the answer in the same pinned session. Vision uses a separately decoded [768×768 PNG](vision-768.png) with a green background, red square and yellow circle. The encoder read the PNG after the ENC path fix. The following image-generation command still split the embedding path at a space. Its remainder was parsed as a token ID, resulting in HTTP 400.

No watchdog event was recorded in the isolated candidate logs. Peak sampled device use was 14,918 MiB on the RTX 5060 Ti and 11,530 MiB on the RTX 3060. Minimum sampled available system RAM was 18,537 MiB. Device measurements include background use.

The run used an isolated loopback listener and USERPROFILE. The working listener, binary and profiles were left as found. This session covers one candidate and three API requests. It does not measure a paired speed comparison, tool calling, prolonged Harness sessions or the cause of the earlier watchdog.

[Protocol](protocol.json) · [Measurements](measurements.json)
