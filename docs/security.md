# Security model

## Trust boundaries

The Qt UI and C# brain run as the signed-in Unix user but remain separate processes.
The local socket is not a remote-control API: it is placed in a user-private runtime
directory, has owner-only permissions, uses a random per-run name, accepts one client,
and disappears during shutdown. The brain verifies `SO_PEERCRED` against its own UID,
and the UI generates a random per-run authentication secret inherited by its brain
child. Authentication failure closes the connection.

Cloud providers, local model runners, speech engines, and tools are untrusted adapters
behind narrow interfaces. Provider output is data. It cannot directly invoke a shell,
edit a file, or change the system.

## Data rules

- ChatGPT credentials are never requested by Ella, copied from browsers, or logged.
- Supported account-backed Codex integration is isolated behind `ICloudBrain`.
- No unsupported browser automation or cookie extraction is permitted.
- `LOCAL ONLY` content and derived memory must be excluded at the storage query layer
  from every cloud prompt and Astra review.
- Ella stores no ChatGPT credential. Future Ella-owned secrets must use Secret
  Service/libsecret or another supported Linux credential store, never plaintext.
- Model weights are user-owned external assets and are ignored by Git.

## Tool policy

Every tool request includes a tool identifier, schema-described arguments, risk
level, required permissions, and correlation ID. The policy levels are `READ_ONLY`,
`SAFE_WRITE`, `SYSTEM_CHANGE`, and `DESTRUCTIVE`. Destructive operations require a
fresh, explicit user confirmation. `SYSTEM_CHANGE` actions also require confirmation.
Generated assistant text is never executed as a shell command; fixed executables receive
separate argument-list entries.

Coding changes will use inspect → plan → diff → apply → build/test → review. Git or
explicit snapshots provide rollback where practical. Astra review does not grant
permission and cannot override a denied local action.

Canonical paths and resolved symlink targets must remain below the selected workspace.
Text reads are capped at 1 MiB. Writes use a same-directory temporary file, expected
SHA-256 when available, atomic replacement, and an out-of-tree rollback snapshot.
Tool requests and outcomes are recorded in SQLite.

## Local data and voice

SQLite files are owner-readable/writable only. Every message carries mode/local-only
metadata. Cloud prompt-history queries contain `local_only=0`; a local-only conversation
cannot be downgraded to cloud. Local llama.cpp endpoints must be plain HTTP loopback.

The separate `LOCAL — ADULT ROLEPLAY` mode has the same storage and routing isolation
as LOCAL and additionally requires a reversible local preference confirming that the
user and Ella's companion persona are 18 or older. Its prompt requires every other
participating character to be an unambiguous fictional adult and retains boundaries against minors,
age-ambiguous characters, coercion, exploitation, sexual violence, and identifiable
real-person sexual content. That prompt is never attached to cloud requests or ordinary
LOCAL conversations.

Microphone audio and transcripts live below the private runtime directory and are
deleted after transcription. TTS runners receive text through a private temporary file,
not a shell argument. Custom voice references require an explicit user rights/permission
acknowledgement. Starting capture cancels active speech before opening the microphone.

Rosy source media and rendered clips never cross the IPC socket. YouTube sources are
imported into the private job directory and the temporary source is deleted after the
job finishes or is cancelled. Temporary caption audio and SRT files are also deleted
after rendering. YouTube caption tracks are fetched directly with the authorized source
import; audio analysis and whisper.cpp fallback caption generation are local. Optional
semantic ranking follows the explicitly selected brain:
LOCAL keeps candidate transcripts on-device, while SOL modes may send candidate
transcript text through the existing authenticated Codex route. Semantic failure falls
back locally and cannot authorize tools or system changes.
Completed Rosy batches are linked to their originating conversation through local SQLite
artifact metadata. The database contains file paths and clip details, not video bytes.

## Test mode

Automated tests force the deterministic mock brain and do not consume hosted-model
usage. They do not open the microphone, play speakers, or require model weights. Native
audio tests validate WAV parsing/format behavior without touching a device.
