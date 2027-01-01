<p align="center">
  <img src="assets/brand/png/logo-256.png" alt="Frameboise logo: a raspberry with one framed piece lifted out" width="112" height="112" />
</p>

<h1 align="center">Frameboise</h1>

<p align="center">
  <strong>Frame it, mark it up, share it.</strong><br />
  Screenshots with a real annotation editor, scrolling ones included, plus video and GIF of any part of the screen.
</p>

<p align="center">
  <a href="https://github.com/luingry/Frameboise/releases/latest"><img src="https://img.shields.io/github/v/release/luingry/Frameboise?style=flat-square&label=release&color=E8386C" alt="Latest release" /></a>
  <img src="https://img.shields.io/badge/SwissTechKnife-module-E8743C?style=flat-square" alt="Also a SwissTechKnife module" />
  <img src="https://img.shields.io/badge/Windows-10%20%7C%2011-0078D4?style=flat-square&logo=windows&logoColor=white" alt="Windows 10 | 11" />
  <img src="https://img.shields.io/badge/.NET%20Framework-4.8-512BD4?style=flat-square" alt=".NET Framework 4.8" />
  <img src="https://img.shields.io/badge/languages-English%20%7C%20Portugu%C3%AAs-555?style=flat-square" alt="English | Português" />
  <img src="https://img.shields.io/badge/license-MIT-555?style=flat-square" alt="MIT license" />
</p>

<p align="center">
  <a href="https://github.com/luingry/Frameboise/releases/latest"><b>⬇ Download for Windows</b></a>
  &nbsp;·&nbsp;
  <a href="#getting-started">Getting started</a>
  &nbsp;·&nbsp;
  <a href="#the-editor">The editor</a>
  &nbsp;·&nbsp;
  <a href="#copying-text">Copying text</a>
  &nbsp;·&nbsp;
  <a href="#scrolling-screenshots">Scrolling</a>
  &nbsp;·&nbsp;
  <a href="#recording">Recording</a>
  &nbsp;·&nbsp;
  <a href="#in-games">In games</a>
  &nbsp;·&nbsp;
  <a href="#for-developers">For developers</a>
</p>

<p align="center">
  <img src="docs/images/editor.png" alt="A captured window cut out and pinned where it was, with the controls floating next to it. An arrow and a text sit outside the picture, which grew to include them over a blurred background" width="820" />
</p>

## Why

Showing something on your screen should take seconds. Too often it takes one app to capture, another to draw an arrow, a third to record, and a wait while the video "processes".

Frameboise does all of it from four shortcuts.

- **It finds the area for you.** Point at a window, a panel or a button and the frame wraps it. Click to take it, or drag to choose your own.
- **Annotations you can still change.** Every arrow, step, text and blur stays an element: click it to move, resize, recolor or delete it.
- **Whole pages in one picture.** It scrolls a page, a folder or an app for you and joins everything in one tall screenshot.
- **Text you can copy out of a picture.** An error message, a table, a video, a PDF that will not let you select: get its text with one key.
- **Recordings are ready when you stop.** Video and GIF are encoded while they record. No processing screen, however long the recording.
- **Small files, clean picture.** Lossless PNGs that drop what they don't need, and video that spends its bytes only on what moves.
- **Light and private.** At rest it does nothing at all, and nothing you capture leaves your PC.

## Getting started

Frameboise comes in two forms, with the same tools. Choose one:

- **On its own.** Download `Frameboise-Setup-<version>.exe` from the [latest release](https://github.com/luingry/Frameboise/releases/latest) and open it. It needs no administrator rights. Windows may warn about an unknown publisher, because the file is not signed: **More info** → **Run anyway**.
- **In SwissTechKnife.** Open [SwissTechKnife](https://github.com/luingry/SwissTechKnife) → **Modules** → **Frameboise** → **Install**.

Then press a shortcut anywhere, even with the window closed:

| Shortcut | What it does |
|---|---|
| **Ctrl + PrtSc** | Screenshot, ready to annotate in the center of the screen |
| **Ctrl + Alt + PrtSc** | Scrolling screenshot. Press again to finish early |
| **Shift + PrtSc** | Records video (MP4). Press again to stop |
| **Ctrl + Shift + PrtSc** | Records a GIF. Press again to stop |

You can change all of them in the settings. The same actions are in the window and in the icon's menu in the notification area.

<p align="center">
  <img src="docs/images/app.png" alt="The Frameboise window: the four captures with their shortcuts, and the latest recordings" width="620" />
</p>

On its own, Frameboise stays in the notification area when you close the window. To have the shortcuts ready every day, turn on **Start with Windows** in the settings. To update, install the new version over the old one: your settings stay.

With both forms running, the first one to start keeps the shortcuts, and the other shows them as taken. Keep only one.

## Choosing the area

<p align="center">
  <img src="docs/images/picker.png" alt="The area picker: the screen is dimmed except for the window under the pointer, with its size in pixels and the keys that work" width="820" />
</p>

The screen freezes the moment you press the shortcut, so open menus and tooltips stay in the picture.

| You want to… | Do this |
|---|---|
| Take the framed area | **Click** |
| Choose a free area | **Drag**. **Shift** keeps it square, **Space** moves it while you drag |
| Frame something larger or smaller | **Mouse wheel** |
| Take the whole screen | **Enter** |
| Cancel | **Esc** or right-click |

## The editor

The capture is cut out and pinned over your desktop, where it was, lifted from it by a soft shadow, with the controls floating next to it. Drag the picture to move it, or any point of its outline to crop it; the controls fade away meanwhile. Elements can go outside the picture: the copied image grows to include them, over a blurred version of the capture.

The keys below are the defaults: each tool's key can be changed in the settings, which warn before taking one that Frameboise already uses.

| Tool | Key | Good to know |
|---|---|---|
| Select | **V** | Click any element to move, resize or change it |
| Pencil | **P** | The stroke is smoothed as you draw |
| Rectangle | **R** | Solid, dashed or dotted, with or without a background, square or rounded corners |
| Ellipse | **E** | **Shift** makes a circle |
| Line | **L** | Solid, dashed or dotted. **Shift** snaps its angle; drag either end to change it |
| Arrow | **A** | Drag the middle handle to bend it. Classic, dashed and dotted styles too |
| Step | **S** | Each click adds the next number. Drag out of the circle to point at something; then drag the circle to move only it, or the tip to move everything |
| Text | **T** | Any installed font. Double-click to edit it again |
| Blur | **B** | Applied when you release; hides whatever is under it |
| Crop | **C** | Drag the outline, the corners or the inside. Can be changed or undone at any time |

- With a tool active, the **mouse wheel** changes its size: line thickness, circle, text or blur strength.
- **Ctrl + wheel** zooms, **Space + drag** moves the view, **Ctrl + 0** goes back to 100%.
- **Ctrl + Z** and **Ctrl + Y** undo and redo, **Ctrl + D** duplicates, **Ctrl + [** and **Ctrl + ]** change what is on top, and the arrow keys nudge.
- **Ctrl + C** copies the finished image and **Ctrl + S** saves it; both close the capture, unless you turn that off in the settings. **Ctrl + Shift + S** asks where to save, as PNG or JPEG.
- **Several captures** can be open at once: a new one leaves the others as they are. Only the one with the focus, or under the pointer, shows its controls. They all step off the screen while you choose, scroll or record a new capture, and then come back.
- **Right-click** anywhere on the capture to discard it: it asks first. **Esc** closes it, and only asks if there are changes you neither copied nor saved.

## Copying text

- **From a screenshot:** the text button in the editor, or **Ctrl + Shift + C**. The editor stays open.
- **Straight from the screen:** press **Ctrl + PrtSc**, then **T**, and choose the area. The text goes to the clipboard and no editor opens.

Tables keep their columns, ready to paste in a spreadsheet. What you blurred is not read. Recognition is the one built into Windows and works offline, in the languages Windows has it for: to add one, install the language in the Windows settings. Very small or low-contrast text may come out with mistakes.

## Scrolling screenshots

Press **Ctrl + Alt + PrtSc** and click what scrolls: a page, a list, a document. Frameboise turns the wheel for you, joins each part as it appears and stops at the end. A small preview next to the area shows the picture growing.

- **It starts where the page is.** Go to the top first if you want all of it.
- **Finish early** with the shortcut or the **Finish** button; what was joined so far opens in the editor. **Esc** cancels.
- **Leave the pointer over the area.** Move it away and the scrolling pauses; bring it back to go on.
- Headers and footers that stay in place appear only once. A side panel that does not scroll repeats along the picture: to leave it out, choose only the part that scrolls.
- The picture goes up to 30,000 pixels tall, less for very wide areas. In the editor, the **mouse wheel** moves along it.

## Recording

<p align="center">
  <img src="docs/images/recording-card.png" alt="The card shown when a recording ends: a thumbnail, the file name, its length and size, and buttons to open it, open its location, copy, save as and delete" width="340" />
</p>

Corner marks show what is being recorded, and a small control has the time, the file size, **Pause**, **Stop** and **Discard**. On Windows 10 2004 and later, neither appears in the recording.

When you stop, a card lets you open the file or its location, copy it to paste in a chat, save it elsewhere or delete it.

| | Video | GIF |
|---|---|---|
| Format | MP4 (H.264, or HEVC for smaller files) | GIF |
| Frame rate | 30 or 60 fps | 10, 20 or 25 fps |
| Sound | System sound, microphone or both | None |
| Size | Original | Up to 960 px wide, or original |

Video is encoded by the graphics card when it has an encoder (NVIDIA, AMD or Intel). Without one, or for a very small or very wide area, the processor does it at up to 30 fps.

## Where files go

Screenshots, videos and GIFs share one folder: `Videos\Frameboise`, or the one you choose in the settings.

With **Save automatically** on, recordings are saved there when they end, and screenshots when you click **Save** or press **Ctrl + S**. With it off, Frameboise asks where each time.

## In games

Frameboise only uses public Windows features: it never injects into, hooks or reads another process.

- **Borderless and most full-screen games:** everything works as on the desktop.
- **Games that minimize when the area picker opens:** in the settings, set **In full-screen games** to **Whole screen at once**. Nothing is drawn over the game: a soft sound confirms, the image goes to the clipboard, and the editor waits until you leave the game.

## Good to know

- A shortcut shown as taken belongs to another program. Change it here or free it there. For plain **PrtSc**, turn off the Snipping Tool shortcut in the Windows keyboard settings.
- A scrolling screenshot needs content that scrolls with the mouse wheel. A video or animation that fills most of the area can make it stop early; you keep what was joined.
- A recording covers one monitor. Screenshots can span several.
- Protected video, such as streaming services, comes out black. That is a Windows rule.
- On an HDR monitor, recorded colors may look washed out.
- If the antivirus blocks `frameboise-engine.exe`, recordings and text copying do not work; screenshots do.

## Where your data lives

Captures stay on your PC, and only in the files you save or record. Frameboise has no account, no upload and no telemetry. Settings stay in `%LOCALAPPDATA%\Frameboise`, or in the module's data folder inside SwissTechKnife.

## Requirements

Windows 10 or 11 (64-bit). .NET Framework 4.8 is already part of Windows.

Recording MP4 needs a graphics card with its driver installed, including the one built into the processor. In a virtual machine without one, only GIF works.

## For developers

The interface is C#/WPF: one module, hosted by SwissTechKnife or by `Frameboise.exe` (`src/Frameboise.App`). A small Rust program, `frameboise-engine.exe`, records and reads text, and runs only while needed.

```powershell
powershell -File scripts/build.ps1              # engine + module + tests + module package
powershell -File scripts/build.ps1 -SkipEngine  # reuse the engine built before
powershell -File scripts/build-installer.ps1    # all of it, plus the installer (needs Inno Setup 6)
powershell -File scripts/render-brand.ps1       # after editing the logo
```

You need the .NET SDK, Rust with the MSVC toolchain and the Visual Studio C++ Build Tools. `Frameboise.DevHost --snapshot <folder> [en|pt-BR]` renders every screen to images.

A new version in `Directory.Build.props`, pushed to `main`, publishes a release with the installer and the module.

- [Requirements, decisions and design](docs/PLAN.md)
- Known problems and their fixes: [ERRORS.md](ERRORS.md)

## License

[MIT](LICENSE) © luingry
