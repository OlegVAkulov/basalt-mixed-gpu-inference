# Car at sunset · 20261205t070022z-car-peer-nvfp4

The user started the run at 10:00:22 Moscow time on 2026-12-05. Harness reported `completed` at 10:09:42, after 560.029 seconds in one turn. The first HTML write occurred after 302.022 seconds. The turn used 18 agent steps, 27 tool calls and 19 Basalt API requests including the automatic title. The longest response produced 29,257 tokens at 104.5 tok/s. Its calculated output budget was 115,366 tokens. It stopped before the previous 32,768-token cap, so this run does not exercise a response beyond that boundary.

| Observation | Result |
| --- | --- |
| Median request prefill, decode and client TTFT | 1,286.5 tok/s, 131.6 tok/s and 1.014 s |
| Prompt, cached prompt and output tokens summed over API requests | 974,270, 913,459 and 41,826 |
| Maximum prompt in one request | 69,824 tokens |
| Sampled peak VRAM | 14,958 MiB on the RTX 5060 Ti and 10,492 MiB on the RTX 3060 |
| Sampled engine resident RAM and system RAM used | 530.50 MiB and 32,908.37 MiB |
| Host sampling coverage | 149 observations, nominal interval 3 s, from 10:02:04 to 10:09:39 Moscow time |

Performance medians pool requests with different cache hits and lengths. VRAM and system RAM samples are device-wide. The first 102 seconds are outside the continuous memory trace. The experiment record includes the process-lifetime peak working set and sampled private commit separately.

[Original prompt](prompt.txt) · [Final car.html](car.html) · [Structured record](record.json) · [API request counters](requests.json) · [Engine timings](engine-timings.json) · [Memory samples](memory-samples.tsv)

## Checks and limitations

- [Final Edge timeline](timeline-report.json) passed at 1440 × 900 and 390 × 844 at 0, 10 and 25 seconds. [Final Edge resize report](resize-report.json) passed at both target dimensions and after resize. All reports use the final HTML SHA‑256.
- An [independent Edge replay](edge-offline-replay.json) ran offline for 35 seconds on desktop, then continued after resizing to 390 × 844. It recorded zero attempted page HTTP requests and zero uncaught JavaScript errors.
- The [desktop frame](timeline-viewport-1440x900-0s.png) and [mobile frame](timeline-viewport-390x844-25s.png) show the complete car and a clear side profile. The scene uses repeated triangular trees, simple cloud shapes and stylized vehicle lighting. The portrait view leaves a large sky area. Exact wheel speed and seam continuity were not quantified.
- Harness rejected one browser-check request that started at 2 seconds. It retried with valid timestamps and passed. Six Edge checks completed in the original session. All 19 API requests stopped normally without a recorded CUDA error.
