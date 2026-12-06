# Basalt Peer context loading boundary on Windows

The sweep used the same pinned Inkling 2 Mini NVFP4 model and build as the 262,144-token benchmark, with RTX 5060 Ti + RTX 3060, FP8 KV, DSpark 16, dynamic GPU Vision and one slot. Each isolated attempt ran on port 18126 while the working model was unloaded. The working 262,144-token listener was reloaded and verified between attempts.

The 400,000-token profile was rejected during model load. Its plan had enough room for the KV pool, while `cudaHostAlloc` could not pin 11,435 MiB of host memory for the spilled experts. At 371,712, the allocation of 10,879 MiB also failed. The largest context loaded on the 1,024-token grid was 370,688, with a reported KV pool of 7,478 MiB and 387 experts assigned to CPU after peer placement. The initial 400,000 attempt never submitted its prepared 397,921-token text and JPEG.

The pinned allocation covers experts leaving the main GPU, including the group planned for the peer. The load boundary reflects this Basalt build and Windows memory state. The model's declared context limit is 1,048,576 tokens. The full near-limit recall request is a separate benchmark record.

[Loading observations](loading-attempts.json) · [Measured bracket](boundary.json)
