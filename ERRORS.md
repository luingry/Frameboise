# Errors and solutions

## 2027-01-01: with the animations of Windows off, a question closed at once stays open and invisible

- **Symptom:** `timed out: Esc keeps the capture` on GitHub's runner only. In use: Esc right after the question appeared left it with opacity 0 but open, and the editor took no more keys or clicks.
- **Cause:** `HideQuestion` collapses it in the `Completed` of the fade. With animations off the fade has no duration, and WPF does not always raise `Completed` for such a clock. Reproduced here with `Theme.Animates` false, `RenderMode.SoftwareOnly`, two processor cores and a window just opened: 22 times in 43.
- **Fix:** `Theme.Fade` uses no animation when the duration is zero: it sets the value and posts the callback. `FloatWindow.Leave` closes its window the same way, so it had the same flaw.
- **Prevention:** never let a state depend on the `Completed` of an animation that may take no time. Window tests of something that fades run with animations on and off.

## 2027-01-01: `Module: idle...` fails with "the engine is running"

- **Symptom:** only when groups of tests run at the same time, in more than one process.
- **Cause:** the test looks for any engine process on the PC, and the recording tests of the other group had one.
- **Fix:** none needed in the code. Run `Windows: editor` apart from the `Engine:` and `Recording:` tests.

## 2026-12-28: "Finishing…" for good, and no new recording can start

- **Symptom:** found while reading the code, reproduced with an engine that does not answer. The shortcut only asked the same engine to stop again.
- **Cause:** the module waited for the engine's output to close, with no limit.
- **Fix:** `RecorderSession.WatchAsync`: from the request to end, the engine may take as long as it writes (`GetProcessIoCounters`); after a minute without a byte it is ended, and what is left of the file goes to the card. The probe has a limit too, and the short commands end with the module.
- **Prevention:** `EngineStandIn` is an engine that misbehaves on request. Never put a recording in a kill-on-close job: the engine completes the file after its host is gone.

## 2026-12-28: settings back to the defaults after a start

- **Symptom:** found while reading the code: a `settings.json` that another program was holding at the start counted as damaged, and closing wrote the defaults over it.
- **Fix:** `SettingsStore` tells "cannot be read now" from "damaged". It tries again for a moment, and then keeps the changes in memory until the file can be read. Closing writes nothing when nothing changed.

## 2026-12-28: the test of the recording log fails now and then

- **Symptom:** `Recording: the log tells how one went...` fails with a sharing violation, or misses lines that were logged.
- **Cause:** the test read the log over and over with `File.ReadAllText`, which keeps the writer out meanwhile; `LogFile` then drops those lines.
- **Fix:** the test opens it with `FileShare.ReadWrite` and pauses between reads.

## 2026-12-28: a recording with Intel's encoder ends after a second (`reading an encoded frame`, 0x8000FFFF)

- **Symptom:** on a laptop with Intel and NVIDIA graphics, whose screen is on the Intel one, every MP4 fails about 1.2 s after it starts, with `encoder_failed reading an encoded frame: 0x8000FFFF` (E_UNEXPECTED).
- **Cause (deduced, there is no Intel card here):** an asynchronous encoder allows one `ProcessOutput` for each `METransformHaveOutput`, and answers E_UNEXPECTED to any other. When the encoder announced a format change (`MF_E_TRANSFORM_STREAM_CHANGE`), the engine accepted it and asked again at once, without an event. That is the only place where it did so.
- **Fix:** `next_output` in `encode.rs` accepts the new format and waits for the next event. A synchronous encoder, which has no events, is still asked again at once. Tests with a simulated encoder that follows the documented rule.
- **If it comes back:** the log now says `The encoder changed its output format` and how many frames came out before the failure. Without the first line, the cause is another one.

## 2026-12-28: a test never sees the app's window open on the invisible desktop

- **Symptom:** `App: opens once...` timed out waiting for the window, although `Frameboise.exe` had opened it.
- **Cause:** `IsWindowVisible` is always false on a window station that is not the interactive one.
- **Fix:** the test reads the window's own style, `GetWindowLong(GWL_STYLE) & WS_VISIBLE`.

## 2026-12-28: leaving the app would cut a recording in progress

- **Symptom:** found while reading the code, not seen in use: `Application.Shutdown` closes every window before the module is stopped.
- **Fix:** `StandaloneHost.Exit` and `SessionEnding` stop the module first, then the application.

## 2026-12-27: NVIDIA's encoder ignores a field of a structure, without an error

- **Symptom:** the QP map per block had no effect in `nvenc.rs`; everything else worked.
- **Cause:** the codec part of `NV_ENC_PIC_PARAMS` is 1544 bytes, not 1536, so every field after it was 8 bytes early. The driver only checks the version number.
- **Fix:** `codec: [u64; 193]`, 3360 bytes in all, with a compile-time check of the size.
- **Prevention:** a size assertion for each structure, and a test with an extreme value for each field after a union: a setting that changes nothing is a wrong offset until proven otherwise.

## 2026-12-27: the engine hangs with NVIDIA's look-ahead

- **Symptom:** with look-ahead on, recording stops for good after some frames.
- **Cause:** not found. The encoder keeps more frames than its documentation leads to expect, and the pool runs dry.
- **Fix:** no look-ahead. Temporal adaptive quantization gives most of the gain without it.

## 2026-12-27: a setting looks far better than it is in VMAF

- **Symptom:** 5 B-frames looked like a large gain that nobody could see.
- **Cause:** VMAF looked at one frame in three, and with groups of six that is always one of the better ones.
- **Prevention:** sample at a step with no common factor with the group (every 5th for groups of 4), or every frame.

## 2026-12-26: a window test passes here and times out on GitHub's runner

- **Symptom:** `comes off the screen with a fade and a shadow` timed out only there, and the window it left open made the next tests fail too.
- **Cause:** the runner has the animations of Windows off, so the capture is in the center before the first callback. The test took that place for the starting point.
- **Fix:** the test measures where the picture is, not how far it went.
- **Again on 2026-12-27, `timed out: on the way`:** the runner stalled longer than the 400 ms of the slide, so the test never saw the picture on its way. Reproduced here with a pause of 600 ms. In that test the slide now takes 3 s (`Theme.Resources["Motion.Center"]`). A test that has to catch an animation halfway must make it longer than any stall.
- **Prevention:** `Theme.Animates` lets the tests answer for Windows, and that test runs both ways. Anything animated needs both. When many window tests fail together, the first one is the cause.

## 2026-12-26: high quality video is soft in fine details, with faint noise around text

- **Symptom:** thin colored text and lines lost sharpness in High, although the calibration said VMAF 97.
- **Cause:** High was the constant-quality value 70, which is QP 25. VMAF was tuned on natural video and hardly drops for this; PSNR of the same clip was 5 dB below what the encoder can do.
- **Fix:** High is 90 (QP 19). Since NVIDIA's encoder ignores `MaxBitRate` at constant quality (408 Mbps in a grainy scene), `governor.rs` holds the peak by changing `AVEncCommonQuality` during the recording, which the encoder does follow.
- **Prevention:** judge screen content by PSNR per plane and by eye at 300%, not by VMAF alone. The engine never overwrites its output: give each run of a sweep a new name, or the old file is measured again.

## 2026-12-26: something that should fade in shows whole for one frame first

- **Symptom:** the shadow of a new screenshot was at full strength in the frame before its fade began.
- **Cause:** `DrawingContext.PushOpacity(value, clock)` draws `value` until the clock's first tick. A clock made inside `CompositionTarget.Rendering` ticks only in the next frame.
- **Fix:** `value` is where the fade starts (`EditorCanvas.LiftBase`), not where it ends. Once it is over, the clock keeps the final value.
- **Prevention:** the window test `comes off the screen with a fade and a shadow` compares a pixel under the shadow in that first frame.

## 2026-12-26: the engine refuses a picture sent through stdin (`invalid_args`), only from some consoles

- **Symptom:** `frameboise-engine.exe text` answered "not a picture that can be read" when the tests ran in a UTF-8 console, and worked from a process with no console.
- **Cause:** on .NET Framework, `Process.StandardInput` is a `StreamWriter` with the console's input encoding, and it writes that encoding's byte order mark as soon as it is created, before anything goes to its `BaseStream`.
- **Fix:** the engine skips a byte order mark at the start of its input (`read_input` in `text.rs`, as `parse_command` already did for commands), with a test.
- **Prevention:** a program that reads binary stdin from .NET Framework must expect those three bytes.

## 2026-12-26: `error calling dlltool 'dlltool.exe': program not found` building the `windows` crate

- **Symptom:** `cargo build` fails in `windows-threading`, `windows-result` and `windows-strings`. With the toolchain's own `dlltool` on `PATH`, it fails with `dlltool could not create import library ... CreateProcess`.
- **Cause:** this PC's default Rust toolchain is `stable-x86_64-pc-windows-gnu`, whose bundled MinGW tools are incomplete. The `windows` crate needs a working `dlltool` on the GNU target.
- **Fix:** build with `stable-x86_64-pc-windows-msvc`, which is installed along with the VS 2022 Build Tools. Verified with a probe on `windows` 0.62.2.
- **Prevention:** pin the MSVC toolchain in `engine/rust-toolchain.toml` instead of relying on the machine default.

## 2026-12-26: text of a card or row cut off instead of wrapping

- **Symptom:** in the module page and in the action cards, a long description ran out of the button and lost its end. `TextWrapping` and `TextTrimming` had no effect.
- **Cause:** the host's `Button` template lays its content out in a horizontal `StackPanel`, which measures children with unlimited width.
- **Fix:** `Fb.Template.CardButton` in `Theme/Controls.xaml`, used by `Fb.Action` and `Fb.Row`: a template of our own with a plain `ContentPresenter`.
- **Prevention:** a button whose content has more than one line needs that template.

## 2026-12-26: gap between the trail and the head of a strongly bent arrow

- **Symptom:** a visible break where the Frameboise arrow's trail meets its head, only with a large curve.
- **Cause:** the neck was placed by the Bezier parameter `t`, treating it as if it were distance. On a bent curve the two differ.
- **Fix:** `ArrowElement.Before(distance)` searches the parameter by the real distance to the tip; the head's axis and the neck both come from it. A test counts the separate pieces of the drawn arrow.

## 2026-12-26: `Could not save settings` with a sharing violation from `File.Replace`

- **Symptom:** `IOException: The process cannot access the file because it is being used by another process`, now and then, when saving right after another save.
- **Cause (deduced):** something else, usually the antivirus, holds a file that was just written for a few milliseconds, and `File.Replace` does not wait. The settings store is the only writer, and it serializes its own writes.
- **Fix:** `FileMover.Place` tries again for up to a quarter of a second, and is used by settings, images and recordings. Settings already on disk are not written again.

## 2026-12-26: windows, clipboard and module tests without touching the desktop in use

- **Symptom:** the overlay, the editor window, the clipboard and the module's life cycle can only be tested with real windows, which would take the focus and the clipboard of whoever is using the PC.
- **Fix:** `WindowTests` starts the test program again on a window station of its own (`CreateWindowStation`, `CreateDesktop`, `STARTUPINFO.lpDesktop`). It has its own clipboard and focus, and nothing is ever visible. That part refuses to run on `WinSta0`.
- **Limits of such a desktop:** `BitBlt` from the screen fails, so tests put a picture in `FrozenScreen.Source`; `RegisterHotKey` is refused; Desktop Duplication does not work. Outside a running `Application`, a `DispatcherSynchronizationContext` has to be set by hand, or code after `await` continues on another thread.

## 2026-12-26: "Whole screen at once" did nothing in a borderless game

- **Symptom:** found before release, from a probe: with Path of Exile 2 in front, `SHQueryUserNotificationState` returns `QUNS_BUSY` (2), and the code only accepted `QUNS_RUNNING_D3D_FULL_SCREEN` (3).
- **Cause:** Windows reports Direct3D only for exclusive full screen. Most current games are borderless.
- **Fix:** `FullscreenState.IsFullScreen` accepts both; the window in front still has to cover a whole monitor. A full-screen video counts too, which is acceptable because the mode is the user's choice.

## 2026-12-26: `#[implement]` fails: cannot find `windows_core` in the crate root

- **Cause:** the macro writes `::windows_core` paths, but the engine depends only on `windows`.
- **Fix:** in `engine/src/main.rs`, `extern crate self as windows_core;` plus `use windows::core::*;`.

## 2026-12-26: NVIDIA's encoder refuses the output type (0xC00D6D76) and the engine falls back to software

- **Cause:** the peak buffer was too large for the requested H.264 level. Without a level, the encoder declared 5.1 or 6.1 for 1080p60.
- **Fix:** do not set `MF_MT_MPEG2_LEVEL`; set `AVEncCommonBufferSize` to one second at the peak rate, in bytes. 1080p60 is then declared as level 4.2.
- **Expected:** very small and very wide H.264 areas (100x40 and 5120x1440 were seen) fail with the same code and are recorded by the processor, with a warning.

## 2026-12-26: video from the software H.264 encoder starts one frame late

- **Cause:** with B-frames, Microsoft's encoder shifts every sample time by one frame.
- **Fix:** measure the shift on the first output and subtract it from all of them (`Worker::display_time` in `video.rs`).

## 2026-12-26: AAC sound is 21 ms early after the edit list

- **Cause:** Microsoft's AAC encoder adds no priming, while the edit list skipped 1024 samples.
- **Fix:** feed 1024 silent samples first.

## 2026-12-26: VMAF near 18 on a visibly good encode

- **Cause:** `setpts=N` on inputs with different time bases pairs the wrong frames.
- **Fix:** `settb=1/60,setpts=N` on both inputs, and never two sweeps on the same temporary files.

## 2026-12-26: the page and the settings scroll far too much with SmoothMice running

- **Symptom:** in the development host, one turn of the wheel jumped past the target.
- **Cause:** WPF's `ScrollViewer` moves a fixed 48 px per message and ignores `Delta`; SmoothMice sends a notch as dozens of small deltas. SwissTechKnife corrects this for its own process (its `ERRORS.md`, 2026-10-26), but the development host is another process.
- **Fix:** the correction now lives in the SDK and its theme turns it on; `lib/SwissTechKnife.Sdk.dll` was refreshed. `WheelSteps` also replaces the sums of fractions in the editor and the picker: 15 times 8/120 can add up to 0.9999 and lose the notch, and a remainder survived a change of direction.
- **Prevention:** the host's `docs/MODULES.md`, *Mouse wheel*. A test sends 15 messages of 8 and expects one notch.

## 2026-12-26: the editor's controls stop following the picture

- **Symptom:** the picture moves and the controls come back where they were.
- **Cause:** dragging the controls once pinned them to the screen for good, and so did a click on their background with a pixel of jitter. Harmless while the capture could not move; found by reading the code, not by watching it happen.
- **Fix:** a drag needs more than 3 px, and the place given to the controls moves along with the picture (`EditorView.Follow`). After a movement they are placed again even with the pointer over them.
- **Prevention:** the window test checks where the controls are, not only that they fade.

## 2026-12-26: a scrolling screenshot of a small list ends early, or repeats a band

- **Symptom:** found in simulated pages: a window whose list is a small part of it stopped at 1500 of 4000 rows, and sparse side panels were taken for a footer hundreds of pixels tall.
- **Cause:** a frame that went too far was read as "nothing moved", because almost everything around the list is still. And cells near the edges, with no counterpart in the other frame, counted as fixed.
- **Fix:** `Movement.Unclear` separates "most is still, but a good part changed" from "nothing moved", and goes back in smaller steps. Fixed cells need a counterpart to compare with, and a strip where nothing passes is a side panel (`Stitcher.FindStill`).
- **Prevention:** `Scroll:` tests print the fixed bars found (`fixed top+bottom`); a page without bars has to print `0+0`.

## 2026-12-26: the DevHost takes 300 MB

- **Symptom:** 296 MB in Task Manager after a few captures, with nothing open but the page.
- **Cause:** two things. A WPF window on the graphics card makes the NVIDIA driver keep some 200 MB in the process. And the pixels of closed captures stay until the next collection, which an idle process never needs.
- **Fix:** `RenderMode.SoftwareOnly` in the DevHost, and `Core/MemoryCare`: a collection off the UI thread shortly after each use, hidden windows closed after two minutes. The driver's DLLs are still loaded, since WPF asks it about the card; what is gone is the device.
- **Prevention:** `Memory:` tests fail above 50 MB at rest. Committed memory levels off around 200 MB on the third capture; one that grows with each capture is a leak.

## 2026-12-26: `RenderOptions.SetBitmapScalingMode` has no effect on a `DrawingVisual`

- **Symptom:** moving the picture took 50 to 100 ms per frame in software, and the fine filter below 100% zoom never applied.
- **Cause:** the property only reaches a `UIElement`. On a plain visual nothing reads it, and there is no error: pictures always use the linear filter, four times slower than copying pixels.
- **Fix:** `Ui/PixelVisual` sets `VisualBitmapScalingMode`. A test compares both filters.

## 2026-12-26, CI: `opening the video processor: No such interface supported (0x80004002)`

- **Symptom:** on GitHub's Windows runner every MP4 recording fails with `encoder_failed`; GIFs record.
- **Cause:** the runner has no graphics card. Windows' software renderer has no `ID3D11VideoDevice`, which converts the picture for the encoder.
- **Fix:** the tests accept exactly that error, only when `GITHUB_ACTIONS` is set, and test discarding with a GIF there. The README says that MP4 needs a graphics card.
- **Prevention:** the MP4 path is only tested locally: run `scripts/build.ps1` before a release.

## 2026-12-26: the pencil's line stays jagged and gets ripples

- **Symptom:** the staircase of whole pixels survived the release, and odd bumps appeared along the line.
- **Cause:** nothing averaged the points. Ramer-Douglas-Peucker at 0.75 px keeps the extremes of a jagged line, which are the noise itself, and leaves points at very uneven distances; a uniform Catmull-Rom curve overshoots between those.
- **Fix:** `StrokeSmoother`: even spacing first, then averages along the line, the strongest that respects the shape.
- **Prevention:** the pencil's test measures the turns of a shaken line, a circle, small loops and a corner; `sheet-pencil.png` shows raw and smoothed side by side.

## CI: `Tests failed.` although every test passed (exit code 0xC000000D)

- **Seen in:** Tamarillo, 2026-10-19. Not yet seen here; the workflow already has the fix.
- **Cause:** on GitHub's Windows Server runner a test process that used WinRT or Media Foundation can fail fast while tearing down, after `Main` returned 0.
- **Fix:** `module-release.yml` builds with `-SkipTests` and runs the tests in a step of their own, judged by the `N passed, 0 failed` line. Locally `scripts/build.ps1` still uses the exit code.

## 2026-12-27: window tests fail together, starting with `a letter picks the tool: expected Rectangle, got Select`

- **Symptom:** most of `Windows: editor, picker, clipboard and module` fails, and passes when run again. A key sent as `B` arrives as `Ctrl + B`.
- **Cause (likely):** Ctrl was held on the real keyboard meanwhile. The tests raise their own key events, but `Keyboard.Modifiers` is the state of the PC, also on the invisible desktop. The tests that follow fail because the first one leaves its window open.
- **Fix:** run the group again without using the keyboard: `Frameboise.Tests.exe "Windows: editor"`.

## 2026-12-28: an annotation inside the screenshot enlarges it with a blurred border

- **Symptom:** after drawing, the image gains some 26 blurred pixels on one or more sides, as if something had been placed outside.
- **Cause:** any ink more than 1 px past the area enlarged the image. A 4 px rectangle drawn along the border passes it by 2 px, the bow of a long arrow near the top by up to 50, a step in a corner by its radius. A capture of a whole screen hid it, because there 24 px were tolerated. Reported from another PC and reproduced here with the same kind of drawing; not confirmed on that PC.
- **Fix:** see *The border (R43)* in `docs/PLAN.md`. Test: `Editor: an annotation along the border of the area does not enlarge the image`.
- **If it comes back:** the log has a line `Editor: the image grew from ...` with the annotation, its size and its bounds.

## 2026-12-28: a recording fails and the log says nothing

- **Cause:** `engine_missing` and `engine_lost` were shown on screen but never logged, and an exception in the discarded task of `Recorder.BeginAsync` was lost.
- **Fix:** all of them are logged, with the engine's exit code in hexadecimal. The engine now says what it does (R42). `_ = SomethingAsync()` hides failures: catch and log inside.
