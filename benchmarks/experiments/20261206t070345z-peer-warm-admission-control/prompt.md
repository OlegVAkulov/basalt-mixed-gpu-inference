# Synthetic warm-cache admission control

For an integer n, create n lines indexed from 1 through n, using the following exact pattern, and join with LF.

> Record {i}: checked the archive inventory and returned the shelf batch.

Warmup: n = 10800, then append a LF and “Reply with the single word HELLO.” as the user message. Send with max_tokens 64 and temperature 0. The output was incidental, as the purpose was to back a large KV cache.

Title analogue: n = 10 followed by the same instruction. Send with max_tokens 64 and temperature 0.

Main request: n = 865, then append a LF and the exact instruction below. Send with max_tokens 256 and temperature 0, approximately 35 ms after the title request. Offer only the current check_html schema, and set tool_choice to force that function. Check the returned arguments without executing the tool.

> Call check_html once with file_path "probe.html" and kind "page".
