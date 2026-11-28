# Ella

### Local model library

Click **Browse local models** beneath the active brain, choose a downloaded model,
then click **Use locally**. Ella starts a fresh LOCAL conversation and loads the
model on your first message. Your selection is saved; files remain in their
original folders. Switching is blocked during an active response or recording.

Ella discovers GGUF files in `~/models`, `~/Models`, the Hugging Face cache,
`~/.cache/llama.cpp`, `~/.lmstudio/models`, and the current directory's `models/`.
`HF_HOME` and `HF_HUB_CACHE` are respected. **Add folder** remembers other model
locations. **Refresh** finds newly downloaded models. Cache symlinks are supported;
duplicate files, incomplete downloads, vision projectors (`mmproj`) and secondary
split shards are excluded. Discovery verifies the GGUF signature, not full model
compatibility; your installed llama.cpp must support the model's architecture.

The managed local server uses a 4,096-token context and a single inference slot.
GPU acceleration is enabled by default and asks llama.cpp to offload all model layers,
use automatic Flash Attention, and fit the allocation to available VRAM. It can be
disabled in Settings for CPU-only troubleshooting. On Arch, install a matching ggml
accelerator backend such as `ggml-vulkan` or `ggml-cuda`.
Selecting a library model clears a previously configured external endpoint so the
selected file is actually used. To return to an external server, use Settings.
For reasoning models that take a long time before answering, Settings → Local
thinking → Faster replies disables thinking on Ella-managed servers. This optional
control requires a llama.cpp build supporting `--reasoning`; Model default adds no
extra flag and keeps the model's original behavior.

Ella is a native Linux desktop AI assistant, separate from the “Project Ella” Linux
distribution. The application targets Arch Linux and Wayland with a C++23/Qt 6 Widgets
interface, a modern C#/.NET orchestration service, and C/C++ integration for PipeWire,
whisper.cpp, llama.cpp, and native system facilities.

The default `SOL` mode uses the installed, authenticated Codex app-server to reach
GPT-5.6 Sol through the user's ChatGPT account. It does not read browser cookies,
expose account tokens, or silently use API-key billing. Tests use a deterministic mock
backend and never consume hosted-model usage.

Milestones 1–4 are implemented end to end, including live inference with the GGUF
models discovered on this machine. The software paths for Milestones 5–10 are also
present and tested without microphone access: PipeWire capture
and playback, whisper.cpp orchestration, replaceable TTS adapters, continuous-mode VAD,
SQLite memory/profiles, permissioned tools, and the coding workspace. Live voice and
voice output remains unavailable until the user supplies TTS runner executables.

## What works

- Native Qt 6 Widgets shell with a centralized lavender/violet glass design system,
  procedural state-aware Ella Core, spacious streamed conversation, floating command
  bar, compact privacy/model controls, retractable glass navigation and task drawers,
  dedicated developer diagnostics, settings, and system tray support.
- Prominent `SOL`, `SOL + ASTRA`, and `LOCAL` modes with explicit cloud/local status.
- Separate `LOCAL — ADULT ROLEPLAY` mode with a reversible one-time local 18+
  preference, hard local-only routing, and explicit boundaries for consensual adult
  fictional content.
- Typed `ICloudBrain`/`IBrainBackend` boundaries and a GPT-5.6 Sol bridge using the
  Codex app-server's generated JSON protocol and streaming delta events.
- Read-only Codex sandbox, no approvals, ephemeral provider threads, and automatic
  rejection of unsolicited tool/permission requests in conversation mode.
- Bounded `SOL + ASTRA` review/revision pipeline with a configurable maximum of three
  cycles and deterministic review-loop tests.
- Independent loopback-only llama.cpp backend with SSE streaming, private conversation
  state, owned server lifecycle, and native Settings fields for a user-supplied GGUF.
- UI-owned C# brain process with a private Unix domain socket.
- Versioned, authenticated structured NDJSON messages, Linux peer-credential checks,
  and incremental response events.
- Native PipeWire microphone capture and PCM WAV playback helpers; local whisper.cpp
  push-to-talk, speech/silence detection, continuous listen-again mode, and voice
  interruption orchestration.
- `ITtsEngine` with Chatterbox as the preferred engine and Kokoro fallback. Adapters use
  direct argument arrays (never a shell), require an explicit rights acknowledgement
  for custom voice references, and accept any compliant local runner.
- SQLite conversation/tool/model-state schema with cloud/local labels and a query-level
  exclusion of `LOCAL ONLY` content from cloud history.
- ChatGPT-style conversation library with search, rename, move, delete, and full message
  restoration. Workspace folders behave like projects and keep their own conversations
  and selected local folder together. Skills and saved memories stay in click-to-open
  dialogs instead of permanently occupying the sidebar.
- Editable personality profiles loaded from `profiles/*.json` and applied to both cloud
  and local brains.
- A natural-conversation pipeline separates permanent personality, active mode/profile,
  compact recent conversation state, and reusable style constraints. It targets short,
  dialogue-first replies by default and removes repeated pet names, canned follow-up
  questions, purple prose, and unnecessary narration before text reaches the chat.
- Structured tool catalog with risk levels and profile permissions. The coding panel
  browses/edits project files, checks file hashes, creates rollback snapshots, previews
  Git diffs, and runs fixed CMake/CTest commands after confirmation.
- Rosy, Ella's private single-user clip studio, accepts YouTube links, local videos,
  and direct media links, analyzes the audio envelope to favor energetic low-silence
  moments, can ask Ella's selected brain to rank candidate transcripts for hook,
  standalone clarity, and payoff, renders multiple 9:16 MP4 clips in the
  background, reuses an available YouTube transcript or falls back to Ella's configured
  local whisper.cpp model, burns bold short-form timed captions into the video, and
  preserves the complete source frame over a blurred vertical background so multiple
  speakers remain visible, presents the results as navigable thumbnail cards, streams job progress
  through Ella's authenticated IPC channel, and saves results under `~/Videos/Rosy`.
- Mock C# backend for deterministic offline tests.
- Graceful shutdown request plus bounded cleanup fallback; no intentionally detached
  brain process.
- Automated brain self-test and headless UI/brain end-to-end streaming test.

See [architecture](docs/architecture.md), [IPC protocol](docs/ipc.md), and
[security model](docs/security.md). The native presentation structure and typed state
mapping are in [UI architecture](docs/ui-architecture.md).

## Arch Linux dependencies

On an up-to-date Arch Linux system:

```bash
sudo pacman -S --needed base-devel cmake ninja qt6-base dotnet-sdk \
  libpipewire pipewire sqlite libportal llama-cpp whisper-cpp ffmpeg
```

The current project targets .NET 10 (`net10.0`), which is the `dotnet-sdk` version in
the Arch repositories at the time of this milestone. Verify the environment with:

```bash
cmake --version
g++ --version
dotnet --info
pkg-config --modversion Qt6Widgets Qt6Network libpipewire-0.3
```

No weights are bundled. Large model files under `models/` are excluded from Git.

For hosted SOL mode, install/sign in to a Codex build that provides `app-server`:

```bash
codex login status
codex app-server --help
```

Ella also recognizes the Codex binary bundled with the ChatGPT desktop application at
`/usr/lib/chatgpt/resources/codex`. Override discovery with `ELLA_CODEX_PATH`.

For LOCAL mode, install llama.cpp and select any compatible GGUF you legally possess:

```bash
sudo pacman -S --needed llama-cpp
```

Open **Settings**, choose the GGUF and optionally `llama-server`. Ella binds an owned
server to `127.0.0.1` only. Alternatively set `ELLA_LLAMA_ENDPOINT` to an existing
loopback HTTP server; non-loopback addresses and HTTPS endpoints are rejected.

For local speech input, select a whisper.cpp model in **Settings**. Ella records 16 kHz
mono PCM through PipeWire, then runs `whisper-cli` locally. An optional whisper.cpp VAD
model can be selected for transcription; conversational mode also uses a lightweight
native speech/silence detector to end each utterance.

Voice output is disabled until a local runner is configured. A Chatterbox or Kokoro
runner must accept this stable process contract:

```text
runner --text-file INPUT.txt --output OUTPUT.wav \
  --speed N --expressiveness N --emotional-intensity N [--voice AUTHORIZED_FILE]
```

The output must be a PCM 16-bit mono or stereo WAV. Configure the executable in
**Settings**, enable voice output, and—only for a custom reference voice—confirm that
you have the rights or permission to use it. Chatterbox is preferred; Kokoro is the
fallback. The repository does not bundle model weights or a Python wrapper.

## Build and test

```bash
./scripts/build.sh
```

The script configures a Debug build with Ninja, publishes `Ella.Brain`, builds the Qt
application, and runs all CTest tests. The equivalent manual commands are:

```bash
cmake -S . -B build -G Ninja -DCMAKE_BUILD_TYPE=Debug -DELLA_BUILD_TESTS=ON
cmake --build build --parallel
ctest --test-dir build --output-on-failure
```

Expected tests:

- `brain-self-test`: validates protocol serialization and multi-event mock streaming.
- `model-library-discovery`: validates GGUF discovery, cache symlinks, deduplication,
  projector filtering, split shards, and invalid-file rejection.
- `model-library-ui-switching`: opens the native model library, selects a model,
  restarts the brain, completes a LOCAL turn, and switches again.
- `milestone1-ui-brain-streaming`: launches the real Qt executable headlessly, starts
  the real C# service, performs a handshake, submits text, requires response start,
  delta, and end events, then verifies that the brain exits during UI shutdown.
- `local-adult-roleplay-confirmed`: enables the isolated adult-roleplay preference,
  restores it as the selected mode, and verifies a complete local-only streamed turn.
- `desktop-entry-valid`: validates the configured freedesktop launcher entry.
- `native-audio-self-test`: validates the capture WAV header format without opening a device.
- `native-playback-self-test`: validates the accepted TTS WAV parser.

The brain self-test additionally covers Sol/Astra revision flow, llama.cpp SSE parsing,
reasoning-only and empty-response rejection through the real Unix-socket protocol,
whisper JSON parsing, profile loading, SQLite `LOCAL ONLY` filtering, structured TTS
arguments, workspace containment, file snapshots, and rollback.

To stage or install the desktop entry, scalable Ella icon, binaries, brain runtime, and
profiles:

```bash
cmake -S . -B build -G Ninja -DCMAKE_BUILD_TYPE=Release \
  -DCMAKE_INSTALL_PREFIX=/usr
cmake --build build --parallel
DESTDIR="$PWD/package-root" cmake --install build
```

Remove `DESTDIR=...` (and run with appropriate package-manager/root permissions) for a
direct installation. Packaging is preferable on Arch so installed files remain tracked.

## Run

From a graphical Wayland or X11 session:

```bash
./scripts/run.sh
```

This checkout is also installed for the current user. Open your application launcher,
search for **Ella**, and click it. For a per-user installation, configure the final
prefix before building so the generated launcher contains the correct absolute binary
path:

```bash
cmake -S . -B build -G Ninja -DCMAKE_BUILD_TYPE=Release \
  -DCMAKE_INSTALL_PREFIX="$HOME/.local"
cmake --build build --parallel
cmake --install build
update-desktop-database "$HOME/.local/share/applications"
```

The desktop launcher detects a per-user .NET installation at `~/.dotnet` as well as
the standard system location.

Enter a message and press **Send** or **Ctrl+Enter**. In `SOL` mode, the C# brain opens
an ephemeral Codex thread pinned to `gpt-5.6-sol`; app-server delta notifications appear
incrementally. Closing Ella shuts down both the brain and app-server processes.

Enable **Ella menu → Developer → Naturalness Debug** to inspect the response-length
target, detected tone, repetition score, narration percentage, follow-up-question decision,
and wording blocked because it was recently repeated.

Open **Rosy clip studio** from Ella's left drawer or the top-right menu. Paste a YouTube
watch, Shorts, or `youtu.be` link and Rosy first links it and shows its thumbnail, title,
channel, and duration without downloading the full video. You can also choose a local
video. Once the source is ready, select the number and length of clips, then generate.
Use each finished clip card to play the clip or reveal its file, use Previous/Next to
move through a batch, or open the whole output folder. Rosy imports a bandwidth-friendly combined
YouTube stream capped at 720p with `yt-dlp`, displays download size, speed, ETA, and
percentage while it runs, removes the temporary source after rendering, and keeps the
finished clips on this computer. Set `ELLA_ROSY_OUTPUT_DIR` to change the private output
folder. Set `ELLA_YTDLP_PATH` only when `yt-dlp` is installed in a non-standard location.
Each completed batch is also attached to the active Ella conversation as lightweight
metadata pointing to the local clips and thumbnails. Reopening that conversation restores
the playable Rosy cards without storing large video blobs inside the conversation database.
For YouTube sources, **Burn timed captions** first reuses the video's English timed
transcript when one is available. Local videos and YouTube videos without a usable
transcript fall back to the configured local whisper.cpp model. Temporary caption files
stay on this computer and are removed after rendering.
Rosy's optional **Ella ranking** uses the currently selected brain. `LOCAL` keeps the
candidate transcripts on-device; `SOL` and `SOL + ASTRA` send only those candidate
transcripts through Ella's existing authenticated ChatGPT/Codex connection. If the
selected brain is unavailable or returns an invalid ranking, Rosy falls back to its
local audio ranking and still completes the job.

For consensual adult fictional roleplay, enable the one-time 18+ preference under
**Settings → Adult Roleplay**. Ella then selects **LOCAL — ADULT ROLEPLAY**, remembers
it for new conversations and future launches, and forces those conversations to remain
local. Disable the same setting at any time to remove that mode and return to LOCAL.
The mode does not affect SOL/cloud prompts, and the selected GGUF model may still apply
its own learned behavior or decline a request; Ella does not label every local model as
uncensored.

On Wayland, **Settings → Wayland shortcut** can request a compositor-approved global
activation shortcut through the XDG GlobalShortcuts portal. Ella suggests
`Super+Space`; the compositor/user decides the final assignment. The feature is off by
default and is omitted automatically when libportal is unavailable.

To run without any hosted request:

```bash
ELLA_BRAIN_BACKEND=mock ./scripts/run.sh
```

For an explicit repeat of the end-to-end proof:

```bash
QT_QPA_PLATFORM=offscreen \
  ./build/src/ui/ella-ui/ella-ui --smoke-test \
  --brain ./build/brain/Ella.Brain
```

For a temporary boundary-by-boundary streaming trace, enable diagnostics only for that
run. The log includes prompts and model output, so store it somewhere private and remove
it after troubleshooting:

```bash
ELLA_DIAGNOSTICS=1 \
ELLA_DIAGNOSTIC_LOG="$XDG_RUNTIME_DIR/ella-streaming.log" \
./scripts/run.sh
```

The trace records UI submission, IPC send/receive, llama-server arguments and stderr,
HTTP/SSE input, parsed chunks, response events, final text, and completion or error.

## Repository map

```text
Ella/
├── CMakeLists.txt
├── docs/                       architecture, IPC, security
├── profiles/                   editable JSON personality profiles
├── src/
│   ├── ui/ella-ui/             C++23 / Qt 6 Widgets
│   ├── brain/Ella.Brain/       C# / .NET service
│   ├── native/audio/           PipeWire capture and playback
│   ├── inference/              reserved for embedded inference libraries
│   └── ipc/                    reserved for generated protocol assets
├── data/                       runtime state; databases ignored
├── models/                     user-provided weights; ignored
├── tests/
└── scripts/
```

## Provider policy and roadmap

Sol is Ella's primary hosted brain through the installed Codex app-server and its
existing ChatGPT sign-in. ChatGPT-specific behavior remains behind `ICloudBrain`.
Ella does not scrape chatgpt.com, copy browser cookies, or silently switch to API
billing. Astra is an opt-in reviewer, not the conversational model, with a default
maximum of three revision cycles.

The independent local path uses llama.cpp with user-chosen compatible GGUF files.
Local conversations never enter the cloud or Astra review. PipeWire audio and
whisper.cpp transcription stay local. Chatterbox/Kokoro are local, replaceable output
engines and are not told which brain produced the text. See `docs/architecture.md` for
the exact milestone and verification status.
