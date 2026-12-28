//! What the screen shows, kept in one texture. Desktop Duplication first; Windows
//! Graphics Capture where duplication is not available (see wgc.rs).

use crate::args::Rect;
use crate::clock::{self, SECOND};
use crate::gpu::{self, Draw, Gpu, Monitor, Painter, Pass};
use crate::ipc::{self, EngineError, OsContext, Result};
use crate::pointer::{self, Pointer};
use std::time::Duration;
use windows::core::Interface;
use windows::Win32::Foundation::RECT;
use windows::Win32::Graphics::Direct3D11::*;
use windows::Win32::Graphics::Dxgi::Common::*;
use windows::Win32::Graphics::Dxgi::*;

const FAIL: &str = "capture_failed";

/// When a frame happened.
#[derive(Clone, Copy, Debug)]
pub enum Moment {
    /// On the performance counter, in 100 ns.
    Counter(i64),
    /// Already a position in the file. Only the test sources use it.
    File(i64),
}

pub enum Update {
    /// Nothing new within the timeout.
    Idle,
    /// `dirty` bounds what changed, pointer included, in region coordinates.
    Frame { at: Moment, dirty: Rect },
    /// The test source is over; the file lasts this long.
    End(i64),
}

pub trait Source {
    fn next(&mut self, desktop: &mut Desktop, timeout: Duration) -> Result<Update>;

    /// Frames must all be encoded, however long that takes, instead of dropped.
    fn lossless(&self) -> bool {
        false
    }
}

/// The recorded region without the pointer, and the pointer.
pub struct Desktop {
    pub gpu: Gpu,
    pub painter: Painter,
    pub w: i32,
    pub h: i32,
    pub texture: ID3D11Texture2D,
    pub pointer: Pointer,
    /// The region upright, when the monitor is rotated or has changed size.
    upright: Option<ID3D11Texture2D>,
}

impl Desktop {
    pub fn new(gpu: &Gpu, w: i32, h: i32) -> Result<Desktop> {
        let texture = gpu.canvas(w, h)?;
        gpu.clear(&texture)?;
        Ok(Desktop { gpu: gpu.clone(), painter: Painter::new(gpu)?, w, h, texture, pointer: Pointer::default(), upright: None })
    }

    pub fn whole(&self) -> Rect {
        Rect::new(0, 0, self.w, self.h)
    }

    /// Brings `dirty` (monitor coordinates) of a captured picture into the region and
    /// returns what changed in region coordinates.
    pub fn update(&mut self, picture: &ID3D11Texture2D, p: &Placement, dirty: &Rect) -> Result<Rect> {
        let dirty = dirty.intersect(&p.from);
        if dirty.is_empty() {
            return Ok(Rect::default());
        }
        if p.direct() {
            let to = dirty.offset(-p.from.x, -p.from.y);
            self.gpu.copy(&self.texture, to.x, to.y, picture, &dirty);
            return Ok(to);
        }
        let (w, h) = (p.from.w, p.from.h);
        let upright = match &self.upright {
            Some(t) if gpu::size_of_texture(t) == (w, h) => t.clone(),
            _ => {
                let t = self.gpu.canvas(w, h)?;
                self.gpu.clear(&self.texture)?;
                self.upright.insert(t).clone()
            }
        };
        let area = Rect::new(0, 0, w, h);
        if p.rotation.0 > DXGI_MODE_ROTATION_IDENTITY.0 {
            self.painter.draw(&Draw {
                pass: Pass::Rotate,
                target: &upright,
                source: picture,
                pointer: None,
                dest: area,
                from: p.from,
                clip: None,
                size: p.monitor,
                mode: p.rotation.0,
            })?;
        } else {
            self.gpu.copy(&upright, 0, 0, picture, &p.from);
        }
        self.painter.draw(&Draw {
            pass: Pass::Scale,
            target: &self.texture,
            source: &upright,
            pointer: None,
            dest: p.to,
            from: area,
            clip: None,
            size: (0, 0),
            mode: 0,
        })?;
        Ok(self.whole())
    }
}

/// How the monitor maps to the recorded region. The region never changes size, because
/// the file cannot; if the monitor does, the picture is fitted into it.
#[derive(Debug, Clone, PartialEq)]
pub struct Placement {
    /// Part of the monitor, in the orientation the user sees.
    pub from: Rect,
    /// Where it goes in the region.
    pub to: Rect,
    pub monitor: (i32, i32),
    pub rotation: DXGI_MODE_ROTATION,
}

impl Placement {
    /// `region` was chosen when the monitor measured `original`; it measures `now`.
    pub fn new(region: Rect, original: (i32, i32), now: (i32, i32), rotation: DXGI_MODE_ROTATION) -> Placement {
        let size = Rect::new(0, 0, region.w, region.h);
        if original == now {
            return Placement { from: region, to: size, monitor: now, rotation };
        }
        let whole = Rect::new(0, 0, now.0, now.1);
        // Even sizes may have cost the region one row or column of the full monitor.
        let was_whole = region.x == 0 && region.y == 0 && original.0 - region.w < 2 && original.1 - region.h < 2;
        let rest = region.intersect(&whole);
        let from = if was_whole || rest.is_empty() { whole } else { rest };
        let scale = (region.w as f64 / from.w as f64).min(region.h as f64 / from.h as f64);
        let w = ((from.w as f64 * scale).round() as i32).clamp(1, region.w);
        let h = ((from.h as f64 * scale).round() as i32).clamp(1, region.h);
        Placement { from, to: Rect::new((region.w - w) / 2, (region.h - h) / 2, w, h), monitor: now, rotation }
    }

    fn direct(&self) -> bool {
        self.rotation.0 <= DXGI_MODE_ROTATION_IDENTITY.0 && (self.from.w, self.from.h) == (self.to.w, self.to.h) && self.to.x == 0 && self.to.y == 0
    }

    fn point(&self, x: i32, y: i32) -> (i32, i32) {
        let map = |v: i32, from: i32, size: i32, to: i32, scaled: i32| {
            to + ((v - from) as i64 * scaled as i64).div_euclid(size as i64) as i32
        };
        (
            map(x, self.from.x, self.from.w, self.to.x, self.to.w),
            map(y, self.from.y, self.from.h, self.to.y, self.to.h),
        )
    }
}

/// Finds the monitor again after a loss, and tells a passing loss from a final one.
pub struct Reconnect {
    name: String,
    /// Since when the monitor has not been listed.
    missing: Option<i64>,
    next: i64,
    delay: i64,
}

impl Reconnect {
    pub fn new(name: &str) -> Reconnect {
        Reconnect { name: name.into(), missing: None, next: 0, delay: 0 }
    }

    /// Schedules the next attempt, each one later than the last, up to 0.5 s.
    pub fn back_off(&mut self) {
        self.delay = (self.delay * 2).clamp(SECOND / 100, SECOND / 2);
        self.next = clock::now() + self.delay;
    }

    /// Sleeps until the next attempt is due, at most `timeout`. `false`: not yet.
    pub fn wait(&self, timeout: Duration) -> bool {
        let left = self.next - clock::now();
        if left <= 0 {
            return true;
        }
        let left = Duration::from_nanos(left as u64 * 100);
        std::thread::sleep(left.min(timeout));
        left <= timeout
    }

    pub fn find(&mut self, gpu: &Gpu) -> Result<Option<Monitor>> {
        match gpu::find_monitor(&self.name) {
            Ok(m) => {
                self.missing = None;
                let luid = unsafe { m.adapter.GetDesc1() }.ctx(FAIL, "reading the graphics adapter")?.AdapterLuid;
                if luid != gpu.luid {
                    return Err(EngineError::new("monitor_lost", "the monitor moved to another graphics card"));
                }
                Ok(Some(m))
            }
            Err(e) => {
                let since = *self.missing.get_or_insert(clock::now());
                // A mode change can hide the monitor for a moment; this long means unplugged.
                if clock::now() - since > 5 * SECOND {
                    return Err(EngineError::new("monitor_lost", e.message));
                }
                Ok(None)
            }
        }
    }

    pub fn succeeded(&mut self) {
        self.delay = 0;
    }
}

pub struct Duplication {
    gpu: Gpu,
    region: Rect,
    original: (i32, i32),
    cursor: bool,
    session: Option<Session>,
    reconnect: Reconnect,
    /// The log has the reason why it is not connected.
    told: bool,
    /// Room for dirty and move rectangles, reused.
    rects: Vec<RECT>,
    moves: Vec<DXGI_OUTDUPL_MOVE_RECT>,
}

struct Session {
    output: IDXGIOutputDuplication,
    placement: Placement,
    opened: i64,
    /// No complete picture was delivered yet.
    fresh: bool,
    /// The first frame came without a present time, so it may still be blank.
    doubtful: bool,
}

impl Duplication {
    /// Fails when the monitor cannot be duplicated at all, so another API can be tried.
    pub fn open(gpu: &Gpu, monitor: &Monitor, region: Rect, cursor: bool) -> Result<Duplication> {
        let mut d = Duplication {
            gpu: gpu.clone(),
            region,
            original: (monitor.rect.w, monitor.rect.h),
            cursor,
            session: None,
            reconnect: Reconnect::new(&monitor.name),
            told: false,
            rects: Vec::new(),
            moves: Vec::new(),
        };
        // Another program changing the display at this very moment is no reason to give up.
        for attempt in 0.. {
            match d.connect(monitor) {
                Ok(()) => break,
                Err(e) if e.code() == DXGI_ERROR_UNSUPPORTED || attempt == 5 => {
                    return Err(EngineError::os(FAIL, "duplicating the monitor", &e));
                }
                Err(e) => {
                    ipc::log(&format!("Duplicating the monitor failed, trying again: {e}"));
                    std::thread::sleep(Duration::from_millis(60));
                }
            }
        }
        Ok(d)
    }

    fn connect(&mut self, monitor: &Monitor) -> windows::core::Result<()> {
        let output: IDXGIOutput1 = monitor.output.cast()?;
        let output = unsafe { output.DuplicateOutput(&self.gpu.device) }?;
        let desc = unsafe { output.GetDesc() };
        let (rotation, mode) = (desc.Rotation, desc.ModeDesc);
        ipc::log(&format!(
            "Desktop duplication: {}x{} at {}/{} Hz, format {}, rotation {}, in system memory: {}",
            mode.Width, mode.Height, mode.RefreshRate.Numerator, mode.RefreshRate.Denominator, mode.Format.0, rotation.0, desc.DesktopImageInSystemMemory.as_bool()
        ));
        let placement = Placement::new(self.region, self.original, (monitor.rect.w, monitor.rect.h), rotation);
        self.session = Some(Session { output, placement, opened: clock::now(), fresh: true, doubtful: false });
        Ok(())
    }

    fn lose(&mut self) -> Result<Update> {
        self.session = None;
        self.reconnect.back_off();
        match self.gpu.lost() {
            Some(e) => Err(e),
            None => Ok(Update::Idle),
        }
    }

    /// Bounds of everything that changed on the monitor. Without usable metadata, all of it.
    fn changed(&mut self, info: &DXGI_OUTDUPL_FRAME_INFO, s: &Session) -> Rect {
        let whole = Rect::new(0, 0, s.placement.monitor.0, s.placement.monitor.1);
        if s.fresh || info.TotalMetadataBufferSize == 0 || s.placement.rotation.0 > DXGI_MODE_ROTATION_IDENTITY.0 {
            return whole;
        }
        let bytes = info.TotalMetadataBufferSize;
        self.rects.resize(bytes as usize / size_of::<RECT>() + 1, RECT::default());
        self.moves.resize(bytes as usize / size_of::<DXGI_OUTDUPL_MOVE_RECT>() + 1, Default::default());
        let (mut dirty, mut moved) = (0, 0);
        let read = unsafe {
            let capacity = (self.moves.len() * size_of::<DXGI_OUTDUPL_MOVE_RECT>()) as u32;
            s.output.GetFrameMoveRects(capacity, self.moves.as_mut_ptr(), &mut moved).and_then(|()| {
                let capacity = (self.rects.len() * size_of::<RECT>()) as u32;
                s.output.GetFrameDirtyRects(capacity, self.rects.as_mut_ptr(), &mut dirty)
            })
        };
        if read.is_err() {
            return whole;
        }
        let moves = self.moves[..moved as usize / size_of::<DXGI_OUTDUPL_MOVE_RECT>()].iter().map(|m| &m.DestinationRect);
        let dirty = self.rects[..dirty as usize / size_of::<RECT>()].iter();
        moves.chain(dirty).fold(Rect::default(), |all, r| all.union(&gpu::to_rect(r)))
    }

    /// Reads the pointer's news. Returns what to repaint because of them.
    fn read_pointer(&self, info: &DXGI_OUTDUPL_FRAME_INFO, s: &Session, desktop: &mut Desktop) -> Result<Rect> {
        if info.LastMouseUpdateTime == 0 || !self.cursor {
            return Ok(Rect::default());
        }
        let before = desktop.pointer.area();
        if info.PointerShapeBufferSize > 0 {
            let mut data = vec![0u8; info.PointerShapeBufferSize as usize];
            let (mut required, mut shape) = (0, DXGI_OUTDUPL_POINTER_SHAPE_INFO::default());
            let read = unsafe {
                s.output.GetFramePointerShape(data.len() as u32, data.as_mut_ptr().cast(), &mut required, &mut shape)
            };
            if let (Ok(()), Some(shape)) = (read, pointer::decode(&shape, &data)) {
                desktop.pointer.set_shape(&self.gpu, &shape)?;
            }
        }
        let position = info.PointerPosition;
        desktop.pointer.visible = position.Visible.as_bool();
        // The position is meaningless while hidden.
        if desktop.pointer.visible {
            (desktop.pointer.x, desktop.pointer.y) = s.placement.point(position.Position.x, position.Position.y);
        }
        Ok(before.union(&desktop.pointer.area()).intersect(&desktop.whole()))
    }
}

impl Source for Duplication {
    fn next(&mut self, desktop: &mut Desktop, timeout: Duration) -> Result<Update> {
        if self.session.is_none() {
            if !self.reconnect.wait(timeout) {
                return Ok(Update::Idle);
            }
            // UAC and the lock screen refuse with "access denied" for as long as they
            // are up. The file goes on with the last picture until they are gone.
            if let Some(monitor) = self.reconnect.find(&self.gpu)? {
                match self.connect(&monitor) {
                    Ok(()) => self.told = false,
                    // Once, not at every attempt.
                    Err(e) if !std::mem::replace(&mut self.told, true) => ipc::log(&format!("The screen is still not available: {e}")),
                    Err(_) => {}
                }
            }
            if self.session.is_none() {
                return self.lose();
            }
        }
        let Some(mut s) = self.session.take() else { return Ok(Update::Idle) };

        let (mut info, mut resource) = (DXGI_OUTDUPL_FRAME_INFO::default(), None);
        if let Err(e) = unsafe { s.output.AcquireNextFrame(timeout.as_millis() as u32, &mut info, &mut resource) } {
            if e.code() != DXGI_ERROR_WAIT_TIMEOUT {
                ipc::log(&format!("The screen is not available for now: {e}"));
                return self.lose();
            }
            // Nothing better came, so what the first frame had is the picture.
            let settled = s.doubtful && clock::now() - s.opened > 3 * SECOND / 10;
            if settled {
                (s.doubtful, s.fresh) = (false, false);
            }
            self.session = Some(s);
            let dirty = desktop.whole();
            return Ok(if settled { Update::Frame { at: Moment::Counter(clock::now()), dirty } } else { Update::Idle });
        }

        let mut dirty = Rect::default();
        let copied = (|| {
            if info.LastPresentTime != 0 || s.fresh {
                let changed = self.changed(&info, &s);
                if let Some(picture) = resource.and_then(|r| r.cast::<ID3D11Texture2D>().ok()) {
                    dirty = desktop.update(&picture, &s.placement, &changed)?;
                }
            }
            dirty = dirty.union(&self.read_pointer(&info, &s, desktop)?);
            Ok(())
        })();
        let released = unsafe { s.output.ReleaseFrame() };
        copied?;
        if released.is_err() {
            return self.lose();
        }
        if s.fresh {
            s.fresh = info.LastPresentTime == 0;
            s.doubtful = s.fresh;
        }
        let ready = !s.fresh;
        self.session = Some(s);
        self.reconnect.succeeded();
        if !ready {
            return Ok(Update::Idle);
        }
        let ticks = info.LastPresentTime.max(info.LastMouseUpdateTime);
        let at = Moment::Counter(if ticks > 0 { clock::from_ticks(ticks) } else { clock::now() });
        Ok(Update::Frame { at, dirty })
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    const UPRIGHT: DXGI_MODE_ROTATION = DXGI_MODE_ROTATION_IDENTITY;

    #[test]
    fn an_unchanged_monitor_copies_one_to_one() {
        let region = Rect::new(100, 50, 640, 480);
        let p = Placement::new(region, (1920, 1080), (1920, 1080), UPRIGHT);
        assert!(p.direct());
        assert_eq!((p.from, p.to), (region, Rect::new(0, 0, 640, 480)));
        assert_eq!(p.point(110, 45), (10, -5));
        assert!(!Placement { rotation: DXGI_MODE_ROTATION_ROTATE90, ..p }.direct());
    }

    #[test]
    fn a_full_monitor_stays_full_after_a_mode_change() {
        let p = Placement::new(Rect::new(0, 0, 2560, 1080), (2560, 1080), (1920, 1080), UPRIGHT);
        assert_eq!((p.from, p.to), (Rect::new(0, 0, 1920, 1080), Rect::new(320, 0, 1920, 1080)));
        let p = Placement::new(Rect::new(0, 0, 1366, 768), (1367, 769), (683, 384), UPRIGHT);
        assert_eq!((p.from.w, p.to), (683, Rect::new(0, 0, 1366, 768)));
        assert_eq!(p.point(683, 384), (1366, 768));
    }

    #[test]
    fn a_region_is_clamped_to_a_smaller_monitor() {
        let p = Placement::new(Rect::new(800, 100, 400, 200), (1920, 1080), (1000, 1000), UPRIGHT);
        assert_eq!((p.from, p.to), (Rect::new(800, 100, 200, 200), Rect::new(100, 0, 200, 200)));
        // Entirely outside: show the whole monitor rather than nothing.
        let p = Placement::new(Rect::new(1500, 100, 400, 200), (1920, 1080), (1000, 1000), UPRIGHT);
        assert_eq!(p.from, Rect::new(0, 0, 1000, 1000));
    }
}
