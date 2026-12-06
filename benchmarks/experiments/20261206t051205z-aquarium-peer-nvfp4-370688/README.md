# Aquarium on the 370,688-token working Harness profile

The operator sent the [exact Aquarium prompt](prompt.md) from a fresh Desktop workspace. The route used the working early-compaction profile with Inkling 2 Mini NVFP4 on the verified Basalt Peer runtime, FP8 KV, DSpark 16, dynamic Vision and one slot. The task completed in one user turn in 1151.692 seconds. The earlier [Aquarium benchmark](../../aquarium/) remains a separate run with 131,072 tokens and a different client output-cap policy.

## Tool execution and latency

Harness recorded 49 steps, 57 calls and matching results, and 50 completed API requests. The first `read` delivered the original prompt text. One reference page returned HTTP 403; other searches and image requests continued. The trace contained eight `check_html` calls and nine reads of rendered images. It contained zero exactly repeated tool-name-and-argument pairs and zero tool-result errors. The model wrote the HTML twice and continued making edits and checking renders. [Detailed verification](verification.json)

The first HTML write followed a generation of 41,018 tokens, beyond the original 32,768-token interruption. Its request counted 43,920 input tokens and reused 43,190. It spent 0.756 seconds in engine prefill and 375.963 seconds in decode. Across all requests 5,045,418 of 5,148,707 input tokens were cached (weighted by input counts). Peak input was 150,741, below the working compaction threshold of 222,412. The session recorded no compaction. These observations isolate which time the request spent decoding; the one-turn completion occurred under the complete working configuration. [Per-request timings](request-metrics.json)

## Final artifact

The [actual HTML](aquarium.html) matched two successful in-session render reports by SHA-256. Independent Edge replay loaded the exact bytes offline at 1440 × 900 and 390 × 844 and captured frames near 0, 7 and 14 seconds. The animation changed across frames, there was no horizontal overflow, and the checker recorded no JavaScript or blocked-resource errors. Its strict full-window canvas check flagged the framed composition at both sizes. On mobile the canvas occupied about 374 × 187 CSS pixels inside the 390 × 844 viewport. The frame preserves the whole aquarium; the surrounding space makes the fish small in portrait. [Desktop frame](viewport-1440x900-7s.png) · [Mobile frame](viewport-390x844-7s.png) · [Independent report](report.json)

The lateral highlights and fin rays make the fish silhouettes legible. The hard-edged light bands and simplified plants and stones still give the scene an illustrative appearance. Visual assessment is qualitative. The archive marks the result partial because the additional strict full-window check flagged layout. The turn and functional animation checks completed.

## Sampling coverage

GPU and memory sampling started after the first steps and covered the remainder of the run. The GPU counters report device usage, and the system counter reports sampled RAM across the machine. The earlier run serves as historical context for the 32,768-token interruption; the runs are separate generations with different settings, so their times alone do not measure a context-window effect.
