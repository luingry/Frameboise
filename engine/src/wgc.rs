//! Windows.Graphics.Capture, for monitors that cannot be duplicated, as happens on some
//! laptops with two graphics chips. The system draws the pointer into the picture.

use crate::args::Rect;
use crate::capture::{Desktop, Moment, Placement, Source, Update};
use crate::clock;
use crate::gpu::{Gpu, Monitor};
use crate::ipc::{self, EngineError, OsContext, Result};
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::{Arc, Condvar, Mutex, PoisonError};
use std::time::Duration;
use windows::core::{factory, Interface};
use windows::Foundation::TypedEventHandler;
use windows::Graphics::Capture::*;
use windows::Graphics::DirectX::Direct3D11::IDirect3DDevice;
use windows::Graphics::DirectX::DirectXPixelFormat;
use windows::Graphics::SizeInt32;
use windows::Win32::Graphics::Direct3D11::ID3D11Texture2D;
use windows::Win32::Graphics::Dxgi::Common::DXGI_MODE_ROTATION_IDENTITY;
use windows::Win32::Graphics::Dxgi::IDXGIDevice;
use windows::Win32::System::WinRT::Direct3D11::{CreateDirect3D11DeviceFromDXGIDevice, IDirect3DDxgiInterfaceAccess};
use windows::Win32::System::WinRT::Graphics::Capture::IGraphicsCaptureItemInterop;

const FAIL: &str = "capture_failed";
const FORMAT: DirectXPixelFormat = DirectXPixelFormat::B8G8R8A8UIntNormalized;

pub struct Wgc {
    gpu: Gpu,
    device: IDirect3DDevice,
    pool: Direct3D11CaptureFramePool,
    session: GraphicsCaptureSession,
    region: Rect,
    original: (i32, i32),
    size: SizeInt32,
    arrived: Arc<(Mutex<bool>, Condvar)>,
    closed: Arc<AtomicBool>,
}

impl Wgc {
    pub fn open(gpu: &Gpu, monitor: &Monitor, region: Rect, cursor: bool) -> Result<Wgc> {
        let doing = "starting Windows.Graphics.Capture";
        if !GraphicsCaptureSession::IsSupported().unwrap_or(false) {
            return Err(EngineError::new(FAIL, "Windows.Graphics.Capture is not available"));
        }
        let interop = factory::<GraphicsCaptureItem, IGraphicsCaptureItemInterop>().ctx(FAIL, doing)?;
        let item: GraphicsCaptureItem = unsafe { interop.CreateForMonitor(monitor.handle) }.ctx(FAIL, doing)?;
        let dxgi: IDXGIDevice = gpu.device.cast().ctx(FAIL, doing)?;
        let device: IDirect3DDevice =
            unsafe { CreateDirect3D11DeviceFromDXGIDevice(&dxgi) }.and_then(|d| d.cast()).ctx(FAIL, doing)?;
        let size = item.Size().ctx(FAIL, doing)?;
        let pool = Direct3D11CaptureFramePool::CreateFreeThreaded(&device, FORMAT, 2, size).ctx(FAIL, doing)?;
        let session = pool.CreateCaptureSession(&item).ctx(FAIL, doing)?;
        // Both options are newer than the API itself; older systems record the pointer
        // and show a border.
        let _ = session.SetIsCursorCaptureEnabled(cursor);
        let _ = session.SetIsBorderRequired(false);

        let arrived = Arc::new((Mutex::new(false), Condvar::new()));
        let signal = arrived.clone();
        pool.FrameArrived(&TypedEventHandler::new(move |_, _| {
            *signal.0.lock().unwrap_or_else(PoisonError::into_inner) = true;
            signal.1.notify_one();
            Ok(())
        }))
        .ctx(FAIL, doing)?;
        let closed = Arc::new(AtomicBool::new(false));
        let flag = closed.clone();
        item.Closed(&TypedEventHandler::new(move |_, _| {
            flag.store(true, Ordering::Relaxed);
            Ok(())
        }))
        .ctx(FAIL, doing)?;
        session.StartCapture().ctx(FAIL, doing)?;
        ipc::log(&format!("Windows.Graphics.Capture: {}x{}", size.Width, size.Height));
        let original = (monitor.rect.w, monitor.rect.h);
        Ok(Wgc { gpu: gpu.clone(), device, pool, session, region, original, size, arrived, closed })
    }
}

impl Source for Wgc {
    fn next(&mut self, desktop: &mut Desktop, timeout: Duration) -> Result<Update> {
        if let Some(e) = self.gpu.lost() {
            return Err(e);
        }
        if self.closed.load(Ordering::Relaxed) {
            return Err(EngineError::new("monitor_lost", "the monitor is gone"));
        }
        // Only the newest frame matters.
        let mut newest = None;
        while let Ok(frame) = self.pool.TryGetNextFrame() {
            newest = Some(frame);
        }
        let Some(frame) = newest else {
            let mut arrived = self.arrived.0.lock().unwrap_or_else(PoisonError::into_inner);
            if !*arrived {
                arrived = self.arrived.1.wait_timeout(arrived, timeout).unwrap_or_else(PoisonError::into_inner).0;
            }
            *arrived = false;
            return Ok(Update::Idle);
        };
        let doing = "reading a captured frame";
        let content = frame.ContentSize().ctx(FAIL, doing)?;
        if content != self.size {
            ipc::log(&format!("The screen is now {}x{}", content.Width, content.Height));
            self.size = content;
            self.pool.Recreate(&self.device, FORMAT, 2, content).ctx(FAIL, "following a mode change")?;
            // This frame still has the old size; the next one is right.
            return Ok(Update::Idle);
        }
        let access: IDirect3DDxgiInterfaceAccess = frame.Surface().and_then(|s| s.cast()).ctx(FAIL, doing)?;
        let picture: ID3D11Texture2D = unsafe { access.GetInterface() }.ctx(FAIL, doing)?;
        let now = (content.Width, content.Height);
        let placement = Placement::new(self.region, self.original, now, DXGI_MODE_ROTATION_IDENTITY);
        let dirty = desktop.update(&picture, &placement, &Rect::new(0, 0, now.0, now.1))?;
        let at = frame.SystemRelativeTime().map_or_else(|_| clock::now(), |t| t.Duration);
        let _ = frame.Close();
        Ok(Update::Frame { at: Moment::Counter(at), dirty })
    }
}

impl Drop for Wgc {
    fn drop(&mut self) {
        let _ = self.session.Close();
        let _ = self.pool.Close();
    }
}
