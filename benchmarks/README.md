# Benchmarks

- [Aquarium](aquarium/README.md) records the first application run including the original prompt, final artifact, browser verification and execution journal.
- [Quality](quality/README.md) compares one RTX 5060 Ti with the mixed pair. It reports PPL, KLD and Top-1 on the same reference windows.
- [Performance](performance/README.md) documents the short request speed samples and long context check.

All measurements were made on the hardware and configuration in [Hardware](../docs/hardware.md). Current public evidence can be checked offline with `python scripts/verify-release.py`.
