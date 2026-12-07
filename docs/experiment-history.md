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

That resumed request produced 19,988 output tokens and wrote an HTML file. The final file passed the Harness browser motion check after two initial JavaScript errors were corrected. The operator preferred its realism to the Inkling result and reported abrupt fish turns as a remaining issue. The turn handled 40 HTTP 200 responses and five HTTP 400 responses. Two checkpoints were accepted. Later recovery failed when the summary was empty or its own input overflowed. The final main request tokenized to 66,992 tokens against a 65,536-token window. The trace reported a 65,536-token summary request maximum despite the lower staged policy. [Continuation and exact HTML](../benchmarks/experiments/20261206t121535z-qwen4-aquarium-adaptive-continuation/)

The next Single run loaded a 262,144-token context and Vision on the same RTX 5060 Ti. The model reported an elastic KV capacity of 3.0 GiB with 0.1 GiB initially mapped. A startup sample showed 15,091 MiB used on the 5060 Ti and 5,616.27 MiB system RAM available. Near-250K prefill and recall are separate acceptance checks. [262K load control](../benchmarks/experiments/20261206t123514z-qwen4-single-262144-load/) · [262K profile](../configs/qwen4-single-262144.json)

A fresh 262K Aquarium session used the same initial prompt and received operator feedback about movement during the turn. All 42 HTTP requests succeeded, with a peak input of 166,822 tokens and no compaction. Median decode was 91.75 tokens/s across those requests with drafting off. The final HTML passed the browser Canvas motion check. A controlled 60 fps betta reversal still switched orientation at full apparent width, although the near-target speed decreased. The operator preferred the scene's realism to the Inkling result and reported abrupt turns and jitter. [Fresh 262K Aquarium](../benchmarks/experiments/20261206t124135z-qwen4-single-262144-aquarium/)

The Single 370,688 candidate reported Vision and an int8 elastic KV pool with 4.3 GiB capacity and 0.1 GiB initially mapped. At readiness the 5060 Ti used 15,093 MiB and the system had 5,673.12 MiB of available RAM. A 349,977-token fixture was prepared with the local tokenizer for a separate Harness recall trial. [370K load control](../benchmarks/experiments/20261206t130610z-qwen4-single-370688-load/) · [370K profile](../configs/qwen4-single-370688.json)

A fresh Harness turn on the Single 370,688 profile completed with HTTP 200 and 362,079 input tokens, including the Harness overhead. It took 55.579 seconds to the first token and 66.497 seconds for the turn. Engine rates were 6,629.6 tokens/s for cold prefill and 82.1 tokens/s for decode. Both codes were exact and the archive requirement was recalled as a full sentence. The stricter reference expected a noun phrase, and the answer enclosed the JSON in Markdown. The experiment is partial under that rubric. It was one text turn with no tool calls or compaction. [Recall trial](../benchmarks/experiments/20261206t131349z-qwen4-single-370688-harness-recall/)

The next application trial used the previous Car Canvas prompt on the Qwen4 370,688 Single profile. No reference photos were supplied. The first file arrived after 7 min 6 s, and the turn finished after 11 min 31 s with 14 HTTP 200 responses, 13 steps and 28 calls. Median decode was 95.2 tokens/s, with an 83,970-token peak input and no compaction. The final HTML matched the passing Edge report for 1440 × 900, 390 × 844 and viewport resize. A separate 60 fps check confirmed wheel contact and the rim speed derived from scene distance at both sizes. See the [experiment, HTML and captured frames](../benchmarks/experiments/20261206t132350z-qwen4-single-370688-car/).

Qwen4 Single also ran the unchanged 16-stage Living Glass Aquarium brief. It wrote the first HTML after 22 min 5 s. Earlier versions passed Edge WebGL and motion checks at 960 × 600, with frames at 0 and 8 seconds. The turn stopped after 31 min 56 s when free system RAM fell to 3,923 MiB against a 4,096 MiB guard. A parallel SM86 build added host memory pressure during the final request. The last saved HTML differs from the earlier browser-verified version. The trial is partial, with 50 metered completions, 72 tool calls and 189,819 peak input tokens. [Aquarium 5D record and artifacts](../benchmarks/experiments/20261206t134541z-qwen4-single-370688-aquarium5d/)

The [first continuation](../benchmarks/experiments/20261206t141850z-qwen4-single-370688-aquarium5d-ram-retry/) was stopped by the RAM guard at 3,943 MiB free. A further continuation in the same Harness session completed in 13 min 12 s with all 56 HTTP requests returning 200 and a peak input of 266,166 tokens. It reused 12,981,922 of 13,006,976 cumulative input tokens. No compaction or RAM-guard stop was observed during that turn. Independent Edge replays matched the final HTML SHA-256 and confirmed WebGL draws and animation at both 1440 × 900 and 390 × 844. The default portrait view crops the sides of the tank. [Final HTML, report and frames](../benchmarks/experiments/20261206t142418z-qwen4-single-370688-aquarium5d-completed/)

## Qwen4 SM86 port diagnostics

The first [SM86 patch](../patches/qwen4-peer-sm86/0001-sm86-mmq-parity.patch) adds an opt-in CUDA build and an NVFP4 MMQ check for Qwen4 expert dimensions. The [synthetic test](../benchmarks/experiments/20261206t144726z-qwen4-nvfp4-mmq-parity-sm120-sm86/) passed independently on SM120 and SM86. The SM86 RMS error against the same-rounding reference was 2.362 × 10⁻⁷. The test did not use model weights or measure peer transfer, long-context behavior or speed.

The [expert-only admission patch](../patches/qwen4-peer-sm86/0002-qwen4-sm86-peer-admission.patch) allowed the pair to load a 370,688-token context. One cold direct request read 350,000 input tokens and matched all three reference fields with 7,491.7 tokens/s prefill and 48.441 s TTFT. The engine reported 3,059 experts on the RTX 3060 at startup and replaced experts in 2,479 existing peer slots as the KV pool grew. Decode was 58.0 tokens/s over 60 tokens. This run establishes placement and recall on the probe workload. [Experiment](../benchmarks/experiments/20261206t150514z-qwen4-peer-370688-long-recall/)


## Qwen4 Peer 500,000 context and RTX 3060 placement

Basalt loaded a 500,000-token window with int8 KV, one running request and dynamic Vision. The two cold direct API runs used the same patched binary, model pack, prompt and sampling settings, with drafting off. Both accepted 490,015 input tokens, generated 73 tokens, and ended normally. Both returned the two recall codes exactly and stated the correct archive rule in a full sentence. The exact-match check expected a short phrase, so the two experiments are marked partial.

| Measurement | Auto placement | `--expert-cache 4600` |
| --- | ---: | ---: |
| RTX 3060 experts at startup | 3,061 of 10,240 | 5,640 of 10,240 |
| Expert weights on RTX 3060 at startup | 5.05 GiB | 9.30 GiB |
| Peak sampled RTX 5060 Ti VRAM | 15,109 MiB | 14,913 MiB |
| Peak sampled RTX 3060 VRAM | 6,944 MiB | 11,081 MiB |
| Minimum sampled available system RAM | 6,390 MiB | 6,570 MiB |
| Cold prefill | 6,818.6 tok/s | 6,727.4 tok/s |
| Client TTFT | 73.753 s | 74.298 s |
| Decode over 73 tokens | 58.0 tok/s | 69.3 tok/s |

The primary card holds the dense path and int8 KV. The cap applies to the primary expert cache and moves more expert weights to the RTX 3060. Elastic KV grew to 490,288 cells in both trials. It replaced experts in existing peer slots, so those swaps are accounted for separately from startup placement. The tuned trial used about 91% of the RTX 3060's device memory at its sampled peak. Sampling covered total device use, including other processes. The reserve settings were 1,024 MiB for the primary GPU, 600 MiB for the peer and 4,096 MiB for system RAM.

These are two measurements of a single synthetic text fixture. The 19.5% decode difference applies to the 73-token response, and the full request took about 75 seconds with either placement. The load advertised Vision. Image inference, Harness compaction, sustained decode and a full model quality comparison remain untested at this window.

[500K profile and launch arguments](../configs/qwen4-peer-500000.json) · [Automatic placement](../benchmarks/experiments/20261206t150826z-qwen4-peer-500000-auto/) · [Tuned placement](../benchmarks/experiments/20261206t151147z-qwen4-peer-500000-cache4600/)


The fresh 500K Peer Aquarium run was cancelled after 12 min 47 s. The median decode reported for five API requests was 67.0 tok/s, compared with 90.85 tok/s in the earlier Single continuation. The two turns generated different content and used different context windows. The first planning request generated 41,288 tokens at 64.9 tok/s before the task list appeared. The agent saved two source fragments before cancellation. It produced no final HTML. No image input, Harness compaction, RAM guard or CUDA failure was observed. The highest sampled memory use was 11,665 MiB on the RTX 5060 Ti and 11,459 MiB on the RTX 3060, with at least 6,171.54 MiB of sampled available system RAM. [Cancelled turn and measurements](../benchmarks/experiments/20261206t152319z-qwen4-peer-500000-aquarium5d/)


## Qwen4 Peer decode with a combined input and plan transfer

The optimized SM86 path reuses the existing mapped-memory quantizer to read one activation row and its routing plan in the same CUDA launch. It replaces two host-to-device submissions on this path and retains the expert math and result scatter. The original executable remains available for rollback. [Mapped staging patch](../patches/qwen4-peer-sm86/0003-mapped-decode-staging.patch)

On four cold requests in ABBA order, each read 25,817 input tokens and generated 512 tokens with drafting off. Baseline decode was 68.9 and 70.1 tok/s, and the candidate ran at 77.6 and 73.3 tok/s. The medians were 69.50 and 75.45 tok/s, an 8.6% increase on this fixture. All four outputs and the separately returned top-five probabilities for the 64-token controls matched. Both cards had the same startup expert placements in all arms. The power limits were 180 W on the primary and 170 W on the peer. The candidate also identified the colors in a fresh image via dynamic Vision. [ABBA and Vision](../benchmarks/experiments/20261206t154212z-qwen4-peer-500000-mapped-decode-abba/)

A separate request read 490,015 input tokens on the candidate and completed normally. The two recall codes matched and the archive rule appeared in the correct full sentence. That full sentence failed the strict short-phrase check. The 73-token decode was 57.7 tok/s versus 69.3 tok/s in the earlier tuned trial. The runs establish the short-fixture gain and give no evidence of a sustained decode gain at nearly 500K input. [Long recall](../benchmarks/experiments/20261206t154706z-qwen4-peer-500000-mapped-long-recall/)

### Mapped Peer Aquarium 5D repeat

A fresh Harness turn used the same Aquarium 5D prompt file, the mapped-staging binary, a 500,000-token context, int8 KV, dynamic Vision and no drafter. The operator cancelled it after 16 min 47 s. The trace recorded three steps, two tool calls (`read` and `todo_write`), four HTTP 200 responses and no HTML. The last unfinished request had reached 16,962 generated tokens in the engine's live counter. This count is outside finalized API usage. The turn did not exercise image encoding or Harness compaction. No CUDA, expert-worker or RAM guard failures were observed.

The first long request reached the same `todo_write` step as the previous Peer run. Both read 7,277 uncached prompt tokens. Decode rose from 64.9 to 76.6 tok/s (+18.0%). The mapped run generated 58,646 tokens versus 41,288, so that request took 766.9 s versus 637.8 s. Median measured request decode across the cancelled turns was 75.15 versus 67.0 tok/s. The earlier Single continuation recorded 90.85 tok/s at a 370,688-token context. Application timings reflect different generations and start states.

Peak sampled device memory was 12,011 MiB on the RTX 5060 Ti and 11,188 MiB on the RTX 3060. Minimum sampled available system RAM was 5,954.25 MiB. In the 174-sample PCIe and utilization window spanning most of decode, median GPU activity was 98% and 37%. The peer reported a median RX of 384.83 MiB/s and TX of 241.64 MiB/s with Gen4 x8 negotiated. The counter aggregates do not measure per-layer synchronization cost. The next controlled comparison will measure the host-planned exchange and test selective copying of the one-token routing plan. Drafting and reasoning budgets are separate controls.

[Cancelled mapped turn, exact prompt and comparison](../benchmarks/experiments/20261206t160154z-qwen4-peer-500000-mapped-aquarium5d/)

### Copying the active ranges of a one-row Peer plan

The next candidate retains the same expert routing order and device plan layout. One CUDA block copies the active prefixes of the six plan fields while the other blocks quantize the activation row. With eight routed entries the copied fields total at most 204 bytes instead of 24,600. Multi-row and larger top-k requests keep their existing transfer paths. Synthetic q8_1 activation bytes and destination poison matched on RTX 5060 Ti and RTX 3060 across 37 group and row combinations on each GPU. The prior executables were retained separately. [Patch](../patches/qwen4-peer-sm86/0004-copy-active-peer-plan-ranges.patch)

On one cold 25,817-token input with a fixed 512-token output, decode was 81.3 tok/s. Earlier mapped-staging controls measured 77.6 and 73.3 tok/s. The generated-message hash and the 64-token top-five control matched those runs. A separate two-color image check passed using dynamic Vision. This is a preliminary timing at the stated input length. [Smoke test and measurements](../benchmarks/experiments/20261206t163913z-qwen4-peer-500000-compact-plan-smoke/)

### Aquarium 5D on the compact plan build

The operator started a new turn with the same Aquarium 5D prompt file. The compact-plan Peer completed in 34 min 9 s. The trace recorded 62 HTTP 200 requests, 61 completed agent steps and 93 tool calls. The first HTML draft appeared after 5 min 35 s. The two earlier fresh Peer trials were cancelled and produced no final HTML. They provide phase timings, with no comparable completion times. This run's first long request used 18,669 generated tokens at 76.2 tok/s. The mapped run used 58,646 at 76.6 tok/s. The work advanced earlier in the compact run because that request generated fewer tokens.

The highest observed input count was 170,058. Across metered requests median decode was 75.7 tok/s, median TTFT 0.555 s and median prefill over fresh inputs of at least 1,024 tokens was 1,546.6 tok/s. The engine produced 40 fresh Vision cache entries. No Harness compaction, CUDA failure or hard RAM guard abort was recorded. One memory pressure event released the mapped expert view at 5,101 MiB available and generation continued. The sampled minimum available RAM was 4,692.12 MiB. Peak sampled total device use was 13,871 MiB on the RTX 5060 Ti and 11,636 MiB on the RTX 3060.

Early browser checks identified an invalid shader identifier and non-finite plant geometry. The final HTML independently passed WebGL drawing and motion in Edge at 1440 × 900 and 390 × 844. Both replay reports refer to the unchanged artifact bytes. Portrait framing crops the sides. The replay does not assess every stage or score visual realism. [Experiment, HTML, and frames](../benchmarks/experiments/20261206t163954z-qwen4-peer-500000-compact-aquarium5d/)

### Strict MTP against draft off on Peer 500K

Four fresh server instances ran in A–B–B–A order using compact build `e6d152d6`. Each kept the same Qwen4 NVFP4 pack, 500,000 context, int8 KV, dynamic Vision and startup placement of 4,600 experts on the RTX 5060 Ti and 5,640 on the RTX 3060. Suffix lookup was off in both arms. Requests explicitly disabled relaxed drafting. A used `--spec 0`. B used `--drafter mtp --spec 8`.

| Cold fixture and metric | `spec 0` median | Strict MTP median |
| --- | ---: | ---: |
| 25,817 input / 512 output, decode | 52.85 tok/s | 118.10 tok/s |
| 25,817 input / 512 output, full request | 13.407 s | 8.587 s |
| 490,015 input / 73 output, decode | 49.90 tok/s | 88.85 tok/s |
| 490,015 input / 73 output, full request | 75.037 s | 75.934 s |

Both B runs accepted 342 of 465 drafted tokens on the fixed 512-token answer and 43 of 50 on near-window recall. The latter was dominated by prefill. The greedy outputs and the 64-token top-five probability control matched across all four runs. The tool call and its follow-up result and the two-color Vision probe passed in every arm. All four recall outputs used the same longer phrasing for the archive rule and matched the two codes exactly. This makes the strict exact-field score 2/3 for both modes. The fixed-request rates apply to this controlled structure and workload, with a different absolute baseline from the earlier isolated compact smoke. The A–B comparison returned the original `spec 0` server to service. [ABBA, quality checks and memory samples](../benchmarks/experiments/20261206t171502z-qwen4-peer-500000-strict-mtp-abba/)

### Aquarium 5D with strict MTP

The operator ran the same prompt file in a fresh workspace using the same compact binary, Peer 500K, int8 KV, dynamic Vision and 4,600 + 5,640 expert slots. Drafting was the configuration change. It used strict MTP with `spec 8` and suffix lookup disabled. Independent application turns can use different plans and generated sequences. Here, draft off built the scene through incremental writes, while MTP produced a substantially larger first draft in one write.

| Application metric | Draft off | Strict MTP |
| --- | ---: | ---: |
| Completed turn | 34:09.2 | 27:05.7 |
| Median request decode | 75.7 tok/s | 101.3 tok/s |
| Median request TTFT | 0.555 s | 0.656 s |
| Peak input tokens | 170,058 | 179,019 |
| Engine output tokens | 136,587 | 130,406 |
| Completed agent steps / tool calls | 61 / 93 | 52 / 87 |
| First saved HTML | 5:35, 16,120 bytes | 11:11, 80,571 bytes |

MTP accepted 67,052 of 95,794 drafts, 70.0%. The first long request decoded at 86.9 tok/s versus 76.2 on draft off, while generating 31,490 versus 18,669 tokens. RTX 3060 median load during that particular response was 67% versus 35%, and power was 102.0 W versus 45.4 W. The two samples reflect independently generated work. Peak sampled total device memory for the MTP turn was 13,993 and 11,715 MiB. The sampled minimum available RAM was 5,785.67 MiB. All 53 requests returned HTTP 200. One edit failed to find its match text and the workflow recovered. The engine produced 43 fresh Vision cache entries. No Harness compaction, hard RAM guard abort or CUDA error was observed.

The first passing Harness check of the MTP aquarium was at about 13:35. The exact final HTML independently passed WebGL drawing and motion in Edge at 1440 × 900 and 390 × 844. The portrait view fits the whole tank, while the draft-off version fills the screen with a cropped view. On desktop the draft-off render has more saturated colors and more separation between fish at the sampled instant. The MTP render makes the bottom inhabitants easier to see. The operator judged both scenes acceptable, with more detailed fish in the draft-off version and better plants and rocks in the MTP version. These are matched-view observations without a full 16-stage score. The final Harness list closed all three MTP items. The draft-off list retained one in-progress item after the completed turn, even though its final HTML passed the independent check. [Experiment, HTML, and frames](../benchmarks/experiments/20261206t172738z-qwen4-peer-500000-mtp-aquarium5d/)

### Basalt 0.7.1 vs 0.7.0 on one RTX 5060 Ti

Four alternating runs held the 34.4 GB Qwen4 NVFP4 pack, 32,768 context, int8 KV, `PLE direct`, dynamic Vision and strict DFlash 2 `spec 8` fixed. At 29,332 input tokens, cold prefill improved from 8,113.6 to 8,381.2 tok/s. First pass structured decode was 364.95 vs 367.45 tok/s, prose 121.05 vs 124.95, and code 195.40 vs 178.60. Prefix-hit repeats were measured separately. Both releases passed 10 of 12 functional assertions per release, and both added wording around the correct fixture value on two exact-format checks. The DFlash 2 score probe diverged after 33 tokens. A separate draft-off check matched all 64 generated tokens. These results cover a single Blackwell card with no change to the working SM86 Peer, so porting the Peer patches requires separate checks. [Method, per-request results and the draft-off control](../benchmarks/experiments/20261207t062212z-qwen4-single-basalt-071-abba/)


## 2026-12-07 · Patched Basalt 0.7.1 on Qwen4 Peer 500K

The four Qwen4 SM86 Peer patches applied unchanged to upstream 0.7.1. CUDA MMQ parity passed independently on the RTX 5060 Ti and RTX 3060. The ABBA comparison used the same NVFP4 weights, 500,000 context, int8 KV, Vision and strict MTP spec 8 in each arm. Cold prefill for 490,015 tokens was 6,598.15 vs 6,600.40 tok/s. Fixed 512-token generation was 166.00 vs 164.15 tok/s. Automatic tool selection, the follow-up tool result, image colors and near-window recall passed in all arms. Both releases failed the exact string argument test with a union schema. The working 0.7.0 remains in use, with 0.7.1 retained as a separate candidate.

[Protocol, results and limitations](../benchmarks/experiments/20261207t070050z-qwen4-peer-500000-basalt-071-abba/report.md).


## 2026-12-07 · Qwen4 Peer 500K with fewer host expert copies

On the same patched Basalt 0.7.1 and weights, `--resident-experts --peer-exclusive` reduced the engine's pinned host expert allocation from 17.55 to 8.39 GiB. The isolated run returned the expected codes from its 490,015-token input and warm follow-up. Prefill was 6,354.5 tok/s, and cold TTFT was 77.506 s. Vision and the ordinary tool round-trip passed. A Harness retry auto-loaded the working endpoint during the ordinary comparison, which makes the observed system peaks incomparable. The owner-approved configuration was then loaded on the original working endpoint. [Report and protocol](../benchmarks/experiments/20261207t075524z-qwen4-peer-exclusive-500000/report.md).


## 2026-12-07 · Windows Launcher prototype and live continuation on exclusive Peer

The resumed Harness task completed 16 API requests with HTTP 200 on the same working endpoint. The cold request read 252,799 tokens, and subsequent requests reused 99.91% of their combined input. Median decode was 104.75 tok/s. The separate Launcher test binary passed an off-screen smoke check and showed Basalt 0.7.1. The portable [Launcher source](../launcher/) passed all 45 local scenarios. Applying a real automatic engine update still requires configured build, comparison and switch scenarios.

[Report and evidence](../benchmarks/experiments/20261207t080348z-qwen-launcher-exclusive-peer-continuation/report.md).


## 2026-12-07 · Qwen Launcher 1.2.0 acceptance

The working shortcut was moved to Launcher 1.2.0 and the previous target was retained for rollback. The local report recorded 55/55 checks. An independent native smoke confirmed the update and link-copy controls and Basalt 0.7.1. The last 100 retained inference requests on exclusive Peer returned HTTP 200. Actual automated engine upgrade remains open after the build preflight and the idle guards for compare and switch.

[Acceptance report and retained timings](../benchmarks/experiments/20261207t084308z-qwen-launcher-120-acceptance/report.md).
