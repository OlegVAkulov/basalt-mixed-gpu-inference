# Launcher update prototype and live Qwen Peer continuation

After the owner resumed a previously interrupted Launcher task, the patched Basalt 0.7.1 Peer endpoint served the original Harness session with exclusive placement, 500K context, KV int8, Vision and strict MTP spec 8.

All **16 recorded chat completions returned HTTP 200**. The first request read 252,799 tokens cold and reached its first token in 34.154 s. Later requests reused 99.91% of their combined input tokens and had a median TTFT of 0.291 s. Median decode was 104.75 tok/s. The largest request contained 267,823 input tokens.
The final health sample showed 16,722 MiB of available system RAM. This is a point sample.

An independent off-screen smoke run of the separate Launcher test binary showed Ready, identified Basalt 0.7.1 and built the update window with its toggle and rollback button. Auto-update defaulted to off. The portable source snapshot passed **45/45** local scenarios, including the rollback and restart fixtures.

The first clean-copy test surfaced an unquoted path in the detached PowerShell stub. The published test fixture quotes that path. Two synthetic fixture paths were also normalized for portability. The installed Launcher and the Harness profile were preserved during publication.

The full automatic upgrade against the working Basalt instance remains an integration test. Supplying trusted build, comparison and switch scenarios is required. Candidate manifests for the current host must carry its exclusive Peer flags explicitly.

[Launcher source and build instructions](https://github.com/OlegVAkulov/basalt-mixed-gpu-inference/tree/8d115a46cec166d0bbe6adc0f834817678f64002/launcher) · [Smoke and test evidence](launcher-checks.json) · [Request timings](requests.json) · [Protocol](protocol.json).
