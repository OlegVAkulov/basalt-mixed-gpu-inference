# Basalt 0.7.1 candidate · 490K, prefix reuse and Vision

December 8, 2026 · **PARTIAL**. Qwen4-35B-A3B NVFP4 on RTX 5060 Ti 16 GB + RTX 3060 12 GB. Candidate binary SHA-256 `3b0520e02708415b5deabefe77cfa631ed5ddf095d2c01a019426f5f81555bbb`, source `c52a2e0dceb880f253afda933092351ff69b75ad`. The previous 0.7.1 installation has a different binary hash.

| Request | Input tokens | Reused | Output | TTFT (s) | Wall (s) | Result |
| --- | ---: | ---: | ---: | ---: | ---: | --- |
| Cold 490K | 490,015 | 0 | 60 | 81.334 | 81.938 | PASS |
| Warm continuation | 490,104 | 490,074 | 11 | 0.197 | 0.359 | PASS |
| Vision 768×768 | — | — | — | — | 0.015 | FAIL |

Cold prefill was 6093.800 tok/s. Exact JSON fields matched 3/3. Text recall uses the published fixture and checks both codes and the rule phrase. The warm request replays the answer in the same pinned session. Vision uses a separately decoded [768×768 PNG](vision-768.png) with a green background, red square and yellow circle. The Vision request returned HTTP 400. The encoder's whitespace-delimited path was split before it could read the image. The PNG passed a local decode check. The test process was given a whitespace-free working and temporary directory. Vision still received a path containing whitespace.

No watchdog event was recorded in the isolated candidate logs. Peak sampled device use was 14,916 MiB on the RTX 5060 Ti and 11,794 MiB on the RTX 3060. Minimum sampled available system RAM was 18,653 MiB. Device measurements include background use.

The run used an isolated loopback listener and USERPROFILE. The working listener, binary and profiles were left as found. This session covers one candidate and three API requests. It does not measure a paired speed comparison, tool calling, prolonged Harness sessions or the cause of the earlier watchdog.

[Protocol](protocol.json) · [Measurements](measurements.json)
