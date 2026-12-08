# Inkling 2 Mini on recent Basalt main

Windows, GeForce RTX 5060 Ti 16 GiB and RTX 3060 12 GiB. Basalt Release builds used MSVC 19.44 and CUDA 13.2.51.
All three builds use the same [upstream main snapshot](https://github.com/jesdga95/basalt/commit/da5506e6df791a3f298d0eac0ac9210e6ca9af1b).

| Arm | Source | GPU setup |
|---|---|---|
| A | Clean main | RTX 5060 Ti |
| B | Adapted [PR #442](https://github.com/jesdga95/basalt/pull/442) and [shared Inkling SM86 bring-up](../patches/inkling-sm86-da5506e6/01-ampere-peer-inkling.patch) | RTX 5060 Ti + RTX 3060 Peer |
| C | B plus [block stride and sparse MMQ bounds fixes](../patches/inkling-sm86-da5506e6/02-inkling-peer-correctness.patch) | RTX 5060 Ti + RTX 3060 Peer |

Inkling 2 Mini NVFP4 used the same weight SHA-256 in every arm. Context 131,072, FP8 KV, spec 0, disk conversation cache disabled, seed 28037. The upstream Inkling benchmark fixtures ran sequentially, two repetitions per arm. The longest fixture contained 110,568 actual input tokens.

The follow-up [tests A and C with DSpark spec 8](inkling-sm86-dspark8.md) on the same fixtures, with a matching cap of 1,750 primary experts.

## Auto-placement run

- [A](../benchmarks/experiments/20261208t153856z-inkling-sm86-auto-a/record.json). Both benchmark repetitions completed. Weighted decode 77.9 tok/s.
- [B](../benchmarks/experiments/20261208t154545z-inkling-sm86-auto-b/record.json). Load refused before READY. The 131,072-token KV pool needed 2,152 MiB on the primary GPU, with 1,481 MiB available.
- [C](../benchmarks/experiments/20261208t154552z-inkling-sm86-auto-c/record.json). Load refused before READY. The 131,072-token KV pool needed 2,152 MiB on the primary GPU, with 1,389 MiB available.

## Fixed 2,000-expert run

| Arm | Completed requests | Weighted decode, tok/s | 110,568-token prefill, tok/s | Mean TTFT at 110,568 | Peak 5060 Ti MiB | Peak 3060 MiB | Min. available RAM MiB |
|---|---:|---:|---:|---:|---:|---:|---:|
| [A](../benchmarks/experiments/20261208t160426z-inkling-sm86-cache2000-a/record.json) | 12/12 | 63.3 | 2,370.8 | 46.69 | 13,460 | 4,634 | 13,558 |
| [B](../benchmarks/experiments/20261208t154709z-inkling-sm86-cache2000-b/record.json) | 12/12 | 63.6 | 1,901.9 | 58.25 | 13,460 | 10,125 | 14,090 |
| [C](../benchmarks/experiments/20261208t155554z-inkling-sm86-cache2000-c/record.json) | 12/12 | 64.8 | 1,949.4 | 56.89 | 13,460 | 10,202 | 14,003 |

**B**. Both benchmark repetitions completed. Weighted decode 63.6 tok/s.
The engine placed 2,000 experts on RTX 5060 Ti and 1,072 on RTX 3060 at load.

**C**. Both benchmark repetitions completed. Weighted decode 64.8 tok/s.
The engine placed 2,000 experts on RTX 5060 Ti and 1,072 on RTX 3060 at load.

**A**. Both benchmark repetitions completed. Weighted decode 63.3 tok/s.
The engine placed 2,000 experts on RTX 5060 Ti and 0 on RTX 3060 at load.

C decoded 2.4% faster than A under the same cap and delivered 17.8% lower engine prefill throughput on the longest input. C decoded 1.9% faster than B. With auto placement, A reached 77.9 tok/s and both Peer arms stopped at load. The auto-placement result is a separate configuration.

The 2,000-expert retry was run in B→C→A order. The launcher sampled whole-device memory and available system RAM approximately every three seconds. Display applications occupied part of RTX 3060 VRAM. Windows file cache was left in its normal state. Two repetitions describe this run.

C's separate synthetic test passed on each GPU. The sum of two sparse MMQ shares agreed with dense MMQ at maximum absolute difference 3.815e-6 and maximum relative difference 7.008e-8. The live speed fixtures measure timing, completion and placement. Semantic quality and Vision require separate checks.

Apply patch 01 to the pinned upstream tree to obtain B. Apply patch 02 on top for C. Build with -DBASALT_MODELS=inkling2 and Release for all arms, and -DPEER_AMPERE=ON -DPEER_ADA=OFF for B and C. Use the upstream Inkling fixtures and the options below, with --gpu 0 for A or --gpu 0,1 --gpu-mode peer for B and C.

~~~text
basalt-bench --model Inkling-2-Mini-NVFP4.basalt --fixtures data/bench/inkling2 -p 16384,65536,114688 -t conv,struct,prose -r 2 --seed 28037 -o json --gpu 0 -- --max-context 131072 --kv fp8 --spec 0 --conversation-cache-disk-mib 0 --expert-cache 2000
~~~
