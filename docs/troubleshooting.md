# Troubleshooting

| Symptom | Check |
| --- | --- |
| No CUDA kernel image on the RTX 3060 | Inspect `cuobjdump --list-elf bin/basalt.exe`. Rebuild from the prepared source with `PEER_AMPERE=ON`. The primary architecture stays 120. |
| Wrong device or CUDA error after a device switch | Confirm `CUDA_VISIBLE_DEVICES` puts the primary before the Ampere expert tier. If the error surfaces on synchronization, locate the earlier asynchronous operation. Run the sparse parity check and confirm that all rebuild targets use the patched headers. |
| Working build seems to retain an earlier stride | Use a new CMake/Ninja build directory. Localized `/showIncludes` output caused Ninja to miss a dependency in an incremental build. The release script requests English when that MSVC language pack is installed. The validated build used a clean tree even with localized include diagnostics. |
| Dashboard says 100% VRAM hits and 0% peer PCIe | Inspect the Inkling-specific expert placement and routing counters. Host-staged Peer can still count as a VRAM hit. |
| Answer loops or ignores a short instruction with a large service context | Compare the exact input, tool list, sampling and message order. Run the three-window KLD gate before changing the prompt. Inspect tokenizer and dialect handling, then compare DSpark on and off at a fixed seed. |
| Tool call appeared in plain text | Check whether the name was declared and whether the caller consumed structured tool fields and sent the matching `tool_call_id`. An interrupted JSON tool call can fail to execute even when the response ends cleanly at the token cap. |
| Output stops long before 131,072 tokens | Check `finish_reason`, actual tokenized prompt, external client reservation and request `max_tokens`. See the optional header in [Architecture](architecture.md). |
| Server fails to load CUDA DLLs or Python | Pass the same CUDA root to build and launch, install upstream Python dependencies in a dedicated venv and keep the executable under the source tree's `bin`. |
| GPU/PCIe topology differs from the measurement | Confirm live topology with `nvidia-smi topo -m` and `nvidia-smi topo -p2p r` / `-p2p w`. Inspect the link under load. |
