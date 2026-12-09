# Qwen4 Unbound v1.1 on Basalt 0.7.2 Peer

On December 9, 2026, two turns completed in an existing DeepSeek Harness session on Windows. The station used an RTX 5060 Ti 16 GiB and RTX 3060 12 GiB. Basalt 0.7.2 used Peer, a 500,000-token window, int8 KV, one slot, strict native MTP spec 8, and a main expert cache of 4,600. Vision was enabled and these turns used text requests.

The standard pack was unloaded before switching. The first attempted use of the old profile triggered the old process while Unbound still occupied the GPUs on a separate port. Basalt returned HTTP 503 for insufficient VRAM for its expert cache. The trial then moved Unbound to the standard loopback port 18131, keeping the existing model alias. The former port was stopped. The listener command line and engine log identified the Unbound pack, whose complete SHA-256 matched the upstream file.

| Metric | Observation |
| --- | ---: |
| Completed Harness turns | 2 |
| Inference requests | 8 HTTP 200, 0 HTTP 503 after the switch |
| Largest prompt | 253,632 tokens |
| First request, cold prefill | 232,794 tokens in 29.05 s |
| First request, decode | 8,535 tokens at 113.1 tok/s |
| Weighted decode, first and second turns | 110.9 and 122.7 tok/s |
| Weighted decode, both turns | 117.1 tok/s |
| RTX 5060 Ti, sampled VRAM peak | 14.49 GiB |
| RTX 3060, sampled VRAM peak | 11.50 GiB |

The earlier stock Qwen4 turn in the same chat averaged 115.6 tok/s over 11 requests at approximately 206K–232K input tokens. The Unbound requests used approximately 233K–254K and different prompts. The step rates on Unbound ranged from 91.2 to 150.3 tok/s. Weighted decode divides generated tokens by total decode time, excluding input processing and tool execution. GPU sampling started during the first decode, after the cold prefill. These observations do not establish an A/B speed or quality difference. Vision ingestion and summary compaction were outside this live test.

Use the [existing Windows Basalt release](https://github.com/OlegVAkulov/basalt-mixed-gpu-inference/releases/tag/v0.7.2-peer.1) and the launch flags in the [build instructions](../20261209t132717z-qwen4-basalt-072-peer-500k/build.md), with the compact IQ4_NL PLE [Unbound NVFP4 pack](https://huggingface.co/nokeepai/Qwen4-35B-A3B-Unbound-Basalt/blob/13105dfd922d4d464ba9c4e8140e3a3de2d8453e/Qwen4-35B-A3B-Unbound-NVFP4.basalt). Keep the normal alias when switching an existing client. Only run one of the two packs on this GPU pair at a time. The project publishes measurements and the pinned upstream reference. The chat contents, raw traces and model files stay out of the report.

[Measurements](measurements.json) · [Experiment record](record.json)
