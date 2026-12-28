//! Monitors, the D3D11 device and the small drawing passes.

use crate::args::Rect;
use crate::ipc::{self, EngineError, OsContext, Result};
use windows::core::{Interface, BOOL};
use windows::Win32::Foundation::{HMODULE, LPARAM, LUID, RECT};
use windows::Win32::Graphics::Direct3D::*;
use windows::Win32::Graphics::Direct3D11::*;
use windows::Win32::Graphics::Dxgi::Common::*;
use windows::Win32::Graphics::Dxgi::*;
use windows::Win32::Graphics::Gdi::{EnumDisplayMonitors, GetMonitorInfoW, HDC, HMONITOR, MONITORINFOEXW};

#[derive(Clone)]
pub struct Monitor {
    pub name: String,
    /// Position and size on the virtual desktop, in physical pixels.
    pub rect: Rect,
    pub primary: bool,
    pub hdr: bool,
    pub handle: HMONITOR,
    pub output: IDXGIOutput,
    pub adapter: IDXGIAdapter1,
}

fn from_wide(text: &[u16]) -> String {
    String::from_utf16_lossy(&text[..text.iter().position(|&c| c == 0).unwrap_or(text.len())])
}

pub fn to_rect(r: &RECT) -> Rect {
    Rect::new(r.left, r.top, r.right - r.left, r.bottom - r.top)
}

/// Enumerates with a fresh factory, because an old one does not see mode changes.
pub fn monitors() -> Result<Vec<Monitor>> {
    let factory: IDXGIFactory1 = unsafe { CreateDXGIFactory1() }.ctx("capture_failed", "creating the DXGI factory")?;
    let mut found = Vec::new();
    for a in 0.. {
        let Ok(adapter) = (unsafe { factory.EnumAdapters1(a) }) else { break };
        for o in 0.. {
            let Ok(output) = (unsafe { adapter.EnumOutputs(o) }) else { break };
            let Ok(desc) = (unsafe { output.GetDesc() }) else { continue };
            if !desc.AttachedToDesktop.as_bool() {
                continue;
            }
            let hdr = output
                .cast::<IDXGIOutput6>()
                .and_then(|o| unsafe { o.GetDesc1() })
                .is_ok_and(|d| d.ColorSpace == DXGI_COLOR_SPACE_RGB_FULL_G2084_NONE_P2020);
            let rect = to_rect(&desc.DesktopCoordinates);
            found.push(Monitor {
                name: from_wide(&desc.DeviceName),
                rect,
                // The primary monitor is the one at the origin, by definition.
                primary: rect.x == 0 && rect.y == 0,
                hdr,
                handle: desc.Monitor,
                output,
                adapter: adapter.clone(),
            });
        }
    }
    Ok(found)
}

/// Writes the graphics cards and monitors to the log.
pub fn log_hardware() {
    let Ok(factory) = (unsafe { CreateDXGIFactory1::<IDXGIFactory1>() }) else { return };
    for i in 0.. {
        let Ok(adapter) = (unsafe { factory.EnumAdapters1(i) }) else { break };
        let Ok(d) = (unsafe { adapter.GetDesc1() }) else { continue };
        // The version of the driver, as Device Manager shows it.
        let driver = unsafe { adapter.CheckInterfaceSupport(&IDXGIDevice::IID) }
            .map_or_else(|e| e.message(), |v| format!("{}.{}.{}.{}", v >> 48 & 0xFFFF, v >> 32 & 0xFFFF, v >> 16 & 0xFFFF, v & 0xFFFF));
        ipc::log(&format!(
            "Graphics card {i}: {} ({:04X}:{:04X}, {} MB, driver {driver}, id {:X}:{:X})",
            from_wide(&d.Description), d.VendorId, d.DeviceId, d.DedicatedVideoMemory >> 20, d.AdapterLuid.HighPart, d.AdapterLuid.LowPart
        ));
    }
    for m in monitors().unwrap_or_default() {
        let card = unsafe { m.adapter.GetDesc1() }.map(|d| from_wide(&d.Description)).unwrap_or_default();
        let rotation = unsafe { m.output.GetDesc() }.map_or(0, |d| (d.Rotation.0 - 1).max(0) * 90);
        ipc::log(&format!("Monitor {}: {}x{} at {},{}, rotated {rotation}, HDR: {}, on {card}", m.name, m.rect.w, m.rect.h, m.rect.x, m.rect.y, m.hdr));
    }
}

pub fn find_monitor(name: &str) -> Result<Monitor> {
    let mut all = monitors()?;
    match all.iter().position(|m| m.name.eq_ignore_ascii_case(name)) {
        Some(i) => Ok(all.swap_remove(i)),
        None => {
            let known: Vec<_> = all.iter().map(|m| m.name.as_str()).collect();
            let extra = if gdi_monitor(name) { "; Windows lists it, but no graphics adapter does" } else { "" };
            Err(EngineError::new("monitor_not_found", format!("no monitor named {name} (found: {}){extra}", known.join(", "))))
        }
    }
}

/// Whether GDI knows the monitor. Only used to explain a failure.
fn gdi_monitor(name: &str) -> bool {
    struct Search<'a>(&'a str, bool);
    unsafe extern "system" fn each(m: HMONITOR, _: HDC, _: *mut RECT, param: LPARAM) -> BOOL {
        let mut info = MONITORINFOEXW::default();
        info.monitorInfo.cbSize = size_of::<MONITORINFOEXW>() as u32;
        // The parameter is the `Search` below, alive for the whole enumeration.
        unsafe {
            let search = &mut *(param.0 as *mut Search);
            if GetMonitorInfoW(m, &mut info.monitorInfo).as_bool() {
                search.1 |= from_wide(&info.szDevice).eq_ignore_ascii_case(search.0);
            }
        }
        true.into()
    }
    let mut search = Search(name, false);
    let _ = unsafe { EnumDisplayMonitors(None, None, Some(each), LPARAM(&mut search as *mut _ as isize)) };
    search.1
}

#[derive(Clone)]
pub struct Gpu {
    pub device: ID3D11Device,
    pub context: ID3D11DeviceContext,
    pub luid: LUID,
}

impl Gpu {
    /// Creates the one device that capture, conversion and encoding share.
    pub fn new(adapter: Option<&IDXGIAdapter1>) -> Result<Gpu> {
        const FAIL: &str = "capture_failed";
        let adapter: Option<IDXGIAdapter> =
            adapter.map(|a| a.cast()).transpose().ctx(FAIL, "reading the graphics adapter")?;
        let kind = if adapter.is_some() { D3D_DRIVER_TYPE_UNKNOWN } else { D3D_DRIVER_TYPE_HARDWARE };
        let levels = [D3D_FEATURE_LEVEL_11_1, D3D_FEATURE_LEVEL_11_0, D3D_FEATURE_LEVEL_10_1, D3D_FEATURE_LEVEL_10_0];
        let (mut device, mut context, mut level) = (None, None, D3D_FEATURE_LEVEL::default());
        // Virtual adapters may lack video support; the rest still works with the
        // software encoder, so try again without it.
        let mut last = Ok(());
        for flags in [D3D11_CREATE_DEVICE_BGRA_SUPPORT | D3D11_CREATE_DEVICE_VIDEO_SUPPORT, D3D11_CREATE_DEVICE_BGRA_SUPPORT] {
            last = unsafe {
                D3D11CreateDevice(
                    adapter.as_ref(),
                    kind,
                    HMODULE::default(),
                    flags,
                    Some(&levels),
                    D3D11_SDK_VERSION,
                    Some(&mut device),
                    Some(&mut level),
                    Some(&mut context),
                )
            };
            match &last {
                Ok(()) => {
                    let video = flags.contains(D3D11_CREATE_DEVICE_VIDEO_SUPPORT);
                    ipc::log(&format!("Direct3D device: feature level {:X}, video support: {video}", level.0));
                    break;
                }
                Err(e) => ipc::log(&format!("Direct3D device refused with flags {:X}: {e}", flags.0)),
            }
        }
        last.ctx(FAIL, "creating the Direct3D device")?;
        let (Some(device), Some(context)) = (device, context) else {
            return Err(EngineError::new(FAIL, "Direct3D returned no device"));
        };

        // The encoder uses the same device from its own threads.
        if let Ok(lock) = context.cast::<ID3D11Multithread>() {
            let _ = unsafe { lock.SetMultithreadProtected(true) };
        }
        let mut luid = LUID::default();
        if let Ok(dxgi) = device.cast::<IDXGIDevice>() {
            // Yield to the game. A frame that comes late is dropped and counted.
            let _ = unsafe { dxgi.SetGPUThreadPriority(GPU_PRIORITY) };
            if let Ok(desc) = unsafe { dxgi.GetAdapter().and_then(|a| a.GetDesc()) } {
                luid = desc.AdapterLuid;
            }
        }
        Ok(Gpu { device, context, luid })
    }

    /// The reason when the driver was reset or the card removed, which ends a recording.
    pub fn lost(&self) -> Option<EngineError> {
        unsafe { self.device.GetDeviceRemovedReason() }
            .err()
            .map(|e| EngineError::os("device_lost", "the graphics device was reset", &e))
    }

    pub fn texture(&self, w: i32, h: i32, format: DXGI_FORMAT, bind: D3D11_BIND_FLAG, usage: D3D11_USAGE, data: Option<&[u8]>) -> Result<ID3D11Texture2D> {
        let desc = D3D11_TEXTURE2D_DESC {
            Width: w as u32,
            Height: h as u32,
            MipLevels: 1,
            ArraySize: 1,
            Format: format,
            SampleDesc: DXGI_SAMPLE_DESC { Count: 1, Quality: 0 },
            Usage: usage,
            BindFlags: bind.0 as u32,
            CPUAccessFlags: if usage == D3D11_USAGE_STAGING { D3D11_CPU_ACCESS_READ.0 as u32 } else { 0 },
            MiscFlags: 0,
        };
        let initial = data.map(|d| {
            assert!(d.len() >= (w * h * 4) as usize, "initial data must cover a 4-byte texture");
            D3D11_SUBRESOURCE_DATA { pSysMem: d.as_ptr().cast(), SysMemPitch: w as u32 * 4, SysMemSlicePitch: 0 }
        });
        let mut texture = None;
        unsafe { self.device.CreateTexture2D(&desc, initial.as_ref().map(|i| i as *const _), Some(&mut texture)) }
            .ctx("capture_failed", "creating a texture")?;
        texture.ok_or_else(|| EngineError::new("capture_failed", "Direct3D returned no texture"))
    }

    /// A BGRA texture that can be drawn to and read by shaders and the video processor.
    pub fn canvas(&self, w: i32, h: i32) -> Result<ID3D11Texture2D> {
        self.texture(w, h, DXGI_FORMAT_B8G8R8A8_UNORM, D3D11_BIND_RENDER_TARGET | D3D11_BIND_SHADER_RESOURCE, D3D11_USAGE_DEFAULT, None)
    }

    pub fn staging(&self, w: i32, h: i32) -> Result<ID3D11Texture2D> {
        self.texture(w, h, DXGI_FORMAT_B8G8R8A8_UNORM, D3D11_BIND_FLAG(0), D3D11_USAGE_STAGING, None)
    }

    /// Copies `from` of `source` to (`x`, `y`) of `target`.
    pub fn copy(&self, target: &ID3D11Texture2D, x: i32, y: i32, source: &ID3D11Texture2D, from: &Rect) {
        let area = D3D11_BOX {
            left: from.x as u32,
            top: from.y as u32,
            front: 0,
            right: from.right() as u32,
            bottom: from.bottom() as u32,
            back: 1,
        };
        unsafe { self.context.CopySubresourceRegion(target, 0, x as u32, y as u32, 0, source, 0, Some(&area)) };
    }

    pub fn clear(&self, target: &ID3D11Texture2D) -> Result<()> {
        let mut view = None;
        unsafe {
            self.device.CreateRenderTargetView(target, None, Some(&mut view)).ctx("capture_failed", "creating a render target")?;
            if let Some(view) = &view {
                self.context.ClearRenderTargetView(view, &[0.0, 0.0, 0.0, 1.0]);
            }
        }
        Ok(())
    }
}

/// -7 to 7. Low enough to yield to the game without starving at 90% load.
const GPU_PRIORITY: i32 = -2;

pub fn size_of_texture(texture: &ID3D11Texture2D) -> (i32, i32) {
    let mut desc = D3D11_TEXTURE2D_DESC::default();
    unsafe { texture.GetDesc(&mut desc) };
    (desc.Width as i32, desc.Height as i32)
}

#[derive(Clone, Copy)]
pub enum Pass {
    Rotate,
    Scale,
    Pointer,
}

/// Matches `Params` in engine.hlsl.
#[repr(C)]
#[derive(Default, Clone, Copy)]
struct Params {
    dest: [i32; 4],
    source: [i32; 4],
    size: [i32; 2],
    mode: i32,
    unused: i32,
}

/// Runs the passes of engine.hlsl.
pub struct Painter {
    gpu: Gpu,
    cover: ID3D11VertexShader,
    passes: [ID3D11PixelShader; 3],
    params: ID3D11Buffer,
}

pub struct Draw<'a> {
    pub pass: Pass,
    pub target: &'a ID3D11Texture2D,
    pub source: &'a ID3D11Texture2D,
    pub pointer: Option<&'a ID3D11Texture2D>,
    /// Where to draw; may stick out of the target.
    pub dest: Rect,
    pub from: Rect,
    /// Limits the drawing to this part of the target.
    pub clip: Option<Rect>,
    pub size: (i32, i32),
    pub mode: i32,
}

impl Painter {
    pub fn new(gpu: &Gpu) -> Result<Painter> {
        const FAIL: &str = "capture_failed";
        let missing = || EngineError::new(FAIL, "Direct3D returned no shader");
        let mut cover = None;
        unsafe { gpu.device.CreateVertexShader(include_bytes!("../shaders/vs_cover.cso"), None, Some(&mut cover)) }
            .ctx(FAIL, "creating a shader")?;
        let pixel = |code: &[u8]| {
            let mut shader = None;
            unsafe { gpu.device.CreatePixelShader(code, None, Some(&mut shader)) }.ctx(FAIL, "creating a shader")?;
            shader.ok_or_else(missing)
        };
        let passes = [
            pixel(include_bytes!("../shaders/ps_rotate.cso"))?,
            pixel(include_bytes!("../shaders/ps_scale.cso"))?,
            pixel(include_bytes!("../shaders/ps_pointer.cso"))?,
        ];
        let desc = D3D11_BUFFER_DESC {
            ByteWidth: size_of::<Params>() as u32,
            Usage: D3D11_USAGE_DEFAULT,
            BindFlags: D3D11_BIND_CONSTANT_BUFFER.0 as u32,
            ..Default::default()
        };
        let mut params = None;
        unsafe { gpu.device.CreateBuffer(&desc, None, Some(&mut params)) }.ctx(FAIL, "creating a buffer")?;
        Ok(Painter { gpu: gpu.clone(), cover: cover.ok_or_else(missing)?, passes, params: params.ok_or_else(missing)? })
    }

    pub fn draw(&self, d: &Draw) -> Result<()> {
        const FAIL: &str = "capture_failed";
        let g = &self.gpu;
        let view = |texture: &ID3D11Texture2D| {
            let mut v = None;
            unsafe { g.device.CreateShaderResourceView(texture, None, Some(&mut v)) }.ctx(FAIL, "creating a texture view")?;
            Ok::<_, EngineError>(v)
        };
        let source = view(d.source)?;
        let pointer = d.pointer.map(view).transpose()?.flatten();
        let mut target = None;
        unsafe { g.device.CreateRenderTargetView(d.target, None, Some(&mut target)) }.ctx(FAIL, "creating a render target")?;

        let (tw, th) = size_of_texture(d.target);
        let whole = Rect::new(0, 0, tw, th);
        let area = d.dest.intersect(&d.clip.unwrap_or(whole)).intersect(&whole);
        if area.is_empty() {
            return Ok(());
        }
        let params = Params {
            dest: [d.dest.x, d.dest.y, d.dest.w, d.dest.h],
            source: [d.from.x, d.from.y, d.from.w, d.from.h],
            size: [d.size.0, d.size.1],
            mode: d.mode,
            unused: 0,
        };
        // The shaders work from the pixel position, so the viewport is just the area
        // to paint and nothing needs clipping.
        let viewport = D3D11_VIEWPORT {
            TopLeftX: area.x as f32,
            TopLeftY: area.y as f32,
            Width: area.w as f32,
            Height: area.h as f32,
            MinDepth: 0.0,
            MaxDepth: 1.0,
        };
        let c = &g.context;
        unsafe {
            c.UpdateSubresource(&self.params, 0, None, (&params as *const Params).cast(), 0, 0);
            c.IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
            c.VSSetShader(&self.cover, None);
            c.PSSetShader(&self.passes[d.pass as usize], None);
            c.PSSetConstantBuffers(0, Some(&[Some(self.params.clone())]));
            c.PSSetShaderResources(0, Some(&[source, pointer]));
            c.OMSetRenderTargets(Some(&[target]), None);
            c.RSSetViewports(Some(&[viewport]));
            c.Draw(3, 0);
            // Unbind, so the next copy or draw may use these textures the other way.
            c.OMSetRenderTargets(None, None);
            c.PSSetShaderResources(0, Some(&[None, None]));
        }
        Ok(())
    }
}
