# Qwen Launcher 1.2.0 acceptance on the exclusive Peer profile

The installed shortcut targets the separate Launcher 1.2.0 build. Its backup targets the earlier binary. An independent off-screen smoke run confirmed Ready, Basalt 0.7.1, the **Update Basalt** button and the link-copy fallback. The local test report contains **55/55** passing scenarios. The NVFP4 pack and the 500K exclusive Peer endpoint were preserved.

The last 100 retained Basalt requests all returned HTTP 200. This is a bounded monitor window, with a maximum input of 399,695 tokens, 98.10% cached input, median decode 100.50 tok/s and median TTFT 0.381 s. A post-run point sample showed 11,034 MiB available system RAM.

The real automatic engine upgrade remains open. The Harness report records build preflight and guard refusals for compare and switch with a loaded model. It records a blocked CMake compiler check before CUDA compilation finished. No end-to-end live upgrade is claimed.

The original Launcher prototype remains available in the repository. This record includes the 1.2.0 executable and adapter digests; machine-specific scenario files and local configuration stay with the Windows setup.

[Acceptance evidence](launcher-checks.json) · [Request timings](requests.json) · [Protocol](protocol.json).
