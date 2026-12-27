//! Brings the changed part of each frame back from the GPU and feeds the GIF encoder,
//! on one low-priority thread.

use crate::args::{Quality, Rect};
use crate::clock::SECOND;
use crate::control::Control;
use crate::encode::Shared;
use crate::gif::Encoder;
use crate::gpu::Gpu;
use crate::ipc::{EngineError, OsContext, Result};
use crate::record::Totals;
use std::fs::File;
use std::sync::atomic::Ordering;
use std::sync::mpsc::{channel, Receiver, RecvTimeoutError, Sender};
use std::sync::Arc;
use std::thread::JoinHandle;
use std::time::Duration;
use windows::Win32::Graphics::Direct3D11::*;
use windows::Win32::Graphics::Dxgi::DXGI_ERROR_WAS_STILL_DRAWING;
use windows::Win32::System::Threading::{GetCurrentThread, SetThreadPriority, THREAD_PRIORITY_BELOW_NORMAL};

/// Frames on their way to the encoder. When it falls behind, new ones are skipped and
/// the image on display simply lasts longer.
const SLOTS: usize = 3;

/// How long a picture waits for the one after it, which tells what is only passing.
const PATIENCE: Duration = Duration::from_millis(150);

enum Message {
    /// The changed area is in the staging texture `slot`.
    Frame { slot: usize, dirty: Rect, time: i64 },
    /// The recording lasts this long; `None` throws it away.
    Finish(Option<i64>),
}

pub struct GifSink {
    pub fps: u32,
    gpu: Gpu,
    staging: Vec<ID3D11Texture2D>,
    free: Receiver<usize>,
    sender: Sender<Message>,
    thread: Option<JoinHandle<(File, Option<Totals>)>>,
}

impl GifSink {
    pub fn new(gpu: &Gpu, (w, h): (i32, i32), fps: u32, dither: bool, quality: Quality, file: File, control: &Arc<Control>) -> Result<GifSink> {
        // Viewers slow down images shorter than two hundredths of a second.
        let fps = fps.min(50);
        let staging = (0..SLOTS).map(|_| gpu.staging(w, h)).collect::<Result<Vec<_>>>()?;
        let (sender, receiver) = channel();
        let (give_back, free) = channel();
        for i in 0..SLOTS {
            let _ = give_back.send(i);
        }
        let worker = Worker {
            encoder: Encoder::new(file, w, h, dither, quality)?,
            gpu: Shared(gpu.clone()),
            staging: Shared(staging.clone()),
            give_back,
            control: control.clone(),
            picture: vec![0; (w * h) as usize],
            pending: None,
            next: vec![0; (w * h) as usize],
            w,
            fps: fps as i64,
            last: None,
        };
        let thread = std::thread::Builder::new()
            .name("gif".into())
            .spawn(move || {
                let _ = unsafe { SetThreadPriority(GetCurrentThread(), THREAD_PRIORITY_BELOW_NORMAL) };
                worker.run(&receiver)
            })
            .map_err(|e| EngineError::new("encoder_failed", format!("starting a thread: {e}")))?;
        Ok(GifSink { fps, gpu: gpu.clone(), staging, free, sender, thread: Some(thread) })
    }

    /// Queues what changed. `false` when the encoder is behind.
    pub fn submit(&mut self, picture: &ID3D11Texture2D, time: i64, dirty: Rect) -> Result<bool> {
        let Ok(slot) = self.free.try_recv() else { return Ok(false) };
        self.gpu.copy(&self.staging[slot], dirty.x, dirty.y, picture, &dirty);
        unsafe { self.gpu.context.Flush() };
        let _ = self.sender.send(Message::Frame { slot, dirty, time });
        Ok(true)
    }

    pub fn finish(mut self, duration: Option<i64>) -> (Option<File>, Option<Totals>) {
        let _ = self.sender.send(Message::Finish(duration));
        match self.thread.take().map(|t| t.join()) {
            Some(Ok((file, totals))) => (Some(file), totals),
            _ => (None, None),
        }
    }
}

struct Worker {
    encoder: Encoder<File>,
    gpu: Shared<Gpu>,
    staging: Shared<Vec<ID3D11Texture2D>>,
    give_back: Sender<usize>,
    control: Arc<Control>,
    picture: Vec<u32>,
    /// Changed area and start of `picture` while it waits for the one after it.
    pending: Option<(Rect, u32)>,
    /// The newest picture, complete once `read` returns.
    next: Vec<u32>,
    w: i32,
    fps: i64,
    /// Number of the last image on the grid of the frame rate.
    last: Option<i64>,
}

impl Worker {
    fn run(mut self, receiver: &Receiver<Message>) -> (File, Option<Totals>) {
        let mut broken = false;
        loop {
            let message = match self.pending {
                Some(_) => receiver.recv_timeout(PATIENCE),
                None => receiver.recv().map_err(|_| RecvTimeoutError::Disconnected),
            };
            match message {
                Err(RecvTimeoutError::Timeout) => {
                    if let Err(e) = self.settle(None) {
                        broken = true;
                        self.control.fail(e);
                    }
                }
                Ok(Message::Frame { slot, dirty, time }) => {
                    let result = if broken { Ok(()) } else { self.frame(slot, &dirty, time) };
                    if let Err(e) = result {
                        broken = true;
                        self.control.fail(e);
                    }
                    let _ = self.give_back.send(slot);
                }
                Ok(Message::Finish(Some(duration))) => return self.finish(duration),
                Ok(Message::Finish(None)) | Err(_) => return (self.encoder.into_output(), None),
            }
        }
    }

    /// Start of image `n` in hundredths of a second. Rounded from the total, so rates
    /// that GIF cannot represent, such as 30, still do not drift.
    fn start(&self, n: i64) -> u32 {
        ((n * 100 + self.fps / 2) / self.fps) as u32
    }

    fn number(&self, time: i64) -> i64 {
        (time * self.fps + SECOND / 2) / SECOND
    }

    fn frame(&mut self, slot: usize, dirty: &Rect, time: i64) -> Result<()> {
        let number = self.last.map_or(0, |l| self.number(time).max(l + 1));
        self.last = Some(number);
        let start = self.start(number);
        self.read(slot, dirty)?;
        self.settle(Some(start))?;
        for y in dirty.y..dirty.bottom() {
            let at = (y * self.w + dirty.x) as usize;
            self.picture[at..at + dirty.w as usize].copy_from_slice(&self.next[at..at + dirty.w as usize]);
        }
        self.pending = Some((*dirty, start));
        Ok(())
    }

    /// Encodes the picture that was waiting. `next` is when the one after it starts, if it
    /// has come.
    fn settle(&mut self, next: Option<u32>) -> Result<()> {
        if let Some((dirty, start)) = self.pending.take() {
            self.encoder.picture(&self.picture, &dirty, start, next.map(|_| &self.next[..]))?;
        }
        if let Some(next) = next {
            self.encoder.leave(&self.picture, next)?;
        }
        self.control.frames.store(self.encoder.images, Ordering::Relaxed);
        self.control.bytes.store(self.encoder.bytes(), Ordering::Relaxed);
        Ok(())
    }

    fn read(&mut self, slot: usize, dirty: &Rect) -> Result<()> {
        let (context, staging) = (&self.gpu.0.context, &self.staging.0[slot]);
        let mut map = D3D11_MAPPED_SUBRESOURCE::default();
        // Waiting inside Map would hold the lock of the device and stall the capture.
        let flags = D3D11_MAP_FLAG_DO_NOT_WAIT.0 as u32;
        loop {
            match unsafe { context.Map(staging, 0, D3D11_MAP_READ, flags, Some(&mut map)) } {
                Err(e) if e.code() == DXGI_ERROR_WAS_STILL_DRAWING => std::thread::sleep(Duration::from_millis(1)),
                other => break other.ctx("capture_failed", "reading a frame back")?,
            }
        }
        for y in dirty.y..dirty.bottom() {
            let to = (y * self.w + dirty.x) as usize;
            // SAFETY: the mapped texture has the size of the canvas, `dirty` lies inside
            // it, and rows start at multiples of RowPitch, which is a multiple of 4.
            let row = unsafe {
                let start = (map.pData as *const u8).add(y as usize * map.RowPitch as usize + dirty.x as usize * 4);
                std::slice::from_raw_parts(start as *const u32, dirty.w as usize)
            };
            self.next[to..to + dirty.w as usize].copy_from_slice(row);
        }
        unsafe { context.Unmap(staging, 0) };
        Ok(())
    }

    fn finish(mut self, duration: i64) -> (File, Option<Totals>) {
        if let Err(e) = self.settle(None) {
            self.control.fail(e);
        }
        // Never shorter than the start of the last image.
        let last = self.last.map_or(0, |l| self.start(l + 1));
        let total = ((duration + SECOND / 200) / (SECOND / 100)).max(0) as u32;
        let total = total.max(last);
        let (file, frames, bytes, error) = self.encoder.finish(&self.picture, total);
        if let Some(e) = error {
            self.control.fail(e);
        }
        let totals = Totals { bytes, frames, duration: total as i64 * SECOND / 100 };
        (file, (frames > 0).then_some(totals))
    }
}
