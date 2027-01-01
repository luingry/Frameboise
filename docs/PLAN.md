# Frameboise: implementation plan

Frame + framboise. Written on 2026-12-26 for whoever implements it, with no other context needed.

## Status

| Phase | Delivers | State |
|---|---|---|
| Brand | Name, vector logo, rasters, catalog tile | **Done** |
| 0 | Scaffold and three risk probes | **Done**, except exclusive full screen |
| 1 | Module shell: shortcuts, settings, page | Implemented, to try in the host |
| 2 | Capture and selection overlay | Implemented, to try on the real desktop |
| 3 | Editor core: view, zoom, selection, undo, copy, save | Implemented and tested |
| 4 | All annotation tools | Implemented and tested |
| 5 | Adaptive detection of elements | Implemented, to try on real apps |
| 6 | Video recording engine | Implemented and tested with synthetic frames, to try on the real screen |
| 7 | GIF | Implemented and tested with synthetic frames, to try on the real screen |
| 8 | Audio | Implemented, to try with real devices |
| 9 | Games and hardening | Code in place; no case measured in a game yet |
| 10 | Package, CI, catalog | **Done**: 0.1.0 published on 2026-12-26 and listed in the SwissTechKnife catalog, which takes later versions by itself |
| 11 | Scrolling screenshot (R25) | Implemented and tested with simulated pages, to try on real applications |
| 12 | Copy text (R28) | Implemented and tested, to try on real applications |
| 13 | On its own, without SwissTechKnife (R41) | Implemented and tested on an invisible desktop, to try installed |

"To try" means the code runs in tests that use no real screen, sound or shortcut, because the owner was using the PC. The list of what is left to check by hand is in section 8.

Phases 0 to 4 already make a useful screenshot tool. Each phase ends with something the owner can test in the host.

## 1. What the owner asked for

**Capture**

- R1. Screenshot, video and GIF, of the full screen or of a chosen part.
- R2. Each of the three has its own configurable shortcut.
- R3. Any of them first previews the area to be captured. The preview adapts: it recognizes windows and elements and wraps the one nearest the mouse. Click and drag selects a free area instead.
- R4. Works in games.

**Screenshot editor**

- R5. Opens automatically and fast after the capture, almost full screen, not zoomed by default. Ctrl + wheel zooms.
- R6. Toolbar: pencil, rectangle, ellipse (Shift locks a circle), crop, blur, arrow, step, text. *Changed on 2026-12-26 by R19.*
- R7. Step: each click adds a numbered marker that increments; a tip can be pulled out of the circle to any point.
- R8. Text: font family, size, bold, italic, underline, strikethrough.
- R9. Blur: select an area; it applies on release.
- R10. Color picker for pencil, rectangle, ellipse and step. Rectangle and ellipse also have outline style (dotted, dashed, solid), thickness, outline color and background color, including none.
- R11. Arrow styles: solid, dotted, dashed. The solid one has personality: a trail that ends in a thin point and a subtly rounded head. The plain, classic arrow stays selectable.
- R12. With a tool active, the wheel controls its size: line thickness (pencil, rectangle, ellipse, arrow), blur intensity, step circle size, text size.
- R13. Save (asks where) and Copy buttons in the toolbar. Elements stack; Ctrl + C copies the edited result.
- R19. (2026-12-26) The screenshot does not open in a window of its own: it stays where it was captured, with the controls floating above it, as in Lightshot.
- R20. (2026-12-26) The card of a finished recording has a button that opens the file's location.
- R21. (2026-12-26) One save folder for screenshots, videos and GIFs, used without asking while *Save automatically* is on: a recording when it ends, a screenshot when Save or Ctrl + S is used.
- R22. (2026-12-26) The selected area is cut out and pinned at once, with no frozen screen around it. Replaces the dimmed screen of R19.
- R23. (2026-12-26) Elements can be placed outside the picture. The exported image grows to include them; the added area is the capture itself, blurred, and nothing else of the screen.
- R24. (2026-12-26) The controls fade out while the picture moves and come back when it stops. Save and Copy are icons only.
- R25. (2026-12-26) A shortcut for a scrolling screenshot: it scrolls a browser page, Explorer or an application, joins the frames into one tall image, and shows a miniature of the result growing. Fast and reliable.
- R26. (2026-12-26) On the module page, the four functions take one row each: icon, name and text, shortcut. Nothing is cut off.
- R27. (2026-12-26) At most 50 MB of memory while running, as Task Manager shows it. What has not been used for two minutes is let go, and opening must stay imperceptible.
- R28. (2026-12-26) Light text recognition: copy the text of a screenshot, or of the area being chosen.
- R29. (2026-12-26) A new screenshot appears with a fade of about 300 ms and a shadow around it, as if it came off the screen.
- R30. (2026-12-26) The pencil smooths strongly: no staircase, no tremor, no ripples along the line.
- R31. (2026-12-26) A rectangle has a corner radius.
- R32. (2026-12-26) A step's tip begins as wide as its circle.
- R33. (2026-12-26) A right click with the editor open closes it and discards the capture, without asking. *Changed on 2027-01-01 by R45.*
- R34. (2026-12-26) A new capture slides from where it was taken to the center of its screen, in about 400 ms.
- R35. (2026-12-26) High quality video keeps thin details sharp, with no visible noise.
- R36. (2026-12-27) Several screenshots can be open at once: a new capture does not close the previous one.
- R37. (2026-12-27) The controls only show while the focus or the pointer is on the screenshot.
- R38. (2026-12-27) The area is resized from any point of its outline, not only from the handles.
- R39. (2026-12-27) A step dragged by its circle keeps its tip where it points; dragged by the tip, it moves whole and keeps its shape.
- R40. (2026-12-27) The shortcut of each editor tool can be changed in the settings. Choosing one that the application already uses says which function would lose it, and asks.
- R41. (2026-12-28) It also works without SwissTechKnife, and each GitHub release has an `.exe` for that.
- R42. (2026-12-28) A silent log that tells what went wrong on another PC, above all with video.
- R43. (2026-12-28) The image only grows when an annotation was placed outside, not when one touches the border.
- R44. (2027-01-01) A line tool, with color, thickness and style.
- R45. (2027-01-01) A right click on the image asks whether to discard it.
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
| Shape | One module with two hosts: SwissTechKnife (`activation: startup`, `loadMode: memory`) and, since 0.8.0, `Frameboise.exe`. The DevHost makes the snapshots. |
| On its own (R41) | `src/Frameboise.App` implements `IModuleContext` and loads the same `Frameboise.Module.dll` and SDK theme, so there is no second interface to maintain. It adds a window with the page and the settings, an icon in the notification area (`Shell_NotifyIcon`, no WinForms), start with Windows, the language and one instance per user. Messages show at the bottom of the screen in use, never over a game. Its folder, `%LOCALAPPDATA%\Frameboise`, has the layout of the host's. With no language chosen it follows Windows. Changing it creates the module again, once no capture is open. |
| Installer | Inno Setup, per user, no administrator, as in Clicket. Not a single portable file: the engine is a second program, and unpacking one to run it at every start is what antiviruses distrust. It closes the running app through its invisible window. Not signed, and there is no update check yet. |
| Default shortcuts | Screenshot `Ctrl+PrtSc`, video `Shift+PrtSc`, GIF `Ctrl+Shift+PrtSc`, scrolling screenshot `Ctrl+Alt+PrtSc`. Plain `PrtSc` belongs to the Windows 11 Snipping Tool unless the user turns that off. Avoid Ctrl+Alt defaults: that is AltGr on ABNT2 keyboards. The scrolling one is the exception, because AltGr + PrtSc types nothing. |
| Shortcut mechanism | `RegisterHotKey` on a message-only window. No keyboard hook, so there is nothing at idle and nothing for an anti-cheat to object to. |
| Stopping a recording | The same shortcut that started it, or the pill's Stop button. |
| "No zoom" when the image is larger than the window | Opens at 100% (one image pixel per screen pixel) when it fits. When it does not, as with a full-screen capture, it opens fitted. `Ctrl+0` fits, `Ctrl+1` is 100%. |
| Recording area | One monitor per recording. A selection across two monitors is clamped to the one holding most of it. Screenshots may span monitors. |
| Save folder | One for every capture: `Videos\Frameboise` unless changed. Videos rather than Pictures, because OneDrive often uploads Pictures and recordings are large. |
| *Save automatically* | On by default. Off, a screenshot opens the save dialog, and the card of a recording waits with *Save…*; closing it asks, then sends the file to the Recycle Bin. The file is recorded in the save folder either way, so nothing is lost if the host closes first. Ctrl + Shift + S always asks where. |
| Copy and Save in the editor | Both finish the screenshot and close it, as in Lightshot. A setting keeps it open. |
| Audio | Not in the request, but expected in game video: system sound on, microphone off, both switchable. GIF has none. |
| File size (R18) | Quality is fixed at "no visible difference" and size is what gets minimized, never the reverse. Targets and techniques in 4.8. |
| Video format | Always `.mp4`, whatever the codec or setting (owner's requirement). |
| Video codec | H.264 by default, because it plays and uploads everywhere. A **Smaller files (HEVC)** setting appears when the GPU supports it, with a note that some browsers and apps do not play it. |
| Undo and redo | Added: an editor with stacked elements needs it. |
| Memory after use (R27) | One single-shot timer that exists only after a use: 1.5 s later the pixels of the capture are collected off the UI thread, and after two minutes the hidden picker windows go too. The next shortcut creates them again in about 40 ms. The working set is never trimmed by force: that only moves the cost to the next use. |
| Graphics card in the interface | The DevHost draws in software. A WPF window on the graphics card keeps some 200 MB of driver memory in the process, against 26 MB in all without it. Inside SwissTechKnife that choice belongs to the host. |
| Drawing without the card | Movement repaints only what changed: the picker draws the area over a still, dimmed screen; the editor's shadow is made of ready pieces instead of an effect; `PixelVisual` sets the picture filter, which `RenderOptions` silently ignores on a `DrawingVisual`. |
| Text recognition (R28) | `Windows.Media.Ocr`, part of Windows: offline, no package, no model to ship. It runs in `frameboise-engine.exe text`, so its memory ends with the process and the module stays as light. The picture is read at twice its size up to 12 MP; tall ones go in parts that overlap. `engine/src/reading.rs` puts the lines in reading order: columns one after the other, cells of a table separated by tabs. In the editor: a button and Ctrl + Shift + C. In the picker: T, so there is no fifth global shortcut. Blurs are applied before reading, other annotations are not. The text is never logged. It reads the languages that Windows has recognition for. |
| Not in scope | Cloud upload, sideways scrolling, webcam, instant replay buffer, rotation of elements, AV1 output. |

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
    Core/                     Settings, Strings, Shortcut, Diagnostics, LogFile, Machine
    Capture/                  ScreenGrabber, MonitorInfo, FullscreenState
    Detection/                WindowProvider, UiaProvider, VisualProvider, DetectionService
    Overlay/                  OverlayWindow, SelectionVisual
    Editor/                   EditorWindow, EditorCanvas, EditorState, Elements/, Tools/, Toolbar/, Export
    Scrolling/                ScrollShot, ScrollLoop, Stitcher, ScrollMatch, ScreenArea, ScrollPanel
    Recording/                RecorderSession, RecordingPill, RecordingFrame, ResultCard
    Native/  Theme/  Views/   P/Invoke; Brand, Tokens, Icons, Controls; HomeView, SettingsView
  src/Frameboise.App/         Frameboise.exe: the module without SwissTechKnife
  src/Frameboise.DevHost/     for development; --snapshot <dir> [en|pt-BR]
  tests/Frameboise.Tests/
  installer/                  Inno Setup script
  scripts/                    build, pack, build-installer, test-installer, render-brand, update-sdk
```

Tamarillo (`../Tamarillo`) is the closest sibling: copy its project files, `build.ps1`, `pack.ps1`, DevHost, `SettingsStore`, `Theme.cs`, completion card pattern and release workflow. Use Clicket or the host for the two-language `Strings`, because Tamarillo's UI is Portuguese only.

### Budgets

| Moment | Budget |
|---|---|
| Idle | 0% CPU, 0 timers (one single-shot during the two minutes after a use), 0 hooks, 0 child processes, under 5 MB added to the host |
| Memory of the process, page open | 50 MB in Task Manager, also while capturing and editing an ordinary screen |
| Shortcut to preview visible | 100 ms, p95 |
| Selection released to editor painted | 150 ms, p95 |
| Zoom, drag, draw | One frame; no gap over 25 ms on a 2560x1080 image |
| Blur after release | 50 ms for a 1000x600 area |
| Ctrl + C | Image available in 100 ms |
| Recording 1080p at 60 fps | Under 3% of total CPU, under 120 MB, under 3% fps loss in a game |
| Stop to playable file | 300 ms, whatever the length |

Log these timings behind an environment variable (`FRAMEBOISE_TRACE=1`) so regressions are measured, not felt.

**Log (R42).** `Core/LogFile`: `data/frameboise/logs/frameboise.log` in SwissTechKnife, `frameboise.log` in the app's folder for `Frameboise.exe`; at most two files of 512 KB. It says nothing on screen, and *Settings, Troubleshooting* shows the file. The important lines also go to the host's log; `Diagnostics.Detail` writes only here. For each recording: Windows, graphics cards with driver, monitors, the engine's arguments, the encoder chosen and those refused, how the screen is captured and when that is lost, audio formats, what is missing when nothing advances for 8 s, and the exit code. The engine sends these as `{"event":"log","message":...}`, only while it records. Never pixels, sound or recognized text, and no timer.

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

**Window.** Borderless and transparent, over every monitor the area touches, showing only the cut-out area, at 100% and at first in the same place. The picker stays up until the editor's first frame is painted, so nothing blinks. That frame is what the picker showed; then, in 300 ms (`Motion.Lift`), the frozen screen around the area fades out while the shadow and the handles fade in. The area's own pixels do not fade: they are already in view, and it would blink. A scrolling screenshot opens somewhere else, so all of it fades in. The base image is all of those monitors and the area is its crop, so it can be moved or enlarged later. Meanwhile the picture slides from where it was taken to the center of the monitor that holds most of it, in 400 ms (R34, `Motion.Center`, `EditorCanvas.CenterIn`). The controls appear at once at the destination. In a direction in which the area is larger than the monitor it does not move, and a press, a zoom or a pan on the way stops it where it is. It stays on top of other applications, except when it covers at least 90% of a monitor, a question is open or a full-screen game is in front; then it goes right behind, with the edits kept.

**Several at once (R36).** A new capture leaves the open ones as they are, edits included. They leave the screen from the shortcut until the area is chosen, or until a scrolling screenshot or a recording ends (`CaptureController.StepAsideAsync`): pinned at the center, they would cover what comes next. So they never show in a capture. A new one stops 32 px down and to the right of any other with the same center (`EditorCanvas.Cascade`), when there is room. A window that takes the mouse everywhere, as with a tool active, gives it up over another capture (`EditorWindow.OnMessage`). On closing, each one saves only the tool options changed in it.

**Discarding (R45).** A right click anywhere in the editor, its controls included, asks whether to discard the capture, changed or not: discard, keep editing, or copy and close. With a question already open it does nothing, so a double click is never the answer. It acts on release, and only if the button was also pressed there: the release of a right click that canceled something else is not a decision. During a drag with another button it is ignored.

**State.** `EditorState` is immutable: base image, crop rectangle, ordered list of elements. An edit creates a new state; undo and redo are a stack of states. The base image is never modified, so every edit stays reversible, crop and blur included.

**Rendering.** One `EditorCanvas` with a `DrawingVisual` per element; only the changed one redraws. Zoom and pan are a transform. Nearest-neighbor at 100% and above, high quality below.

**Controls.** Two floating bars: options of the active tool (they cross-fade when the tool changes) with the size of the area, and tools, undo, redo, zoom level (only when not 100%), Save, Copy (primary) and Close. Above the area when they fit, else below, else over its top edge, always on the monitor that holds most of it (`ControlsPlacement`). They follow the area and can be dragged by their background, after which they follow it from the place they were given, and turn see-through while something is drawn below them. They fade out while the picture moves or its edges are dragged, and return on release or after 0.4 s of rest. They only show while the capture has the focus or the pointer (R37); without the focus, they stay 0.4 s after the pointer leaves, to give it time to come back.

The keys are defaults (R40). A tool may take the key of a fixed command, such as Ctrl + C: it then answers first (`EditorController.ToolOf`) and the command keeps its button.

| Tool | Key | Options | Wheel (range) |
|---|---|---|---|
| Select | V | Options of the selected element; with none selected, a drag moves the picture and its edges crop it | Scrolls the view when it does not fit |
| Pencil | P | Color, thickness | Thickness (1 to 40 px) |
| Rectangle | R | Outline style, thickness, corner radius (0 to 100 px), color, background or none | Thickness (1 to 40 px) |
| Ellipse | E | Same as rectangle, without the radius; Shift locks a circle | Thickness (1 to 40 px) |
| Line | L | Style (solid, dashed, dotted), color, thickness; Shift snaps to steps of 15° | Thickness (1 to 40 px) |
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
- Lines, arrows and step tips show their end points instead of a box. The arrow also has a middle handle for its curve.
- Text resizes its font size from the corners. Double click edits it.
- With an element selected, toolbar options and the wheel change that element.
- Delete removes; Ctrl + D duplicates; Ctrl + `[` and `]` change the order.

**Pencil.** `StrokeSmoother` runs while drawing, so the release changes nothing. The raw points become evenly spaced samples of a centripetal Catmull-Rom curve, averaged along the line at four strengths (3 to 22 px of the screen, whatever the zoom). Each stretch takes the strongest average that keeps it within 2 to 4 px of the lightest one: long lines lose the tremor, small letters keep their shape and corners are only slightly rounded. The ends stay where the pointer was. The result, evenly spaced, is drawn as Catmull-Rom converted to Bezier.

**Rectangle corners.** The radius is that of the outline's center line, limited to half the shorter side. It stays the same when the rectangle is resized.

**Frameboise arrow.** One closed, filled shape, not a line with a triangle:

- Centerline: quadratic Bezier from tail to tip, bowed to one side by 8% of its length by default. The middle handle changes that; 0 is straight.
- Trail: starts at a point and widens to `W` at the neck, following `W * t^0.75`.
- Head: length `3.6 W`, at most 45% of the arrow; half width `1.9 W`; back edges swept in by 25% of the head length.
- Tip and barbs subtly rounded (radius about `0.35 W`) by widening the outline with a round join in the same color.
- `W` is the tool's thickness. Check very short, very long and near-vertical arrows in a snapshot sheet.

The classic style is a straight shaft with a plain triangular head. Dashed and dotted use the classic shape, with the head always solid.

**Step.** A click places a circle with the next number. Dragging out of the circle while placing it, or later from its handle, pulls a tapered tip to any point, along the circle's own tangents, so it begins as wide as the circle; dragging back inside removes it. A drag of the circle leaves the tip where it points; a drag of the tip moves everything (R39, `Element.DragBody`). Digit color is black or white by contrast. Deleting a step renumbers the ones after it.

**The border (R43).** Nobody aims to the pixel. While drawing, a point up to 8 DIPs past the border counts as the border, and what is painted around it stays inside (`EditorController.KeepIn`); an arrow whose bow alone would leave bows to the other side. Afterwards, half the thickness of a line may pass the border without enlarging the image (`Element.Spill`, `Sheet.Around`). Farther out, it was placed outside (R23). Each enlargement is logged with the annotation that caused it.

**Blur.** Applied on release, to whatever is below it in the stack, off the UI thread: downscale, three box-blur passes, edge clamping. Latest request wins while moving or using the wheel. The minimum intensity scales with the area so that blurred text cannot be read back at low settings.

**Crop.** Draw, adjust with the handles or any point of the outline (R38), Enter or Apply. The edge keeps its distance to the pointer, so grabbing it does not move it. Without the crop tool, an annotation that crosses the outline is grabbed there instead. Outside is dimmed. The crop stays editable.

**Text.** Edits in place, with a transparent text box in the final font and scale. Esc finishes the edit first. While typing, Ctrl + C copies the text selection and the wheel still changes the size.

**Output (R13).**

- Render at image resolution, whatever the zoom, through the same drawing code as the screen.
- Clipboard: `PNG` and `CF_DIBV5`, with retries while another app holds it. Confirm with a short in-window message.
- Save: PNG in the save folder under a name still free, or the system save dialog (PNG or JPEG, last folder remembered) when *Save automatically* is off or with Ctrl + Shift + S. Saved files use the compact encoder in 4.8; the clipboard uses the fast one. Name: `Frameboise 2026-12-26 14.03.22.png`. Write to a temporary file, then rename. After saving and closing, the host's notification says where the file is.
- Closing with edits that were neither copied nor saved asks once, over the picture.

### 4.3b Scrolling screenshot (R25)

- The picker chooses the area; the pointer then goes to a free point of it, and a worker thread turns the wheel (`SendInput`), which works in any application. UI Automation's scroll pattern was left out: many applications do not have it, or report it wrong.
- **It works by looking, not by waiting a fixed time.** After each turn it grabs the area every 12 ms until two frames are equal, finds how far the content moved, appends only the new rows, and turns again by up to 68% of what passes between the bars. The distance of one notch is learned from the page.
- **Matching.** Each frame becomes a grid of light and contrast, one row by strips of about 48 px. Cells with nothing to recognize do not vote. Some samples pick 12 candidate distances, then every cell checks them. Identical rows are resolved by the expected distance.
- **What stays still.** Bars and floating buttons are found by cells that are pixel-equal while the content next to them passes, and appear once. A strip where nothing passes is a side panel and goes along with the content.
- **Ends.** Three turns with no effect are the end, because pages load more content there. If a frame cannot be placed, it goes back and on in smaller steps; after that it stops and keeps what was joined, with a notice.
- **Never on the wrong window.** It turns the wheel only with the pointer over the window it began on and no key or button held; otherwise it pauses. Refused over a full-screen game.
- The shortcut again or *Finish* ends it, `Esc` cancels. `Esc` is a registered shortcut only while it scrolls.
- The preview sits beside the area, on another monitor, or in a corner if Windows can keep it out of captures. It adds only the new rows, reduced.
- Largest picture: 30,000 rows or 60 megapixels. In the editor it opens reduced to what is readable, and the wheel moves along it.

### 4.4 Recording interface

- After the selection the screen unfreezes and recording starts at once. A countdown (3 s) is a setting, off by default.
- Click-through corners mark the area, just outside it. A small pill shows a red dot, time, file size, Pause, Stop and Discard (second click confirms).
- Both use `SetWindowDisplayAffinity(WDA_EXCLUDEFROMCAPTURE)` (Windows 10 2004 and later) so they never appear in the recording. On older systems, keep them outside the area.
- When the area is the whole monitor, the pill goes to another monitor; with only one, it is hidden and the shortcut stops the recording.
- When it ends, a card shows a thumbnail with Open, Open file location, Copy file, Save as (a rename when on the same volume) and Delete. With *Save automatically* off: Save, Open and Copy file until it is saved.

### 4.5 Engine (R15, R16)

```
frameboise-engine.exe record --kind mp4|gif --out <path> --monitor <device name>
      --rect x,y,w,h --fps N --quality N --cursor 0|1 --audio none|system|mic|both [--max-width N]
frameboise-engine.exe shot --monitor <device name>      raw BGRA to stdout, for exclusive full screen
frameboise-engine.exe probe                             encoders and monitors as JSON
```

Events: `started`, `progress` (once per second), `warning`, `stopped` (path, duration, bytes, dropped frames), `error` (code, message). When stdin closes, because the host exited or crashed, the engine finalizes the file and exits. Do not put a recording in a kill-on-close job: that would cut the finalization. The short commands are in one (`Native/ProcessJob`), and have time limits. After a request to end, `RecorderSession` lets the engine work for as long as it writes, and ends it after a minute without a single byte. If the engine dies, what is left of the file goes to the result card.

**Capture.** DXGI Desktop Duplication on the adapter that owns the monitor. It delivers only changed frames, so a still screen costs almost nothing. Draw the pointer from its shape metadata. Recreate on `DXGI_ERROR_ACCESS_LOST` (mode change, UAC, full-screen switch) and keep the file going. If duplication is unavailable, as on some hybrid-GPU laptops, fall back to Windows.Graphics.Capture.

**Video.**

1. Copy the region to a pool of 4 to 6 GPU textures. If the pool is full, drop the frame and count it; never queue without limit or stall the game.
2. Convert to NV12 (BT.709, limited range) and scale with the D3D11 video processor. Even dimensions.
3. Encode with the vendor's asynchronous H.264 encoder through Media Foundation, on the same D3D11 device, with no copy to system memory. High profile and constant quality, so a still screen spends almost nothing and motion gets what it needs. Compression settings in 4.8. On NVIDIA cards `nvenc.rs` talks to the driver's own library instead (`nvEncodeAPI64.dll`, part of the driver), and falls back to Media Foundation if anything about it fails.
4. Try NVIDIA, AMD and Intel through one code path. Without hardware, use Microsoft's software encoder at up to 30 fps and send a `warning`.
5. Timestamps come from the capture (QPC). Variable frame rate, capped at the chosen fps, with at least one frame per second.

**MP4 that is ready when it stops.** Write it as OBS's Hybrid MP4 does: a fragment every 2 s during recording, so a crash loses at most that; on stop, append a complete `moov` index and turn the placeholder at the start into one large `mdat` header that covers the fragments. Players see an ordinary MP4 and nothing is copied, so the time does not depend on the length. The muxer is ours, for H.264 and AAC only. References: [OBS article](https://obsproject.com/blog/obs-studio-hybrid-mp4) and [pull request](https://github.com/obsproject/obs-studio/pull/10608); confirm the byte layout there before writing it. OBS is GPL: learn the format, do not copy code. If this stalls, a Media Foundation sink writer with plain MP4 also finishes quickly but loses the file on a crash.

**GIF.** No GPU encodes GIF, so it is compressed on the CPU while recording and the file only needs its trailer on stop.

- Scale on the GPU, then read back only the changed rectangle.
- One below-normal thread builds a palette of up to 256 colors per changed area (histogram and median cut), reuses the previous palette when it still fits, and appends the LZW data.
- If it falls behind, extend the previous frame's delay instead of queuing.
- Rates that GIF can represent exactly: 10, 20 (default), 25 fps. Width up to 960 px by default; original size optional.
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

Settings tab: the four shortcuts (with an explanation when Windows owns the key), the shortcuts of the editor's tools, both asking before they take one already in use (`Core/ShortcutSlot`), recognize elements, full-screen game behavior, close after copying or saving, save folder, save automatically, fps (30, 60), quality (Balanced by default, High), smaller files (HEVC), pointer, system sound, microphone, countdown, GIF rate and width.

If the user picks plain `PrtSc` while Windows owns it, explain it and offer to open the Windows keyboard settings page. Do not change that setting for them.

Page: the four functions, one per row with its shortcut, and the recent recordings. Tray menu: Screenshot, Record video, Record GIF, Open recordings folder.

### 4.8 Small files, same quality (R18)

"No perceptible loss" needs a number, so tune against these and confirm by eye at 100% zoom, on text and on motion:

| Output | Quality floor | How it gets small |
|---|---|---|
| PNG | Lossless, pixel-identical | Drop the alpha channel when opaque. Use an indexed palette when the image has 256 colors or fewer, common in interfaces. Choose the best filter per row and compress at the highest level. Off the UI thread, within 1 s for 2560x1080 |
| JPEG (optional) | Quality 90 | Offered for photos and games, where PNG is large. Never the default: it smears text |
| MP4 | Interfaces and text: VMAF 92 or more, still areas no worse than before. Motion: no difference found at 300% zoom, and above the owner's own reference (*Smaller files*, section 9). It was VMAF 95 everywhere until 2026-12-27 | Constant quality with a peak limit, variable frame rate, B-frames with references, temporal adaptive quantization, keyframes 5 s apart in motion and up to 15 s when little changes |
| GIF | No visible banding or trails at 100% | Spend by how long a pixel stays on screen (section 9). Only changed pixels: tight rectangle, unchanged pixels transparent, identical frames merged into a longer delay, one shared palette while it fits, small differences between frames ignored below a visible threshold |

- **Calibrate, do not guess.** Capture four lossless clips once (text and scrolling, a browser, a game, a video playing) and sweep the quality value for H.264 and HEVC. Keep the smallest file that meets the floor, and record the table here. The clips stay out of the repository.
- **B-frames** need decode and composition times in the muxer (`ctts`). Design `mp4.rs` for them from the start.
- **Fragments and keyframes are separate.** Fragments stay at 2 s for crash safety while keyframes go up to 5 s apart. Check that an unfinalized file still opens; if it does not, align both at 2 s and note the size cost.
- **Hardware encoders compress less than slow software ones.** Do not re-encode after stopping to win that back: it would break R15. A later, optional "Compress" button on the result card could, at the user's request.
- **Encoder control.** Media Foundation may not expose every option above for each vendor. Check it in probe (b). If NVIDIA's encoder is held back, consider its native API, whose library ships with the driver, and bring the measured gain to the owner before adding that path. *Done on 2026-12-27: the owner allowed any rewrite, and it is about 40% smaller.*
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

**13. On its own.** `Frameboise.App`, the installer and its place in the release. *Done when the installed app captures, records and starts with Windows on a PC without SwissTechKnife, and the release has both files.*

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

## 8. Results

### Probes of phase 0 (2026-12-26, owner's PC)

| Question | Answer |
|---|---|
| Are the default shortcuts free? | Yes, all three, with ShareX and SwissTechKnife running. Plain `PrtSc` is taken |
| What does `SHQueryUserNotificationState` say over a borderless game? | `QUNS_BUSY`, not the Direct3D full-screen state. So it does not tell a game from another full-screen app: *Whole screen at once* accepts both states, and choosing the area stays the default |
| Does GDI see a borderless game? | Yes: Path of Exile 2 at 2560x1080 was not black. One copy took 41 ms with the game running |
| And an exclusive full-screen game? | Not probed |

### Measured without a real screen

| What | Result |
|---|---|
| Idle module, 4 s | 0 to 16 ms of processor in all, no timer, no engine process |
| Memory in Task Manager, page and settings open | 26 MB on the real desktop with a hidden window (296 MB before, in the owner's DevHost) |
| `Frameboise.exe` on its own, 3 s after starting, on the invisible desktop | 24 MB with the page open, 14 MB with only the shortcuts |
| The same during a session, monitors of 2560x1080 and 1920x1080 | Picker open 37 MB, editor 39, after copying 47, closed 36; the same after seven captures |
| Shortcut to picker visible | 20 to 60 ms, also after the two minutes |
| New process to page drawn | About 0.55 s, of which some 0.25 s are .NET and WPF starting |
| Processor per frame in software, 1920x1080 | Choosing an area 5 ms, near the whole screen 20; drawing 12; moving a 1000x600 picture 14 (52 before), the whole screen 27 (103 before) |
| PNG against the Windows encoder | Interface 2,514 vs 64,270 bytes; gradient 22,974 vs 50,714; noise 101,243 vs 101,347 |
| Scrolling: comparing two 1920x1040 frames | 7 to 10 ms |
| Scrolling: 1900x14000 page with smooth scrolling, simulated | 26 turns, 5.8 s |
| Copying a 1320x9600 picture with one element | About 250 ms, on the UI thread; it grows with the size, so close to 60 megapixels it should take over a second (not measured) |

### Engine (synthetic 1080p60 frames, NVIDIA encoder, with a game running)

| What | Result |
|---|---|
| Stop to closed file | 163 ms (H.264 with sound), 71 ms (HEVC), 35 ms (GIF), recordings of about 8 s |
| Processor and memory | H.264 0.69% and 84 MB; HEVC 0.68% and 81 MB; GIF 720p at 20 fps 1.92% and 73 MB |
| Process killed after 5 s | The file plays, with 4.02 s |
| Sound against image | Test clicks at each second decoded on the exact millisecond |
| Dropped frames | Usually 0, with bursts of up to a third of a 6 s run while the game kept the GPU at about 90%. 20 runs with other GPU priorities and a larger pool lost 2 frames in all and showed no difference, so the engine keeps yielding to the game |
| Real capture | One 3 s recording of the secondary monitor with system sound and one still: correct format, size and duration. Neither was looked at |

**Quality values (4.8).** Balanced is 55 and High is 90, for both codecs (65 and 80 at first, then 55 and 70; High again in 0.4.0, see below). 55 meets the floor on clips closer to real use: interface scrolling 736 kbps, 97.7/94.5; camera pan 857, 99.1/91.5; pan with rotation and grain 2590, 99.4/91.8 (3924 at 65), or 1436 with HEVC. The table below is the first sweep; its fractal alone falls slightly short at 55. kbps, then VMAF mean / 1st percentile, 1920x1080 at 60 fps:

| Clip | Codec | 40 | 60 | 65 | 70 | 80 |
|---|---|---|---|---|---|---|
| Text | H.264 | 514, 94.8/91.9 | 624, 98.2/95.4 | - | 659, 98.8/95.9 | 722, 99.3/96.2 |
| Text | HEVC | 359, 93.7/90.2 | 437, 97.8/94.8 | - | 464, 98.8/96.0 | 502, 98.7/95.7 |
| Colored text | H.264 | 877, 92.2/89.7 | 1985, 96.8/94.5 | 2305, 97.0/94.7 | 2804, 97.5/95.2 | 4357, 98.4/96.1 |
| Colored text | HEVC | 646, 92.3/89.5 | 1732, 96.3/93.8 | 2119, 96.4/93.9 | 2534, 97.3/95.0 | 4226, 97.8/95.6 |
| Fractal | H.264 | 24494, 87.3/86.2 | 42691, 94.98/92.5 | 46172, 95.7/93.2 | 50381, 96.6/93.9 | 61890, 98.2/95.1 |
| Fractal | HEVC | 22319, 87.2/85.3 | 37903, 94.7/92.1 | 40803, 95.5/93.0 | 44011, 96.2/93.6 | 53752, 97.9/94.9 |
| testsrc2 | H.264 | 9950, 94.7/92.9 | 16910, 97.2/95.6 | - | 19511, 97.7/96.1 | 23247, 98.1/96.4 |
| testsrc2 | HEVC | 9443, 94.2/92.6 | 16294, 96.9/95.4 | - | 18959, 97.4/96.0 | 22827, 97.9/96.5 |

These clips are generated. The real ones that 4.8 asks for (desktop, browser, game, video) are still to be captured by the owner. A gradient with faint noise was left out: the encoder removes the noise at every value, so it stays near VMAF 85.

**High quality since 0.4.0 (R35).** 70 met every VMAF floor and still looked soft: VMAF hardly notices thin colored text. In QP, 55 is 29, 70 is 25, 90 is 19 and 100 is 16 (through Media Foundation; see *Smaller files* for NVIDIA's own interface). A rendered page with small text in many colors, photos and scrolling, 2560x1080 at 60 fps, H.264 on NVIDIA's encoder; PSNR in dB for luma and one chroma plane:

| Value | kbps | VMAF mean / 1st percentile | PSNR Y / U |
|---|---|---|---|
| 55 (Balanced) | 2156 | 95.9 / 91.9 | 38.6 / 37.6 |
| 70 (High before) | 2894 | 97.3 / 94.6 | 42.1 / 40.6 |
| 80 | 3485 | 97.8 / 95.5 | 44.6 / 43.0 |
| 90 (High) | 4246 | 98.2 / 96.3 | 47.0 / 45.6 |
| 100 | 5009 | 98.4 / 96.8 | 49.1 / 48.0 |

HEVC at 90: 4307 kbps, 48.9 / 46.2 dB. Microsoft's software encoder: QP 24 at 70 and 19 at 90. A slow pan with light grain goes from 2.3 to 15.8 Mbps. What remains is 4:2:0 color, which halves the color resolution: thin saturated text on a dark background loses some color at any value, and 4:4:4 does not play in most players and browsers.

**The peak limit** is accepted by NVIDIA's encoder and ignored at constant quality: a full-screen scene with heavy grain reached 408 Mbps at 95, for a limit of 83. Its peak-constrained mode holds the limit but starts blurred (QP 22 to 30) and undershoots to 31 Mbps. So `engine/src/governor.rs` watches the rate every 250 ms and lowers the value, never below Balanced, while it is over the limit. The same scene settles at about 81 Mbps in HEVC and between 50 and 90 in H.264. The other clips never reach it.

**GIF size since 2026-12-26.** Balanced uses similar colors that compress better, a budget of 600 KB/s (360 since 2026-12-27) that raises the tolerance and halves the rate under full-screen motion, and refines the picture once it stands still. 1280x720, 20 fps, 3 s: camera pan 14.48 to 4.48 MB (ffmpeg without dithering 17.74, default dithering 24.64); interface scrolling 2.01 to 1.53 MB (ffmpeg 3.53). High stays without the budget.

**GIF before that change, against ffmpeg's `palettegen`/`paletteuse`** (1280x720, 20 fps, 4 s, no dithering): text 3.84 vs 4.04 MB, fractal 18.67 vs 21.24, testsrc2 4.09 vs 4.10, grain 27.00 vs 50.92 (at a lower PSNR, 46.3 vs 50.7 dB).

**What NVIDIA's encoder accepts through Media Foundation:** constant quality, peak limit, buffer, GOP size, reference count, forced key frames, CABAC. It refuses B-frames, look-ahead, multipass, adaptive mode and content type. The native API is the way to those, and is used since 2026-12-27.

**Smaller files (2026-12-27).** The owner asked for 40% less without a visible loss, having taken a 60 MB recording to 22 MB with Tamarillo and hardly noticed. That setting (CRF 28) is VMAF 74 on the same game clip, so it is the reference for what is acceptable in motion.

*Video*, NVIDIA's own interface against Media Foundation, 1280x540 at 60 fps, real recordings and a synthetic text clip. Size change, then VMAF before and after:

| Clip | H.264 Balanced | H.264 High | HEVC Balanced | HEVC High |
|---|---|---|---|---|
| Game A | -50%, 86.6 to 80.2 | -30%, 95.7 to 94.9 | -53%, 88.0 to 81.1 | -34%, 95.7 to 94.5 |
| Game B | -47%, 88.1 to 82.3 | -33%, 94.8 to 93.8 | - | - |
| Game C | -47%, 86.4 to 78.4 | -42%, 96.3 to 94.7 | - | - |
| Scrolling text | -20%, 93.9 to 93.3 | -15%, same | -7%, 93.9 to 92.8 | -1%, same |
| Desktop | -28%, 92.8 to 92.9 | -32%, same | -28%, 93.0 to 93.9 | -33%, 95.9 to 96.4 |

- Settings: 3 B-frames with the middle one as a reference, constant QP (P 32 in Balanced and 21 in High, B +4, I -3), the chip's temporal adaptive quantization. The loss sits in what moves (about 2 dB); still areas stay within 1 dB.
- Tried without a gain: 5 and 7 B-frames, a map of quality per block made on the GPU, spatial adaptive quantization. Look-ahead hangs.
- Encoding takes the same time (2560x1080: 9.7 ms per frame before and after). Through Media Foundation nothing changes, except fewer key frames when little moves.

*GIF*, 20 fps, against the encoder of 0.6.0:

| Clip | Balanced | High |
|---|---|---|
| Games, three clips | -32%, -44%, -31% | -25%, -14%, -22% |
| Game, 640x360 | -35% | -26% |
| Scrolling text | -34% | -27% |
| Desktop | -30% | -9% |
| Interface with windows that fade (the owner's) | -26% | -12% |

- A picture waits for the one after it. 8x8 blocks that hardly differ and change again are left to the next one; large changes get 63 colors, which shortens every code; what stays is refined.
- A sequence may start with a similar color, not only continue with one. Errors in brightness have to even out nearby, and errors in color weigh less.
- The floor for interfaces: the window animations are most of the file, and going from 63 to 31 colors gives 5% more with a visible tint. 40% there means fewer images per second.
- Balanced takes up to 25% more processor than before in full-screen motion, High about 15%.
- **On the real screen**, 5 s at a time, 2560x1080: H.264 and HEVC at 60 fps lost no frame and closed the file in 53 and 69 ms; GIF at the default 960 px wide lost none and closed in 17 ms. A GIF at the full 2560 px can lose images in busy scenes, as before.

**Copying text, 2026-12-26**, whole engine process, on rendered interfaces: 1320x800 138 ms and 57 MB at its peak, 2560x1440 307 ms and 151 MB, 1320x7200 1.04 s and 145 MB with every repeated line found once. Names, prices and accents came out right; what fails is the very small (a "+3.1%" at 13 px) and an icon now and then read as a letter.

**Never run:** the Windows.Graphics.Capture fallback, AMD and Intel encoders, HDR, rotated monitors, the microphone.

### Left to check by hand

1. Install in the host; the four shortcuts with the host window closed.
2. The picker on two monitors, over Explorer, a browser and an Electron app. `FRAMEBOISE_TRACE=1` logs the timings to compare with the budgets.
3. The editor over the real screen, also with an area across two monitors of different scale: it appears with no blink, Alt + Tab puts it behind the other application, and the focus returns when it closes. Copy, paste in another app.
4. A video of the real screen with system sound, then with the microphone; a GIF; a 10 minute recording.
5. A borderless and an exclusive full-screen game: picker, whole-screen mode, fps with and without recording.
6. Scrolling screenshots: Chrome or Edge, Explorer in details and icons, an Electron app, a page with a fixed header, a page that loads more at the end, a full-screen area with one monitor and with two, with and without SmoothMice.
7. Copying the text of a browser, a PDF, a video and a game, from the editor and with T in the picker.
8. Sleep, monitor unplugged, UAC prompt and full disk during a recording.
9. Several captures open at once: the controls follow the focus and the pointer, a new capture hides them and they come back, clicks reach each one with a tool active.
10. The installed `Frameboise.exe`: the four shortcuts, the icon's menu, starting with Windows, and installing a new version over a running one.
