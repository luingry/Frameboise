//! The two one-off commands: a picture of a monitor, and a description of the machine.

use crate::args::{Codec, Rect};
use crate::capture::{Desktop, Duplication, Source, Update};
use crate::clock::{self, SECOND};
use crate::encode;
use crate::gpu::{self, Gpu};
use crate::ipc::{self, EngineError, Json, OsContext, Result};
use crate::wgc::Wgc;
use std::io::Write;
use std::time::Duration;
use windows::Win32::Graphics::Direct3D11::*;

/// Errors of `shot` go to stderr, because its stdout is the picture.
pub fn report(e: &EngineError) {
    eprintln!("{}", Json::event("error").str("code", e.code).str("message", &e.message).finish());
}

pub fn run(monitor: &str) -> bool {
    let result = take(monitor).and_then(|data| {
        let mut out = std::io::stdout().lock();
        out.write_all(&data).and_then(|()| out.flush()).map_err(|e| EngineError::io("sending the picture", &e))
    });
    result.map_err(|e| report(&e)).is_ok()
}

fn take(name: &str) -> Result<Vec<u8>> {
    let monitor = gpu::find_monitor(name)?;
    let gpu = Gpu::new(Some(&monitor.adapter))?;
    let region = Rect::new(0, 0, monitor.rect.w, monitor.rect.h);
    let mut source: Box<dyn Source> = match Duplication::open(&gpu, &monitor, region, false) {
        Ok(d) => Box::new(d),
        Err(e) => Box::new(Wgc::open(&gpu, &monitor, region, false).map_err(|_| e)?),
    };
    let mut desktop = Desktop::new(&gpu, region.w, region.h)?;
    let deadline = clock::now() + 2 * SECOND;
    loop {
        match source.next(&mut desktop, Duration::from_millis(50))? {
            Update::Frame { dirty, .. } if !dirty.is_empty() => break,
            _ if clock::now() > deadline => {
                return Err(EngineError::new("capture_failed", "the monitor delivered no picture"));
            }
            _ => {}
        }
    }
    let staging = gpu.staging(region.w, region.h)?;
    unsafe { gpu.context.CopyResource(&staging, &desktop.texture) };
    let mut map = D3D11_MAPPED_SUBRESOURCE::default();
    unsafe { gpu.context.Map(&staging, 0, D3D11_MAP_READ, 0, Some(&mut map)) }.ctx("capture_failed", "reading the picture")?;
    let (stride, rows) = (region.w as usize * 4, region.h as usize);
    let mut data = Vec::with_capacity(16 + stride * rows);
    data.extend(b"FBS1");
    for v in [region.w as u32, region.h as u32, stride as u32] {
        data.extend(v.to_le_bytes());
    }
    for y in 0..rows {
        // SAFETY: a mapped staging texture has `rows` rows of RowPitch >= stride bytes.
        let row = unsafe { std::slice::from_raw_parts((map.pData as *const u8).add(y * map.RowPitch as usize), stride) };
        data.extend(row);
    }
    unsafe { gpu.context.Unmap(&staging, 0) };
    // The desktop has no meaningful alpha; consumers expect opaque.
    data[16..].iter_mut().skip(3).step_by(4).for_each(|a| *a = 255);
    Ok(data)
}

pub fn probe() -> bool {
    let monitors = match gpu::monitors() {
        Ok(m) => m,
        Err(e) => {
            ipc::emit_error(&e);
            return false;
        }
    };
    let monitors: Vec<String> = monitors
        .iter()
        .map(|m| {
            Json::object()
                .str("name", &m.name)
                .num("x", m.rect.x)
                .num("y", m.rect.y)
                .num("w", m.rect.w)
                .num("h", m.rect.h)
                .bool("primary", m.primary)
                .bool("hdr", m.hdr)
                .finish()
        })
        .collect();
    let mut encoders = Vec::new();
    let mut found = [false; 2];
    for (codec, name) in [(Codec::H264, "h264"), (Codec::Hevc, "hevc")] {
        for hardware in [true, false] {
            for c in encode::candidates(codec, hardware, None) {
                found[(codec == Codec::Hevc) as usize] |= hardware;
                encoders.push(Json::object().str("name", &c.name).str("codec", name).bool("hardware", hardware).finish());
            }
        }
    }
    ipc::emit(
        Json::event("probe").array("monitors", &monitors).array("encoders", &encoders).bool("h264_hw", found[0]).bool("hevc_hw", found[1]),
    );
    true
}
