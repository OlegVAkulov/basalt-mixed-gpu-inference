# v0.1.0 verification

Validation on 2026-12-05 used a fresh source checkout, a fresh Ninja build directory and an isolated Edge profile. These checks complement the historical inference measurements in [Benchmarks](../benchmarks/README.md).

| Check | Result |
| --- | --- |
| Public source replay | GitHub fetch at the full PR #442 commit and application of the first three patches produced tree `5e34906147877dc07afed3be2b61e037570f5d75`. All four patches produced server tree `d5c576aaecdf5133c2587c59b825ded6a3eb3549`. Both equal the original local Git trees. |
| Clean Windows build | CMake and Ninja built Basalt v0.6.2 and `inkling2_prompt_parity` from the replayed server tree. The validation executable SHA‑256 was `6ead8fd5dd4e400fb11e20cfcf777376df5664b615767de55611a4bae303480e`. The benchmark executable is separately identified in [Build Windows](build-windows.md). |
| Kernel coverage | The clean build had 49 SM120, 8 SM120a, 30 SM86 and 30 SM80 CUDA images according to `cuobjdump`. |
| Server tests | 265 tests passed in `serve.tests.test_inkling2_dialect`, `serve.tests.test_monitor` and `serve.tests.test_server` on the replayed source. |
| Model and reference | Full SHA-256 recomputation matched the pinned 17,696,702,353-byte model and 10,203,366,820-byte KLD reference. |
| Benchmark files | The offline verifier matched prompt and final HTML hashes, validated four 1440 × 900 screenshots and recomputed PPL, KLD, Top-1, and short-run timing medians from the exported evidence. |
| Browser | Edge 158.0.4370.45 opened the local staged Space. A separate local render of the same archived Aquarium showed three distinct Canvas states at approximately 0, 7 and 14 seconds with zero external page resources. |
| Public file review | Release and Hugging Face payload scans reported no secrets. The review additionally inspected paths, the screenshot content, Git diff inputs and the artifact allowlists. |

The clean compilation and artifact checks were independent of the working Basalt service. The application benchmark and GPU KLD numbers remain those from the recorded live runs. The clean-build validation compiled, but did not rerun, the CUDA parity executable and the GPU inference workloads. Hosted Dataset/Space verification starts after publication approval.
