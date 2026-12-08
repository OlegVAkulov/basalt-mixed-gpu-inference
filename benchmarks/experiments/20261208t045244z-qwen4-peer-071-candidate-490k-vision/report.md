# Basalt 0.7.1 candidate · 490K, prefix reuse and Vision

December 8, 2026 · **PASSED**. Qwen4-35B-A3B NVFP4 on RTX 5060 Ti 16 GB + RTX 3060 12 GB. Candidate binary SHA-256 `f654e0d6ad45723c849b3261718c870b9c0ec829d9d9c587f61ca7488df89397`, source `8c1d1184ec944a720172029f68955ca47c533b07`. The previous 0.7.1 installation has a different binary hash.

| Request | Input tokens | Reused | Output | TTFT (s) | Wall (s) | Result |
| --- | ---: | ---: | ---: | ---: | ---: | --- |
| Cold 490K | 490,015 | 0 | 60 | 80.954 | 81.594 | PASS |
| Warm continuation | 490,104 | 490,074 | 11 | 0.216 | 0.391 | PASS |
| Vision 768×768 | 634 | 0 | 13 | 1.228 | 1.344 | PASS |

Cold prefill was 6120.200 tok/s. Exact JSON fields matched 3/3. Text recall uses the published fixture and checks both codes and the rule phrase. The warm request replays the answer in the same pinned session. Vision uses a separately decoded [768×768 PNG](vision-768.png) with a green background, red square and yellow circle. The Windows candidate quotes paths both when encoding the image and when sending the resulting embedding to the model. Both operations ran with paths containing whitespace. All three colors matched.

No watchdog event was recorded in the isolated candidate logs. Peak sampled device use was 14,914 MiB on the RTX 5060 Ti and 11,847 MiB on the RTX 3060. Minimum sampled available system RAM was 17,661 MiB. Device measurements include background use.

The run used an isolated loopback listener and USERPROFILE. The working listener, binary and profiles were left as found. This session covers one candidate and three API requests. It does not measure a paired speed comparison, tool calling, prolonged Harness sessions or the cause of the earlier watchdog.

[Protocol](protocol.json) · [Measurements](measurements.json)
