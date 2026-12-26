//! Sources for tests, so that no test has to look at the real screen: a pattern drawn on
//! the GPU, and raw frames from a file.

use crate::args::Rect;
use crate::capture::{Desktop, Moment, Source, Update};
use crate::clock::{self, SECOND};
use crate::control::Control;
use crate::gpu::Gpu;
use crate::ipc::{EngineError, Result};
use crate::pointer::Shape;
use std::fs::File;
use std::io::Read;
use std::path::Path;
use std::sync::Arc;
use std::time::Duration;
use windows::Win32::Graphics::Direct3D11::*;
use windows::Win32::Graphics::Dxgi::Common::DXGI_FORMAT_B8G8R8A8_UNORM;

const BALL: i32 = 96;

/// Left: still text. Right: text that scrolls 2 pixels per frame. Over both: a shaded
/// ball that moves, and a pointer that goes through the three kinds of shape. Costs no
/// CPU time per frame, so measurements are about the engine.
pub struct Synthetic {
    control: Arc<Control>,
    fps: i64,
    limit: Option<i64>,
    next: i64,
    /// Twice as tall as the region, so that scrolling is one copy.
    page: ID3D11Texture2D,
    ball: ID3D11Texture2D,
    ball_at: Rect,
    cursor: bool,
}

impl Synthetic {
    pub fn new(gpu: &Gpu, w: i32, h: i32, fps: u32, cursor: bool, limit: Option<i64>, control: Arc<Control>) -> Result<Synthetic> {
        let still = |w, h, pixels: &[u8]| {
            gpu.texture(w, h, DXGI_FORMAT_B8G8R8A8_UNORM, D3D11_BIND_SHADER_RESOURCE, D3D11_USAGE_IMMUTABLE, Some(pixels))
        };
        let page = page(w, h * 2);
        let ball = ball();
        Ok(Synthetic {
            control,
            fps: fps as i64,
            limit,
            next: 0,
            page: still(w, h * 2, &page)?,
            ball: still(BALL, BALL, &ball)?,
            ball_at: Rect::default(),
            cursor,
        })
    }

    fn time(&self, frame: i64) -> i64 {
        (frame * SECOND + self.fps / 2) / self.fps
    }

    fn draw(&mut self, d: &mut Desktop, frame: i64) -> Result<Rect> {
        let whole = d.whole();
        let split = whole.w / 2;
        let scrolling = Rect::new(split, 0, whole.w - split, whole.h);
        let first = self.ball_at.is_empty();
        if first {
            d.gpu.copy(&d.texture, 0, 0, &self.page, &whole);
        } else {
            let old = self.ball_at;
            d.gpu.copy(&d.texture, old.x, old.y, &self.page, &old);
        }
        d.gpu.copy(&d.texture, split, 0, &self.page, &scrolling.offset(0, (frame * 2 % whole.h as i64) as i32));

        let t = frame as f64 / self.fps as f64;
        let place = |speed: f64, room: i32| ((1.0 + (t * speed).sin()) / 2.0 * room.max(0) as f64) as i32;
        let ball = Rect::new(place(1.7, whole.w - BALL), place(2.3, whole.h - BALL), BALL, BALL).intersect(&whole);
        d.gpu.copy(&d.texture, ball.x, ball.y, &self.ball, &ball.offset(-ball.x, -ball.y));
        let mut dirty = if first { whole } else { scrolling.union(&self.ball_at).union(&ball) };
        self.ball_at = ball;

        if self.cursor {
            dirty = dirty.union(&d.pointer.area());
            if first || frame % self.fps == 0 {
                let shape = pointer(frame / self.fps % 3);
                d.pointer.set_shape(&d.gpu.clone(), &shape)?;
            }
            // Runs past the edges on purpose, to exercise clipping.
            d.pointer.visible = true;
            d.pointer.x = place(1.1, whole.w + 32) - 16;
            d.pointer.y = place(0.9, whole.h + 32) - 16;
            dirty = dirty.union(&d.pointer.area());
        }
        Ok(dirty.intersect(&whole))
    }
}

impl Source for Synthetic {
    fn next(&mut self, desktop: &mut Desktop, timeout: Duration) -> Result<Update> {
        let time = self.time(self.next);
        if self.limit.is_some_and(|l| time >= l) {
            return Ok(Update::End(self.limit.unwrap_or(time)));
        }
        let late = {
            let s = self.control.state();
            s.clock.elapsed(clock::now()) - time
        };
        if self.next > 0 && late < 0 {
            let wait = Duration::from_nanos(late.unsigned_abs() * 100);
            if wait > timeout {
                self.control.sleep(timeout);
                return Ok(Update::Idle);
            }
            self.control.sleep(wait);
        }
        // Behind by more than a frame: skip ahead, as a real screen would have.
        let missed = (late * self.fps / SECOND).max(0);
        if missed > 1 {
            self.next += missed - 1;
            (1..missed).for_each(|_| Control::count(&self.control.dropped));
        }
        let frame = self.next;
        let dirty = self.draw(desktop, frame)?;
        self.next += 1;
        Ok(Update::Frame { at: Moment::File(self.time(frame)), dirty })
    }
}

/// Reproducible noise.
struct Random(u32);

impl Random {
    fn next(&mut self, below: u32) -> u32 {
        self.0 = self.0.wrapping_mul(1_664_525).wrapping_add(1_013_904_223);
        (((self.0 >> 8) as u64 * below as u64) >> 24) as u32
    }
}

/// Lines of glyph-like marks in the colors of a dark code editor.
fn page(w: i32, h: i32) -> Vec<u8> {
    const COLORS: [[u8; 4]; 6] =
        [[220, 220, 220, 255], [214, 156, 86, 255], [120, 170, 206, 255], [85, 153, 106, 255], [170, 220, 220, 255], [189, 99, 197, 255]];
    let mut r = Random(7);
    let glyphs: Vec<[u32; 7]> = (0..60).map(|_| std::array::from_fn(|_| 1 + r.next(31))).collect();
    let mut pixels = [30, 30, 30, 255].repeat((w * h) as usize);
    let half = w / 2;
    // The same lines above and below, so that the scroll wraps without a seam.
    let lines = h / 2 / 20;
    for (line, left, right) in (0..lines).flat_map(|l| [(l, 0, half - 8), (l, half + 8, w)]) {
        let mut x = left + 12 + r.next(5) as i32 * 24;
        while x < right - 60 {
            let color = COLORS[r.next(6) as usize];
            for _ in 0..2 + r.next(9) {
                let glyph = glyphs[r.next(60) as usize];
                for (gy, row) in glyph.iter().enumerate() {
                    for gx in 0..5 {
                        if row >> gx & 1 == 0 {
                            continue;
                        }
                        for (dx, dy) in [(0, 0), (1, 0), (0, 1), (1, 1)] {
                            let (px, py) = (x + gx * 2 + dx, line * 20 + 3 + gy as i32 * 2 + dy);
                            for y in [py, py + h / 2] {
                                let at = ((y * w + px) * 4) as usize;
                                pixels[at..at + 4].copy_from_slice(&color);
                            }
                        }
                    }
                }
                x += 12;
                if x >= right - 60 {
                    break;
                }
            }
            x += 14;
            if r.next(7) == 0 {
                break;
            }
        }
    }
    pixels
}

fn ball() -> Vec<u8> {
    let c = BALL as f32 / 2.0;
    let mut pixels = Vec::new();
    for y in 0..BALL {
        for x in 0..BALL {
            let (dx, dy) = ((x as f32 - c) / c, (y as f32 - c) / c);
            let light = (1.0 - ((dx + 0.4).powi(2) + (dy + 0.4).powi(2)).sqrt() / 1.6).clamp(0.0, 1.0);
            pixels.extend(if dx * dx + dy * dy > 1.0 {
                [48, 40, 36, 255]
            } else {
                [(60.0 + 100.0 * light) as u8, (30.0 + 90.0 * light) as u8, (90.0 + 165.0 * light) as u8, 255]
            });
        }
    }
    pixels
}

/// An arrow as each of the three kinds of pointer: blended, masked, monochrome style.
fn pointer(kind: i64) -> Shape {
    const SIZE: i32 = 32;
    let mut pixels = Vec::new();
    for y in 0..SIZE {
        for x in 0..SIZE {
            let inside = x <= y && x + y / 2 < 24 && y < 28;
            let edge = inside && (x == 0 || x == y || y == 27 || x + y / 2 == 23);
            pixels.extend(match (kind, inside, edge) {
                (0, false, _) => [0, 0, 0, 0],
                (0, true, true) => [0, 0, 0, 255],
                (0, true, false) => [255, 255, 255, 200],
                // Masked: alpha 255 with zeros leaves the picture alone.
                (_, false, _) => [0, 0, 0, 255],
                (1, true, true) => [0, 165, 255, 0],
                _ => [255, 255, 255, 255],
            });
        }
    }
    Shape { w: SIZE, h: SIZE, pixels, masked: kind != 0 }
}

/// Raw BGRA frames of the size of the region.
pub struct FileSource {
    file: File,
    fps: i64,
    next: i64,
    limit: Option<i64>,
    buffer: Vec<u8>,
}

impl FileSource {
    pub fn new(path: &Path, w: i32, h: i32, fps: u32, limit: Option<i64>) -> Result<FileSource> {
        let file = File::open(path).map_err(|e| EngineError::new("invalid_args", format!("opening {}: {e}", path.display())))?;
        Ok(FileSource { file, fps: fps as i64, next: 0, limit, buffer: vec![0; (w * h * 4) as usize] })
    }
}

impl Source for FileSource {
    fn next(&mut self, desktop: &mut Desktop, _: Duration) -> Result<Update> {
        let time = (self.next * SECOND + self.fps / 2) / self.fps;
        if self.limit.is_some_and(|l| time >= l) || self.file.read_exact(&mut self.buffer).is_err() {
            return Ok(Update::End(time));
        }
        // SAFETY: the buffer holds exactly one frame of the texture's size.
        unsafe {
            desktop.gpu.context.UpdateSubresource(&desktop.texture, 0, None, self.buffer.as_ptr().cast(), desktop.w as u32 * 4, 0)
        };
        self.next += 1;
        Ok(Update::Frame { at: Moment::File(time), dirty: desktop.whole() })
    }

    fn lossless(&self) -> bool {
        true
    }
}
