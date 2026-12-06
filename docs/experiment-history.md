# Experiment history

## Earlier failures

Some earlier runs could not dispatch valid code on SM86. The Ampere bring-up addressed the missing image for expert ID remapping and selected supported expert kernels on the active CUDA device. It also kept staged transfers and the Inkling server/tool fixes. Its deployed baseline binary was SHA-256 `4b9dd4f7c4a009b2dbb0e1e97714eb421ad4faadaa46c3f1ed85f953d6b8ec5c`. With the original service messages in order, even a short greeting could loop in the API replay. It was possible to perturb the symptom by changing the order, but that left the inference error intact.

With identical model bytes, the original Peer build reached KLD 0.45300, PPL 8.9598 and 74.90% Top-1 agreement over the first three reference windows (765 rows). The native quant-block stride error was confirmed in the expert-cache remap. A stride-only build still hit CUDA illegal memory access in the first gate window. The exception surfaced in `mix_norm` at a synchronization point, which does not identify the kernel that originally accessed invalid memory.

## Working combination

The sparse MMQ patch uses the valid routed-row bounds and drains both transfer lanes on an error. Clean recompilation was necessary after a localized MSVC `/showIncludes` audit showed a missing dependency under Ninja. The final GPU binary collected all 25,500 reference rows, passed the agent scenario without a CUDA error and reached median 88.99 tok/s in the short API benchmark with DSpark enabled. The first three windows on corrected Peer reached KLD 0.00576, PPL 5.9963 and 96.86% Top-1 agreement. The Single control reached KLD 0.00538 and 96.73% Top-1 on those windows.

CUDA sparse parity on both cards included nonzero poison in unused rows. The sparse versus dense MMQ check measured a maximum absolute error of 3.815e-6 and relative error of 7.008e-8. A separate 765-row check gave identical rows after reversing the visibility order and explicitly preserving the logical primary GPU. A same-build Single check also matched the original Single control bit for bit over 765 rows. The primary 100-window Single and Peer runs used different binaries, which makes the short same-build check important. The distribution tails and the limited comparison are documented with the [quality data](../benchmarks/quality/README.md).

The selected base contains parser fixes `54650f2`, `f0d3d06`, and `0162223`. The Quality Suite code in `6035661e` and `d1fd4ff9` matched in the local comparison. Server-side recovery can repair recognized tool call syntax. Repeated outputs that never form a call are a separate failure mode. [Basalt issue #577](https://github.com/jesdga95/basalt/issues/577) · [PR #1094](https://github.com/jesdga95/basalt/pull/1094) · [PR #1092](https://github.com/jesdga95/basalt/pull/1092).

## What changed agent outcomes

### Tool execution and progress

An early Desktop trace included `read` and `pwsh` in the active tool catalog. Inkling attempted undeclared `Bash` and `list_files`. Local grammar and parser regression tests verified rejection of undeclared names and recovery to a valid structured call. In a separate live attempt, `read` successfully returned the same Markdown three times. The request reconstruction and tokenizer round trip verified that the text reached the model intact, but the model continued to describe it as unusable. That attempt had no compaction and produced no final HTML. The cause of the model's interpretation in that attempt remains undetermined.

The corrected runtime passed an API control that used the result with its `tool_call_id` and stopped without another call. It also completed Aquarium, where the final HTML hash matched the final Edge report even though the Desktop checklist still had open entries. Car recovered from one rejected browser-check invocation and its final artifact passed. The financial control shows another limit of protocol checks. The same malformed duplicate advanced 50 RUB in the original Peer run and in the Single control, and 0 RUB in the Peer repeat. The defect reproduced in the generated Python outside inference. Judge calls by valid dispatch, correct result use, progress after errors, and independent artifact checks. [Aquarium journal](../benchmarks/aquarium/execution-journal.md) · [Car checks](../benchmarks/experiments/20261205t070022z-car-peer-nvfp4/#checks-and-limitations) · [Financial control](../benchmarks/experiments/20261205t101648z-finance-reconciliation-peer-control/)

### Compaction timing and recall

At a 370,688-token context, the stock threshold of 296,550 was applied to saved history before the new message was recorded. Part C therefore reached the client budget calculation without a summary. In the stock control the client estimated 368,646 tokens from text and tool schemas, while the engine counted 329,927. The client reserved 4,096 positions and sent an output limit of one. The working threshold of 222,412 triggered before C in the pilot. Its first summary replaced A and retained B, C completed, and a second summary replaced B before the final question. Final recall matched all four reference fields. The original late-compaction experiment also recovered 4/4 after its interrupted C, so the demonstrated benefit of the earlier threshold is completion of C. [Stock control](../benchmarks/experiments/20261206t042508z-harness-stock-compaction-control/) · [Early pilot](../benchmarks/experiments/20261206t043531z-harness-early-compaction-pilot/) · [Final recall](../benchmarks/experiments/20261206t044554z-harness-early-compaction-final-recall/) · [Original late compaction](../benchmarks/experiments/20261206t034932z-harness-auto-compaction-peer-370688/)

The installed compactor retains complete recent messages up to its token target, respects tool-call/result boundaries, and summarizes an older contiguous range. It kept the protected system message where present. The nominal verbatim tail was 54,067 tokens and the summary cap was 8,192. Next controls should verify exact identifiers, later corrections, outstanding work and tool evidence separately. The threshold controls when to compact. A robust trigger would price the pending message and the full request, and the client should preserve a usable generation budget when the engine can admit it. [Compaction source replay and limits](../benchmarks/experiments/20261206t041712z-harness-compaction-pressure-replay/)

### Prefix reuse and prefill

The same synthetic Part A text went through two fresh Desktop sessions with the same engine. The API counted 119,413 input tokens in each. Measured prefill fell from 75.088 s with 13,429 cached tokens to 1.274 s with 119,338 cached tokens. This is an observed pair, and the two sampled replies differed in length. On C the first summary reduced total prompt length and changed the reusable prefix. The stock request read 105,002 new tokens in 124.913 s. The early-compaction request read 211,978 new tokens in 178.151 s and completed normally. The second summary plus its following final request took 166.479 s in total, largely because both had to read over 106,000 new tokens. [Stock timings](../benchmarks/experiments/20261206t042508z-harness-stock-compaction-control/request-metrics.json) · [Pilot timings](../benchmarks/experiments/20261206t043531z-harness-early-compaction-pilot/request-metrics.json) · [Final timings](../benchmarks/experiments/20261206t044554z-harness-early-compaction-final-recall/request-metrics.json)

For timing comparisons, keep the setup stable, measure cached and newly read tokens separately, and include summary overhead. The experiments establish a latency benefit from prefix reuse. Answer quality requires an independent correctness check.

## Remaining measurements

Collect sampled GPU and host-memory traces during future reruns, repeat the agent task from clean sessions and add tasks other than Aquarium. Rerun the agent test with the opt-in HTTP budget and establish whether the two-turn interruption disappears. The greeting, long text recall and one application test cover distinct paths. They cannot establish stability across all prompts, hardware or contexts.
## Multimodal prefill watchdog at 151K

On 2026-12-06, a follow-up to the 370,688-token Aquarium run stopped at 151,598 of 151,712 prompt tokens. No output arrived. Basalt's native watchdog detected 60 seconds without progress and exited with code 70. All 144 jobs in the last CPU expert batch had completed, and all 11 workers were asleep. After the watchdog released the doorbell, the CUDA streams finished within 112 ms. The API's CPU-experts-stopped error came from the watchdog shutdown. The logs do not identify which CUDA wait or doorbell acknowledgement stalled. [Failed request](../benchmarks/experiments/20261206t053812z-aquarium-vision-watchdog/)

On a manual continuation in the same Harness session, the restarted engine processed all 151,718 input tokens with zero prefix reuse. Cold prefill took 108.058 seconds and the first token arrived at 118.525 seconds. The client trace showed no compaction and the turn ultimately completed. The matched HTML and browser evidence are archived separately from the original Aquarium run. [Manual recovery and updated Aquarium](../benchmarks/experiments/20261206t054144z-aquarium-vision-manual-retry/)

Patch 0005 adds one fresh attempt on the OpenAI chat route for that exact error, confirmed exit 70 and no model output or cancellation. The same HTTP request retains its reply ID and renders the same message history and media again. The native executable and working profile were kept. The server test suite passed 73 cases, including fault injection before any output and after partial reasoning, text or tool calls. [Patch 0005](../patches/0005-openai-prefill-watchdog-recovery.patch)

Three synthetic image follow-ups used 150,722 cached tokens at 151,371–151,653 total input tokens and identified the colors correctly. The final request reproduced the Vision loan of 186 expert copies and the KV growth to 153,600 positions. The native stall did not recur, so the patch is validated as a recovery path by fault injection. Native prevention remains unverified. [Warm prefill control](../benchmarks/experiments/20261206t055123z-peer-vision-warm-prefill-control/)

## Procedural Three.js Aquarium on Peer

The 370,688-token profile completed the 3D Aquarium turn. The first HTML rendered with Three.js from the permitted CDN. Harness's offline checker blocked those modules. A temporary inline build exceeded its 512 KiB file limit and stopped in a browser with a duplicate declaration. The final application returned to the CDN and passed independent Edge checks for WebGL animation, desktop/mobile viewport and orbit, zoom and pan. The clownfish body bands merge visually. [Prompt, final rendering and telemetry](../benchmarks/experiments/20261206t055712z-aquarium-three-peer-370688/)

## Aquarium 5D prefill stalled at token zero

On December 6 a new Desktop turn stalled before any tool call or model token. The main prompt was 14,440 tokens, and a concurrent title request was 179. Basalt expanded its resident expert copies from 1,175 to 1,943 at admission. The 60-second native watchdog reported zero layers since its last heartbeat. All 144 jobs from the previous CPU expert batch were complete, with 11 sleeping workers. The doorbell drain reported 0 ms. The server kept reporting the pending read after the user cancelled. The narrower multimodal recovery from patch 0005 did not trigger in this incident.

A token-zero incident with an expert-cache promotion also occurred on December 5, before the Three.js checker update. After manually restarting the same Basalt profile, a text probe and sequential 13K-token schema controls both worked. The controls returned correct structured calls with both the previous and current checker descriptions. They did not reproduce the warm-cache state or concurrent title admission. The exact native wait and why the server did not observe recovery remain open. [Incident and control evidence](../benchmarks/experiments/20261206t064233z-aquarium5d-token-zero-watchdog/)

A follow-up with 182,624 input tokens backed 184,320 cache positions, then overlapped 183- and 14,417-token requests. The engine promoted 1,185 to 2,018 expert copies during shrink and completed both requests, including the forced structured checker call. This synthetic control reproduced promotion and overlap without reproducing the stall. The Python server's fallback silence allowance before the first prompt progress line is 300 seconds plus the first chunk's tokens at 50 tok/s. For 14,440 tokens that is about 589 seconds if the control reader entered that path. The earlier capture ended before that allowance elapsed, so it does not establish that the fallback failed. [Warm admission control](../benchmarks/experiments/20261206t070345z-peer-warm-admission-control/)

## Warm text prefill watchdog during the Aquarium 5D retry

The original Markdown brief was read and the user selected an offline WebGL2 adaptation after a CDN question. On agent step 78, the 207,903-token request stalled after resuming at position 207,767. The session had no compaction event. The watchdog saw zero layer progress and all 145 previous expert jobs complete. The CUDA doorbell drain took 126 ms. The server returned the CPU-experts-stopped error and the turn ended with source modules on disk. A manually repeated request then began a cold read. [Failed run and timings](../benchmarks/experiments/20261206t080908z-aquarium5d-warm-prefix-watchdog/)

Patch 0006 keeps the active generation in the only slot. In the scripted regression, two overlapping requests need two admissions after the change, compared with six on the previous code. The regression and 94 selected scheduler, cancellation and recovery checks passed. Patch 0007 extends the guarded recovery to text chat. The HTTP fault-injection test reproduces the error with the old handler and verifies that the patched handler reloads once, submits the same prompt and retains one reply ID. A separate set of 25 tests passed. These tests establish recovery behavior, while native stall prevention still requires a reproduction. [Patch replay](../patches/README.md)

The user's continuation successfully handled a cold 207,909-token request and later reached the early compaction threshold. The first three attempts each stopped at 8,192 output tokens. Harness kept its history because the summaries were incomplete. These attempts spent 388.646 seconds in total; most of the second and third summaries' input was reused. The proposed isolated summary profile changes the thinking budget and retains the output cap for the first control. [Compaction sub-run](../benchmarks/experiments/20261206t085118z-harness-compaction-cap-retries/)

The first live check with the one-slot queue guard still repeated a long read. The working engine advertises a continuous slot and a lone request already runs the solo window there. Patch 0008 adapts the upstream continuous-slot guard. On the unchanged SM120/SM86 binary, a 13,855-token request read its prompt once and produced the exact number list while the short title request waited. The short answer also matched. [GPU control](../benchmarks/experiments/20261206t090911z-peer-continuous-slot-overlap/)

The user stopped the continuation during a fourth summary. No final HTML or browser validation was available at that point. [Cancelled continuation](../benchmarks/experiments/20261206t084310z-aquarium5d-continuation-cancelled/)

The subsequently installed Desktop profile uses a separate summarization route on the same local model with a 1,024-token thinking budget. The 8,192-token output cap, 222,412-token compaction threshold and 54,067-token retained tail were preserved. A direct GPU control completed a synthetic summary of 141,898 input tokens in 96.802 seconds with 208 output tokens and retained all five seeded facts. Checkpoint acceptance and retention in an actual Desktop turn remain separate checks. [Summary budget control](../benchmarks/experiments/20261206t091025z-peer-summary-budget-control/)

## Live Aquarium 5D continuation with watchdog recovery

The next Desktop turn accepted two compaction checkpoints. Five other summaries reached the 8,192-token output cap; Harness rejected those checkpoints and preserved the history. Subsequent cold main prompts reached approximately 223K tokens. The user stopped the turn during that repeated pattern.

The native engine watchdog fired on warm requests of 182,715 and 146,597 tokens. Both exited with code 70 before output, and the guarded HTTP handler recovered each with one cold retry and a single successful logical response. The two client-side TTFTs including recovery were 202.550 and 176.092 seconds. This verifies recovery on the live text path. The native cause is still open.

The published intermediate HTML runs offline in Edge with WebGL2 and working orbit, pause, and resume. The frames retain a red debug object and do not show the requested fauna or scenery clearly, so the visual acceptance failed. [Artifact, measurements and checks](../benchmarks/experiments/20261206t091831z-aquarium5d-resumed-compaction/)

## Native SM86 warm-prefill reproduction and window fence

In the native 146,597-token replay, the first short part is 28 tokens. Basalt submitted a 16-row window and stalled while starting the next 12. The watchdog snapshot found the row publication acknowledged and the doorbell thread in peer finish, waiting with ticket 1443 still incomplete. The opt-in synchronization control completed the same continuation in 0.694 seconds.

Patch 0009 applies the fence only to consecutive windows of a resumed short prefill on Windows with an SM86 Peer. The rebuilt binary completed that fixture in 0.699 seconds with all 158 greedy output token IDs matching the passing diagnostic control. A longer 182,715-token fixture after 10,559 decode tokens reused 182,579 tokens and completed in 1.072 seconds. The tests establish behavior for these controls. The underlying CUDA scheduling condition and stability across long applied tasks require more evidence.

[Native failure](../benchmarks/experiments/20261206t103600z-peer-warm-prefill-watchdog-reproduced/) · [Fence A/B](../benchmarks/experiments/20261206t103905z-peer-warm-prefill-serial-control/) · [146K build](../benchmarks/experiments/20261206t104254z-peer-warm-prefill-fence-146k/) · [182K build](../benchmarks/experiments/20261206t104455z-peer-warm-prefill-fence-182k/)

## Working Windows Peer profile and live 16K checkpoints

The operator resumed the same live Aquarium 5D session on the fenced binary. Harness accepted all three summaries on its 16,384-token profile, producing 9,874, 6,462 and 8,668 tokens. The maximum HTTP input was 223,542 tokens. Over 185 HTTP requests and 54 minutes 52 seconds, the engine and HTTP logs reported zero native watchdog exits, CUDA illegal-address errors or guarded recoveries. Engine counters include 48 completed native reads of 17–160 new tokens after at least 120,000 reused tokens, including auxiliary engine calls. The lab selected the tested profile for regular use.

The operator stopped before completing the scene acceptance checklist. The staged HTML renders visible fish, a castle and the substrate in Edge on desktop and mobile. The independently tested pause did not hold an identical frame, and the diagnostic overlay, pale lighting, jagged fins and narrow framing remain. See the [experiment](../benchmarks/experiments/20261206t110314z-aquarium5d-fenced-peer-compaction/) and [working profile](../configs/inkling-peer-370688.json).

## Qwen4 Single load controls

The next model uses the official Qwen4-35B-A3B NVFP4 pack with Basalt v0.7.0. The first 65,536-token startup received HTTP 503 when a manual load was sent during eager startup. Rollback reloaded Inkling while Qwen was still allocating memory. The attempt ended without a chat request. [Failed attempt](../benchmarks/experiments/20261206t120422z-qwen4-single-eager-load-overlap/)

With Inkling unloaded and the automatic startup allowed to finish, Basalt exposed the expected 65,536-token context and image input on one RTX 5060 Ti. The observed startup took 34.582 seconds after launch. The ready-state sample showed 15,091 MiB used on the 5060 Ti and 5,885.45 MiB of available system RAM. The next comparison uses the same minimal Aquarium prompt as the Inkling benchmark. This control measured loading only. [Successful control](../benchmarks/experiments/20261206t120641z-qwen4-single-65536-load/) · [Single profile](../configs/qwen4-single-65536.json)

## Qwen4 Single Aquarium output budget

The first Aquarium turn used the exact release prompt and ended before writing HTML. Its final request used 34,266 input tokens and exhausted the Harness provider's 8,192-token output cap in a 65,536-token window. Wikimedia returned HTTP 429 on five of six image fetches; one aquarium image opened. [First turn](../benchmarks/experiments/20261206t120904z-qwen4-single-aquarium-output-cap/)

The replacement Harness profile advertises a 65,536-token output capability without a per-request default cap. Harness estimates the available budget and the official Basalt `--fit-max-tokens` option clamps it to the room left after tokenization. The separate 16,384-token summary budget applies only to compaction. The first resumed request showed a 24,053-token generation budget in the Basalt log.
