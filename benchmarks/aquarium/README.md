# Aquarium benchmark

The user launched this Russian-language agent task on 2026-12-05 using the regular desktop Harness client, GPU Vision and DSpark. The task asked for a realistic, autonomous HTML aquarium, for photo references of fish and aquariums, and for visual comparison and revisions. The public [prompt](prompt.md) is byte-for-byte identical to the input document.

- [aquarium.html](aquarium.html) (40,382 bytes) is the exact final artifact. Save locally and open in a browser to run it.
- [report.json](report.json) is the final Edge PASS report with relative artifact names. Its SHA‑256 matches the HTML, `897ea4dbea33af0ea065f5efb43fa7ab77fea4e6a3dbacd75d538b1df3b0b51f`.
- Frames at [0 seconds](viewport-1440x900-0s.png), [7 seconds](viewport-1440x900-7s.png) and [14 seconds](viewport-1440x900-14s.png) were observed at 0, 7,014 and 14,007 ms at 1440 × 900. A [default viewport capture](viewport-1440x900-1.png) is also included.
- [Execution journal](execution-journal.md), [API requests](requests.json) and [engine timings](engine-timings.json) record the trajectory and actual timings. The JSON files are reduced exports of the 49 requests and engine completions.

## What worked

The agent produced a single-file animation and completed both tool-driven editing and validation. Its browser check saw changing Canvas frames. The delivered HTML embeds its styles and script. The run covered two client turns with user continuation, 46 agent steps, five successful Edge checks and two context compactions. Final input length reached 94,567 in one request. The API export contains 49 detected tool-call entries. The application summary counted 48 executed calls, reflecting a different measurement boundary. The first turn contained an incomplete generated call at the length cap.

The engine recorded 1,846 tok/s prefill for a 91,763-token uncached request and 107.9 tok/s decode during the request that generated 32,768 tokens. The highest example in the long trace was 218.8 tok/s while writing 21,888 tokens from a partially cached request with 87% draft acceptance. These are individual engine timings. The [controlled short API samples](../performance/README.md) use a different aggregation and workload.

## Deficiencies and scope

The first turn stopped at the client’s output cap before the HTML write completed. The user had to resume. After the second turn ended, the UI checklist still showed open items because the agent did not send a final checklist update. The final artifact and the Edge report establish deliverable completion and motion even with this stale checklist.

The result remains stylized. The three frames show thin rod-like plants, flat rock bases and simplified coral. Fish shading suggests volume, while linework, eye proportions, fin geometry, schooling overlap and discrete lighting beams still read as illustration. The browser test checks motion at one desktop size over 14 seconds. It supplies no quantitative photorealism score and no coverage for mobile, other browsers or sustained runtime.
