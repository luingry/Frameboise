//! MP4 that is safe while it is being written and complete the moment it ends.
//!
//! While recording, the file is a fragmented MP4: a short `moov` with no samples, then a
//! `moof` + `mdat` pair every two seconds. If the process dies, that is what is left and
//! it plays. When the recording ends, a normal `moov` that indexes every sample goes at
//! the end, and a 16-byte `free` box reserved near the start becomes the header of one
//! `mdat` that spans everything in between. Players then see an ordinary MP4. Nothing is
//! copied, so ending takes the same time whatever the length.
//!
//! ```text
//! recording: ftyp free moov(empty) moof mdat moof mdat ...
//! finished:  ftyp mdat[..............................] moov
//! ```
//!
//! Decode times are the display times in ascending order. With B-frames a frame can be
//! shown before its decode time: fragments say so with signed offsets, and the final
//! index shifts every offset by the largest difference, which an edit list takes back.

use crate::args::Codec;
use crate::ipc::{EngineError, Result};
use std::fs::File;
use std::io::{self, Seek, SeekFrom, Write};

/// Ticks per second of the movie and of the video track.
pub const TIMESCALE: u32 = 90_000;
pub const AUDIO_RATE: u32 = 48_000;
/// Samples per AAC frame.
pub const AUDIO_FRAME: u32 = 1024;
const FRAGMENT: i64 = 2 * TIMESCALE as i64;
const KEY_FLAGS: u32 = 0x0200_0000;
const DELTA_FLAGS: u32 = 0x0101_0000;

/// 100 ns units to ticks, rounded once from the absolute time so nothing accumulates.
pub fn ticks(hns: i64) -> i64 {
    (hns * 9 + 500).div_euclid(1000)
}

/// The file, or a stand-in for tests.
pub trait Output {
    fn write_at(&mut self, offset: u64, data: &[u8]) -> io::Result<()>;
    fn truncate(&mut self, length: u64) -> io::Result<()>;
}

impl Output for File {
    fn write_at(&mut self, offset: u64, data: &[u8]) -> io::Result<()> {
        self.seek(SeekFrom::Start(offset))?;
        self.write_all(data)
    }

    fn truncate(&mut self, length: u64) -> io::Result<()> {
        self.set_len(length)
    }
}

pub struct VideoFormat {
    pub codec: Codec,
    pub width: u32,
    pub height: u32,
    /// Contents of `avcC` or `hvcC`.
    pub record: Vec<u8>,
}

pub struct AudioFormat {
    /// AudioSpecificConfig.
    pub config: Vec<u8>,
    pub bitrate: u32,
    /// Samples the encoder adds before the first real one.
    pub priming: u32,
}

struct VideoSample {
    size: u32,
    duration: u32,
    /// Display time minus decode time. Negative values come with B-frames.
    offset: i64,
    key: bool,
}

struct Fragment {
    start: u64,
    /// Where the video samples begin, followed by the audio ones.
    data: u64,
    video: u32,
    video_bytes: u64,
    audio: u32,
}

struct Pending {
    data: Vec<u8>,
    dts: i64,
    offset: i64,
    key: bool,
}

pub struct Muxer<O: Output> {
    out: O,
    video: VideoFormat,
    audio: Option<AudioFormat>,
    placeholder: u64,
    /// End of the last complete fragment.
    end: u64,
    fragments: Vec<Fragment>,
    video_index: Vec<VideoSample>,
    audio_index: Vec<u32>,
    /// The newest frame, whose duration is only known when the next one comes.
    last: Option<Pending>,
    /// Samples of the fragment being filled.
    video_data: Vec<u8>,
    video_new: Vec<VideoSample>,
    video_time: i64,
    video_span: i64,
    audio_data: Vec<u8>,
    audio_new: Vec<u32>,
}

pub struct Summary {
    pub bytes: u64,
    pub frames: u64,
    /// In ticks.
    pub duration: i64,
}

pub struct Finished<O> {
    /// What the file holds; `None` when it holds nothing playable.
    pub summary: Option<Summary>,
    /// A failure on the way, even if the file could be closed.
    pub error: Option<EngineError>,
    /// Handed back so that the caller decides when it closes.
    pub out: O,
}

impl<O: Output> Muxer<O> {
    pub fn new(mut out: O, video: VideoFormat, audio: Option<AudioFormat>) -> Result<Self> {
        let mut head = Vec::new();
        file_type(&mut head, video.codec);
        let placeholder = head.len() as u64;
        boxed(&mut head, b"free", |b| b.extend([0; 8]));
        let mut muxer = Muxer {
            placeholder,
            end: 0,
            fragments: Vec::new(),
            video_index: Vec::new(),
            audio_index: Vec::new(),
            last: None,
            video_data: Vec::new(),
            video_new: Vec::new(),
            video_time: 0,
            video_span: 0,
            audio_data: Vec::new(),
            audio_new: Vec::new(),
            video,
            audio,
            out: {
                out.truncate(0).map_err(|e| EngineError::io("preparing the file", &e))?;
                out
            },
        };
        muxer.movie(&mut head, None);
        muxer.out.write_at(0, &head).map_err(|e| EngineError::io("writing the file", &e))?;
        muxer.end = head.len() as u64;
        Ok(muxer)
    }

    /// Gives the file back without finishing it.
    pub fn into_output(self) -> O {
        self.out
    }

    pub fn bytes(&self) -> u64 {
        self.end + (self.video_data.len() + self.audio_data.len()) as u64
    }

    /// Adds a frame in decode order. Times are in ticks.
    pub fn video(&mut self, data: Vec<u8>, dts: i64, pts: i64, key: bool) -> Result<()> {
        // Two frames cannot share a decode time.
        let dts = self.last.as_ref().map_or(dts, |l| dts.max(l.dts + 1));
        self.settle(dts);
        self.last = Some(Pending { data, dts, offset: pts - dts, key });
        if self.video_span >= FRAGMENT {
            self.fragment()?;
        }
        Ok(())
    }

    /// Moves the newest frame into the fragment, now that its end is known.
    fn settle(&mut self, end: i64) {
        if let Some(l) = self.last.take() {
            let duration = (end - l.dts).max(1) as u32;
            self.video_new.push(VideoSample { size: l.data.len() as u32, duration, offset: l.offset, key: l.key });
            self.video_data.extend(&l.data);
            self.video_span += duration as i64;
        }
    }

    /// Adds one AAC frame.
    pub fn audio(&mut self, data: &[u8]) {
        self.audio_new.push(data.len() as u32);
        self.audio_data.extend(data);
    }

    fn fragment(&mut self) -> Result<()> {
        if self.video_new.is_empty() && self.audio_new.is_empty() {
            return Ok(());
        }
        let mut b = Vec::with_capacity(self.video_data.len() + self.audio_data.len() + 4096);
        // Positions of the two data offsets, known only once the moof is complete.
        let mut patches = Vec::new();
        boxed(&mut b, b"moof", |b| {
            full(b, b"mfhd", 0, 0, |b| u32be(b, self.fragments.len() as u32 + 1));
            if !self.video_new.is_empty() {
                boxed(b, b"traf", |b| {
                    // 0x20000: offsets count from the start of this moof.
                    full(b, b"tfhd", 0, 0x02_0000, |b| u32be(b, 1));
                    full(b, b"tfdt", 1, 0, |b| u64be(b, self.video_time as u64));
                    let offsets = self.video_new.iter().any(|s| s.offset != 0);
                    full(b, b"trun", 1, if offsets { 0xf01 } else { 0x701 }, |b| {
                        u32be(b, self.video_new.len() as u32);
                        patches.push((b.len(), 0));
                        u32be(b, 0);
                        for s in &self.video_new {
                            u32be(b, s.duration);
                            u32be(b, s.size);
                            u32be(b, if s.key { KEY_FLAGS } else { DELTA_FLAGS });
                            if offsets {
                                b.extend((s.offset as i32).to_be_bytes());
                            }
                        }
                    });
                });
            }
            if !self.audio_new.is_empty() {
                boxed(b, b"traf", |b| {
                    full(b, b"tfhd", 0, 0x02_0028, |b| {
                        u32be(b, 2);
                        u32be(b, AUDIO_FRAME);
                        u32be(b, KEY_FLAGS);
                    });
                    full(b, b"tfdt", 1, 0, |b| u64be(b, self.audio_index.len() as u64 * AUDIO_FRAME as u64));
                    full(b, b"trun", 0, 0x201, |b| {
                        u32be(b, self.audio_new.len() as u32);
                        patches.push((b.len(), self.video_data.len()));
                        u32be(b, 0);
                        self.audio_new.iter().for_each(|&s| u32be(b, s));
                    });
                });
            }
        });
        let data = b.len() + 8;
        for (at, extra) in patches {
            b[at..at + 4].copy_from_slice(&((data + extra) as u32).to_be_bytes());
        }
        let video_bytes = self.video_data.len() as u64;
        boxed(&mut b, b"mdat", |b| {
            b.append(&mut self.video_data);
            b.append(&mut self.audio_data);
        });

        let fragment = Fragment {
            start: self.end,
            data: self.end + data as u64,
            video: self.video_new.len() as u32,
            video_bytes,
            audio: self.audio_new.len() as u32,
        };
        if let Err(e) = self.out.write_at(self.end, &b) {
            // Forget this fragment; what is before it stays valid.
            self.video_new.clear();
            self.audio_new.clear();
            self.video_span = 0;
            self.last = None;
            let _ = self.out.truncate(self.end);
            return Err(EngineError::io("writing the file", &e));
        }
        self.end += b.len() as u64;
        self.video_time += self.video_span;
        self.video_span = 0;
        self.fragments.push(fragment);
        self.video_index.append(&mut self.video_new);
        self.audio_index.append(&mut self.audio_new);
        Ok(())
    }

    /// Writes what is left and the complete index. `end` is the duration of the
    /// recording in ticks. After a failed write it still ends the file with what is
    /// already there, giving up the last seconds if the index does not fit otherwise.
    pub fn finish(mut self, end: i64) -> Finished<O> {
        self.settle(end);
        let mut error = self.fragment().err();
        while !self.video_index.is_empty() {
            match self.complete() {
                Ok(bytes) => {
                    let summary = Summary { bytes, frames: self.video_index.len() as u64, duration: self.duration() };
                    return Finished { summary: Some(summary), error, out: self.out };
                }
                Err(e) => {
                    error.get_or_insert(EngineError::io("finishing the file", &e));
                    let Some(f) = self.fragments.pop() else { break };
                    self.video_index.truncate(self.video_index.len() - f.video as usize);
                    self.audio_index.truncate(self.audio_index.len() - f.audio as usize);
                    self.end = f.start;
                    let _ = self.out.truncate(self.end);
                }
            }
        }
        Finished { summary: None, error, out: self.out }
    }

    fn duration(&self) -> i64 {
        self.video_index.iter().map(|s| s.duration as i64).sum()
    }

    /// Appends the index and makes the file an ordinary MP4.
    fn complete(&mut self) -> io::Result<u64> {
        let mut index = Vec::new();
        self.movie(&mut index, Some(self.duration()));
        self.out.write_at(self.end, &index)?;
        // Only now, with the index in place, turn the file into an ordinary MP4.
        let mut head = Vec::new();
        u32be(&mut head, 1);
        head.extend(b"mdat");
        u64be(&mut head, self.end - self.placeholder);
        self.out.write_at(self.placeholder, &head)?;
        Ok(self.end + index.len() as u64)
    }

    /// The `moov`: empty and followed by fragments when `duration` is `None`, else final.
    fn movie(&self, out: &mut Vec<u8>, duration: Option<i64>) {
        let total = duration.unwrap_or(0) as u64;
        boxed(out, b"moov", |b| {
            timed(b, b"mvhd", 0, total, |b, long| {
                u32be(b, TIMESCALE);
                time(b, total, long);
                u32be(b, 0x1_0000); // normal speed
                u16be(b, 0x100); // full volume
                b.extend([0; 10]);
                matrix(b);
                b.extend([0; 24]);
                u32be(b, 3); // next track id
            });

            // The shift that makes every composition offset positive, see the module docs.
            let shift = self.video_index.iter().map(|s| -s.offset).max().unwrap_or(0).max(0);
            boxed(b, b"trak", |b| {
                track_header(b, 1, total, 0, self.video.width, self.video.height);
                if shift > 0 {
                    edit(b, total, shift as u64);
                }
                boxed(b, b"mdia", |b| {
                    media_header(b, TIMESCALE, total);
                    handler(b, b"vide", "VideoHandler");
                    boxed(b, b"minf", |b| {
                        full(b, b"vmhd", 0, 1, |b| b.extend([0; 8]));
                        data_reference(b);
                        boxed(b, b"stbl", |b| {
                            full(b, b"stsd", 0, 0, |b| {
                                u32be(b, 1);
                                video_entry(b, &self.video);
                            });
                            self.video_tables(b, shift);
                        });
                    });
                });
            });

            if let Some(audio) = &self.audio {
                let samples = self.audio_index.len() as u64 * AUDIO_FRAME as u64;
                boxed(b, b"trak", |b| {
                    // The track lasts as long as the video: the last AAC frame may not.
                    let real = samples.saturating_sub(audio.priming as u64) * TIMESCALE as u64 / AUDIO_RATE as u64;
                    let shown = total.min(real);
                    track_header(b, 2, shown, 0x100, 0, 0);
                    edit(b, shown, audio.priming as u64);
                    boxed(b, b"mdia", |b| {
                        media_header(b, AUDIO_RATE, samples);
                        handler(b, b"soun", "SoundHandler");
                        boxed(b, b"minf", |b| {
                            full(b, b"smhd", 0, 0, |b| b.extend([0; 4]));
                            data_reference(b);
                            boxed(b, b"stbl", |b| {
                                full(b, b"stsd", 0, 0, |b| {
                                    u32be(b, 1);
                                    audio_entry(b, audio);
                                });
                                self.audio_tables(b);
                            });
                        });
                    });
                });
            }

            if duration.is_none() {
                boxed(b, b"mvex", |b| {
                    for id in 1..=1 + self.audio.is_some() as u32 {
                        full(b, b"trex", 0, 0, |b| {
                            u32be(b, id);
                            u32be(b, 1);
                            b.extend([0; 12]);
                        });
                    }
                });
            }
        });
    }

    fn video_tables(&self, b: &mut Vec<u8>, shift: i64) {
        full(b, b"stts", 0, 0, |b| runs(b, self.video_index.iter().map(|s| s.duration)));
        if shift > 0 || self.video_index.iter().any(|s| s.offset != 0) {
            full(b, b"ctts", 0, 0, |b| runs(b, self.video_index.iter().map(|s| (s.offset + shift) as u32)));
        }
        if self.video_index.iter().any(|s| !s.key) {
            full(b, b"stss", 0, 0, |b| {
                let keys: Vec<u32> = (1..).zip(&self.video_index).filter(|(_, s)| s.key).map(|(n, _)| n).collect();
                u32be(b, keys.len() as u32);
                keys.iter().for_each(|&k| u32be(b, k));
            });
        }
        full(b, b"stsz", 0, 0, |b| {
            u32be(b, 0);
            u32be(b, self.video_index.len() as u32);
            self.video_index.iter().for_each(|s| u32be(b, s.size));
        });
        chunks(b, self.fragments.iter().map(|f| (f.data, f.video)));
    }

    fn audio_tables(&self, b: &mut Vec<u8>) {
        full(b, b"stts", 0, 0, |b| runs(b, self.audio_index.iter().map(|_| AUDIO_FRAME)));
        full(b, b"stsz", 0, 0, |b| {
            u32be(b, 0);
            u32be(b, self.audio_index.len() as u32);
            self.audio_index.iter().for_each(|&s| u32be(b, s));
        });
        chunks(b, self.fragments.iter().map(|f| (f.data + f.video_bytes, f.audio)));
    }
}

// Box writers.

fn u16be(b: &mut Vec<u8>, v: u16) {
    b.extend(v.to_be_bytes());
}

fn u32be(b: &mut Vec<u8>, v: u32) {
    b.extend(v.to_be_bytes());
}

fn u64be(b: &mut Vec<u8>, v: u64) {
    b.extend(v.to_be_bytes());
}

fn boxed(b: &mut Vec<u8>, name: &[u8; 4], body: impl FnOnce(&mut Vec<u8>)) {
    let start = b.len();
    u32be(b, 0);
    b.extend(name);
    body(b);
    let size = (b.len() - start) as u32;
    b[start..start + 4].copy_from_slice(&size.to_be_bytes());
}

fn full(b: &mut Vec<u8>, name: &[u8; 4], version: u8, flags: u32, body: impl FnOnce(&mut Vec<u8>)) {
    boxed(b, name, |b| {
        u32be(b, (version as u32) << 24 | flags);
        body(b);
    });
}

/// A header with creation times (left at zero) and a duration, in the 64-bit version
/// only when the duration needs it. `body` starts right after the creation times.
fn timed(b: &mut Vec<u8>, name: &[u8; 4], flags: u32, duration: u64, body: impl FnOnce(&mut Vec<u8>, bool)) {
    let long = duration > u32::MAX as u64;
    full(b, name, long as u8, flags, |b| {
        b.resize(b.len() + if long { 16 } else { 8 }, 0);
        body(b, long);
    });
}

fn time(b: &mut Vec<u8>, v: u64, long: bool) {
    if long {
        u64be(b, v);
    } else {
        u32be(b, v as u32);
    }
}

fn matrix(b: &mut Vec<u8>) {
    for v in [0x1_0000, 0, 0, 0, 0x1_0000, 0, 0, 0, 0x4000_0000] {
        u32be(b, v);
    }
}

fn file_type(b: &mut Vec<u8>, codec: Codec) {
    boxed(b, b"ftyp", |b| {
        b.extend(b"isom");
        u32be(b, 0x200);
        b.extend(b"isomiso2iso6mp41");
        b.extend(if codec == Codec::H264 { b"avc1" } else { b"hvc1" });
    });
}

fn track_header(b: &mut Vec<u8>, id: u32, duration: u64, volume: u16, width: u32, height: u32) {
    timed(b, b"tkhd", 3, duration, |b, long| {
        u32be(b, id);
        u32be(b, 0);
        time(b, duration, long);
        b.extend([0; 12]);
        u16be(b, volume);
        u16be(b, 0);
        matrix(b);
        u32be(b, width << 16);
        u32be(b, height << 16);
    });
}

/// Plays `duration` (movie ticks) starting at `from` (track ticks). A duration of 0 in
/// the fragmented form means "all of it".
fn edit(b: &mut Vec<u8>, duration: u64, from: u64) {
    boxed(b, b"edts", |b| {
        full(b, b"elst", 1, 0, |b| {
            u32be(b, 1);
            u64be(b, duration);
            u64be(b, from);
            u32be(b, 0x1_0000);
        });
    });
}

fn media_header(b: &mut Vec<u8>, timescale: u32, duration: u64) {
    timed(b, b"mdhd", 0, duration, |b, long| {
        u32be(b, timescale);
        time(b, duration, long);
        u16be(b, 0x55c4); // language: undetermined
        u16be(b, 0);
    });
}

fn handler(b: &mut Vec<u8>, kind: &[u8; 4], name: &str) {
    full(b, b"hdlr", 0, 0, |b| {
        u32be(b, 0);
        b.extend(kind);
        b.extend([0; 12]);
        b.extend(name.as_bytes());
        b.push(0);
    });
}

fn data_reference(b: &mut Vec<u8>) {
    boxed(b, b"dinf", |b| {
        full(b, b"dref", 0, 0, |b| {
            u32be(b, 1);
            full(b, b"url ", 0, 1, |_| {}); // in this file
        });
    });
}

fn video_entry(b: &mut Vec<u8>, v: &VideoFormat) {
    // hvc1, not hev1: Apple players insist on parameter sets outside the stream.
    let (name, record) = if v.codec == Codec::H264 { (b"avc1", b"avcC") } else { (b"hvc1", b"hvcC") };
    boxed(b, name, |b| {
        b.extend([0; 6]);
        u16be(b, 1);
        b.extend([0; 16]);
        u16be(b, v.width as u16);
        u16be(b, v.height as u16);
        u32be(b, 0x48_0000); // 72 dpi
        u32be(b, 0x48_0000);
        u32be(b, 0);
        u16be(b, 1);
        b.extend([0; 32]);
        u16be(b, 24);
        u16be(b, 0xffff);
        boxed(b, record, |b| b.extend(&v.record));
        // BT.709 primaries, transfer and matrix, limited range.
        boxed(b, b"colr", |b| {
            b.extend(b"nclx");
            u16be(b, 1);
            u16be(b, 1);
            u16be(b, 1);
            b.push(0);
        });
        boxed(b, b"pasp", |b| {
            u32be(b, 1);
            u32be(b, 1);
        });
    });
}

fn audio_entry(b: &mut Vec<u8>, a: &AudioFormat) {
    boxed(b, b"mp4a", |b| {
        b.extend([0; 6]);
        u16be(b, 1);
        b.extend([0; 8]);
        u16be(b, 2);
        u16be(b, 16);
        u32be(b, 0);
        u32be(b, AUDIO_RATE << 16);
        full(b, b"esds", 0, 0, |b| {
            let config = a.config.len() as u8;
            // ES descriptor > decoder config (AAC audio) > AudioSpecificConfig.
            b.extend([3, 3 + 2 + 13 + 2 + config + 3, 0, 2, 0]);
            b.extend([4, 13 + 2 + config, 0x40, 0x15, 0, 0, 0]);
            u32be(b, a.bitrate);
            u32be(b, a.bitrate);
            b.extend([5, config]);
            b.extend(&a.config);
            b.extend([6, 1, 2]);
        });
    });
}

/// Run-length table: (count, value) pairs.
fn runs(b: &mut Vec<u8>, values: impl Iterator<Item = u32>) {
    let at = b.len();
    u32be(b, 0);
    let (mut entries, mut run) = (0u32, None::<(u32, u32)>);
    let mut flush = |b: &mut Vec<u8>, run: Option<(u32, u32)>| {
        if let Some((count, value)) = run {
            u32be(b, count);
            u32be(b, value);
            entries += 1;
        }
    };
    for v in values {
        match &mut run {
            Some((count, value)) if *value == v => *count += 1,
            _ => flush(b, run.replace((1, v))),
        }
    }
    flush(b, run);
    b[at..at + 4].copy_from_slice(&entries.to_be_bytes());
}

/// `stsc` and `stco`/`co64`: one chunk per fragment that has samples of the track.
fn chunks(b: &mut Vec<u8>, all: impl Iterator<Item = (u64, u32)>) {
    let all: Vec<(u64, u32)> = all.filter(|c| c.1 > 0).collect();
    full(b, b"stsc", 0, 0, |b| {
        let at = b.len();
        u32be(b, 0);
        let (mut entries, mut previous) = (0u32, 0);
        for (n, &(_, count)) in (1..).zip(&all) {
            if count != previous {
                u32be(b, n);
                u32be(b, count);
                u32be(b, 1);
                entries += 1;
                previous = count;
            }
        }
        b[at..at + 4].copy_from_slice(&entries.to_be_bytes());
    });
    let long = all.last().is_some_and(|c| c.0 > u32::MAX as u64);
    full(b, if long { b"co64" } else { b"stco" }, 0, 0, |b| {
        u32be(b, all.len() as u32);
        all.iter().for_each(|c| time(b, c.0, long));
    });
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::collections::HashMap;

    /// A file in memory, optionally on a disk that fills up.
    #[derive(Default)]
    struct Memory {
        data: Vec<u8>,
        capacity: Option<usize>,
    }

    impl Output for Memory {
        fn write_at(&mut self, offset: u64, data: &[u8]) -> io::Result<()> {
            let end = offset as usize + data.len();
            let limit = self.capacity.unwrap_or(usize::MAX);
            if end > self.data.len() {
                self.data.resize(end.min(limit), 0);
            }
            let fits = end.min(limit).saturating_sub(offset as usize);
            self.data[offset as usize..offset as usize + fits].copy_from_slice(&data[..fits]);
            if fits < data.len() {
                return Err(io::Error::from_raw_os_error(112));
            }
            Ok(())
        }

        fn truncate(&mut self, length: u64) -> io::Result<()> {
            self.data.truncate(length as usize);
            Ok(())
        }
    }

    const CONTAINERS: [&[u8; 4]; 10] =
        [b"moov", b"trak", b"mdia", b"minf", b"stbl", b"moof", b"traf", b"mvex", b"edts", b"dinf"];

    /// Every box as (path, position of its contents, contents). Fails on a bad size.
    fn parse(data: &[u8]) -> Vec<(String, usize, Vec<u8>)> {
        fn walk(data: &[u8], base: usize, path: &str, out: &mut Vec<(String, usize, Vec<u8>)>) {
            let mut at = 0;
            while at < data.len() {
                let mut size = u32::from_be_bytes(data[at..at + 4].try_into().unwrap()) as usize;
                let name: [u8; 4] = data[at + 4..at + 8].try_into().unwrap();
                let mut head = 8;
                if size == 1 {
                    size = u64::from_be_bytes(data[at + 8..at + 16].try_into().unwrap()) as usize;
                    head = 16;
                }
                let full = format!("{path}/{}", String::from_utf8_lossy(&name));
                assert!(size >= head && at + size <= data.len(), "box {full} overflows its parent");
                let body = &data[at + head..at + size];
                out.push((full.clone(), base + at + head, body.to_vec()));
                if CONTAINERS.contains(&&name) {
                    walk(body, base + at + head, &full, out);
                }
                at += size;
            }
        }
        let mut out = Vec::new();
        walk(data, 0, "", &mut out);
        out
    }

    fn top_level(boxes: &[(String, usize, Vec<u8>)]) -> Vec<&str> {
        boxes.iter().filter(|b| b.0.matches('/').count() == 1).map(|b| b.0.as_str()).collect()
    }

    fn words(b: &[u8]) -> Vec<u32> {
        b.chunks_exact(4).map(|c| u32::from_be_bytes(c.try_into().unwrap())).collect()
    }

    fn muxer(audio: bool, capacity: Option<usize>) -> Muxer<Memory> {
        let video = VideoFormat { codec: Codec::H264, width: 640, height: 360, record: vec![1, 100, 0, 30] };
        let audio = audio.then(|| AudioFormat { config: vec![0x11, 0x90], bitrate: 160_000, priming: 1024 });
        Muxer::new(Memory { data: Vec::new(), capacity }, video, audio).unwrap()
    }

    /// Display position of frame `n` of the decode order, in the pattern I P B B P B B.
    fn display(n: i64) -> i64 {
        match n {
            0 => 0,
            n if n % 3 == 1 => n + 2,
            n => n - 1,
        }
    }

    fn feed(m: &mut Muxer<Memory>, frames: i64, reorder: bool) -> Result<()> {
        for n in 0..frames {
            let shown = if reorder { display(n) } else { n };
            m.video(vec![n as u8; 10 + n as usize % 7], n * 9000, shown * 9000, n % 25 == 0)?;
            if m.audio.is_some() {
                (0..5).for_each(|i| m.audio(&[n as u8, i, 0xaa]));
            }
        }
        Ok(())
    }

    #[test]
    fn finished_file_is_an_ordinary_mp4() {
        let mut m = muxer(true, None);
        feed(&mut m, 61, true).unwrap();
        let done = m.finish(61 * 9000);
        let s = done.summary.unwrap();
        assert!(done.error.is_none());
        assert_eq!((s.frames, s.duration, s.bytes), (61, 61 * 9000, done.out.data.len() as u64));

        let boxes = parse(&done.out.data);
        assert_eq!(top_level(&boxes), ["/ftyp", "/mdat", "/moov"]);
        let mut tracks: Vec<HashMap<&str, &[u8]>> = Vec::new();
        for (path, _, body) in &boxes {
            if path == "/moov/trak" {
                tracks.push(HashMap::new());
            } else if let Some(t) = tracks.last_mut() {
                t.insert(path.rsplit('/').next().unwrap(), body);
            }
        }
        let (video, audio) = (&tracks[0], &tracks[1]);

        // Composition offsets are positive and the edit list takes the shift back.
        let ctts = words(&video["ctts"][4..]);
        let offsets: Vec<u32> = ctts[1..].chunks(2).flat_map(|c| vec![c[1]; c[0] as usize]).collect();
        assert_eq!(offsets.len(), 61);
        assert_eq!(words(&video["elst"][4..]), [1, 0, 61 * 9000, 0, 9000, 0x1_0000]);
        for (n, o) in offsets.iter().enumerate() {
            assert_eq!(n as i64 * 9000 + *o as i64 - 9000, display(n as i64) * 9000, "frame {n}");
        }
        assert_eq!(words(&video["stts"][4..]), [1, 61, 9000]);
        assert_eq!(words(&video["stss"][4..]), [3, 1, 26, 51]);

        // Every sample is where the index says it is.
        for (track, is_video) in [(video, true), (audio, false)] {
            let sizes = &words(&track["stsz"][4..])[2..];
            let offsets = &words(&track["stco"][4..])[1..];
            let map = &words(&track["stsc"][4..])[1..];
            let mut n = 0;
            for (chunk, &offset) in (1..).zip(offsets) {
                let count = map.chunks(3).rfind(|m| m[0] <= chunk).unwrap()[1];
                let mut at = offset as usize;
                for _ in 0..count {
                    let sample = &done.out.data[at..at + sizes[n] as usize];
                    if is_video {
                        assert_eq!(sample, vec![n as u8; 10 + n % 7]);
                    } else {
                        assert_eq!(sample, [(n / 5) as u8, (n % 5) as u8, 0xaa]);
                    }
                    at += sizes[n] as usize;
                    n += 1;
                }
            }
            assert_eq!(n, sizes.len());
        }
        let edit = words(&audio["elst"][4..]);
        // The sound skips the encoder's priming and ends with the picture.
        assert_eq!((edit[4], edit[2]), (1024, 61 * 9000));
    }

    #[test]
    fn killed_file_is_a_valid_fragmented_mp4() {
        let mut m = muxer(true, None);
        feed(&mut m, 61, true).unwrap();
        let data = m.out.data;
        let boxes = parse(&data);
        assert_eq!(
            top_level(&boxes),
            ["/ftyp", "/free", "/moov", "/moof", "/mdat", "/moof", "/mdat", "/moof", "/mdat"]
        );
        assert!(boxes.iter().any(|b| b.0 == "/moov/mvex/trex"));

        let (mut start, mut frames, mut time) = (0, 0i64, 0u64);
        for (path, at, body) in &boxes {
            match path.as_str() {
                "/moof" => start = at - 8,
                "/moof/traf/tfdt" => time = u64::from_be_bytes(body[4..12].try_into().unwrap()),
                "/moof/traf/trun" if body[0] == 1 => {
                    assert_eq!(time, frames as u64 * 9000);
                    let w = words(body);
                    let mut at = start + w[2] as usize;
                    for s in w[3..].chunks(4) {
                        assert_eq!(data[at], frames as u8);
                        assert_eq!(s[3] as i32 as i64, (display(frames) - frames) * 9000);
                        assert_eq!(s[2], if frames % 25 == 0 { KEY_FLAGS } else { DELTA_FLAGS });
                        at += s[1] as usize;
                        frames += 1;
                    }
                }
                _ => {}
            }
        }
        // The newest frame waits for its duration, so at most one fragment is missing.
        assert_eq!(frames, 60);
    }

    #[test]
    fn without_reordering_there_are_no_offsets_or_edits() {
        let mut m = muxer(false, None);
        feed(&mut m, 5, false).unwrap();
        let boxes = parse(&m.finish(5 * 9000).out.data);
        assert!(!boxes.iter().any(|b| b.0.ends_with("ctts") || b.0.ends_with("elst")));
    }

    #[test]
    fn a_full_disk_leaves_a_playable_file() {
        let mut saved = 0;
        // Sizes chosen so that the disk fills at different points of the file.
        for capacity in (2600..12000).step_by(311) {
            let mut m = muxer(true, Some(capacity));
            let error = feed(&mut m, 300, true).unwrap_err();
            assert_eq!(error.code, "disk_full");
            let done = m.finish(300 * 9000);
            let Some(s) = done.summary else { continue };
            let boxes = parse(&done.out.data);
            assert_eq!(top_level(&boxes), ["/ftyp", "/mdat", "/moov"], "disk of {capacity} bytes");
            let sizes = boxes.iter().find(|b| b.0.ends_with("stbl/stsz")).unwrap();
            assert_eq!(words(&sizes.2)[2] as u64, s.frames);
            saved += 1;
        }
        assert!(saved > 20, "only {saved} files were saved");
    }

    #[test]
    fn nothing_recorded() {
        assert!(muxer(true, None).finish(9000).summary.is_none());
    }

    #[test]
    fn times() {
        assert_eq!((ticks(0), ticks(166_667), ticks(10_000_000), ticks(-1000)), (0, 1500, 90_000, -9));
        // Durations over 13 hours need the 64-bit headers.
        let mut m = muxer(false, None);
        m.video(vec![1], 0, 0, true).unwrap();
        let end = 4_000_000_000;
        m.video(vec![2], end, end, false).unwrap();
        let boxes = parse(&m.finish(2 * end).out.data);
        let header = boxes.iter().find(|b| b.0 == "/moov/mvhd").unwrap();
        assert_eq!(header.2[0], 1);
        assert_eq!(u64::from_be_bytes(header.2[24..32].try_into().unwrap()), 8_000_000_000);
    }
}
