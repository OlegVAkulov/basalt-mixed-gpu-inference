# Harness desktop automatic compaction at 370,688 tokens

The operator manually sent three calibrated, synthetic text parts followed by a short recall question in the same Harness Desktop chat. The routed model reported a 370,688-token context. Its installed compaction policy uses an 80% pressure fraction, a 32,768-token output reservation and 4,096 tokens of headroom. The resulting estimated trigger is 296,550 tokens, the estimated verbatim-tail budget is 54,067 tokens and the summary output cap is 8,192 tokens.

| Request | Input tokens | Output tokens |
|---|---:|---:|
| Part A | 128,961 | 671 |
| Part B | 234,627 | 290 |
| Part C | 339,918 | 1 |
| Automatic summary | 235,326 | 3,469 |
| Final recall | 121,238 | 515 |

Part C finished with a `max-tokens` indication after Basalt returned one generated token. The monitor retained the timing and usage, while its truncated request-body capture prevented an exact reconstruction of that request's effective output cap. The next user turn triggered automatic compaction before generating the answer. The compaction markers opened and closed normally. Harness estimated that it replaced 215,286 tokens, including Parts A and B. The summary preserved their three test facts, and Part C remained in the verbatim tail. The next main request was 218,680 input tokens smaller than the preceding long request. All four expected facts were correct in the final answer, including the updated date. The short phrase stating that a paper record is required was semantically equal to the expected field.

A short unrelated menu-text turn was stopped before Part A in the same chat. Measurements begin with A. This test had zero tool calls from A onward. Prompt-text checksums match the prepared files. Timing includes human pauses between pastes. Only measurements and synthetic artifacts are archived. This is one controlled conversation.

## Reproduction

Use the pinned Basalt runtime and a Harness Desktop profile with context 370,688 and automatic compaction as described above. Open a new local chat on the Basalt Inkling profile, paste and send each of the four text files in manifest order, and wait between turns. Use the final question after Part C completes or hits its observed output cap. Check for the opening, summary and closing compaction markers around the final turn, and score the four fields independently.

[Trial manifest](dialogue-manifest.json) · [Verification](verification.json) · [Request timings](request-metrics.json) · [VRAM components](vram-components.json)
