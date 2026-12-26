//! Command line of the engine.

use std::path::PathBuf;

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Kind {
    Mp4,
    Gif,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Codec {
    H264,
    Hevc,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Quality {
    Balanced,
    High,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Audio {
    None,
    System,
    Mic,
    Both,
    /// Hidden, for tests: a click at every second.
    Test,
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub enum Source {
    Screen,
    /// Tests: a pattern drawn on the GPU at the asked rate.
    Synthetic,
    /// Tests: raw BGRA frames of the size of `--rect`, read as fast as they are encoded.
    File(PathBuf),
}

/// Which capture API to use; the default tries duplication first.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum CaptureApi {
    Auto,
    Duplication,
    Wgc,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Default)]
pub struct Rect {
    pub x: i32,
    pub y: i32,
    pub w: i32,
    pub h: i32,
}

impl Rect {
    pub fn new(x: i32, y: i32, w: i32, h: i32) -> Self {
        Self { x, y, w, h }
    }

    pub fn right(&self) -> i32 {
        self.x + self.w
    }

    pub fn bottom(&self) -> i32 {
        self.y + self.h
    }

    pub fn is_empty(&self) -> bool {
        self.w <= 0 || self.h <= 0
    }

    pub fn intersect(&self, o: &Rect) -> Rect {
        let (x, y) = (self.x.max(o.x), self.y.max(o.y));
        let r = Rect::new(x, y, self.right().min(o.right()) - x, self.bottom().min(o.bottom()) - y);
        if r.is_empty() {
            Rect::default()
        } else {
            r
        }
    }

    pub fn union(&self, o: &Rect) -> Rect {
        if self.is_empty() {
            return *o;
        }
        if o.is_empty() {
            return *self;
        }
        let (x, y) = (self.x.min(o.x), self.y.min(o.y));
        Rect::new(x, y, self.right().max(o.right()) - x, self.bottom().max(o.bottom()) - y)
    }

    pub fn offset(&self, dx: i32, dy: i32) -> Rect {
        Rect::new(self.x + dx, self.y + dy, self.w, self.h)
    }
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct Record {
    pub kind: Kind,
    pub out: PathBuf,
    pub monitor: String,
    pub rect: Rect,
    pub fps: u32,
    pub quality: Quality,
    pub codec: Codec,
    pub cursor: bool,
    pub audio: Audio,
    pub max_width: Option<u32>,
    pub dither: bool,
    pub source: Source,
    pub duration_ms: Option<u64>,
    pub api: CaptureApi,
    /// Tests: overrides the constant-quality value that `quality` stands for.
    pub level: Option<u32>,
    /// Tests: uses the software encoder even when there is hardware.
    pub software: bool,
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub enum Invocation {
    Record(Box<Record>),
    Shot { monitor: String },
    Probe,
    /// Reads the text of a picture given on stdin.
    Text,
    /// Diagnostics: what the hardware encoders accept.
    EncoderInfo,
}

pub fn parse(args: &[String]) -> Result<Invocation, String> {
    let (command, rest) = args.split_first().ok_or("missing command: record, shot, text or probe")?;
    match command.as_str() {
        "probe" => Ok(Invocation::Probe),
        "text" => Ok(Invocation::Text),
        "encoder-info" => Ok(Invocation::EncoderInfo),
        "shot" => {
            let mut monitor = None;
            for (name, value) in pairs(rest)? {
                match name {
                    "--monitor" => monitor = Some(value.to_string()),
                    _ => return Err(format!("unknown option {name}")),
                }
            }
            Ok(Invocation::Shot { monitor: monitor.ok_or("--monitor is required")? })
        }
        "record" => record(rest).map(|r| Invocation::Record(Box::new(r))),
        other => Err(format!("unknown command {other}")),
    }
}

fn pairs(args: &[String]) -> Result<Vec<(&str, &str)>, String> {
    args.chunks(2)
        .map(|c| match c {
            [name, value] if name.starts_with("--") => Ok((name.as_str(), value.as_str())),
            [name, ..] if !name.starts_with("--") => Err(format!("unexpected argument {name}")),
            [name, ..] => Err(format!("{name} needs a value")),
            [] => unreachable!("chunks are never empty"),
        })
        .collect()
}

fn record(args: &[String]) -> Result<Record, String> {
    let (mut kind, mut out, mut monitor, mut rect) = (None, None, None, None);
    let (mut fps, mut quality, mut codec, mut cursor) = (None, Quality::Balanced, Codec::H264, true);
    let (mut audio, mut max_width, mut dither) = (Audio::None, None, false);
    let (mut source, mut duration_ms, mut input) = (Source::Screen, None, None);
    let (mut api, mut level, mut software) = (CaptureApi::Auto, None, false);

    for (name, value) in pairs(args)? {
        let bad = || format!("invalid value for {name}: {value}");
        match name {
            "--kind" => {
                kind = Some(match value {
                    "mp4" => Kind::Mp4,
                    "gif" => Kind::Gif,
                    _ => return Err(bad()),
                })
            }
            "--out" => out = Some(PathBuf::from(value)),
            "--monitor" => monitor = Some(value.to_string()),
            "--rect" => rect = Some(parse_rect(value).ok_or_else(bad)?),
            "--fps" => fps = Some(value.parse().ok().filter(|f| (1..=240).contains(f)).ok_or_else(bad)?),
            "--quality" => {
                quality = match value {
                    "balanced" => Quality::Balanced,
                    "high" => Quality::High,
                    _ => return Err(bad()),
                }
            }
            "--codec" => {
                codec = match value {
                    "h264" => Codec::H264,
                    "hevc" => Codec::Hevc,
                    _ => return Err(bad()),
                }
            }
            "--cursor" => cursor = parse_bool(value).ok_or_else(bad)?,
            "--audio" => {
                audio = match value {
                    "none" => Audio::None,
                    "system" => Audio::System,
                    "mic" => Audio::Mic,
                    "both" => Audio::Both,
                    "test" => Audio::Test,
                    _ => return Err(bad()),
                }
            }
            "--max-width" => {
                // 0 means "original size", so the host can always send the option.
                let w: u32 = value.parse().map_err(|_| bad())?;
                max_width = (w > 0).then_some(w.max(16));
            }
            "--dither" => dither = parse_bool(value).ok_or_else(bad)?,
            "--source" => {
                source = match value {
                    "screen" => Source::Screen,
                    "synthetic" => Source::Synthetic,
                    "file" => Source::File(PathBuf::new()),
                    _ => return Err(bad()),
                }
            }
            "--in" => input = Some(PathBuf::from(value)),
            "--duration-ms" => duration_ms = Some(value.parse().ok().filter(|&d| d > 0).ok_or_else(bad)?),
            "--capture" => {
                api = match value {
                    "auto" => CaptureApi::Auto,
                    "duplication" => CaptureApi::Duplication,
                    "wgc" => CaptureApi::Wgc,
                    _ => return Err(bad()),
                }
            }
            "--level" => level = Some(value.parse().map_err(|_| bad())?),
            "--software" => software = parse_bool(value).ok_or_else(bad)?,
            _ => return Err(format!("unknown option {name}")),
        }
    }

    let kind = kind.ok_or("--kind is required")?;
    if let Source::File(path) = &mut source {
        *path = input.ok_or("--source file needs --in")?;
    }
    let monitor = match (monitor, &source) {
        (Some(m), _) => m,
        (None, Source::Screen) => return Err("--monitor is required".into()),
        (None, _) => String::new(),
    };
    Ok(Record {
        kind,
        out: out.ok_or("--out is required")?,
        monitor,
        rect: rect.ok_or("--rect is required")?,
        fps: fps.unwrap_or(if kind == Kind::Gif { 20 } else { 60 }),
        quality,
        codec,
        cursor,
        audio: if kind == Kind::Gif { Audio::None } else { audio },
        max_width,
        dither,
        source,
        duration_ms,
        api,
        level,
        software,
    })
}

fn parse_bool(value: &str) -> Option<bool> {
    match value {
        "0" => Some(false),
        "1" => Some(true),
        _ => None,
    }
}

fn parse_rect(value: &str) -> Option<Rect> {
    let mut parts = value.split(',').map(|p| p.trim().parse::<i32>().ok());
    let mut next = || parts.next().flatten();
    let r = Rect::new(next()?, next()?, next()?, next()?);
    (parts.next().is_none() && !r.is_empty() && r.w <= 32768 && r.h <= 32768 && r.x.abs() <= 65536 && r.y.abs() <= 65536)
        .then_some(r)
}

#[cfg(test)]
mod tests {
    use super::*;

    fn run(line: &str) -> Result<Invocation, String> {
        parse(&line.split(' ').map(String::from).collect::<Vec<_>>())
    }

    #[test]
    fn full_command_line() {
        let Ok(Invocation::Record(r)) = run(
            "record --kind mp4 --out C:\\a.mp4 --monitor \\\\.\\DISPLAY2 --rect 10,-20,300,400 --fps 30 \
             --quality high --codec hevc --cursor 0 --audio both --max-width 1280 --dither 1 --duration-ms 500",
        ) else {
            panic!("should parse")
        };
        assert_eq!(r.rect, Rect::new(10, -20, 300, 400));
        assert_eq!((r.fps, r.quality, r.codec, r.cursor), (30, Quality::High, Codec::Hevc, false));
        assert_eq!((r.audio, r.max_width, r.dither, r.duration_ms), (Audio::Both, Some(1280), true, Some(500)));
        assert_eq!(r.monitor, "\\\\.\\DISPLAY2");
    }

    #[test]
    fn defaults_and_shot() {
        let Ok(Invocation::Record(r)) = run("record --kind gif --out a.gif --rect 0,0,9,9 --source synthetic --audio mic --max-width 0")
        else {
            panic!("should parse")
        };
        assert_eq!((r.fps, r.audio, r.max_width, r.cursor), (20, Audio::None, None, true));
        assert_eq!(run("shot --monitor X"), Ok(Invocation::Shot { monitor: "X".into() }));
        assert_eq!(run("probe"), Ok(Invocation::Probe));
    }

    #[test]
    fn mistakes_are_named() {
        for (line, part) in [
            ("record --kind avi", "--kind"),
            ("record --kind mp4 --rect 0,0,10,10 --monitor X", "--out"),
            ("record --kind mp4 --out a --rect 0,0,10,10", "--monitor"),
            ("record --rect 1,2,3", "--rect"),
            ("record --rect 1,2,3,0", "--rect"),
            ("record --rect 1,2,3,4,5", "--rect"),
            ("record --fps 0", "--fps"),
            ("record --fps", "needs a value"),
            ("record --wat 1", "unknown option"),
            ("record kind mp4", "unexpected"),
            ("play", "unknown command"),
        ] {
            let e = run(line).unwrap_err();
            assert!(e.contains(part), "{line}: {e}");
        }
        assert!(parse(&[]).is_err());
    }

    #[test]
    fn rectangles() {
        let a = Rect::new(0, 0, 10, 10);
        assert_eq!(a.intersect(&Rect::new(5, 5, 10, 10)), Rect::new(5, 5, 5, 5));
        assert!(a.intersect(&Rect::new(20, 0, 5, 5)).is_empty());
        assert_eq!(a.union(&Rect::new(20, 0, 5, 5)), Rect::new(0, 0, 25, 10));
        assert_eq!(Rect::default().union(&a), a);
    }
}
