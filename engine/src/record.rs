//! One recording: picks the source and the output, and moves frames between them.

use crate::args::{Audio, CaptureApi, Kind, Record, Rect, Source as SourceKind};
use crate::audio::AudioTrack;
use crate::capture::{Desktop, Duplication, Moment, Source, Update};
use crate::clock::{self, SECOND};
use crate::control::{Control, End};
use crate::gif_sink::GifSink;
use crate::gpu::{self, Draw, Gpu, Pass};
use crate::ipc::{self, Command, EngineError, Json, Result};
use crate::synthetic::{FileSource, Synthetic};
use crate::video::{self, VideoSink};
use crate::wgc::Wgc;
use std::fs::{File, OpenOptions};
use std::os::windows::fs::OpenOptionsExt;
use std::sync::Arc;
use std::time::Duration;
use windows::Win32::Graphics::Direct3D11::ID3D11Texture2D;
use windows::Win32::Storage::FileSystem::{FILE_SHARE_DELETE, FILE_SHARE_READ};

/// The longest the loop sleeps, which bounds how late a stop is noticed.
const TICK: Duration = Duration::from_millis(50);

/// What the file ended up holding.
pub struct Totals {
    pub bytes: u64,
    pub frames: u64,
    /// In 100 ns.
    pub duration: i64,
}

enum Sink {
    Video(VideoSink),
    Gif(GifSink),
}

impl Sink {
    fn submit(&mut self, picture: &ID3D11Texture2D, time: i64, dirty: Rect) -> Result<bool> {
        match self {
            Sink::Video(v) => v.submit(picture, time),
            Sink::Gif(g) => g.submit(picture, time, dirty),
        }
    }

    fn fps(&self) -> u32 {
        match self {
            Sink::Video(v) => v.fps,
            Sink::Gif(g) => g.fps,
        }
    }

    fn started(&self, (w, h): (i32, i32)) {
        let (name, hardware) = match self {
            Sink::Video(v) => (v.encoder.as_str(), v.hardware),
            Sink::Gif(_) => ("GIF", false),
        };
        ipc::emit(
            Json::event("started").str("encoder", name).bool("hardware", hardware).num("width", w).num("height", h).num("fps", self.fps()),
        );
    }
}

/// Turns the region and its pointer into the picture to encode.
struct Composer {
    output: (i32, i32),
    cursor: bool,
    /// The region with the pointer on it.
    composed: Option<ID3D11Texture2D>,
    /// The final size, when it differs from the region.
    scaled: Option<(ID3D11Texture2D, Rect)>,
}

impl Composer {
    fn new(gpu: &Gpu, region: (i32, i32), output: (i32, i32), cursor: bool) -> Result<Composer> {
        let scaled = if region == output {
            None
        } else {
            Some((gpu.canvas(output.0, output.1)?, Rect::new(0, 0, output.0, output.1)))
        };
        Ok(Composer { output, cursor, composed: None, scaled })
    }

    /// `dirty` comes in region coordinates and leaves in output coordinates.
    fn render(&mut self, d: &Desktop, dirty: &mut Rect) -> Result<ID3D11Texture2D> {
        let mut picture = d.texture.clone();
        if self.cursor && !d.pointer.area().intersect(&d.whole()).is_empty() {
            let composed = match &self.composed {
                Some(c) => c.clone(),
                None => self.composed.insert(d.gpu.canvas(d.w, d.h)?).clone(),
            };
            d.gpu.copy(&composed, 0, 0, &d.texture, &d.whole());
            d.pointer.draw(&d.painter, &d.texture, &composed)?;
            picture = composed;
        }
        if let Some((target, size)) = &self.scaled {
            // Grown to whole pixels.
            *dirty = {
                let r = *dirty;
                let (x, y) = (r.x as i64 * size.w as i64 / d.w as i64, r.y as i64 * size.h as i64 / d.h as i64);
                let right = (r.right() as i64 * size.w as i64 + d.w as i64 - 1) / d.w as i64;
                let bottom = (r.bottom() as i64 * size.h as i64 + d.h as i64 - 1) / d.h as i64;
                Rect::new(x as i32, y as i32, (right - x) as i32, (bottom - y) as i32).intersect(size)
            };
            d.painter.draw(&Draw {
                pass: Pass::Scale,
                target,
                source: &picture,
                pointer: None,
                dest: *size,
                from: d.whole(),
                clip: Some(*dirty),
                size: (0, 0),
                mode: 0,
            })?;
            picture = target.clone();
        }
        Ok(picture)
    }
}

pub fn run(r: &Record) -> bool {
    let file = match create(r) {
        Ok(f) => f,
        Err(e) => {
            ipc::emit_error(&e);
            return false;
        }
    };
    gpu::log_hardware();
    let control = Arc::new(Control::default());
    listen(control.clone());
    let progress = Progress::start(control.clone());

    let ended = record(r, file, &control);
    progress.stop();
    ipc::log(&format!("The screen changed {} times", Control::read(&control.updates)));

    let (discard, error) = {
        let mut s = control.state();
        (s.end == Some(End::Discard), s.error.take())
    };
    let (file, totals, error) = match ended {
        Ok((file, totals, size)) => (file, totals.map(|t| (t, size)), error),
        Err(e) => (None, None, Some(e)),
    };
    // Closed before the host is told that it can open it.
    drop(file);
    if discard {
        let _ = std::fs::remove_file(&r.out);
        ipc::emit(Json::event("discarded"));
        return true;
    }
    if let Some(e) = &error {
        ipc::emit_error(e);
    }
    match totals {
        Some((t, (w, h))) => ipc::emit(
            Json::event("stopped")
                .str("path", &r.out.to_string_lossy())
                .num("ms", (t.duration + 5_000) / 10_000)
                .num("bytes", t.bytes)
                .num("frames", t.frames)
                .num("dropped", Control::read(&control.dropped))
                .num("width", w)
                .num("height", h),
        ),
        None => {
            // Nothing playable: leave no empty file behind. It is ours, see `create`.
            let _ = std::fs::remove_file(&r.out);
            if error.is_none() {
                ipc::emit_error(&EngineError::new("no_frames", "the recording ended before the first frame"));
                return false;
            }
        }
    }
    error.is_none()
}

/// Creates the file, never replacing one that exists.
fn create(r: &Record) -> Result<File> {
    OpenOptions::new()
        .write(true)
        .create_new(true)
        .share_mode((FILE_SHARE_READ | FILE_SHARE_DELETE).0)
        .open(&r.out)
        .map_err(|e| match e.kind() {
            std::io::ErrorKind::AlreadyExists => EngineError::new("file_exists", format!("{} already exists", r.out.display())),
            _ => EngineError::io(&format!("creating {}", r.out.display()), &e),
        })
}

/// Follows the host's commands. The thread is left behind when the process ends,
/// because a blocked read of stdin cannot be interrupted.
fn listen(control: Arc<Control>) {
    let handle = move |command| {
        ipc::log(&format!("Told to {command:?}"));
        match command {
            Command::Stop => control.end(End::Stop),
            Command::Discard => control.end(End::Discard),
            Command::Pause if control.pause() => ipc::emit(Json::event("paused")),
            Command::Resume if control.resume() => ipc::emit(Json::event("resumed")),
            Command::Pause | Command::Resume => {}
        }
    };
    let _ = std::thread::Builder::new().name("commands".into()).spawn(move || ipc::read_commands(handle));
}

/// Seconds without getting any further after which the log says so. An encoder that looks
/// ahead takes a few even when all is well, because a still screen has one frame a second.
const STALL: u32 = 8;

/// What a recording cannot go on without right now, or `None` when all is well.
fn waiting_for(started: bool, paused: bool, ended: bool, frames: u64) -> Option<&'static str> {
    match () {
        _ if ended => Some("the end of the file"),
        _ if paused => None,
        _ if !started => Some("the first picture of the screen"),
        _ if frames == 0 => Some("the first frame from the encoder"),
        _ => None,
    }
}

/// Reports once per second while recording.
struct Progress {
    done: std::sync::mpsc::Sender<()>,
    thread: Option<std::thread::JoinHandle<()>>,
}

impl Progress {
    fn start(control: Arc<Control>) -> Progress {
        let (done, wait) = std::sync::mpsc::channel::<()>();
        let run = move || {
            let mut stalled = (None, 0);
            while wait.recv_timeout(Duration::from_secs(1)) == Err(std::sync::mpsc::RecvTimeoutError::Timeout) {
                let ms = {
                    let s = control.state();
                    let frames = Control::read(&control.frames);
                    let what = waiting_for(s.clock.started(), s.paused, s.end.is_some(), frames);
                    stalled = if what == stalled.0 { (what, stalled.1 + 1) } else { (what, 1) };
                    if let (Some(what), STALL) = stalled {
                        let (updates, dropped) = (Control::read(&control.updates), Control::read(&control.dropped));
                        ipc::log(&format!("Waiting for {what} for {STALL} s; the screen changed {updates} times, {frames} frames encoded, {dropped} dropped"));
                    }
                    if !s.clock.started() || s.paused || s.end.is_some() {
                        continue;
                    }
                    s.clock.elapsed(clock::now()) / 10_000
                };
                ipc::emit(
                    Json::event("progress")
                        .num("ms", ms)
                        .num("bytes", Control::read(&control.bytes))
                        .num("frames", Control::read(&control.frames))
                        .num("dropped", Control::read(&control.dropped)),
                );
            }
        };
        Progress { done, thread: std::thread::Builder::new().name("progress".into()).spawn(run).ok() }
    }

    fn stop(self) {
        drop(self.done);
        if let Some(t) = self.thread {
            let _ = t.join();
        }
    }
}

type Outcome = (Option<File>, Option<Totals>, (i32, i32));

fn record(r: &Record, file: File, control: &Arc<Control>) -> Result<Outcome> {
    let limit = r.duration_ms.map(|ms| ms as i64 * 10_000);
    let (gpu, monitor, region) = match &r.source {
        SourceKind::Screen => {
            let monitor = gpu::find_monitor(&r.monitor)?;
            let whole = Rect::new(0, 0, monitor.rect.w, monitor.rect.h);
            let region = r.rect.intersect(&whole);
            if region.is_empty() {
                return Err(EngineError::new("invalid_args", "the area is outside the monitor"));
            }
            (Gpu::new(Some(&monitor.adapter))?, Some(monitor), region)
        }
        _ => (Gpu::new(None)?, None, Rect::new(0, 0, r.rect.w, r.rect.h)),
    };
    let (region, output) = sizes(r.kind, region, r.max_width)?;
    ipc::log(&format!("Region {}x{} at {},{}; output {}x{}", region.w, region.h, region.x, region.y, output.0, output.1));

    let mut desktop = Desktop::new(&gpu, region.w, region.h)?;
    let mut composer = Composer::new(&gpu, (region.w, region.h), output, r.cursor)?;
    let mut sink = match r.kind {
        Kind::Mp4 => {
            let options = video::Options {
                width: output.0,
                height: output.1,
                fps: r.fps,
                codec: r.codec,
                quality: r.quality,
                level: r.level,
                software: r.software,
            };
            let audio = match r.audio {
                Audio::None => None,
                kind => AudioTrack::open(kind)
                    .map_err(|e| ipc::warn("audio_unavailable", &format!("Recording without sound: {}", e.message)))
                    .ok(),
            };
            Sink::Video(VideoSink::new(&gpu, &options, file, control, audio)?)
        }
        Kind::Gif => Sink::Gif(GifSink::new(&gpu, output, r.fps, r.dither, r.quality, file, control)?),
    };

    let fps = sink.fps();
    // The test sources keep to the limit themselves, on their own time.
    let screen_limit = limit.filter(|_| r.source == SourceKind::Screen);
    let source: Result<Box<dyn Source>> = match (&r.source, &monitor) {
        (SourceKind::Synthetic, _) => {
            Synthetic::new(&gpu, region.w, region.h, fps, r.cursor, limit, control.clone()).map(|s| Box::new(s) as _)
        }
        (SourceKind::File(path), _) => FileSource::new(path, region.w, region.h, fps, limit).map(|s| Box::new(s) as _),
        (SourceKind::Screen, Some(m)) => open_screen(&gpu, m, region, r),
        (SourceKind::Screen, None) => Err(EngineError::new("monitor_not_found", "no monitor")),
    };
    let result = source.and_then(|mut s| pump(s.as_mut(), &mut desktop, &mut composer, &mut sink, control, screen_limit));

    // Whatever happened, what was recorded so far is worth keeping.
    let duration = match result {
        Ok(d) => d,
        Err(e) => {
            control.fail(gpu.lost().unwrap_or(e));
            let s = control.state();
            limit.map_or(s.clock.elapsed(clock::now()), |l| l.min(s.clock.elapsed(clock::now())))
        }
    };
    let discard = {
        let mut s = control.state();
        s.length = Some(duration);
        s.end == Some(End::Discard)
    };
    let (file, totals) = match sink {
        Sink::Video(v) if discard => (v.abort(), None),
        Sink::Video(v) => {
            let (file, summary) = v.finish(duration);
            // From 1/90000 s to 100 ns.
            (file, summary.map(|s| Totals { bytes: s.bytes, frames: s.frames, duration: s.duration * 1000 / 9 }))
        }
        Sink::Gif(g) => g.finish((!discard).then_some(duration)),
    };
    Ok((file, totals, output))
}

fn open_screen(gpu: &Gpu, monitor: &gpu::Monitor, region: Rect, r: &Record) -> Result<Box<dyn Source>> {
    if monitor.hdr {
        ipc::warn("hdr", "The monitor is in HDR mode; colors in the recording may look washed out");
    }
    let duplication = match r.api {
        CaptureApi::Wgc => Err(None),
        _ => Duplication::open(gpu, monitor, region, r.cursor).map_err(Some),
    };
    match (duplication, r.api) {
        (Ok(d), _) => Ok(Box::new(d)),
        (Err(Some(e)), CaptureApi::Duplication) => Err(e),
        (Err(e), _) => {
            let w = Wgc::open(gpu, monitor, region, r.cursor).map_err(|w| match &e {
                Some(e) => EngineError::new(e.code, format!("{}; {}", e.message, w.message)),
                None => w,
            })?;
            let why = e.map_or_else(|| "asked for".into(), |e| e.message);
            ipc::warn("capture_fallback", &format!("Using Windows.Graphics.Capture ({why})"));
            Ok(Box::new(w))
        }
    }
}

/// The recorded region and the size of the file.
fn sizes(kind: Kind, mut region: Rect, max_width: Option<u32>) -> Result<(Rect, (i32, i32))> {
    let mut limit = max_width.map_or(i32::MAX, |w| w.min(i32::MAX as u32) as i32);
    let (mut w, mut h) = (region.w, region.h);
    if kind == Kind::Mp4 {
        // 4:2:0 video needs even dimensions. One row or column less, not a blurry resize.
        region.w &= !1;
        region.h &= !1;
        limit &= !1;
        (w, h) = (region.w, region.h);
    }
    if w > limit {
        h = ((h as i64 * limit as i64 + w as i64 / 2) / w as i64).max(1) as i32;
        w = limit;
        if kind == Kind::Mp4 {
            h = (h + 1) & !1;
        }
    }
    if w < 1 || h < 1 || (kind == Kind::Gif && (w > 65535 || h > 65535)) {
        return Err(EngineError::new("invalid_args", "the area is too small or too large"));
    }
    Ok((region, (w, h)))
}

/// Moves frames until the end and returns the duration of the recording.
fn pump(source: &mut dyn Source, desktop: &mut Desktop, composer: &mut Composer, sink: &mut Sink, control: &Control, limit: Option<i64>) -> Result<i64> {
    let interval = SECOND / sink.fps() as i64;
    // The next poll is due one interval after the last one. The allowance lets a frame
    // that is a little early through, so a 60 Hz screen at 60 fps loses none.
    let allowance = interval / 4;
    let mut due = clock::now();
    // Time of the last frame that the sink took, and what changed since.
    let mut last = None::<i64>;
    let mut pending = Rect::default();
    let mut was_paused = false;

    loop {
        let (elapsed, end, paused) = {
            let s = control.state();
            (s.clock.elapsed(clock::now()), s.end, s.paused)
        };
        if end.is_some() {
            return Ok(limit.map_or(elapsed, |l| l.min(elapsed)));
        }
        if let Some(l) = limit.filter(|&l| elapsed >= l) {
            return Ok(l);
        }
        if paused {
            was_paused = true;
            control.sleep(TICK);
            continue;
        }
        if was_paused {
            // The screen may have changed meanwhile, and nothing else would show it.
            was_paused = false;
            pending = desktop.whole();
        }
        let early = due - allowance - clock::now();
        if early > 0 && !source.lossless() {
            control.sleep(Duration::from_nanos(early as u64 * 100).min(TICK));
            continue;
        }

        let mut at = Moment::Counter(clock::now());
        let mut news = false;
        match source.next(desktop, TICK)? {
            Update::End(duration) => return Ok(duration),
            Update::Idle => {}
            // An empty `dirty` means that the change was outside the region.
            Update::Frame { at: when, dirty } => {
                Control::count(&control.updates);
                let now = clock::now();
                due = (due + interval).max(now + interval / 2);
                if !dirty.is_empty() {
                    news = true;
                    at = when;
                    pending = pending.union(&dirty);
                }
            }
        }
        // Even a still screen gets one frame per second, so that a player can seek and a
        // crash loses little.
        if last.is_some_and(|l| elapsed - l >= SECOND) && !source.lossless() {
            pending = desktop.whole();
        }
        // The very first frame has to come from the source.
        if pending.is_empty() || (last.is_none() && !news) {
            continue;
        }

        let time = {
            let mut s = control.state();
            s.clock.start(clock::now());
            match at {
                Moment::File(t) => t,
                // What happened during a pause, or before the first frame, is shown now.
                Moment::Counter(t) => match s.clock.map(t).or_else(|| s.clock.map(clock::now())) {
                    Some(t) => t,
                    None => continue,
                },
            }
        };
        let time = last.map_or(0, |l| time.max(l + allowance));
        if limit.is_some_and(|l| time >= l) {
            continue;
        }

        let mut dirty = pending;
        let picture = composer.render(desktop, &mut dirty)?;
        let mut taken = sink.submit(&picture, time, dirty)?;
        while !taken && source.lossless() && control.state().end.is_none() {
            std::thread::sleep(Duration::from_millis(1));
            taken = sink.submit(&picture, time, dirty)?;
        }
        if !taken {
            // `pending` stays, so the change is shown as soon as there is room.
            if news {
                Control::count(&control.dropped);
            }
            continue;
        }
        if last.is_none() {
            ipc::log("First picture of the screen sent to the encoder");
            sink.started(composer.output);
        }
        last = Some(time);
        pending = Rect::default();
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn a_stall_is_named_by_what_is_missing() {
        assert_eq!(waiting_for(false, false, false, 0), Some("the first picture of the screen"));
        assert_eq!(waiting_for(true, false, false, 0), Some("the first frame from the encoder"));
        assert_eq!(waiting_for(true, false, false, 1), None);
        assert_eq!(waiting_for(true, true, false, 0), None);
        assert_eq!(waiting_for(true, true, true, 9), Some("the end of the file"));
    }

    #[test]
    fn output_sizes() {
        let r = Rect::new(3, 5, 101, 51);
        assert_eq!(sizes(Kind::Mp4, r, None).unwrap(), (Rect::new(3, 5, 100, 50), (100, 50)));
        assert_eq!(sizes(Kind::Gif, r, None).unwrap(), (r, (101, 51)));
        assert_eq!(sizes(Kind::Gif, Rect::new(0, 0, 2560, 1080), Some(1280)).unwrap().1, (1280, 540));
        assert_eq!(sizes(Kind::Mp4, Rect::new(0, 0, 1920, 1080), Some(1281)).unwrap().1, (1280, 720));
        assert!(sizes(Kind::Mp4, Rect::new(0, 0, 1, 50), None).is_err());
    }
}
