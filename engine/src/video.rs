//! The video path after capture: a pool of NV12 textures, the encoder and the muxer.

use crate::args::{Codec, Quality};
use crate::audio::AudioTrack;
use crate::clock::SECOND;
use crate::control::Control;
use crate::convert::Converter;
use crate::encode::{self, Candidate, Config, Encoder, Event, Packet, Shared};
use crate::governor::Governor;
use crate::gpu::Gpu;
use crate::ipc::{self, EngineError, OsContext, Result};
use crate::mp4::{self, AudioFormat, Muxer, Summary, VideoFormat};
use crate::nal::{self, ParameterSets};
use crate::nvenc;
use std::collections::VecDeque;
use std::fs::File;
use std::sync::atomic::Ordering;
use std::sync::mpsc::{channel, Receiver, RecvTimeoutError, Sender};
use std::sync::Arc;
use std::thread::JoinHandle;
use std::time::Duration;
use windows::core::Interface;
use windows::Win32::Graphics::Direct3D11::*;
use windows::Win32::Graphics::Dxgi::Common::DXGI_FORMAT_NV12;
use windows::Win32::Media::MediaFoundation::*;
use windows::Win32::System::Threading::{GetCurrentThread, SetThreadPriority, THREAD_PRIORITY_BELOW_NORMAL};

const FAIL: &str = "encoder_failed";

/// Frames that may be waiting for the encoder. When all are taken the next frame is
/// dropped and counted, so a busy GPU never makes the engine queue without limit.
const POOL: u32 = 6;

/// Time between key frames: long, because each one costs as much as dozens of others,
/// but short enough to seek.
const KEY_INTERVAL: i64 = 5 * SECOND;

/// While little changes, a key frame would be most of the file: then it waits until the
/// frames since the last one took `KEY_SHARE` times its size, or for `KEY_LATEST`. Frames
/// that small decode fast enough to seek across.
const KEY_SHARE: usize = 8;
const KEY_LATEST: i64 = 15 * SECOND;

/// How long to wait for the encoder to hand over its last frames.
const DRAIN: Duration = Duration::from_secs(3);

/// A converted picture on its way to the encoder.
pub enum Frame {
    /// For Media Foundation. Goes back to its pool by itself.
    Sample(Shared<IMFSample>),
    /// For NVIDIA's interface: which of the textures.
    Slot(usize),
}

pub enum Message {
    Frame(Frame, i64),
    Encoder(Event),
    /// One AAC frame.
    Audio(Vec<u8>),
    /// Everything was sent; the recording lasts this long.
    Finish(i64),
    Abort,
}

pub struct Options {
    pub width: i32,
    pub height: i32,
    pub fps: u32,
    pub codec: Codec,
    pub quality: Quality,
    pub level: Option<u32>,
    pub software: bool,
}

/// The constant-quality value of each setting, 0 to 100, as Media Foundation takes it;
/// `quantizer` has what NVIDIA's own interface gets. 55 is the lowest that reached a
/// mean VMAF of 95 and a 1st percentile of 90 on the clips that look like real use, with
/// NVIDIA's encoder and both codecs. Only a full-screen fractal falls a little short of
/// it, and holding everything to that one cost a third more. High is for looking closely:
/// at 70 VMAF was already satisfied, but thin colored text had lost 5 dB and showed faint
/// noise around it. 90 is where more bits stop being visible at 300% zoom.
fn level(quality: Quality) -> u32 {
    match quality {
        Quality::Balanced => 55,
        Quality::High => 90,
    }
}

enum Pool {
    Samples(IMFVideoSampleAllocatorEx),
    Slots { textures: Vec<ID3D11Texture2D>, free: Receiver<usize> },
}

pub struct VideoSink {
    pub encoder: String,
    pub hardware: bool,
    pub fps: u32,
    pool: Pool,
    converter: Converter,
    sender: Sender<Message>,
    thread: Option<JoinHandle<(Option<File>, Option<Summary>)>>,
    interval: i64,
}

impl VideoSink {
    pub fn new(gpu: &Gpu, options: &Options, file: File, control: &Arc<Control>, audio: Option<AudioTrack>) -> Result<VideoSink> {
        let manager = encode::device_manager(gpu)?;
        let (sender, receiver) = channel();
        let (engine, pool, fps, governor) = match open_native(gpu, options) {
            Ok((engine, pool, governor)) => (engine, pool, options.fps, governor),
            Err(reason) => {
                ipc::log(&format!("Without NVIDIA's own interface: {}", reason.message));
                let (encoder, fps, governor) = open_encoder(gpu, &manager, options, &sender)?;
                let pool = Pool::Samples(allocator(&manager, options.width, options.height)?);
                (Engine::Media(Shared(encoder)), pool, fps, governor)
            }
        };
        let converter = Converter::new(gpu, options.width, options.height, fps)?;

        let (name, hardware, codec) = match &engine {
            Engine::Media(e) => (e.0.name.clone(), e.0.hardware, e.0.codec),
            Engine::Native(n) => (n.name.into(), true, n.codec),
        };
        ipc::log(&format!("Encoding {}x{} with {name}, {codec:?}, up to {fps} fps, sound: {}", options.width, options.height, audio.is_some()));
        let mut worker = Worker {
            engine,
            codec,
            governor,
            size: (options.width as u32, options.height as u32),
            control: control.clone(),
            waiting: VecDeque::new(),
            credits: 0,
            order: VecDeque::new(),
            unclaimed: Vec::new(),
            bias: None,
            last_key: None,
            key_size: 0,
            since_key: 0,
            sets: ParameterSets::default(),
            audio_format: audio.as_ref().map(|a| a.format()),
            audio_early: Vec::new(),
            file: Some(file),
            muxer: None,
        };
        // The audio starts after everything that can fail, so its thread needs no undo.
        let sound = audio.map(|a| a.start(control.clone(), sender.clone())).transpose();
        let sound = sound.map_err(|e| EngineError::new(FAIL, format!("starting a thread: {e}")))?;
        let thread = std::thread::Builder::new()
            .name("encoder".into())
            .spawn(move || {
                let _ = unsafe { SetThreadPriority(GetCurrentThread(), THREAD_PRIORITY_BELOW_NORMAL) };
                let end = worker.run(&receiver);
                if let Some(sound) = sound {
                    let _ = sound.join();
                }
                worker.leftovers(&receiver);
                worker.close(end)
            })
            .map_err(|e| EngineError::new(FAIL, format!("starting a thread: {e}")))?;
        Ok(VideoSink { encoder: name, hardware, fps, pool, converter, sender, thread: Some(thread), interval: SECOND / fps as i64 })
    }

    /// Hands a frame to the encoder. `false` means it was dropped.
    pub fn submit(&mut self, frame: &ID3D11Texture2D, time: i64) -> Result<bool> {
        let allocator = match &mut self.pool {
            Pool::Samples(allocator) => allocator,
            Pool::Slots { textures, free } => {
                let Ok(slot) = free.try_recv() else { return Ok(false) };
                self.converter.convert(frame, &textures[slot], 0)?;
                let _ = self.sender.send(Message::Frame(Frame::Slot(slot), time));
                return Ok(true);
            }
        };
        let sample = match unsafe { allocator.AllocateSample() } {
            Ok(s) => s,
            Err(e) if e.code() == MF_E_SAMPLEALLOCATOR_EMPTY => return Ok(false),
            Err(e) => return Err(EngineError::os(FAIL, "taking a texture from the pool", &e)),
        };
        unsafe {
            let buffer = sample.GetBufferByIndex(0).ctx(FAIL, "opening a texture")?;
            let dxgi: IMFDXGIBuffer = buffer.cast().ctx(FAIL, "opening a texture")?;
            let mut texture = None::<ID3D11Texture2D>;
            dxgi.GetResource(&ID3D11Texture2D::IID, &mut texture as *mut _ as *mut _).ctx(FAIL, "opening a texture")?;
            let slice = dxgi.GetSubresourceIndex().unwrap_or(0);
            let texture = texture.ok_or_else(|| EngineError::new(FAIL, "the pool returned no texture"))?;
            self.converter.convert(frame, &texture, slice)?;
            if let Ok(b) = buffer.cast::<IMF2DBuffer>() {
                let _ = buffer.SetCurrentLength(b.GetContiguousLength().unwrap_or(0));
            }
            sample.SetSampleTime(time).ctx(FAIL, "stamping a frame")?;
            sample.SetSampleDuration(self.interval).ctx(FAIL, "stamping a frame")?;
        }
        // The thread only goes away after a failure, which `control` already holds.
        let _ = self.sender.send(Message::Frame(Frame::Sample(Shared(sample)), time));
        Ok(true)
    }

    /// Ends the file. `None` when it holds nothing playable.
    pub fn finish(mut self, duration: i64) -> (Option<File>, Option<Summary>) {
        self.leave(Message::Finish(duration))
    }

    pub fn abort(mut self) -> Option<File> {
        self.leave(Message::Abort).0
    }

    fn leave(&mut self, message: Message) -> (Option<File>, Option<Summary>) {
        let _ = self.sender.send(message);
        match self.thread.take().map(|t| t.join()) {
            Some(Ok(report)) => report,
            _ => (None, None),
        }
    }
}

/// Opens the best encoder that works: the asked codec on the GPU, H.264 on the GPU,
/// H.264 in software. Says so whenever it is not the first choice.
fn open_encoder(gpu: &Gpu, manager: &IMFDXGIDeviceManager, o: &Options, sender: &Sender<Message>) -> Result<(Encoder, u32, Governor)> {
    let mut choices: Vec<Candidate> = Vec::new();
    if !o.software {
        choices.extend(encode::candidates(o.codec, true, Some(gpu.luid)));
        if o.codec == Codec::Hevc {
            choices.extend(encode::candidates(Codec::H264, true, Some(gpu.luid)));
        }
    }
    choices.extend(encode::candidates(Codec::H264, false, None));

    let names: Vec<_> = choices.iter().map(|c| format!("{} ({:?}, hardware: {})", c.name, c.codec, c.hardware)).collect();
    ipc::log(&format!("Encoders to try: {}", if names.is_empty() { "none".into() } else { names.join("; ") }));

    let mut reason = String::from("no encoder found");
    for c in &choices {
        let fps = if c.hardware { o.fps } else { o.fps.min(30) };
        let peak = peak(o, fps);
        let config = Config {
            width: o.width,
            height: o.height,
            fps,
            level: o.level.unwrap_or_else(|| level(o.quality)),
            peak,
        };
        let sender = Shared(sender.clone());
        let notify = move |event| {
            let sender = &sender;
            let _ = sender.0.send(Message::Encoder(event));
        };
        match Encoder::open(c, manager, &config, Box::new(notify)) {
            Ok(encoder) => {
                if !c.hardware && !o.software {
                    ipc::warn("software_encoder", &format!("No usable hardware encoder ({reason}); encoding on the CPU at up to 30 fps"));
                } else if c.codec != o.codec {
                    ipc::warn("hevc_unavailable", &format!("HEVC is not available ({reason}); recording H.264"));
                }
                return Ok((encoder, fps, Governor::new(config.level, level(Quality::Balanced), peak)));
            }
            Err(e) => {
                reason = format!("{}: {}", c.name, e.message);
                ipc::log(&format!("Encoder refused. {reason}"));
            }
        }
    }
    Err(EngineError::new(FAIL, reason))
}

/// NVIDIA's own interface, with its textures.
fn open_native(gpu: &Gpu, o: &Options) -> Result<(Engine, Pool, Governor)> {
    if o.software {
        return Err(EngineError::new(FAIL, "not asked for"));
    }
    let level = o.level.unwrap_or_else(|| level(o.quality));
    let bind = D3D11_BIND_RENDER_TARGET | D3D11_BIND_VIDEO_ENCODER;
    let textures = (0..nvenc::SLOTS)
        .map(|_| gpu.texture(o.width, o.height, DXGI_FORMAT_NV12, bind, D3D11_USAGE_DEFAULT, None))
        .collect::<Result<Vec<_>>>()?;
    let qp = quantizer(level);
    let options = nvenc::Options { codec: o.codec, width: o.width, height: o.height, fps: o.fps, qp };
    let encoder = nvenc::Encoder::open(gpu, &textures, options)?;
    let (give_back, free) = channel();
    (0..textures.len()).for_each(|i| {
        let _ = give_back.send(i);
    });
    let name = if o.codec == Codec::H264 { "NVIDIA H.264" } else { "NVIDIA HEVC" };
    let native = Native { name, codec: o.codec, encoder, give_back, qp, shift: 0, key: false };
    let governor = Governor::new(level, crate::video::level(Quality::Balanced), peak(o, o.fps));
    Ok((Engine::Native(native), Pool::Slots { textures, free }, governor))
}

/// The QP for a quality value: 32 for Balanced and 21 for High. Media Foundation makes 29
/// and 19 of them on the same chip. The files are about 47% and 35% smaller; still areas
/// look the same or better, and what moves loses less than can be told apart in motion.
fn quantizer(level: u32) -> u32 {
    (32.0 - (level as f32 - 55.0) * 11.0 / 35.0).round().clamp(1.0, 51.0) as u32
}

/// Room for busy scenes, about 60 Mbit/s for 1080p60, without letting noise produce a file
/// that players cannot keep up with.
fn peak(o: &Options, fps: u32) -> u32 {
    (o.width as u64 * o.height as u64 * fps as u64 / 2).clamp(6_000_000, 160_000_000) as u32
}

struct Native {
    name: &'static str,
    codec: Codec,
    encoder: nvenc::Encoder,
    give_back: Sender<usize>,
    /// The QP asked for, and what the governor adds to it.
    qp: u32,
    shift: i8,
    /// Whether the next frame is a key frame.
    key: bool,
}

enum Engine {
    Media(Shared<Encoder>),
    Native(Native),
}

impl Engine {
    /// Whether the encoder says by itself when it wants a frame and when it has one.
    fn asynchronous(&self) -> bool {
        matches!(self, Engine::Media(e) if e.0.asynchronous)
    }

    fn force_key_frame(&mut self) {
        match self {
            Engine::Media(e) => e.0.force_key_frame(),
            Engine::Native(n) => n.key = true,
        }
    }

    fn input(&mut self, frame: Frame, time: i64) -> Result<()> {
        match (self, frame) {
            (Engine::Media(e), Frame::Sample(sample)) => e.0.input(&sample.0),
            (Engine::Native(n), Frame::Slot(slot)) => {
                n.encoder.input(slot, time, std::mem::take(&mut n.key), n.shift)
            }
            _ => Err(EngineError::new(FAIL, "a frame for another encoder")),
        }
    }

    fn output(&mut self) -> Result<Option<Packet>> {
        match self {
            Engine::Media(e) => e.0.output(),
            Engine::Native(n) => Ok(n.encoder.output()?.map(|(packet, free)| {
                for slot in free {
                    let _ = n.give_back.send(slot);
                }
                packet
            })),
        }
    }

    /// Whether to go on giving it frames before asking for finished ones.
    fn hungry(&self) -> bool {
        matches!(self, Engine::Native(n) if !n.encoder.full())
    }

    fn set_level(&mut self, level: u32) {
        match self {
            Engine::Media(e) => {
                e.0.set_level(level);
            }
            Engine::Native(n) => n.shift = (quantizer(level) as i32 - n.qp as i32) as i8,
        }
    }

    fn drain(&mut self) -> Result<()> {
        match self {
            Engine::Media(e) => e.0.drain(),
            Engine::Native(n) => n.encoder.drain(),
        }
    }

    fn header(&self) -> Vec<u8> {
        match self {
            Engine::Media(e) => e.0.header(),
            Engine::Native(_) => Vec::new(), // in the stream
        }
    }
}

/// Whether it is time for a key frame, `elapsed` after the last one.
fn key_due(elapsed: i64, key_size: usize, since_key: usize) -> bool {
    elapsed >= KEY_LATEST || elapsed >= KEY_INTERVAL && since_key >= key_size * KEY_SHARE
}

/// The pool: NV12 textures that come back by themselves when the encoder lets go.
fn allocator(manager: &IMFDXGIDeviceManager, w: i32, h: i32) -> Result<IMFVideoSampleAllocatorEx> {
    let doing = "creating the texture pool";
    unsafe {
        let mut allocator = None::<IMFVideoSampleAllocatorEx>;
        MFCreateVideoSampleAllocatorEx(&IMFVideoSampleAllocatorEx::IID, &mut allocator as *mut _ as *mut _).ctx(FAIL, doing)?;
        let allocator = allocator.ok_or_else(|| EngineError::new(FAIL, doing))?;
        allocator.SetDirectXManager(manager).ctx(FAIL, doing)?;
        let t = MFCreateMediaType().ctx(FAIL, doing)?;
        t.SetGUID(&MF_MT_MAJOR_TYPE, &MFMediaType_Video).ctx(FAIL, doing)?;
        t.SetGUID(&MF_MT_SUBTYPE, &MFVideoFormat_NV12).ctx(FAIL, doing)?;
        t.SetUINT64(&MF_MT_FRAME_SIZE, ((w as u64) << 32) | h as u64).ctx(FAIL, doing)?;
        t.SetUINT32(&MF_MT_INTERLACE_MODE, MFVideoInterlace_Progressive.0 as u32).ctx(FAIL, doing)?;
        let mut a = None;
        MFCreateAttributes(&mut a, 2).ctx(FAIL, doing)?;
        let a = a.ok_or_else(|| EngineError::new(FAIL, doing))?;
        a.SetUINT32(&MF_SA_D3D11_USAGE, D3D11_USAGE_DEFAULT.0 as u32).ctx(FAIL, doing)?;
        // The video processor writes to it; the encoder flag is what drivers ask for.
        for bind in [D3D11_BIND_RENDER_TARGET | D3D11_BIND_VIDEO_ENCODER, D3D11_BIND_RENDER_TARGET] {
            a.SetUINT32(&MF_SA_D3D11_BINDFLAGS, bind.0 as u32).ctx(FAIL, doing)?;
            if allocator.InitializeSampleAllocatorEx(POOL, POOL, &a, &t).is_ok() {
                return Ok(allocator);
            }
        }
        Err(EngineError::new(FAIL, doing))
    }
}

struct Worker {
    engine: Engine,
    codec: Codec,
    governor: Governor,
    size: (u32, u32),
    control: Arc<Control>,
    waiting: VecDeque<(Frame, i64)>,
    /// Inputs the asynchronous encoder asked for and has not received.
    credits: u32,
    /// Display times of the frames inside the encoder, ascending. The encoder returns
    /// frames in decode order; giving the n-th one the n-th display time as its decode
    /// time is always monotonic, with or without B-frames.
    order: VecDeque<i64>,
    /// Display times that no encoded frame has claimed yet.
    unclaimed: Vec<i64>,
    /// What the encoder adds to display times. Microsoft's adds one frame with B-frames.
    bias: Option<i64>,
    last_key: Option<i64>,
    /// Bytes of the newest key frame, and of the frames after it.
    key_size: usize,
    since_key: usize,
    sets: ParameterSets,
    audio_format: Option<AudioFormat>,
    /// Sound that arrived before the first encoded frame.
    audio_early: Vec<Vec<u8>>,
    file: Option<File>,
    muxer: Option<Muxer<File>>,
}

impl Worker {
    /// Runs until the end of the recording and returns its duration, or `None` when it
    /// is being thrown away.
    fn run(&mut self, receiver: &Receiver<Message>) -> Option<i64> {
        let mut end = None;
        let mut draining = false;
        let mut broken = false;
        loop {
            let message = if draining {
                match receiver.recv_timeout(DRAIN) {
                    Ok(m) => m,
                    Err(RecvTimeoutError::Timeout) => {
                        self.control.fail(EngineError::new(FAIL, "the encoder did not finish in time"));
                        return end;
                    }
                    Err(RecvTimeoutError::Disconnected) => return end,
                }
            } else {
                match receiver.recv() {
                    Ok(m) => m,
                    Err(_) => return end,
                }
            };
            let result = match message {
                Message::Abort => return None,
                Message::Finish(duration) => {
                    end = Some(duration);
                    Ok(())
                }
                Message::Audio(data) => {
                    self.audio(data);
                    Ok(())
                }
                // After a failure the frames are only let go of.
                Message::Frame(..) if broken => Ok(()),
                Message::Frame(sample, time) => {
                    self.waiting.push_back((sample, time));
                    Ok(())
                }
                Message::Encoder(Event::NeedInput) => {
                    self.credits += 1;
                    Ok(())
                }
                Message::Encoder(Event::HaveOutput) if !broken => self.take(),
                Message::Encoder(Event::HaveOutput) => Ok(()),
                Message::Encoder(Event::Drained) => return end,
                Message::Encoder(Event::Failed(e)) => Err(e),
            };
            let result = result.and_then(|()| if broken { Ok(()) } else { self.feed() });
            if let Err(e) = result {
                broken = true;
                ipc::log(&format!("The encoder failed after {} frames, with {} still in it", Control::read(&self.control.frames), self.order.len()));
                self.waiting.clear();
                self.control.fail(e);
            }
            if end.is_some() && !draining {
                if broken {
                    return end;
                }
                if self.waiting.is_empty() {
                    draining = true;
                    if let Err(e) = self.engine.drain() {
                        self.control.fail(e);
                        return end;
                    }
                    if !self.engine.asynchronous() {
                        while self.take_one().unwrap_or_else(|e| {
                            self.control.fail(e);
                            false
                        }) {}
                        return end;
                    }
                }
            }
        }
    }

    fn feed(&mut self) -> Result<()> {
        while self.credits > 0 || !self.engine.asynchronous() {
            let Some((sample, time)) = self.waiting.pop_front() else { break };
            // By time, not by frame count: a still screen produces one frame a second.
            if self.last_key.is_none_or(|k| key_due(time - k, self.key_size, self.since_key)) {
                self.engine.force_key_frame();
                self.last_key = Some(time);
            }
            self.engine.input(sample, time)?;
            self.order.push_back(time);
            self.unclaimed.push(time);
            self.credits = self.credits.saturating_sub(1);
            if !self.engine.asynchronous() && !(self.engine.hungry() && !self.waiting.is_empty()) {
                while self.take_one()? {}
            }
        }
        Ok(())
    }

    fn take(&mut self) -> Result<()> {
        self.take_one().map(|_| ())
    }

    fn take_one(&mut self) -> Result<bool> {
        let codec = self.codec;
        let Some(packet) = self.engine.output()? else { return Ok(false) };
        let dts = self.order.pop_front().unwrap_or(packet.pts);
        let pts = self.display_time(packet.pts);
        if let Some(level) = self.governor.frame(packet.data.len(), pts) {
            self.engine.set_level(level);
        }
        if self.muxer.is_none() {
            self.sets.collect(codec, &packet.data);
            if !self.sets.complete(codec) {
                self.sets.collect(codec, &self.engine.header());
            }
            if !self.sets.complete(codec) {
                return Err(EngineError::new(FAIL, "the encoder sent no parameter sets"));
            }
            let Some(file) = self.file.take() else { return Err(EngineError::new(FAIL, "the file is closed")) };
            let format = VideoFormat { codec, width: self.size.0, height: self.size.1, record: self.sets.record(codec) };
            let mut muxer = Muxer::new(file, format, self.audio_format.take())?;
            self.audio_early.drain(..).for_each(|a| muxer.audio(&a));
            self.muxer = Some(muxer);
        }
        if let Some(muxer) = &mut self.muxer {
            let data = nal::to_sample(codec, &packet.data);
            let key = nal::is_key(codec, &packet.data);
            if key {
                (self.key_size, self.since_key) = (data.len(), 0);
            } else {
                self.since_key += data.len();
            }
            muxer.video(data, mp4::ticks(dts), mp4::ticks(pts), key)?;
            Control::count(&self.control.frames);
            self.control.bytes.store(muxer.bytes(), Ordering::Relaxed);
        }
        Ok(true)
    }

    /// Finds which of the submitted frames an encoded one is.
    fn display_time(&mut self, reported: i64) -> i64 {
        // The first one out is always the first one in.
        let first = self.unclaimed.first().copied().unwrap_or(reported);
        let time = reported - *self.bias.get_or_insert(reported - first);
        match (0..self.unclaimed.len()).min_by_key(|&i| (self.unclaimed[i] - time).abs()) {
            Some(i) => self.unclaimed.remove(i),
            None => time,
        }
    }

    fn audio(&mut self, data: Vec<u8>) {
        match &mut self.muxer {
            Some(m) => m.audio(&data),
            None => self.audio_early.push(data),
        }
    }

    /// Sound that was still on its way when the video ended.
    fn leftovers(&mut self, receiver: &Receiver<Message>) {
        while let Ok(m) = receiver.try_recv() {
            if let Message::Audio(data) = m {
                self.audio(data);
            }
        }
    }

    fn close(self, end: Option<i64>) -> (Option<File>, Option<Summary>) {
        let Some(muxer) = self.muxer else { return (self.file, None) };
        let Some(end) = end else { return (Some(muxer.into_output()), None) };
        let done = muxer.finish(mp4::ticks(end));
        if let Some(e) = done.error {
            self.control.fail(e);
        }
        (Some(done.out), done.summary)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn each_quality_has_its_quantizer() {
        assert_eq!([Quality::Balanced, Quality::High].map(|q| quantizer(level(q))), [32, 21]);
        assert!((0..=100).map(quantizer).all(|q| (1..=51).contains(&q)));
    }

    #[test]
    fn key_frames_come_when_they_cost_little() {
        const KEY: usize = 100_000;
        // Never early, however much moves.
        assert!(!key_due(KEY_INTERVAL - 1, KEY, KEY * 1000));
        // On time in motion, late when hardly anything changes, but never later than that.
        assert!(key_due(KEY_INTERVAL, KEY, KEY * KEY_SHARE));
        assert!(!key_due(KEY_INTERVAL, KEY, KEY * KEY_SHARE - 1));
        assert!(!key_due(KEY_LATEST - 1, KEY, 0));
        assert!(key_due(KEY_LATEST, KEY, 0));
    }
}
