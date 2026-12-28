//! Sound of the computer and of the microphone, through WASAPI in shared mode.

use crate::aac::Aac;
use crate::args::Audio;
use crate::clock::{self, Clock, SECOND};
use crate::control::{Control, End};
use crate::encode::Shared;
use crate::ipc::{self, EngineError, OsContext, Result};
use crate::mp4::{AudioFormat, AUDIO_FRAME};
use crate::sound::{keep, position, Format, Frame, Lane, Sample, Timeline};
use crate::video::Message;
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::mpsc::Sender;
use std::sync::Arc;
use std::thread::JoinHandle;
use windows::core::{implement, PCWSTR};
use windows::Win32::Foundation::{CloseHandle, HANDLE, PROPERTYKEY};
use windows::Win32::Media::Audio::*;
use windows::Win32::Media::KernelStreaming::WAVE_FORMAT_EXTENSIBLE;
use windows::Win32::Media::Multimedia::{KSDATAFORMAT_SUBTYPE_IEEE_FLOAT, WAVE_FORMAT_IEEE_FLOAT};
use windows::Win32::System::Com::{CoCreateInstance, CoInitializeEx, CoTaskMemFree, CLSCTX_ALL, COINIT_MULTITHREADED};
use windows::Win32::System::Threading::{CreateEventW, SetEvent, WaitForMultipleObjects};

const FAIL: &str = "audio_failed";

/// How long the mix waits for a device before it writes silence in its place. Loopback
/// delivers nothing at all while nothing plays.
const PATIENCE: i64 = SECOND / 5;
/// How long the end of the recording waits for the last packets.
const LAST_PACKETS: i64 = SECOND * 6 / 100;
/// Room for the thread to be late without losing sound.
const BUFFER: i64 = SECOND / 2;
/// The longest sleep. Without sound there are no events, so this bounds how late the
/// end of the recording is noticed.
const TICK: u32 = 30;
const RETRY: i64 = SECOND;

#[derive(Clone, Copy, PartialEq, Eq)]
enum Kind {
    System,
    Mic,
    /// Clicks once per second, for the tests of synchronization.
    Test,
}

impl Kind {
    fn name(self) -> &'static str {
        match self {
            Kind::System => "the sound of the computer",
            Kind::Mic => "the microphone",
            Kind::Test => "the test sound",
        }
    }
}

/// An auto-reset event.
struct Signal(HANDLE);

// SAFETY: event handles can be used from any thread.
unsafe impl Send for Signal {}
unsafe impl Sync for Signal {}

impl Signal {
    fn new() -> Result<Signal> {
        unsafe { CreateEventW(None, false, false, None) }.map(Signal).ctx(FAIL, "creating an event")
    }
}

impl Drop for Signal {
    fn drop(&mut self) {
        let _ = unsafe { CloseHandle(self.0) };
    }
}

/// Which default devices changed. Set from a thread of Windows.
struct Changes {
    signal: Signal,
    system: AtomicBool,
    mic: AtomicBool,
}

#[implement(IMMNotificationClient)]
struct Watcher(Arc<Changes>);

impl IMMNotificationClient_Impl for Watcher_Impl {
    fn OnDefaultDeviceChanged(&self, flow: EDataFlow, role: ERole, _: &PCWSTR) -> windows::core::Result<()> {
        if role == eConsole {
            let flag = if flow == eRender { &self.0.system } else { &self.0.mic };
            flag.store(true, Ordering::Release);
            let _ = unsafe { SetEvent(self.0.signal.0) };
        }
        Ok(())
    }

    fn OnDeviceStateChanged(&self, _: &PCWSTR, _: DEVICE_STATE) -> windows::core::Result<()> {
        Ok(())
    }

    fn OnDeviceAdded(&self, _: &PCWSTR) -> windows::core::Result<()> {
        Ok(())
    }

    fn OnDeviceRemoved(&self, _: &PCWSTR) -> windows::core::Result<()> {
        Ok(())
    }

    fn OnPropertyValueChanged(&self, _: &PCWSTR, _: &PROPERTYKEY) -> windows::core::Result<()> {
        Ok(())
    }
}

/// An open device.
struct Stream {
    client: IAudioClient,
    capture: IAudioCaptureClient,
    format: Format,
    signal: Signal,
}

impl Stream {
    fn open(devices: &IMMDeviceEnumerator, kind: Kind) -> Result<Stream> {
        let doing = format!("opening {}", kind.name());
        let (flow, flags) = match kind {
            Kind::Mic => (eCapture, 0),
            _ => (eRender, AUDCLNT_STREAMFLAGS_LOOPBACK),
        };
        unsafe {
            let device = devices.GetDefaultAudioEndpoint(flow, eConsole).ctx(FAIL, &doing)?;
            let client: IAudioClient = device.Activate(CLSCTX_ALL, None).ctx(FAIL, &doing)?;
            let native = client.GetMixFormat().ctx(FAIL, &doing)?;
            let format = read_format(native);
            let opened = client.Initialize(AUDCLNT_SHAREMODE_SHARED, flags | AUDCLNT_STREAMFLAGS_EVENTCALLBACK, BUFFER, 0, native, None);
            CoTaskMemFree(Some(native as *const _));
            opened.ctx(FAIL, &doing)?;
            let format = format.ok_or_else(|| EngineError::new(FAIL, format!("{doing}: unknown sample format")))?;
            let signal = Signal::new()?;
            client.SetEventHandle(signal.0).ctx(FAIL, &doing)?;
            let capture = client.GetService().ctx(FAIL, &doing)?;
            client.Start().ctx(FAIL, &doing)?;
            ipc::log(&format!("Listening to {}: {} Hz, {} channels, {:?}", kind.name(), format.rate, format.channels, format.sample));
            Ok(Stream { client, capture, format, signal })
        }
    }

    /// Hands over everything that was captured: when, and the samples. The time is
    /// `None` when the device could not tell.
    fn read(&self, mut take: impl FnMut(Option<i64>, Vec<Frame>)) -> windows::core::Result<()> {
        unsafe {
            while self.capture.GetNextPacketSize()? > 0 {
                let (mut data, mut frames, mut flags, mut at) = (std::ptr::null_mut(), 0, 0, 0);
                self.capture.GetBuffer(&mut data, &mut frames, &mut flags, None, Some(&mut at))?;
                if frames == 0 {
                    break;
                }
                let sound = if flags & AUDCLNT_BUFFERFLAGS_SILENT.0 as u32 != 0 || data.is_null() {
                    vec![[0.0; 2]; frames as usize]
                } else {
                    // SAFETY: valid until ReleaseBuffer, `frames` frames of the format.
                    self.format.stereo(std::slice::from_raw_parts(data, frames as usize * self.format.frame_bytes()))
                };
                self.capture.ReleaseBuffer(frames)?;
                let known = flags & AUDCLNT_BUFFERFLAGS_TIMESTAMP_ERROR.0 as u32 == 0;
                take(known.then_some(at as i64), sound);
            }
            Ok(())
        }
    }
}

impl Drop for Stream {
    fn drop(&mut self) {
        let _ = unsafe { self.client.Stop() };
    }
}

/// # Safety
/// `f` must point to a format from Windows, including its extension if it has one.
unsafe fn read_format(f: *const WAVEFORMATEX) -> Option<Format> {
    // Packed structures: fields are copied, never borrowed.
    let head = *f;
    let (mut tag, bits, mut speakers) = (head.wFormatTag as u32, head.wBitsPerSample, 0);
    if tag == WAVE_FORMAT_EXTENSIBLE {
        let whole = *(f as *const WAVEFORMATEXTENSIBLE);
        let sub = whole.SubFormat;
        speakers = whole.dwChannelMask;
        tag = if sub == KSDATAFORMAT_SUBTYPE_IEEE_FLOAT { WAVE_FORMAT_IEEE_FLOAT } else { WAVE_FORMAT_PCM };
    }
    let sample = match (tag, bits) {
        (WAVE_FORMAT_IEEE_FLOAT, 32) => Sample::Float,
        (WAVE_FORMAT_PCM, 16 | 24 | 32) => Sample::Integer(bits as usize / 8),
        _ => return None,
    };
    (head.nChannels > 0 && head.nSamplesPerSec > 0).then_some(Format {
        sample,
        channels: head.nChannels as usize,
        rate: head.nSamplesPerSec,
        speakers,
    })
}

struct Input {
    kind: Kind,
    /// `None` while there is no device; tried again from `retry` on.
    stream: Option<Stream>,
    lane: Lane,
    retry: i64,
    warned: bool,
    /// Progress of the test sound, on the performance counter.
    generated: Option<i64>,
}

/// Rate of the test sound: one that has to be resampled.
const TEST_RATE: u32 = 44_100;

impl Input {
    fn open(devices: &IMMDeviceEnumerator, kind: Kind) -> Result<Input> {
        let stream = if kind == Kind::Test { None } else { Some(Stream::open(devices, kind)?) };
        let rate = stream.as_ref().map_or(TEST_RATE, |s| s.format.rate);
        Ok(Input { kind, stream, lane: Lane::new(rate, 0), retry: 0, warned: false, generated: None })
    }

    fn read(&mut self, devices: &IMMDeviceEnumerator, changed: bool, clock: &Clock, out: &mut Timeline) {
        if self.kind == Kind::Test {
            return self.generate(clock, out);
        }
        let lane = &mut self.lane;
        if let Some(stream) = &self.stream {
            let rate = stream.format.rate;
            let result = stream.read(|at, sound| {
                let Some(at) = at else { return lane.push(None, &sound, out) };
                if let Some((skip, count, time)) = keep(clock, at, sound.len(), rate) {
                    lane.push(Some(position(time)), &sound[skip..skip + count], out);
                }
            });
            if result.is_ok() && !changed {
                return;
            }
            // Unplugged, reconfigured, or no longer the default one.
            self.stream = None;
            self.retry = 0;
        }
        let now = clock::now();
        if now < self.retry {
            return;
        }
        match Stream::open(devices, self.kind) {
            Ok(s) => {
                lane.flush(out);
                self.lane = Lane::new(s.format.rate, lane.written);
                self.stream = Some(s);
                self.warned = false;
            }
            Err(e) => {
                self.retry = now + RETRY;
                if !std::mem::replace(&mut self.warned, true) {
                    ipc::warn("audio_interrupted", &format!("Recording silence until a device returns: {}", e.message));
                }
            }
        }
    }

    fn generate(&mut self, clock: &Clock, out: &mut Timeline) {
        const PACKET: i64 = SECOND / 100;
        let next = self.generated.get_or_insert_with(clock::now);
        while *next + PACKET <= clock::now() {
            let count = TEST_RATE as usize / 100;
            if let Some((_, count, time)) = keep(clock, *next, count, TEST_RATE) {
                // A click of 1 ms at each whole second of the recording.
                let sound: Vec<Frame> = (0..count)
                    .map(|i| {
                        let t = time + i as i64 * SECOND / TEST_RATE as i64;
                        [if t % SECOND < SECOND / 1000 { 0.8 } else { 0.0 }; 2]
                    })
                    .collect();
                self.lane.push(Some(position(time)), &sound, out);
            }
            *next += PACKET;
        }
    }
}

pub struct AudioTrack {
    devices: IMMDeviceEnumerator,
    watcher: IMMNotificationClient,
    changes: Arc<Changes>,
    inputs: Vec<Input>,
    encoder: Aac,
}

impl AudioTrack {
    /// Opens the devices. With two asked for, one is enough.
    pub fn open(audio: Audio) -> Result<AudioTrack> {
        let encoder = Aac::new()?;
        let devices: IMMDeviceEnumerator =
            unsafe { CoCreateInstance(&MMDeviceEnumerator, None, CLSCTX_ALL) }.ctx(FAIL, "listing the sound devices")?;
        let kinds: &[Kind] = match audio {
            Audio::None => &[],
            Audio::System => &[Kind::System],
            Audio::Mic => &[Kind::Mic],
            Audio::Both => &[Kind::System, Kind::Mic],
            Audio::Test => &[Kind::Test],
        };
        let (mut inputs, mut errors) = (Vec::new(), Vec::new());
        for &kind in kinds {
            match Input::open(&devices, kind) {
                Ok(i) => inputs.push(i),
                Err(e) => errors.push(e.message),
            }
        }
        if inputs.is_empty() {
            return Err(EngineError::new(FAIL, errors.join("; ")));
        }
        if !errors.is_empty() {
            ipc::warn("audio_unavailable", &format!("Recording without one of the sources: {}", errors.join("; ")));
        }
        let changes = Arc::new(Changes { signal: Signal::new()?, system: AtomicBool::new(false), mic: AtomicBool::new(false) });
        let watcher: IMMNotificationClient = Watcher(changes.clone()).into();
        // Without it a change of device is still noticed when the old one goes away.
        let _ = unsafe { devices.RegisterEndpointNotificationCallback(&watcher) };
        Ok(AudioTrack { devices, watcher, changes, inputs, encoder })
    }

    pub fn format(&self) -> AudioFormat {
        self.encoder.format()
    }

    pub fn start(self, control: Arc<Control>, sender: Sender<Message>) -> std::io::Result<JoinHandle<()>> {
        let track = Shared(self);
        std::thread::Builder::new().name("audio".into()).spawn(move || {
            // The whole wrapper moves here, not only the field in it.
            let track = track;
            let _ = unsafe { CoInitializeEx(None, COINIT_MULTITHREADED) };
            let track = track.0;
            if let Err(e) = track.run(&control, &sender) {
                // The picture goes on; the sound ends here.
                ipc::warn("audio_interrupted", &format!("The sound stopped: {}", e.message));
            }
        })
    }

    fn run(mut self, control: &Control, sender: &Sender<Message>) -> Result<()> {
        let mut mix = Timeline::default();
        let mut deadline = None;
        let send = |data| drop(sender.send(Message::Audio(data)));
        loop {
            self.wait();
            let (clock, length, end) = {
                let s = control.state();
                (s.clock.clone(), s.length, s.end)
            };
            if end == Some(End::Discard) {
                return Ok(());
            }
            let now = clock::now();
            for input in &mut self.inputs {
                let changed = match input.kind {
                    Kind::System => self.changes.system.swap(false, Ordering::Acquire),
                    Kind::Mic => self.changes.mic.swap(false, Ordering::Acquire),
                    Kind::Test => false,
                };
                input.read(&self.devices, changed, &clock, &mut mix);
            }
            // Complete once every device got there, and in any case after a while.
            let ready = self.inputs.iter().map(|i| i.lane.written).min().unwrap_or(0);
            let ready = ready.max(position(clock.elapsed(now) - PATIENCE) as i64);
            let length = length.map(|l| position(l).ceil() as i64);
            let ready = length.map_or(ready, |l| ready.min(l));
            while mix.start + AUDIO_FRAME as i64 <= ready {
                let block = mix.take(AUDIO_FRAME as usize);
                self.encoder.encode(&block, send)?;
            }
            let Some(length) = length else { continue };
            if ready < length && now < *deadline.get_or_insert(now + LAST_PACKETS) {
                continue;
            }
            self.inputs.iter_mut().for_each(|i| i.lane.flush(&mut mix));
            let rest = mix.take((length - mix.start).max(1) as usize);
            for block in rest.chunks(AUDIO_FRAME as usize) {
                self.encoder.encode(block, send)?;
            }
            return self.encoder.finish(send);
        }
    }

    /// Sleeps until a device has sound or changes, or for a tick.
    fn wait(&self) {
        let mut handles = vec![self.changes.signal.0];
        handles.extend(self.inputs.iter().filter_map(|i| i.stream.as_ref()).map(|s| s.signal.0));
        unsafe { WaitForMultipleObjects(&handles, false, TICK) };
    }
}

impl Drop for AudioTrack {
    fn drop(&mut self) {
        let _ = unsafe { self.devices.UnregisterEndpointNotificationCallback(&self.watcher) };
    }
}
