# Performance

The [short benchmark](../../scripts/bench-api.py) streams three fixed requests, twice per mode, at temperature 0.7 with reasoning disabled and a 400-token cap. Client decode speed is (generated tokens − 1) divided by the time from the first to last content or reasoning chunk. TTFT is measured from the client HTTP call start to its first such chunk. Test order and prefix cache affect the observed numbers. Samples include cache counts so that this effect is visible.

| Mode | Sample count | Median decode | Median TTFT |
| --- | ---: | ---: | ---: |
| [DSpark `--spec 16`](spec16.jsonl) | 6 | 88.99 tok/s | 0.219 s |
| [DSpark disabled with `--spec 1`](spec1.jsonl) | 6 | 65.815 tok/s | 0.609 s |

A separate synthetic needle test used 129,447 input tokens with 10 cached, 86 output tokens and a correct recall response. Engine prefill was 67.602 s at 1,914.7 tok/s and the client completed in 68.86 s. The shorter 36,447-token recall took 16.75 s end to end. These inputs deliberately test context capacity and recall. See the [Aquarium timing export](../aquarium/engine-timings.json) for the application path.
