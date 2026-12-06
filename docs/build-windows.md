# Build and run on Windows

Use x64 PowerShell, Git, Python 3.12, VS 2022 Build Tools with Desktop development with C++ and CMake/Ninja, and CUDA Toolkit 13.2.51. Put the new source, build and toolkit paths on ASCII paths. Run commands from the release checkout and change the example paths to unused local directories.

## Source and build

```powershell
$src = 'C:/basalt-lab/basalt'
$build = 'C:/basalt-lab/build'
$cuda = 'C:/cuda-13.2'
./scripts/prepare-source.ps1 -Source $src
./scripts/build-windows.ps1 -Source $src -Build $build -CudaToolkit $cuda -WithParity
py -3.12 -m venv 'C:/basalt-lab/venv'
$python = 'C:/basalt-lab/venv/Scripts/python.exe'
& $python -m pip install -r "$src/requirements.txt"
```

[The patch series](../patches/README.md) reconstructs the working server source. Use `-Profile Aquarium` to get the exact pre-HTTP-change source used during the original application run. Keep the executable in `$src/bin` so it can find the Python server and Basalt data. The build hashes its output. Path and toolchain differences can change the binary hash.

Use `-Profile PeerSingleSlot` to replay the later HTTP recovery and one-slot admission changes on the same GPU source. Use `-Profile PeerShortPrefill` to include the tested Windows SM86 short-prefill change. The build recipe selects the launch context separately from source replay.

The measured binary was built at `483000eaea7bbf30ed1da5b19725ec4847559ef9` and its SHA-256 is `f7e658e99cb5bfa3a2f2f7395fb02e532efc0e1364e5905edecec643b849ae8c`. The later HTTP source was `912e809c26f72b4475a8d75c817196c696dbbe05` with that same GPU binary. NVIDIA libraries are obtained from the toolkit. The earlier measured process reported runtime API 13.5 while the compiler was 13.2.51. The scripts use the runtime DLLs from the CUDA path provided on the command line.

## Pinned inputs

| File | Revision, bytes and SHA-256 |
| --- | --- |
| [Inkling-2-Mini-NVFP4.basalt](https://huggingface.co/nathaninline/Inkling-2-Mini-NVFP4-Basalt/blob/362d4b0db92b8f934cf0d0e317f4cb2180c035f2/Inkling-2-Mini-NVFP4.basalt) | `362d4b0db92b8f934cf0d0e317f4cb2180c035f2`, 17,696,702,353 bytes, `45ca652a59141c7a3651bf3b91eba7f99870ac316fe995cc3cfee579efea4c8b` |
| [inkling2-bf16-base.kld](https://huggingface.co/datasets/jesdga/basalt-kld-bases/blob/50798d4037e351269c35ef0bd4677ecfd7080b63/inkling2-bf16-base.kld) | `50798d4037e351269c35ef0bd4677ecfd7080b63`, 10,203,366,820 bytes, `918fc09a7ded81db1a8b72fe10fb58722eb4ca80bae3bc8127f4900caa06635c` |

```powershell
hf download nathaninline/Inkling-2-Mini-NVFP4-Basalt Inkling-2-Mini-NVFP4.basalt --revision 362d4b0db92b8f934cf0d0e317f4cb2180c035f2 --local-dir C:/basalt-lab/inputs
hf download jesdga/basalt-kld-bases inkling2-bf16-base.kld --type dataset --revision 50798d4037e351269c35ef0bd4677ecfd7080b63 --local-dir C:/basalt-lab/inputs
$model = 'C:/basalt-lab/inputs/Inkling-2-Mini-NVFP4.basalt'
$ref = 'C:/basalt-lab/inputs/inkling2-bf16-base.kld'
```

## Serve, inspect and test

```powershell
./scripts/run-peer.ps1 -Source $src -Model $model -CudaToolkit $cuda -Python $python
```

In another shell, check `http://127.0.0.1:18096/v1/models` and `/health`. The launcher keeps the server in the foreground. Stop it and free both GPUs before running the standalone KLD process.

For the current 370,688-token lab profile, prepare the checkout with `-Profile PeerShortPrefill` before building. Run `./scripts/run-peer.ps1 -Profile Working370688 -Source $src -Model $model -CudaToolkit $cuda -Python $python`. The profile uses port 18097, FP8 KV, DSpark 16, dynamic GPU Vision and one slot. See the [working profile manifest](../configs/inkling-peer-370688.json) for the measured binary SHA-256, runtime settings and validation scope.

```powershell
./scripts/quality.ps1 -Source $src -Model $model -Reference $ref -Out C:/basalt-lab/gate -CudaToolkit $cuda -Python $python
```

Use `-Windows 3` for triage. The reference result uses 100 windows. [Aquarium](../benchmarks/aquarium/README.md) describes the separate interactive application workload.
