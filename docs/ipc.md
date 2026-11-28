# Ella IPC protocol v1

Ella uses UTF-8, newline-delimited JSON (NDJSON) over an `AF_UNIX` stream socket.
Each line is one complete event. Arbitrary text is never interpreted as a command.
Messages are limited to 1 MiB. Binary audio and model data use owner-private files,
not JSON blobs.

## Envelope

```json
{
  "version": 1,
  "type": "response.delta",
  "messageId": "f8c…",
  "conversationId": "a31…",
  "timestampMs": 1789612345678,
  "payload": {
    "delta": "Hello ",
    "sequence": 0
  }
}
```

Required fields are `version`, `type`, `timestampMs`, and `payload`. Message and
conversation IDs are required for chat and response events. Unknown event types are
rejected with a structured error. A peer using an unsupported version receives
`unsupported_version`.

## Lifecycle

| Direction | Event | Purpose |
|---|---|---|
| UI → brain | `hello` | Announces the UI client/version and proves the per-run secret. |
| brain → UI | `hello.ack` | Confirms protocol, backends, voice, profiles, and memory status. |
| UI → brain | `shutdown.request` | Requests graceful service termination. |
| brain → UI | `shutdown.ack` | Confirms that the service will exit. |

## Chat streaming

The UI sends:

```json
{"version":1,"type":"chat.submit","messageId":"m1","conversationId":"c1","timestampMs":1789612345678,"payload":{"text":"Hello Ella","brainMode":"SOL","profileId":"default","localOnly":false,"adultRoleplayEnabled":false}}
```

The brain replies in this order:

1. `response.start` with backend and displayed brain mode.
2. `naturalness.metrics` with length target, tone, repetition, narration, question decision,
   and any blocked recent wording.
3. Zero or more ordered `response.delta` events with the cleaned `delta` and `sequence`.
4. Exactly one `response.end` with `finishReason` and event count, or an `error`.

The brain buffers the model draft until the naturalness cleanup completes, then emits the
cleaned response in bounded chunks. Raw drafts are diagnostic-only and are not persisted,
spoken, or displayed.

The C# router validates `brainMode` before selecting a backend. Local modes are never
implicitly promoted to cloud. `localOnly=true` is accepted only with a local mode; once
a conversation is local-only, later cloud submissions are rejected.

`LOCAL — ADULT ROLEPLAY` is also treated as a local mode and can resolve only to the
llama.cpp backend. It forces `localOnly=true` and requires
`adultRoleplayEnabled=true`, sourced from Ella's persisted local preference. A disabled
preference is rejected before the message is stored or sent to a model. The field has no effect on
`SOL`, `SOL + ASTRA`, or ordinary `LOCAL` prompts.

## Conversation library, workspaces, and memory

| Direction | Event | Purpose |
|---|---|---|
| UI → brain | `library.request` | Requests workspace folders and conversation summaries. |
| brain → UI | `library.snapshot` | Returns persisted workspaces and conversations. |
| UI → brain | `conversation.open` | Loads a conversation and all of its stored messages. |
| brain → UI | `conversation.loaded` | Returns conversation metadata and ordered messages. |
| UI → brain | `conversation.rename` | Changes a conversation title. |
| UI → brain | `conversation.move` | Assigns a conversation to a workspace or general chats. |
| UI → brain | `conversation.delete` | Deletes one conversation and its stored messages. |
| UI → brain | `workspace.add` | Saves a named local project folder. |
| UI → brain | `memory.list` | Requests saved memories. |
| UI → brain | `memory.add` / `memory.delete` | Adds or removes a saved memory. |
| brain → UI | `memory.list` | Returns the current saved-memory list. |

`chat.submit` may include `workspaceId`. The first user message becomes the default
conversation title, and the workspace assignment remains attached to that conversation.

## Voice

| Direction | Event | Purpose |
|---|---|---|
| UI → brain | `voice.capture.start` | Begin PipeWire capture; payload may set `continuous`. |
| brain → UI | `voice.capture.started` | Reports local capture format and mode. |
| UI → brain | `voice.capture.stop` | Stop, finalize WAV, and start local transcription. |
| brain → UI | `voice.capture.stopped` | Reports the transcribing state. |
| brain → UI | `voice.transcription` | Returns local whisper.cpp text. |
| brain → UI | `voice.output.started` | TTS synthesis/playback began. |
| brain → UI | `voice.output.completed` | PipeWire playback completed. |
| UI → brain | `voice.output.stop` | Interrupt speech. |
| brain → UI | `voice.output.stopped` | Confirms interruption. |

No audio bytes cross the IPC socket. Runtime WAV/transcript files live in an
owner-private per-run directory and are deleted after use.

## Rosy clip jobs

| Direction | Event | Purpose |
|---|---|---|
| UI → brain | `rosy.preview` | Resolves source metadata before a clip job starts. |
| brain → UI | `rosy.preview.ready` | Returns title, channel, duration, thumbnail, and canonical URL. |
| brain → UI | `rosy.preview.failed` | Reports a source that could not be linked. |
| UI → brain | `rosy.create` | Starts a private clip job with source, count, and duration. |
| brain → UI | `rosy.job.started` | Confirms the output root and requested settings. |
| brain → UI | `rosy.job.progress` | Reports import bytes, speed, ETA, analysis, and rendering progress. |
| brain → UI | `rosy.job.completed` | Persists and returns ranked clip metadata, preview thumbnails, and local output paths. |
| UI → brain | `rosy.cancel` | Cancels the active Rosy job. |

Rosy media never crosses the socket. For YouTube watch, Shorts, and `youtu.be` sources,
the preview request reads metadata with `yt-dlp` without downloading the full video.
When generation begins, the brain imports a combined MP4 source capped at 720p into the
current private job directory. During import, progress events carry a percentage and a
human-readable status containing downloaded size, estimated total size, speed, and ETA.
It then invokes FFmpeg with structured argument lists, computes a one-second audio-energy
envelope, favors energetic windows with little silence, slices an available YouTube
transcript into short-form timed captions or invokes the configured local whisper.cpp
model as a fallback, and writes captioned vertical MP4 files plus lightweight JPEG previews
under the user-private Rosy output directory. The imported source is deleted when the job
finishes or is cancelled. Only one job runs at a time, but it does not block chat or other
IPC events.

On completion, the same payload is stored as a `rosy.clip-batch` conversation artifact.
`conversation.loaded` returns those artifacts with the text transcript so the UI can
restore playable clip cards. SQLite stores only metadata and paths; MP4 and JPEG files
remain in the private Rosy output directory.

When `semanticRanking=true`, the brain transcribes a larger candidate pool and asks the
explicitly selected Ella brain mode to return a strict ordering of candidate IDs. The
ranking considers hook strength, standalone clarity, specificity, and payoff. LOCAL
uses the configured local model; SOL modes may send candidate transcript text to the
existing Codex-backed cloud route. A failed or malformed model ranking falls back to
local audio ranking without failing the render job.

## Tools

`tool.catalog.request` returns `tool.catalog` with each tool's parameter schema, risk,
and permission requirement. Execution is always structured:

```json
{
  "version": 1,
  "type": "tool.execute",
  "messageId": "request-id",
  "conversationId": "conversation-id",
  "timestampMs": 1789612345678,
  "payload": {
    "name": "project.test",
    "parameters": {},
    "workspacePath": "/absolute/project",
    "profileId": "coding",
    "confirmed": false
  }
}
```

The brain checks the profile permission and canonical workspace path. A high-risk
request returns `tool.confirmation.required`; only a second request with the same
visible details and `confirmed=true` may execute. Activity and results use
`tool.activity.start` and `tool.result`. There is no shell-string event.

## Errors

Errors contain a stable `code` and may carry a human-readable `message` or relevant
metadata. Representative codes include `authentication_failed`, `invalid_json`,
`message_too_large`, `unsupported_version`, `invalid_chat_request`,
`local_only_boundary`, `tool_permission_denied`, and `path_outside_workspace`.

## Security properties

- The socket directory is mode `0700`; the socket is mode `0600`.
- The brain verifies `SO_PEERCRED` against its Unix UID.
- The first event must prove a random per-run secret passed in the brain child's environment.
- The UI chooses a random per-run filename below a per-user runtime directory.
- The brain accepts one authenticated local client and exits with its UI.
- No credentials or tokens are part of this protocol.
- Privileged tool requests use typed schemas, explicit risk metadata, profile
  permissions, fresh confirmation where required, and request/result correlation.
