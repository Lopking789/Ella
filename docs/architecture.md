# Ella architecture

Ella is a native Linux desktop AI assistant. It is unrelated to the “Project Ella”
Linux distribution. The design deliberately separates presentation, orchestration,
native integration, and replaceable inference providers.

## Process model

```text
┌──────────────────────────────┐       versioned NDJSON       ┌──────────────────────────────┐
│ ella-ui                      │◄──── Unix domain socket ────►│ Ella.Brain                   │
│ C++23 / Qt 6 Widgets         │       user-only access       │ C# / modern .NET             │
│                              │                              │                              │
│ conversation + token stream  │                              │ conversation orchestration   │
│ mode/privacy indicators      │                              │ backend routing              │
│ settings + tray              │                              │ permissions + memory         │
└──────────────────────────────┘                              └──────────────┬───────────────┘
                                                                            │ typed interfaces
                          ┌─────────────────────────────────────────────────┼───────────────────┐
                          ▼                                                 ▼                   ▼
                  ChatGPT/Codex bridge                                  llama.cpp          tools/memory
                  Sol + Astra reviewer                                  local only          SQLite

┌──────────────────────────────┐
│ ella-native                  │    PipeWire, Wayland, hotkeys, process integration
│ C / C++                      │    (introduced in voice/native milestones)
└──────────────────────────────┘
```

`ella-ui` owns the lifetime of the brain it launches. On exit it sends a structured
`shutdown.request`, waits two seconds, then uses bounded terminate/kill fallbacks.
The socket path is unique per UI instance and lives below `XDG_RUNTIME_DIR/ella`
(or a UID-qualified temporary fallback). Both the directory and socket are restricted
to the current user.

Wayland global activation uses libportal's XDG GlobalShortcuts API. It is opt-in and
compositor-authorized; Ella never attempts an unsupported raw global key grab.

The native presentation shell, component boundaries, responsive drawers, and typed
protocol-to-animation mapping are documented in [ui-architecture](ui-architecture.md).

## Milestone 1 vertical slice

Milestone 1 implements the full process boundary without pretending to integrate a
real model:

1. The Qt UI launches `Ella.Brain` with an absolute socket path.
2. The C# service binds the socket and applies mode `0600`.
3. The UI connects and exchanges a protocol handshake.
4. `chat.submit` carries user text and the visible brain mode.
5. `MockBrainBackend` emits delayed chunks through `response.delta` events.
6. The Qt conversation widget appends each delta immediately.
7. UI shutdown requests graceful brain termination and removes the socket.

The mock backend is an implementation of `IBrainBackend`. Its replacement in
later milestones does not change UI code or the wire protocol.

## Milestone 2 — authenticated Sol bridge

`CodexChatGptBackend` implements `ICloudBrain` and starts the supported Codex
app-server over redirected stdio. It uses only the protocol emitted by the installed
`codex app-server generate-json-schema` command:

1. `initialize` / `initialized` negotiates the connection.
2. `model/list` verifies that exact model `gpt-5.6-sol` is available; provider fallback
   is disabled.
3. `thread/start` creates an ephemeral, read-only thread with approval policy `never`.
4. `turn/start` sends text and pins the turn to Sol.
5. `item/agentMessage/delta` becomes Ella IPC `response.delta` without buffering the
   final message.
6. `turn/completed` or typed error notifications close the response.

Conversation mode rejects every app-server-initiated tool or permission request.
Provider stderr is drained but intentionally not forwarded into Ella logs because it
may contain request context. Automated tests force `ELLA_BRAIN_BACKEND=mock`; a live
Sol smoke test is explicit so tests never consume account usage.

## Replaceable boundaries

- `IBrainBackend`: common streaming contract for `ChatGPTSolBackend` and
  `LlamaCppBackend`.
- `ICloudBrain`: isolates all supported ChatGPT/Codex transport details. Ella will
  not scrape browser pages, copy cookies, or silently fall back to paid API use.
- `IReviewer`: optional Astra pass that returns `PASS` or structured revision
  guidance. Default maximum revision cycles: three.
- `VoiceCoordinator`: native PipeWire capture → whisper.cpp, always local.
- `ITtsEngine`: implemented by Chatterbox and Kokoro adapters; independent of the
  brain that produced the text.
- `ITool`: metadata and a typed parameter schema, risk classification, permission
  policy, and structured result. Generated prose is never passed to a shell.
- `IMemoryStore`: SQLite-backed, with hard separation of local-only and cloud-eligible
  conversation state.

## Milestone 3 — Astra reviewer

`AstraReviewingBackend` composes two independently pinned Codex backends. Sol generates
the draft; Astra receives only the user request and draft and must return `PASS` or
`REVISE:` with instructions. A revision goes back to Sol. The configured limit is
clamped to one through eight and defaults to three. Only `SOL + ASTRA` enters this
pipeline; `SOL` remains direct and `LOCAL` cannot resolve to any cloud backend.

The final answer is buffered until review completes so an unapproved draft is not
presented as final. Tests cover a complete revise/pass cycle without hosted requests.

## Milestone 4 — local llama.cpp path

`LlamaCppBackend` either owns `/usr/bin/llama-server` with a selected GGUF or connects
to an explicitly configured loopback endpoint. It uses the documented streaming
`/v1/chat/completions` route and parses SSE deltas. Endpoint validation accepts only
plain HTTP loopback addresses; LOCAL cannot be pointed at a remote host.

Local history and the local system prompt exist only inside this backend. The router
has no fallback from LOCAL to Sol, and no reviewer reference is reachable from the
local path. Settings persist only model/runtime paths and restart the C# brain to apply
changes. No model is selected or downloaded on the user's behalf.

## Mode and privacy invariants

The visible modes are `SOL`, `SOL + ASTRA`, `LOCAL`, and `LOCAL — ADULT ROLEPLAY`.
UI chrome always shows the
active brain and whether transport is local or cloud. Each mode fails closed with a
visible availability error when its required runtime is missing. They never silently
fall back to Sol.

The `LOCAL` routing rule is a hard invariant: local-only history,
prompts, generated text, and derived memories cannot enter a cloud request or Astra
review. Provider-specific conversation identifiers are stored separately.

`LOCAL — ADULT ROLEPLAY` is a separate route to the same local llama.cpp backend. A
reversible one-time local preference records that the user and Ella's companion persona
are 18 or older. Enabling it selects and persists the mode for new conversations and
future launches; disabling it removes the mode and returns to LOCAL. The route forces
`LOCAL ONLY` and adds its policy prompt only while the preference is enabled.
The policy permits consensual adult fictional roleplay while retaining boundaries for
minors and age-ambiguous characters, coercion, exploitation, sexual violence, and sexual content involving
identifiable real people. It does not change the ordinary LOCAL prompt or any Codex
cloud prompt, and it does not promise that a selected GGUF model will follow every
request.

## Source layout

- `src/ui/ella-ui`: Qt 6 Widgets application.
- `src/brain/Ella.Brain`: .NET orchestrator service.
- `src/native/audio`: C++ PipeWire capture/playback components.
- `src/inference`: reserved for future embedded llama.cpp/whisper.cpp/TTS libraries.
- `src/ipc`: future shared/generated protocol assets.
- `profiles`: editable personality profiles.
- `data`: runtime databases (ignored by Git).
- `models`: user-supplied model files (weights ignored by Git).
- `tests`: cross-component test assets as later milestones require.

## Milestone sequence

Real provider work starts only after the shell remains green. Subsequent increments
are: supported Sol bridge, Astra reviewer, llama.cpp, PipeWire/whisper.cpp, Chatterbox
then Kokoro, conversational voice, memory/profiles, permissioned tools, and finally
the coding workspace with diffs/tests/review/rollback.

## Milestones 5–7 — local voice pipeline

`ella-audio-capture` is a native PipeWire client that records 16 kHz mono S16LE WAV.
Push-to-talk sends the completed file to `whisper-cli`; the optional whisper VAD model
is passed directly to whisper.cpp. Continuous mode enables a low-cost native amplitude
detector, ending an utterance after speech followed by approximately 900 ms of silence
or after a 30-second ceiling. The UI submits the local transcript to the active brain.

`ITtsEngine` is implemented by `ChatterboxEngine` and `KokoroEngine`. Both invoke an
explicitly configured local executable through an argument list and require a PCM
16-bit WAV. `ella-audio-playback` sends that WAV to PipeWire. Starting a microphone
capture cancels synthesis/playback first, providing interruption. Continuous mode
re-enters listening after response playback completes.

Because the upstream Chatterbox and Kokoro packages do not provide a shared native CLI
contract, Ella defines a small runner boundary instead of embedding Python in the
application. No runner, voice, or weights are bundled. A custom reference voice is
rejected unless the user records an explicit rights/permission acknowledgement.

## Milestone 8 — memory and personality

`SqliteMemoryStore` uses the system SQLite C library through a narrow C# interop layer.
It separates conversations, messages, preferences, memories, tool history, and
model-specific state. Rows carry a `local_only` bit. Cloud history queries include an
explicit `local_only=0` predicate, and a conversation marked local-only cannot later be
downgraded or routed to Sol/Astra.

`PersonalityProfileStore` validates versioned files from `profiles/*.json`. A selected
profile contributes its system prompt, response style, voice controls, permissions,
memory behavior, and review preferences without hard-coding personality in UI logic.

`NaturalConversationStyle` constructs four explicit prompt layers: permanent Ella
personality, current mode/profile, compact conversation state, and shared style constraints.
The state derives tone, topic, continuity, recent statements, recent wording/pet names,
response-length target, and whether clarification is genuinely needed from persisted turns.
Backends generate from those layers; the brain then performs a deterministic naturalness
cleanup before emitting UI deltas. The cleanup removes known purple-prose beats, repeated
pet names and exact phrases, habitual closing questions, and disproportionate length while
preserving structured technical replies. Only the cleaned response enters SQLite and TTS.

## Milestones 9–10 — tools and coding workspace

`ToolRegistry` exposes typed metadata: name, description, parameter schema, risk, and
permission. Profiles grant capabilities. `SYSTEM_CHANGE` and `DESTRUCTIVE` requests
require a fresh UI confirmation; generated prose is never passed to a shell. Fixed
build/test tools use `ProcessStartInfo.ArgumentList` to execute CMake and CTest directly.

The Qt coding panel selects a workspace, lists and opens contained files, edits with an
expected SHA-256 to catch races, previews Git diffs, and shows build/test output. Writes
are atomic and create out-of-tree snapshots. Rollback is a typed destructive tool with
confirmation. Canonical-path and final-symlink checks prevent paths from escaping the
chosen workspace.

## Verification status

- Automated and exercised end to end: UI/brain lifecycle, authenticated IPC, mock token
  streaming, graceful shutdown, SQLite/privacy logic, reviewer loop, local SSE parser,
  tool policy/snapshots, and native WAV capture/playback logic.
- Live verified on this host: GPT-5.6 Sol through the installed authenticated Codex
  app-server; exact Sol/Astra model availability from the app-server catalog.
- Requires user assets before live verification: llama.cpp inference (GGUF), whisper.cpp
  transcription (Whisper model and microphone authorization), and Chatterbox/Kokoro
  speech (compatible runner, weights, and authorized voice).
