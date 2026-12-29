---
name: token-meter
description: "Use when the user wants to show, hide, or check Token Meter, the local Windows Codex composer overlay for output tok/s, turn totals and cached input."
---

Use the bundled token_meter tools. For display requests, call set_meter_visible with visible true or false. For an explicit metrics request, call get_meter_stats. The tool reports the visible desktop conversation. If the user means the current execution thread and the foreground thread may differ, run the installed bin/TokenMeter.exe --status through a pipeline from this skill's directory (../../bin/TokenMeter.exe --status | Out-String). This uses CODEX_THREAD_ID. The local commands --show and --hide can be used if MCP has not reloaded.

The main thread uses reading. An open side chat has its own side_chat.reading. Keep those values separate even when the titles match. An empty or unmatched side chat must never borrow the main thread's data.

Report only returned measurements. The default ≈ rate is a client-side estimate from matching output item intervals. It excludes reasoning and the initial wait, includes generated tool calls and updates after a completed model response. Do not describe it as exact token timing or hardware throughput. If sample coverage is insufficient, the footer uses 均 for the effective speed including latency and reasoning. The estimated first output latency belongs to this response. The separate TTFT range is reported by Codex for up to 20 completed turns.

Reused input is already part of input. Window cache percent weights all input since the last compaction. Misses count zero-cache follow-up requests, excluding the first. The context breakdown estimates additional input as the residual after initial input and cumulative output. Missing values mean unavailable. Do not infer cost or remaining subscription quota. If there is no unambiguous thread or sample, explain the state. No need to read chat text or run a test prompt.
