# Agent guide

Frameboise is a screenshot tool with an annotation editor, plus video and GIF recording of any part of the screen. It is one module with two hosts: SwissTechKnife, and `Frameboise.exe` (`src/Frameboise.App`) on its own. **Read `docs/PLAN.md` first**: it holds the requirements, the decisions already made and the phases. Update its status table as phases land.

## Conventions

- Code, comments, docs, commit messages and release notes in English. UI text in English (default) and Brazilian Portuguese through one `Strings` table, every key in both; a test fails on a missing translation. Never hardcode UI text.
- Follow the host's rules: `../SwissTechKnife/AGENTS.md`, `docs/MODULES.md`, `docs/DESIGN_SYSTEM.md`. Host tokens and styles first; the overlay and the editor may add tokens in `src/Frameboise/Theme/Tokens.xaml`. No hard-coded colors, sizes or durations, no solid borders on UI chrome, no native-looking controls, every state change animated. The file save dialog is the one native surface.
- **Lightness is a feature.** Idle means no timer, no polling, no hook, no child process. The one exception is `Core/MemoryCare`, a single-shot timer for the two minutes after a use. The process stays under 50 MB with the page open; `Memory:` tests check it. Nothing on the UI thread touches disk, UI Automation or an encoder.
- **Two hosts, one module.** Features go in the module (`src/Frameboise`) and work the same in both. `src/Frameboise.App` only does what a host does: window, notification-area icon, start with Windows, language, messages.
- **Two languages, one boundary.** UI is C#/WPF on .NET Framework 4.8, in the host process. `frameboise-engine.exe` (Rust, `engine/`) records, reads text and exists only while it is needed. The engine has no UI; the module has no encoder.
- Mouse wheel: `Delta` is any amount, not a notch. Steps go through `Core/WheelSteps`, continuous changes are proportional to it, and `ScrollViewer`s follow it through the SDK theme (host's `docs/MODULES.md`, *Mouse wheel*).
- Never inject into, hook or read the memory of another process. Capture and shortcuts use only public OS APIs (anti-cheat safety).
- `ScreenArea` is the only place that sends input: wheel turns, only during a scrolling screenshot the user started, only while the pointer is over that window, and never over a full-screen game.
- New packages or crates need the owner's approval. Approved: `Microsoft.Windows.SDK.Contracts` (reference only) and the `windows` crate.
- Never overwrite a user's file silently, and never log or persist captured pixels outside what the user asked to save. The same goes for recognized text.
- Test harnesses must not drive `SendInput`, the cursor or global hooks on the real desktop without the owner's explicit OK.
- Logo: edit `src/Frameboise/Theme/Brand.xaml`, then run `scripts/render-brand.ps1`. Never edit the rasters.
- `.ps1` files stay pure ASCII. Edit UTF-8 files with the file tools, never Windows PowerShell `Set-Content`.
- `Directory.Build.props` has the one version, and `module.json` needs a `releaseNotes` entry for it. Pushing a new version to `main` publishes the installer and the module: only with the owner's go-ahead. `scripts/test-installer.ps1` runs only in CI.
- Run `powershell -File scripts/build.ps1` before handing off, look at the `--snapshot` images for visual changes, and record non-trivial fixes in `ERRORS.md`.
