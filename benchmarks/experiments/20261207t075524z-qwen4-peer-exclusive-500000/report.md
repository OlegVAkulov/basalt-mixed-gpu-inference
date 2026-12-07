# Qwen4 Peer 500K with exclusive RTX 3060 expert placement

Patched Basalt 0.7.1, RTX 5060 Ti + RTX 3060, pinned original NVFP4 pack, 500,000 context, KV int8, Vision and strict MTP spec 8.

| Observation | Ordinary Peer | Exclusive Peer |
| --- | ---: | ---: |
| Pinned host expert memory | 17.55 GiB | 8.39 GiB |
| Peak sampled whole-system RAM | 48267 MiB | 33672 MiB |
| Short 512-token decode | 156.5 tok/s | 161.8 tok/s |
| Cold 490,015-token request | RAM guard | 77.506 s to first token |
| Cached follow-up | Unavailable | 0.194 s TTFT, 490,087 cached tokens |

A Harness retry began loading the working server during the ordinary control. Its peak system RAM includes that overlap. The engine's pinned expert allocation is recorded separately. The exclusive trial ran after stopping the working listener.

The exclusive cold prefill was 6,354.5 tok/s. The earlier completed ordinary 0.7.1 controls had a median of 6,600.4 tok/s. This compares different runs with changing background load.

Ordinary tool selection, the tool result, Vision and long recall passed in the exclusive run.
The union-schema argument test is reported separately. Both engine releases already showed limited adherence to the exact string instruction in the earlier ABBA test.

Installed the verified candidate on the original Harness endpoint by owner request.

The raw engine logs remain local. See [measurements.json](measurements.json) and [protocol.json](protocol.json).
