# Reduced execution journal

Times are local Moscow time on 2026-12-05. Wall time in the API export includes queueing and request handling. Engine timings cover its own prefill and decode. The two exports use their original event order. They are separate observations and should be joined by token counts and timing when needed.

| Time | Recorded event |
| --- | --- |
| 08:20:45 | User starts the task. The first short auxiliary call and the main application call start together. The agent reads the task, searches for visual references, opens photos and starts a checklist. |
| 08:26:37 | Long request stops at `length` after 32,768 generated tokens. Prompt 29,451, cached 26,752, decode 107.9 tok/s. The interrupted call did not write the final file. |
| About 08:28:22 | User resumes the task in the same session. |
| 08:30:48 | Initial HTML written, 39,467 bytes. |
| 08:31:17 | Edge passes this draft at 0, 5 and 12 seconds. The agent opens its frames. |
| 08:35:03 | Revised draft passes Edge at 0, 6 and 14 seconds. The agent identifies a dorsal-fin defect and makes further visual changes. |
| During continuation | Two compactions. The first summarized 68,247 input tokens into 5,374 output tokens. After it, a main request used 55,840 input tokens. The second summary used 56,249 input tokens and produced 6,360. |
| Before finish | Fifth Edge PASS observes the final file at 0, 7.014 and 14.007 seconds in the same viewport. |
| 08:45:52 | Desktop turn 2 ends with reason `completed`, about 17:30 after continuation. Artifact and final report have identical SHA‑256. Checklist still has open entries. |

The run ended before the optional HTTP remaining-context header was activated. The later exact-service-context API probe exercised that change separately.
