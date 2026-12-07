# Live Harness compaction on Qwen4 exclusive Peer 500K

On 2026-12-07, in an existing Launcher coding session, Harness recorded `compaction/start`, `compaction/summary` and `compaction/end` within turn 5. The configured threshold was 80% of 500,000 tokens, with a 4,096-token headroom and 16,384-token summary budget. The preceding request used 399,456 input tokens and generated 2,465.

| Observation | Result |
| --- | ---: |
| Compaction time | 123.166 s |
| History shadowed | 268,032 tokens across 428 items |
| Summary request | 312,450 input, including 11,198 cached |
| Tokens generated for summary request | 8,413 of 16,384 |
| First resumed request | 106,139 input, TTFT 17.05 s |
| Following request | 106,895 cached of 106,998 input, TTFT 0.44 s |
| Resumed HTTP requests before turn end | 11 of 11 HTTP 200 |
| Further tool calls in the same turn | 13 |

The first resumed request was 73.43% smaller than the preceding ordinary request. The summary generation ended with stop and the same turn reached `turn/end` after another 11 steps. The test verifies compaction and continued task execution. A separate exact-recall fixture would be needed to quantify what was retained.

[Protocol](protocol.json) · [Measurements](measurements.json).
