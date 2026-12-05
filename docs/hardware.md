# Measured hardware and software

| Item | Tested configuration |
| --- | --- |
| Motherboard and CPU | ASUS ProArt B650-CREATOR, AMD Ryzen 9 9900X |
| Installed RAM | 48 GiB (51,539,607,552 bytes) |
| Primary | GeForce RTX 5060 Ti 16 GB, SM120, 16,311 MiB reported by NVIDIA, PCI 01:00.0, power limit 180 W |
| Expert tier | GeForce RTX 3060 12 GB, SM86, 12,288 MiB, PCI 03:00.0, power limit 170 W |
| PCIe | Separate CPU root ports GPP0/GPP2. Both negotiated Gen4 ×8 during the topology measurement. Link speed can drop at idle. |
| Windows | Windows 10 Pro for Workstations, 10.0.19045, WDDM on both GPUs, display on RTX 3060 |
| Driver | NVIDIA 621.24. Engine reported CUDA driver/runtime API 13.5 for the measured process. |
| Build | CUDA Toolkit/nvcc 13.2.51, MSVC 19.44.35227.0, MSVC tools 14.44.35207, VS Build Tools 2022 shell 17.14.32, CMake 3.31.6-msvc6 and Ninja 1.12.1 |
| Server Python | 3.12.10 |

Direct P2P read and write came back `NS` in NVML and `cuDeviceCanAccessPeer` returned 0 in both directions. Basalt's staged transfers through host RAM were used. This observation applies to the tested topology. [NVIDIA developer response on GeForce RTX 50 P2P](https://forums.developer.nvidia.com/t/p2p-issue-using-two-rtx-5090-gpus/326776/8) · [ASUS motherboard manual](https://www.asus.com/motherboards-components/motherboards/proart/proart-b650-creator/helpdesk_manual/).

The 100-window Peer startup plan showed 7.41 GiB of primary expert storage, 5.84 GiB of expert storage on the RTX 3060 and a 2,742 MiB total KV pool. The vision encoder logged 0.60 GiB staged in pinned host memory and up to 1.37 GiB borrowed from expert VRAM when needed. Embeddings used 0.86 GiB of host memory. These are allocations or budgets, rather than total usage counters. The model-local RAM plan can coexist with WDDM allocations, caches and host staging.

A live Aquarium device snapshot recorded 14,956 MiB on the 5060 Ti and 9,630 MiB on the 3060. These are device-wide samples including other WDDM reservations. Run-wide peak VRAM per GPU and peak process/system RAM are unavailable in the retained measurements. No peak is inferred from card capacity, the allocation plan or the single sample.
