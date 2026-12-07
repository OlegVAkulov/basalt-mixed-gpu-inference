# Patched Basalt 0.7.1 on Qwen4 Peer 500K

Pinned Qwen4-35B-A3B NVFP4 pack, RTX 5060 Ti and RTX 3060, int8 KV, Vision, strict MTP spec 8.
One isolated inference slot per arm. A1 and A2 are the working 0.7.0 build. B1 and B2 are patched 0.7.1.
The four published Peer patches applied unchanged on the 0.7.1 tag. The original profiles were preserved during comparison.

| Median | Patched 0.7.0 | Patched 0.7.1 |
| --- | ---: | ---: |
| Cold long prefill, tok/s | 6598.150 | 6600.400 |
| Cold long TTFT, s | 74.995 | 74.972 |
| Cached long follow-up TTFT, s | 0.183 | 0.192 |
| Fixed 512-token decode, tok/s | 166.000 | 164.150 |

| Functional test | Patched 0.7.0 | Patched 0.7.1 |
| --- | ---: | ---: |
| Automatic tool selection and exact ID | 2/2 | 2/2 |
| Exact result after a tool call | 2/2 | 2/2 |
| Image input and colors | 2/2 | 2/2 |
| Cold near-window recall | 2/2 | 2/2 |
| Exact code after warm prefix reuse | 2/2 | 2/2 |
| Forced tool and exact string argument with a union schema | 0/2 | 0/2 |

Sampled peaks and per-arm placements are in [measurements.json](measurements.json). VRAM is total device use and RAM is system-wide. Available GPU memory changed the automatic peer cache size between arms.

The working 0.7.0 Peer remains the active installation. The tested 0.7.1 binary is retained as a separate candidate.

The forced tool selected an object in all four trials where the prompt requested a string. One 0.7.1 trial also shortened the value to the bare code. The comparison does not locate the cause of this variation.
The 512-token answer and the 64-token top-five log probability export matched byte for byte across all arms. The cold recall codes, key phrase, cached final code, image colors and automatic tool result passed each time. The archive rule was paraphrased, so its verbatim field check failed.
A transient RAM guard warning occurred during B1 and the request completed. The host workload and automatic Peer placement varied. The sampled difference in system RAM is therefore observational.
All four arms completed. Cold prefill was effectively unchanged, with 1.1% lower median fixed decode on the candidate. Tool argument fidelity and the lack of a measured benefit led to deferring activation.

Two repeats per build, fixed synthetic API fixtures and identical weights. The test did not cover prolonged Harness activity, video, or the newer weight pack.

See [protocol.json](protocol.json) for the exact inputs, build and launch configuration.
