# Windows x64 build and replay

Use the [release archive](https://github.com/OlegVAkulov/basalt-mixed-gpu-inference/releases/tag/v0.7.2-peer.1) or build the source. Open an x64 Visual Studio developer terminal with MSVC, Ninja, CMake and the CUDA 13.2 toolkit available. Use a short working path for the CUDA build.

~~~powershell
git clone https://github.com/jesdga95/basalt.git basalt-072
git clone https://github.com/OlegVAkulov/basalt-mixed-gpu-inference.git mixed-gpu-lab
Set-Location basalt-072
git checkout --detach c696074aa19b348df8efcdf2ce5da31f3a61293e
Get-ChildItem ../mixed-gpu-lab/patches/qwen4-peer-072/*.patch |
    Sort-Object Name |
    ForEach-Object {
        git apply --index $_.FullName
        if ($LASTEXITCODE) { throw "Patch apply failed" }
    }
git write-tree
cmake -S . -B build-qwen4 -G Ninja -DCMAKE_BUILD_TYPE=Release -DBASALT_MODELS=qwen4exp -DPEER_AMPERE=ON -DPEER_ADA=OFF -DBUILD_TESTING=ON
cmake --build build-qwen4 --target basalt basalt-vision gpu_select_test
ctest --test-dir build-qwen4 -R '^gpu_select_test$' --output-on-failure
~~~

The patched Git tree is `d7d639a1692741adef4770f3e0eeef6e2b52655a`. With an already initialized x64 MSVC environment, NVCC can use `NVCC_PREPEND_FLAGS=--use-local-env` to skip repeated toolchain initialization. Use Python 3.12 with the runtime's `requirements.txt`. Make the matching CUDA runtime and cuBLAS DLLs available on PATH and keep `basalt-vision.exe` next to `basalt.exe`.

~~~powershell
hf download jesdga/Qwen4-35B-A3B-Basalt Qwen4-35B-A3B-NVFP4.basalt --revision 9d50f2fabe6d78389e9ad26c013ac9d2bb45edd0 --local-dir models
Get-FileHash models/Qwen4-35B-A3B-NVFP4.basalt -Algorithm SHA256
~~~

The expected pack SHA-256 is `09bc931b1a7b8e2544fcc2b9d8c567f72e778fd4b4cbad0d7c21f7a74e3d07c0`. Set `CUDA_VISIBLE_DEVICES` to the UUIDs from `nvidia-smi -L`, with the RTX 5060 Ti first and the RTX 3060 second.

~~~powershell
bin/basalt.exe serve models/Qwen4-35B-A3B-NVFP4.basalt --host 127.0.0.1 --port 18131 --gpu 0,1 --gpu-mode peer --max-context 500000 --max-running 1 --kv int8 --vision dynamic --drafter mtp --spec 8 --suffix-draft 0 --expert-cache 4600 --resident-experts --peer-exclusive --peer-reserve-mib 600 --vram-reserve-mib 1024 --ram-reserve-mib 4096 --ple-io direct --fit-max-tokens
~~~

## Replay the recall check

1. In a Harness chat with a long existing history, paste the [synthetic archive](long-recall-200k.txt) as a text message. Leave room for the archive and the reply inside the model window.
2. Check the trace for `compaction/start`, `compaction/summary` and `compaction/end`. Confirm the summary shadows the original archive message. A `compaction/prune` event records dropped history blocks.
3. Once the summary is in use, ask for one JSON object with `release_code`, `north_rule` as a short value, and `last_check`. Compare case-sensitive values with the [fixture reference](expected.json). Keep the reference on the evaluator's side.

[Run report](report.md)

The downloadable build makes five CUDA diagnostic source labels repository-relative. The runtime code section and Vision encoder binary match the tested build. See the [release verification record](packaging-verification.json) for the respective hashes and the unpacked executable checks.
