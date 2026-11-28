# Ella native UI architecture

Ella's presentation remains a C++23 Qt 6 Widgets application. The redesign keeps the
existing C# brain, authenticated Unix socket, model routes, tools, memory, voice, and
settings contracts intact. Visual state is deliberately mapped in the UI rather than
allowing provider strings to drive animation.

## Shell composition

- `MainWindow` owns application wiring, responsive layout, shortcuts, tray behavior,
  and protocol-to-presentation mapping.
- `EllaCoreWidget` is a small custom-painted surface. It draws only its own bounds,
  throttles when inactive, stops when hidden, and changes color/motion by typed state.
- `AnimatedDrawer` provides bounded left/right navigation without permanent columns.
- `ConversationView`, `StatusPill`, and the shared stylesheet provide reusable native
  conversation and status primitives.
- `DesignTokens.hpp` is the source of truth for the lavender/violet palette, three
  glass material strengths, spacing, radii, typography, layout, and motion timing.
- `EllaTheme.cpp` composes those tokens into the application-wide Qt stylesheet so
  shell, navigation, command bar, dialogs, Rosy, menus, and controls cannot drift into
  separate visual themes.
- Raw backend telemetry is isolated in a persistent developer dialog opened with
  `Ctrl+Shift+D`. The ordinary right drawer contains human-readable activity only.

The left drawer contains new-chat and search controls, Rosy, click-to-open Skills and
Memory dialogs, workspace folders, and the persisted conversation list. Selecting a
workspace filters the conversation list and points Ella's file tools at that folder;
conversation menus support rename, move, and delete. The right drawer contains active
work, recent skill, routing, and permission summaries. Both are collapsed by default,
animated through `maximumWidth`, and close automatically on narrow windows.

## Typed presentation state

`PresentationState` is independent of backend wording:

| UI state | Principal input events | Core behavior |
|---|---|---|
| `Idle` | handshake, response/tool/TTS completion | slow teal breathing |
| `Listening` | `voice.capture.started` | cyan waveform and inner pulse |
| `Transcribing` | `voice.capture.stopped` | controlled cyan motion |
| `Routing` | local submission/transcription | violet route transition |
| `Thinking` | `response.start` / streamed deltas | violet orbital movement |
| `Acting` | `tool.activity.start` | amber progress orbit |
| `Speaking` | `voice.output.started` | mint waveform and outward pulse |
| `WaitingForPermission` | `tool.confirmation.required` | amber hold state |
| `Error` | structured `error` | muted red, no flashing |
| `Offline` | socket disconnect/restart | low-motion muted red |

Only `MainWindow::setPresentationState` updates the core and state pill. Backend names,
tool identifiers, and error strings are converted to typed state plus friendly text.

## Responsive and performance behavior

At normal desktop widths, drawers can be opened independently. Below 1180 px they are
closed automatically so the message column and composer remain usable; the verified
minimum window is 900×640 and the target layouts are 1366×768 and 1920×1080.

The core uses a precise 16 ms timer only while its window is visible and active. It
falls back to a coarse 66 ms timer when inactive and stops when hidden or minimized.
No full-window shader, video, blur, or continuously repainted background is used.
Token streaming appends directly to the document without blocking the brain or audio
processes.

The lavender core keeps particle counts bounded and lowers its frame rate when idle,
inactive, or running on battery. `ELLA_REDUCE_MOTION=1` freezes ambient movement while
preserving clear state color and waveform information. Only major surfaces receive the
glass treatment; nested controls use translucent fills rather than additional blur.

## Test-only visual capture

The established headless smoke-test path accepts `ELLA_UI_PREVIEW_STATE` and
`ELLA_SMOKE_SIZE` to capture deterministic UI states. These variables do not inject
activity into a production session and do not alter brain behavior.
