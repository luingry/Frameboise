# Frameboise: implementation plan

Frame + framboise. Written on 2026-12-26 for whoever implements it, with no other context needed.

## Status

| Phase | Delivers | State |
|---|---|---|
| Brand | Name, vector logo, rasters, catalog tile | **Done** |
| 0 | Scaffold and three risk probes | Pending |
| 1 | Module shell: shortcuts, settings, page | Pending |
| 2 | Capture and selection overlay | Pending |
| 3 | Editor core: view, zoom, selection, undo, copy, save | Pending |
| 4 | All annotation tools | Pending |
| 5 | Adaptive detection of elements | Pending |
| 6 | Video recording engine | Pending |
| 7 | GIF | Pending |
| 8 | Audio | Pending |
| 9 | Games and hardening | Pending |
| 10 | Package, CI, catalog | Pending |

Phases 0 to 4 already make a useful screenshot tool. Each phase ends with something the owner can test in the host.

## 1. What the owner asked for

**Capture**

- R1. Screenshot, video and GIF, of the full screen or of a chosen part.
- R2. Each of the three has its own configurable shortcut.
- R3. Any of them first previews the area to be captured. The preview adapts: it recognizes windows and elements and wraps the one nearest the mouse. Click and drag selects a free area instead.
- R4. Works in games.

**Screenshot editor**

- R5. Opens automatically and fast after the capture, almost full screen, not zoomed by default. Ctrl + wheel zooms.
- R6. Toolbar at the top: pencil, rectangle, ellipse (Shift locks a circle), crop, blur, arrow, step, text.
- R7. Step: each click adds a numbered marker that increments; a tip can be pulled out of the circle to any point.
- R8. Text: font family, size, bold, italic, underline, strikethrough.
- R9. Blur: select an area; it applies on release.
- R10. Color picker for pencil, rectangle, ellipse and step. Rectangle and ellipse also have outline style (dotted, dashed, solid), thickness, outline color and background color, including none.
- R11. Arrow styles: solid, dotted, dashed. The solid one has personality: a trail that ends in a thin point and a subtly rounded head. The plain, classic arrow stays selectable.
- R12. With a tool active, the wheel controls its size: line thickness (pencil, rectangle, ellipse, arrow), blur intensity, step circle size, text size.
- R13. Save (asks where) and Copy buttons in the toolbar. Elements stack; Ctrl + C copies the edited result.
- R14. Every element can be clicked, then moved, resized or edited, like a Photoshop layer.

**Recording**

- R15. Encoded to its final form while recording, so stopping has no processing step.
- R16. As efficient as possible; the cost must not be perceptible.

**Overall**

- R17. Ultra light. Rust is acceptable where its advantage is very large, with the same interface and features.
- R18. Files as small as possible with no perceptible loss of quality: images, video and GIF.

## 2. Decisions

### Stack: C#/WPF for everything visible, Rust only for the recorder

| Part | Where | Why |
|---|---|---|
| Shortcuts, overlay, editor, settings | C#/WPF, net48, inside the host process | The runtime and design system are already loaded there, so idle cost is close to zero. A Rust UI would rebuild text editing, pickers and the whole design system for no perceptible gain. |
| Recording | `frameboise-engine.exe`, Rust, one crate (`windows`) | No GC pauses during a game, direct access to D3D11, DXGI and Media Foundation without hand-written COM interop, crash isolation from the host, and a small exe that only runs while recording. |

Measured on the owner's PC (Ryzen 5 5600X, RTX 3060 Ti, 2560x1080 primary, 4480x1146 virtual desktop):

| Probe | Result | Consequence |
|---|---|---|
| GDI copy of the whole virtual desktop | 28 to 40 ms, 68 ms the first time | Fast enough for screenshots, in process |
| Create a D3D11 device | 185 to 209 ms | Too slow for the shortcut path; do not start the engine for ordinary screenshots |
| Duplication, first frame, readback | 12 to 25 ms after the device exists | Good fallback when GDI returns black |
| Desktop Duplication + NVENC, 60 fps (through ffmpeg) | **0.85%** of total CPU, encoder at about 20% | The recording design |
| GDI + x264, 60 fps (through ffmpeg) | **16.4%** of total CPU | What the design avoids |
| Media Foundation hardware encoders found | NVIDIA H.264 and HEVC; no AV1 | H.264 is the default |
| Probe exe in Rust with all of the above | 136 KB | Size is not a concern |

These are single short runs, enough to choose a design, not benchmarks. The game impact is unmeasured (phase 9).

### Other decisions

| Topic | Decision |
|---|---|
| Shape | SwissTechKnife module only, `activation: startup`, `loadMode: memory`. No standalone app. A DevHost runs it during development, as in Tamarillo. |
| Default shortcuts | Screenshot `Ctrl+PrtSc`, video `Shift+PrtSc`, GIF `Ctrl+Shift+PrtSc`. Plain `PrtSc` belongs to the Windows 11 Snipping Tool unless the user turns that off. Avoid Ctrl+Alt defaults: that is AltGr on ABNT2 keyboards. |
| Shortcut mechanism | `RegisterHotKey` on a message-only window. No keyboard hook, so there is nothing at idle and nothing for an anti-cheat to object to. |
| Stopping a recording | The same shortcut that started it, or the pill's Stop button. |
| "No zoom" when the image is larger than the window | Opens at 100% (one image pixel per screen pixel) when it fits. When it does not, as with a full-screen capture, it opens fitted. `Ctrl+0` fits, `Ctrl+1` is 100%. |
| Recording area | One monitor per recording. A selection across two monitors is clamped to the one holding most of it. Screenshots may span monitors. |
| Recording files | Written straight to `Videos\Frameboise` (configurable). After stopping, a card offers Open, Copy file, Save as and Delete. |
| Ctrl + C in the editor | Copies and keeps the editor open. A setting closes it after copying (off by default). |
| Audio | Not in the request, but expected in game video: system sound on, microphone off, both switchable. GIF has none. |
| File size (R18) | Quality is fixed at "no visible difference" and size is what gets minimized, never the reverse. Targets and techniques in 4.8. |
| Video format | Always `.mp4`, whatever the codec or setting (owner's requirement). |
| Video codec | H.264 by default, because it plays and uploads everywhere. A **Smaller files (HEVC)** setting appears when the GPU supports it, with a note that some browsers and apps do not play it. |
| Undo and redo | Added: an editor with stacked elements needs it. |
| Not in scope | Cloud upload, OCR, scrolling capture, webcam, instant replay buffer, rotation of elements, AV1 output. |

## 3. Architecture

```
Ctrl+PrtSc -> HotkeyWindow -> CaptureController (host UI thread)
                                |- ScreenGrabber: GDI copy of all monitors        ~30 ms
                                |- OverlayWindow, one per monitor, shows the frozen image
                                |     '- DetectionService (background): windows -> UIA -> visual
                                |- screenshot -> EditorWindow -> clipboard / file
                                '- video, GIF -> unfreeze -> RecorderSession
                                                    | stdin: stop, pause, resume, discard
                                                    v stdout: one JSON event per line
                                       frameboise-engine.exe (exists only while recording)
                                       duplication -> GPU crop/scale/NV12 -> hardware encoder -> MP4
                                                   '-> GPU scale -> readback -> palette -> GIF
```

```
Frameboise/
  engine/                     Rust: main.rs capture.rs convert.rs encode.rs mp4.rs gif.rs audio.rs ipc.rs
  src/Frameboise/
    FrameboiseModule.cs       IBackgroundModule, IModuleSettings, IModuleTrayMenu
    CaptureController.cs      the state machine: Idle, Selecting, Editing, Recording
    Core/                     Settings, Strings, Shortcut, Diagnostics
    Capture/                  ScreenGrabber, MonitorInfo, FullscreenState
    Detection/                WindowProvider, UiaProvider, VisualProvider, DetectionService
    Overlay/                  OverlayWindow, SelectionVisual
    Editor/                   EditorWindow, EditorCanvas, EditorState, Elements/, Tools/, Toolbar/, Export
    Recording/                RecorderSession, RecordingPill, RecordingFrame, ResultCard
    Native/  Theme/  Views/   P/Invoke; Brand, Tokens, Icons, Controls; HomeView, SettingsView
  src/Frameboise.DevHost/     runs without the host; --snapshot <dir> [en|pt-BR]
  tests/Frameboise.Tests/
  scripts/                    build, pack, render-brand, update-sdk
```

Tamarillo (`../Tamarillo`) is the closest sibling: copy its project files, `build.ps1`, `pack.ps1`, DevHost, `SettingsStore`, `Theme.cs`, completion card pattern and release workflow. Use Clicket or the host for the two-language `Strings`, because Tamarillo's UI is Portuguese only.

### Budgets

| Moment | Budget |
|---|---|
| Idle | 0% CPU, 0 timers, 0 hooks, 0 child processes, under 5 MB added to the host |
| Shortcut to preview visible | 100 ms, p95 |
| Selection released to editor painted | 150 ms, p95 |
| Zoom, drag, draw | One frame; no gap over 25 ms on a 2560x1080 image |
| Blur after release | 50 ms for a 1000x600 area |
| Ctrl + C | Image available in 100 ms |
| Recording 1080p at 60 fps | Under 3% of total CPU, under 120 MB, under 3% fps loss in a game |
| Stop to playable file | 300 ms, whatever the length |

Log these timings behind an environment variable (`FRAMEBOISE_TRACE=1`) so regressions are measured, not felt.

## 4. Specification

### 4.1 Selection overlay (R1, R3)

1. On the shortcut, grab every monitor first, then show the overlay with that frozen image. Menus, tooltips and hover states survive because the grab comes before any window appears.
2. One borderless, opaque, topmost window per monitor, not one large window: monitors can have different DPI. Create them at `ApplicationIdle` after start and keep them hidden. Disable DWM transitions and cloak them until the first frame is painted, so nothing flashes.
3. Use a DIB section shared with WPF (`CreateBitmapSourceFromMemorySection`) to avoid a copy. Release all of it when the overlay closes.
4. The area outside the candidate is dimmed. The candidate rectangle **glides** between targets (`Motion.Fast`) instead of jumping. A label shows its size in pixels.
5. Input:

| Action | Result |
|---|---|
| Move | Preview wraps the recognized area under the mouse |
| Wheel | Up selects the containing area, down returns to the smaller one |
| Click | Accepts the preview |
| Drag over 4 px | Free selection; Shift for a square, Space moves it while dragging |
| Enter | The whole monitor under the mouse |
| Esc, right click | Cancels |

6. All geometry is in physical pixels; convert to WPF units only when drawing. Test with 100% and 150% monitors and negative coordinates.
7. Give focus back to the previous window when the overlay is canceled.

### 4.2 Adaptive detection (R3)

Three providers feed one list of nested rectangles. The preview uses the smallest one under the mouse that is at least 24x24 px, with hysteresis so it does not flicker at edges.

| Provider | How | When |
|---|---|---|
| Windows | `EnumWindows` in z-order at grab time, `DWMWA_EXTENDED_FRAME_BOUNDS`, skipping cloaked and minimized windows, plus child windows | Ready before the overlay shows; always available |
| UI Automation | COM `IUIAutomation` on an MTA background thread. Start from the window's handle and descend by bounding rectangle with a `CacheRequest`. Do not use `ElementFromPoint`: it would hit the overlay | On hover, per window, cached. 150 ms budget; late results are dropped |
| Visual | On the frozen image: downscale, edge map, long horizontal and vertical runs, closed rectangles around the mouse | Games, canvases, elevated apps and anything UIA does not describe |

The screen is frozen, so results belong to the moment of the grab. UIA wakes accessibility in Chromium apps, which costs them something: query only the window under the mouse, never all of them. A **Recognize elements** setting turns UIA off.

### 4.3 Editor (R5 to R14)

**Window.** 94% of the work area of the monitor captured, custom title bar, opens at its final size. The image paints first; the toolbar's heavier parts (font list, pickers) are created on first use.

**State.** `EditorState` is immutable: base image, crop rectangle, ordered list of elements. An edit creates a new state; undo and redo are a stack of states. The base image is never modified, so every edit stays reversible, crop and blur included.

**Rendering.** One `EditorCanvas` with a `DrawingVisual` per element; only the changed one redraws. Zoom and pan are a transform. Nearest-neighbor at 100% and above, high quality below.

**Toolbar.** Fixed height, at the top: tools on the left, options of the active tool in the middle (they cross-fade when the tool changes), undo, redo, zoom level, Save and Copy (primary) on the right. Below about 1100 px wide, options move to a second row.

| Tool | Key | Options | Wheel (range) |
|---|---|---|---|
| Select | V | Options of the selected element | Scrolls the view |
| Pencil | P | Color, thickness | Thickness (1 to 40 px) |
| Rectangle | R | Outline style, thickness, color, background or none | Thickness (1 to 40 px) |
| Ellipse | E | Same as rectangle; Shift locks a circle | Thickness (1 to 40 px) |
| Arrow | A | Style (Frameboise, classic, dashed, dotted), color, thickness | Thickness (2 to 40 px) |
| Step | S | Color, size, next number | Circle (20 to 120 px) |
| Text | T | Family, size, bold, italic, underline, strikethrough, color | Size (8 to 200) |
| Blur | B | Intensity | Intensity (4 to 60 px) |
| Crop | C | Apply, cancel | Scrolls the view |

- Outline styles are solid, dashed and dotted; dotted uses round caps with zero-length dashes.
- Each tool remembers its own options between sessions. The wheel shows the new value by the cursor, with a ring at the real size.
- The color picker has a row of swatches, recent colors and a custom picker (field, hue, hex). It is our own control, not the system dialog.
- Ctrl + wheel always zooms around the mouse, with any tool (10% to 1600%). Space + drag or middle drag pans.

**Selecting versus drawing (R14).**

- A click without a drag on an element selects it, with any tool active.
- A drag that starts on the selected element moves it; anywhere else it draws.
- Only a click on empty space creates a step or a text.
- Selected: eight handles; Shift keeps the ratio, Alt resizes from the center, arrow keys nudge 1 px (Shift, 10 px).
- Arrows and step tips show their end points instead of a box. The arrow also has a middle handle for its curve.
- Text resizes its font size from the corners. Double click edits it.
- With an element selected, toolbar options and the wheel change that element.
- Delete removes; Ctrl + D duplicates; Ctrl + `[` and `]` change the order.

**Pencil.** Collect raw points, simplify on release (Ramer-Douglas-Peucker, 0.75 px) and smooth with Catmull-Rom converted to Bezier.

**Frameboise arrow.** One closed, filled shape, not a line with a triangle:

- Centerline: quadratic Bezier from tail to tip, bowed to one side by 8% of its length by default. The middle handle changes that; 0 is straight.
- Trail: starts at a point and widens to `W` at the neck, following `W * t^0.75`.
- Head: length `3.6 W`, at most 45% of the arrow; half width `1.9 W`; back edges swept in by 25% of the head length.
- Tip and barbs subtly rounded (radius about `0.35 W`) by widening the outline with a round join in the same color.
- `W` is the tool's thickness. Check very short, very long and near-vertical arrows in a snapshot sheet.

The classic style is a straight shaft with a plain triangular head. Dashed and dotted use the classic shape, with the head always solid.

**Step.** A click places a circle with the next number. Dragging out of the circle while placing it, or later from its handle, pulls a tapered tip to any point; dragging back inside removes it. Digit color is black or white by contrast. Deleting a step renumbers the ones after it.

**Blur.** Applied on release, to whatever is below it in the stack, off the UI thread: downscale, three box-blur passes, edge clamping. Latest request wins while moving or using the wheel. The minimum intensity scales with the area so that blurred text cannot be read back at low settings.

**Crop.** Draw, adjust with handles, Enter or Apply. Outside is dimmed. The crop stays editable.

**Text.** Edits in place, with a transparent text box in the final font and scale. Esc finishes the edit first. While typing, Ctrl + C copies the text selection and the wheel still changes the size.

**Output (R13).**

- Render at image resolution, whatever the zoom, through the same drawing code as the screen.
- Clipboard: `PNG` and `CF_DIBV5`, with retries while another app holds it. Confirm with a short in-window message.
- Save: system save dialog, PNG by default, JPEG optional, last folder remembered. Saved files use the compact encoder in 4.8; the clipboard uses the fast one. Name: `Frameboise 2026-12-26 14.03.22.png`. Write to a temporary file, then rename.
- Closing with edits that were neither copied nor saved asks once, inside the window.

### 4.4 Recording interface

- After the selection the screen unfreezes and recording starts at once. A countdown (3 s) is a setting, off by default.
- Click-through corners mark the area, just outside it. A small pill shows a red dot, time, file size, Pause, Stop and Discard (second click confirms).
- Both use `SetWindowDisplayAffinity(WDA_EXCLUDEFROMCAPTURE)` (Windows 10 2004 and later) so they never appear in the recording. On older systems, keep them outside the area.
- When the area is the whole monitor, the pill goes to another monitor; with only one, it is hidden and the shortcut stops the recording.
- When it ends, a card shows a thumbnail with Open, Copy file, Save as (a rename when on the same volume) and Delete.

### 4.5 Engine (R15, R16)

```
frameboise-engine.exe record --kind mp4|gif --out <path> --monitor <device name>
      --rect x,y,w,h --fps N --quality N --cursor 0|1 --audio none|system|mic|both [--max-width N]
frameboise-engine.exe shot --monitor <device name>      raw BGRA to stdout, for exclusive full screen
frameboise-engine.exe probe                             encoders and monitors as JSON
```

Events: `started`, `progress` (once per second), `warning`, `stopped` (path, duration, bytes, dropped frames), `error` (code, message). When stdin closes, because the host exited or crashed, the engine finalizes the file and exits. Do not put it in a kill-on-close job: that would cut the finalization.

**Capture.** DXGI Desktop Duplication on the adapter that owns the monitor. It delivers only changed frames, so a still screen costs almost nothing. Draw the pointer from its shape metadata. Recreate on `DXGI_ERROR_ACCESS_LOST` (mode change, UAC, full-screen switch) and keep the file going. If duplication is unavailable, as on some hybrid-GPU laptops, fall back to Windows.Graphics.Capture.

**Video.**

1. Copy the region to a pool of 4 to 6 GPU textures. If the pool is full, drop the frame and count it; never queue without limit or stall the game.
2. Convert to NV12 (BT.709, limited range) and scale with the D3D11 video processor. Even dimensions.
3. Encode with the vendor's asynchronous H.264 encoder through Media Foundation, on the same D3D11 device, with no copy to system memory. High profile and constant quality, so a still screen spends almost nothing and motion gets what it needs. Compression settings in 4.8.
4. Try NVIDIA, AMD and Intel through one code path. Without hardware, use Microsoft's software encoder at up to 30 fps and send a `warning`.
5. Timestamps come from the capture (QPC). Variable frame rate, capped at the chosen fps, with at least one frame per second.

**MP4 that is ready when it stops.** Write it as OBS's Hybrid MP4 does: a fragment every 2 s during recording, so a crash loses at most that; on stop, append a complete `moov` index and turn the placeholder at the start into one large `mdat` header that covers the fragments. Players see an ordinary MP4 and nothing is copied, so the time does not depend on the length. The muxer is ours, for H.264 and AAC only. References: [OBS article](https://obsproject.com/blog/obs-studio-hybrid-mp4) and [pull request](https://github.com/obsproject/obs-studio/pull/10608); confirm the byte layout there before writing it. OBS is GPL: learn the format, do not copy code. If this stalls, a Media Foundation sink writer with plain MP4 also finishes quickly but loses the file on a crash.

**GIF.** No GPU encodes GIF, so it is compressed on the CPU while recording and the file only needs its trailer on stop.

- Scale on the GPU, then read back only the changed rectangle.
- One below-normal thread builds a palette of up to 256 colors per changed area (histogram and median cut), reuses the previous palette when it still fits, and appends the LZW data.
- If it falls behind, extend the previous frame's delay instead of queuing.
- Rates that GIF can represent exactly: 10, 20 (default), 25 fps. Width up to 1280 px by default; original size optional.
- No dithering by default: sharper and smaller for interfaces. A setting enables it.
- Size techniques in 4.8.
- The pill shows the size growing, because GIF files get large.

**Audio.** WASAPI loopback and microphone, event-driven, mixed to 48 kHz stereo, AAC at 160 kbps. Loopback is silent when nothing plays: fill the gap so sound stays in sync.

### 4.6 Games (R4)

| Mode | Screenshot | Recording |
|---|---|---|
| Borderless, or full screen with Windows optimizations (most current games) | Normal flow with overlay | Normal flow |
| Exclusive full screen | An overlay would minimize the game: capture the whole monitor through `engine shot`, copy it to the clipboard, play a soft sound, open the editor when the game leaves the foreground | The shortcut starts and stops on the whole monitor, with sounds instead of a pill |
| Protected content (DRM) | Black, by design of Windows | Same |

- `SHQueryUserNotificationState` reports full-screen Direct3D but may not tell exclusive from optimized. Probe that in phase 0. If it cannot, add a setting: *In full-screen games: choose the area, or capture the whole screen at once*.
- The overlay must release `ClipCursor`, show the pointer and return focus to the game afterwards.
- No injection, no hooks in the game, no overlay drawn inside it.

### 4.7 Settings and module page

Settings tab: the three shortcuts (with conflict detection and an explanation when Windows owns the key), recognize elements, full-screen game behavior, close after copying, recording folder, fps (30, 60), quality (Balanced by default, High), smaller files (HEVC), pointer, system sound, microphone, countdown, GIF rate and width.

If the user picks plain `PrtSc` while Windows owns it, explain it and offer to open the Windows keyboard settings page. Do not change that setting for them.

Page: three large actions with their shortcuts and the recent recordings. Tray menu: Screenshot, Record video, Record GIF, Open recordings folder.

### 4.8 Small files, same quality (R18)

"No perceptible loss" needs a number, so tune against these and confirm by eye at 100% zoom, on text and on motion:

| Output | Quality floor | How it gets small |
|---|---|---|
| PNG | Lossless, pixel-identical | Drop the alpha channel when opaque. Use an indexed palette when the image has 256 colors or fewer, common in interfaces. Choose the best filter per row and compress at the highest level. Off the UI thread, within 1 s for 2560x1080 |
| JPEG (optional) | Quality 90 | Offered for photos and games, where PNG is large. Never the default: it smears text |
| MP4 | VMAF 95 or more on average, 90 or more at the 1st percentile, against a lossless capture | Constant quality with a peak limit, variable frame rate, B-frames with references, adaptive quantization, look-ahead when offered, keyframes up to 5 s apart |
| GIF | No visible banding or trails at 100% | Only changed pixels: tight rectangle, unchanged pixels transparent, identical frames merged into a longer delay, one shared palette while it fits, small differences between frames ignored below a visible threshold |

- **Calibrate, do not guess.** Capture four lossless clips once (text and scrolling, a browser, a game, a video playing) and sweep the quality value for H.264 and HEVC. Keep the smallest file that meets the floor, and record the table here. The clips stay out of the repository.
- **B-frames** need decode and composition times in the muxer (`ctts`). Design `mp4.rs` for them from the start.
- **Fragments and keyframes are separate.** Fragments stay at 2 s for crash safety while keyframes go up to 5 s apart. Check that an unfinalized file still opens; if it does not, align both at 2 s and note the size cost.
- **Hardware encoders compress less than slow software ones.** Do not re-encode after stopping to win that back: it would break R15. A later, optional "Compress" button on the result card could, at the user's request.
- **Encoder control.** Media Foundation may not expose every option above for each vendor. Check it in probe (b). If NVIDIA's encoder is held back, consider its native API, whose library ships with the driver, and bring the measured gain to the owner before adding that path.
- **Resolution** stays original for video. Reducing it is a visible loss, so it is only ever the user's choice.

## 5. Phases

Every phase ends with `scripts/build.ps1` passing, snapshots reviewed, `ERRORS.md` and the status table updated, and a build the owner can try.

**0. Scaffold and probes.** Projects, scripts, DevHost, `engine/rust-toolchain.toml` pinned to `stable-x86_64-pc-windows-msvc` (see `ERRORS.md`), static CRT, release profile tuned for size. Probes, thrown away afterwards:

- (a) Overlay from the shortcut in a borderless game and in an exclusive one: what GDI returns, what `SHQueryUserNotificationState` says, whether the game minimizes. *Needs the owner's PC and a game.*
- (b) The engine records 30 s through Media Foundation at 60 fps; measure CPU and memory against the budget, and list which compression options of 4.8 the encoder accepts.
- (c) `Ctrl+PrtSc`, `Shift+PrtSc` and `Ctrl+Shift+PrtSc` register and arrive on Windows 11.

*Done when each probe has a written answer here and decisions are corrected if needed.*

**1. Shell.** Module entry, controller, `RegisterHotKey`, settings store, `Strings` in both languages, page, settings tab, tray menu. *Done when the shortcuts fire with the host window closed, conflicts are reported, and idle cost matches the budget.*

**2. Capture and overlay.** 4.1, with the window provider only. *Done when screenshots of a window, a free area and a monitor are pixel-exact with mixed DPI, and the timing budget holds.*

**3. Editor core.** Window, zoom, pan, state, undo, selection handles, copy, save, with the rectangle as the first element. *Done when draw, move, resize, undo, copy and paste into another app work, the exported pixels match the screen, and the saved PNG is lossless and no larger than the one WPF's encoder writes.*

**4. Tools.** The rest of 4.3. *Done when every row of the tool table works with its wheel, options, reselection and resizing, and a snapshot sheet shows every arrow, outline, step, text and blur.*

**5. Detection.** UIA and visual providers. *Done when Explorer, a browser, an Electron app, a WPF app and a game screenshot give sensible areas, and the overlay never waits for a provider.*

**6. Video.** Engine, muxer, pill, frame, result card. *Done when a 10 minute recording is playable within 300 ms of stopping, opens in Windows Media Player, a browser and one video editor, survives killing the engine, meets the CPU budget, and the calibration table of 4.8 is filled in and met.*

**7. GIF.** *Done when a 30 s recording is ready within 300 ms of stopping, plays at the right speed in a browser, memory stays flat, and the file is no larger than ffmpeg's `palettegen`/`paletteuse` output at the same size and rate, with no visible loss.*

**8. Audio.** *Done when sound stays within 40 ms of the image after 10 minutes, including silent stretches and a change of output device.*

**9. Games and hardening.** 4.6; sleep, monitor unplugged, disk full, UAC prompt, module update during a recording (`Dispose` finalizes the file). Measure game fps with and without recording. *Done when each case has a recorded result.*

**10. Release.** `pack.ps1` includes the engine, the workflow builds Rust and .NET, first catalog entry, README with screenshots. *Done when the module installs from the host's store. Creating the GitHub repository and publishing need the owner's go-ahead.*

Phases 6 to 8 touch only `engine/` and `Recording/`, so they can run in parallel with 3 to 5 once phase 2 is in.

### Tests

- **Unit:** geometry and hit testing, undo, step numbering, arrow outline, wheel ranges, strings in both languages, settings round trip, detection on saved images, MP4 structure, GIF decode and delays.
- **Snapshots:** overlay, editor with every tool, pill, card, page and settings, in both languages.
- **Engine:** synthetic frames through the real encoder, checked with `ffprobe` (installed on this PC, never shipped).
- **By hand:** games, mixed DPI, long recordings.

## 6. Risks

| Risk | Response |
|---|---|
| Overlay in exclusive full-screen games | Probed first; the fallback captures without an overlay |
| Encoder differences between AMD, Intel and NVIDIA | Only NVIDIA can be tested here. Query capabilities instead of assuming, keep the software fallback, log the encoder used |
| Own MP4 muxer | Small scope, structure tests, sink writer as fallback |
| HDR monitors: washed-out colors | Accept in the first version and detect it. Tone mapping comes later |
| Antivirus flags an unsigned exe that records the screen | The Winput LAN case is in the host's `ERRORS.md`: show a clear Blocked state instead of failing silently |
| Editor work slows the shared host UI thread | Heavy work off thread; `FRAMEBOISE_TRACE` reports gaps over 25 ms |
| Large GIFs | Techniques in 4.8, width limit, visible size, suggestion to use video |

## 7. Brand

Concept: a raspberry whose drupelets are pixels, with one rectangular piece selected, lifted out and framed. It is the sibling of Kiwindow and Tamarillo: fruit on the same dark badge, with a cut that shows what the product does.

| Asset | File |
|---|---|
| Vector source: logo, small logo, mark, tile | `src/Frameboise/Theme/Brand.xaml` |
| Exe icon, 16 to 256 px (up to 32 px uses the small drawing) | `assets/brand/frameboise.ico` |
| PNGs | `assets/brand/png/` |
| Catalog tile, full-bleed 256 px; copy to the host as `catalog/icons/frameboise.png` | `assets/brand/catalog-tile-256.png` |

Brand pink `#E8386C` is for the logo and the catalog accent only. Inside the interface the accent is the host's orange. Red marks recording state.

Catalog entry fields:

```json
{
  "id": "frameboise",
  "name": "Frameboise",
  "tagline": "Screenshots with annotations, plus video and GIF recording.",
  "icon": "M4,8 V4 H8 M16,4 H20 V8 M20,16 V20 H16 M8,20 H4 V16 M12,9 C9,7.5 7.5,9 7.5,11 C7.5,13.5 10,16.5 12,16.5 C14,16.5 16.5,13.5 16.5,11 C16.5,9 15,7.5 12,9 Z M12,9 L13,6.5",
  "accent": "#E8386C",
  "iconImage": "icons/frameboise.png",
  "iconBackground": "#2B2825",
  "settings": true
}
```

A quick web search found no app named Frameboise. Trademarks and domains were not checked.
