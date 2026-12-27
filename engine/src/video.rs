//! The video path after capture: a pool of NV12 textures, the encoder and the muxer.

use crate::args::{Codec, Quality};
use crate::audio::AudioTrack;
use crate::clock::SECOND;
use crate::control::Control;
use crate::convert::Converter;
use crate::encode::{self, Candidate, Config, Encoder, Event, Shared};
use crate::governor::Governor;
use crate::gpu::Gpu;
use crate::ipc::{self, EngineError, OsContext, Result};
use crate::mp4::{self, AudioFormat, Muxer, Summary, VideoFormat};
use crate::nal::{self, ParameterSets};
use std::collections::VecDeque;
use std::fs::File;
use std::sync::atomic::Ordering;
use std::sync::mpsc::{channel, Receiver, RecvTimeoutError, Sender};
use std::sync::Arc;
use std::thread::JoinHandle;
use std::time::Duration;
use windows::core::Interface;
use windows::Win32::Graphics::Direct3D11::*;
use windows::Win32::Media::MediaFoundation::*;
use windows::Win32::System::Threading::{GetCurrentThread, SetThreadPriority, THREAD_PRIORITY_BELOW_NORMAL};

const FAIL: &str = "encoder_failed";

/// Frames that may be waiting for the encoder. When all are taken the next frame is
/// dropped and counted, so a busy GPU never makes the engine queue without limit.
const POOL: u32 = 6;

/// Time between key frames: long, because each one costs as much as dozens of others,
/// but short enough to seek.
const KEY_INTERVAL: i64 = 5 * SECOND;

/// How long to wait for the encoder to hand over its last frames.
const DRAIN: Duration = Duration::from_secs(3);

pub enum Message {
    Frame(Shared<IMFSample>, i64),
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

/// The constant-quality value of each setting, 0 to 100. 55 is the lowest that reached a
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

pub struct VideoSink {
    pub encoder: String,
    pub hardware: bool,
    pub fps: u32,
    allocator: IMFVideoSampleAllocatorEx,
    converter: Converter,
    sender: Sender<Message>,
    thread: Option<JoinHandle<(Option<File>, Option<Summary>)>>,
    interval: i64,
}

impl VideoSink {
    pub fn new(gpu: &Gpu, options: &Options, file: File, control: &Arc<Control>, audio: Option<AudioTrack>) -> Result<VideoSink> {
        let manager = encode::device_manager(gpu)?;
        let (sender, receiver) = channel();
        let (encoder, fps, governor) = open_encoder(gpu, &manager, options, &sender)?;
        let allocator = allocator(&manager, options.width, options.height)?;
        let converter = Converter::new(gpu, options.width, options.height, fps)?;

        let (name, hardware) = (encoder.name.clone(), encoder.hardware);
        let mut worker = Worker {
            encoder: Shared(encoder),
            governor,
            size: (options.width as u32, options.height as u32),
            control: control.clone(),
            waiting: VecDeque::new(),
            credits: 0,
            order: VecDeque::new(),
            unclaimed: Vec::new(),
            bias: None,
            last_key: None,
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
        Ok(VideoSink { encoder: name, hardware, fps, allocator, converter, sender, thread: Some(thread), interval: SECOND / fps as i64 })
    }

    /// Hands a frame to the encoder. `false` means it was dropped.
    pub fn submit(&mut self, frame: &ID3D11Texture2D, time: i64) -> Result<bool> {
        let sample = match unsafe { self.allocator.AllocateSample() } {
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
        let _ = self.sender.send(Message::Frame(Shared(sample), time));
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

    let mut reason = String::from("no encoder found");
    for c in &choices {
        let fps = if c.hardware { o.fps } else { o.fps.min(30) };
        // Room for busy scenes, about 60 Mbit/s for 1080p60, without letting noise
        // produce a file that players cannot keep up with.
        let peak = (o.width as u64 * o.height as u64 * fps as u64 / 2).clamp(6_000_000, 160_000_000) as u32;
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
            Err(e) => reason = format!("{}: {}", c.name, e.message),
        }
    }
    Err(EngineError::new(FAIL, reason))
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
    encoder: Shared<Encoder>,
    governor: Governor,
    size: (u32, u32),
    control: Arc<Control>,
    waiting: VecDeque<(Shared<IMFSample>, i64)>,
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
                self.waiting.clear();
                self.control.fail(e);
            }
            if end.is_some() && !draining {
                if broken {
                    return end;
                }
                if self.waiting.is_empty() {
                    draining = true;
                    let encoder = &self.encoder.0;
                    if let Err(e) = encoder.drain() {
                        self.control.fail(e);
                        return end;
                    }
                    if !encoder.asynchronous {
                        while self.take_one().unwrap_or(false) {}
                        return end;
                    }
                }
            }
        }
    }

    fn feed(&mut self) -> Result<()> {
        while self.credits > 0 || !self.encoder.0.asynchronous {
            let Some((sample, time)) = self.waiting.pop_front() else { break };
            // By time, not by frame count: a still screen produces one frame a second.
            if self.last_key.is_none_or(|k| time - k >= KEY_INTERVAL) {
                self.encoder.0.force_key_frame();
                self.last_key = Some(time);
            }
            self.encoder.0.input(&sample.0)?;
            self.order.push_back(time);
            self.unclaimed.push(time);
            self.credits = self.credits.saturating_sub(1);
            if !self.encoder.0.asynchronous {
                while self.take_one()? {}
            }
        }
        Ok(())
    }

    fn take(&mut self) -> Result<()> {
        self.take_one().map(|_| ())
    }

    fn take_one(&mut self) -> Result<bool> {
        let codec = self.encoder.0.codec;
        let Some(packet) = self.encoder.0.output()? else { return Ok(false) };
        let dts = self.order.pop_front().unwrap_or(packet.pts);
        let pts = self.display_time(packet.pts);
        if let Some(level) = self.governor.frame(packet.data.len(), pts) {
            self.encoder.0.set_level(level);
        }
        if self.muxer.is_none() {
            self.sets.collect(codec, &packet.data);
            if !self.sets.complete(codec) {
                self.sets.collect(codec, &self.encoder.0.header());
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
