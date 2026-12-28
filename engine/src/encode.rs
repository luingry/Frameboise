//! H.264 and HEVC through Media Foundation. The vendor's asynchronous encoder when
//! there is one, on the D3D11 device of the capture, and Microsoft's software encoder
//! otherwise. Nothing here is specific to a vendor: options are asked for one by one
//! and an encoder that refuses one simply goes without it.

use crate::args::Codec;
use crate::gpu::Gpu;
use crate::ipc::{self, EngineError, OsContext, Result};
use std::mem::ManuallyDrop;
use windows::core::{implement, IUnknownImpl, Interface, GUID, PWSTR};
use windows::Win32::Foundation::{E_NOTIMPL, LUID};
use windows::Win32::Media::MediaFoundation::*;
use windows::Win32::System::Com::CoTaskMemFree;
use windows::Win32::System::Variant::VARIANT;

const FAIL: &str = "encoder_failed";

/// Wraps a COM pointer that is used from one thread at a time. Everything here is
/// created in the multithreaded apartment, where that is allowed.
pub struct Shared<T>(pub T);
unsafe impl<T> Send for Shared<T> {}
unsafe impl<T> Sync for Shared<T> {}

#[derive(Clone)]
pub struct Candidate {
    activate: IMFActivate,
    pub name: String,
    pub codec: Codec,
    pub hardware: bool,
}

/// Lists encoders, best first. `adapter` limits hardware ones to the GPU that owns the
/// monitor: another GPU's encoder cannot read its textures.
pub fn candidates(codec: Codec, hardware: bool, adapter: Option<LUID>) -> Vec<Candidate> {
    let output = MFT_REGISTER_TYPE_INFO {
        guidMajorType: MFMediaType_Video,
        guidSubtype: if codec == Codec::H264 { MFVideoFormat_H264 } else { MFVideoFormat_HEVC },
    };
    let flags = if hardware {
        MFT_ENUM_FLAG_HARDWARE | MFT_ENUM_FLAG_SORTANDFILTER
    } else {
        MFT_ENUM_FLAG_SYNCMFT | MFT_ENUM_FLAG_SORTANDFILTER
    };
    let mut attributes = None;
    if let (true, Some(luid)) = (hardware, adapter) {
        let bytes = [luid.LowPart.to_le_bytes(), luid.HighPart.to_le_bytes()].concat();
        unsafe {
            if MFCreateAttributes(&mut attributes, 1).is_ok() {
                if let Some(a) = &attributes {
                    let _ = a.SetBlob(&MFT_ENUM_ADAPTER_LUID, &bytes);
                }
            }
        }
    }
    let (mut list, mut count) = (std::ptr::null_mut(), 0u32);
    let found = unsafe {
        MFTEnum2(MFT_CATEGORY_VIDEO_ENCODER, flags, None, Some(&output), attributes.as_ref(), &mut list, &mut count)
    };
    if let Err(e) = &found {
        ipc::log(&format!("Listing the encoders for {codec:?}, hardware: {hardware}: {e}"));
    }
    if found.is_err() || list.is_null() {
        return Vec::new();
    }
    // The array and its references now belong to us: take each one out, then free it.
    let items: Vec<Option<IMFActivate>> = (0..count as usize).map(|i| unsafe { list.add(i).read() }).collect();
    unsafe { CoTaskMemFree(Some(list.cast())) };
    items
        .into_iter()
        .flatten()
        .map(|activate| Candidate { name: friendly_name(&activate), activate, codec, hardware })
        .collect()
}

fn friendly_name(activate: &IMFActivate) -> String {
    let (mut text, mut length) = (PWSTR::null(), 0);
    unsafe {
        if activate.GetAllocatedString(&MFT_FRIENDLY_NAME_Attribute, &mut text, &mut length).is_err() {
            return "Unknown encoder".into();
        }
        let name = text.to_string().unwrap_or_default();
        CoTaskMemFree(Some(text.0.cast()));
        name
    }
}

/// What the encoder reports to the thread that feeds it.
pub enum Event {
    NeedInput,
    HaveOutput,
    Drained,
    Failed(EngineError),
}

pub type Notify = Box<dyn Fn(Event) + Send + Sync>;

/// Receives the events of an asynchronous encoder on a Media Foundation thread.
#[implement(IMFAsyncCallback)]
struct Listener {
    events: IMFMediaEventGenerator,
    notify: Notify,
}

impl IMFAsyncCallback_Impl for Listener_Impl {
    fn GetParameters(&self, _: *mut u32, _: *mut u32) -> windows::core::Result<()> {
        // Means "the defaults are fine".
        Err(E_NOTIMPL.into())
    }

    fn Invoke(&self, result: windows::core::Ref<IMFAsyncResult>) -> windows::core::Result<()> {
        let event = match unsafe { self.events.EndGetEvent(result.as_ref()) } {
            Ok(event) => event,
            Err(e) => {
                if e.code() != MF_E_SHUTDOWN {
                    (self.notify)(Event::Failed(EngineError::os(FAIL, "waiting for the encoder", &e)));
                }
                return Ok(());
            }
        };
        let status = unsafe { event.GetStatus() }.unwrap_or_default();
        let kind = MF_EVENT_TYPE(unsafe { event.GetType() }.unwrap_or_default() as i32);
        if status.is_err() {
            (self.notify)(Event::Failed(EngineError::os(FAIL, "the encoder reported an error", &status.into())));
        } else if kind == METransformNeedInput {
            (self.notify)(Event::NeedInput);
        } else if kind == METransformHaveOutput {
            (self.notify)(Event::HaveOutput);
        } else if kind == METransformDrainComplete {
            (self.notify)(Event::Drained);
        }
        // Ask for the next one. This fails once the encoder is shut down, which is how
        // the chain of callbacks ends.
        let me: IMFAsyncCallback = self.to_interface();
        let _ = unsafe { self.events.BeginGetEvent(&me, None) };
        Ok(())
    }
}

pub struct Config {
    pub width: i32,
    pub height: i32,
    pub fps: u32,
    /// Constant-quality value, in the scale of `Level`.
    pub level: u32,
    /// Peak limit in bits per second. NVIDIA's encoder accepts it and then ignores it at
    /// constant quality; `governor` is what really holds it.
    pub peak: u32,
}

pub struct Packet {
    /// Annex B, as the encoder wrote it.
    pub data: Vec<u8>,
    pub pts: i64,
}

pub struct Encoder {
    pub name: String,
    pub hardware: bool,
    pub codec: Codec,
    pub asynchronous: bool,
    transform: IMFTransform,
    controls: Option<ICodecAPI>,
    activate: IMFActivate,
    own_output: bool,
    output_size: u32,
}

impl Encoder {
    pub fn open(candidate: &Candidate, manager: &IMFDXGIDeviceManager, config: &Config, notify: Notify) -> Result<Encoder> {
        let transform: IMFTransform =
            unsafe { candidate.activate.ActivateObject() }.ctx(FAIL, "opening the encoder")?;
        let attributes = unsafe { transform.GetAttributes() }.ok();
        let asynchronous =
            attributes.as_ref().is_some_and(|a| unsafe { a.GetUINT32(&MF_TRANSFORM_ASYNC) }.unwrap_or(0) != 0);
        if let Some(a) = &attributes {
            if asynchronous {
                unsafe { a.SetUINT32(&MF_TRANSFORM_ASYNC_UNLOCK, 1) }.ctx(FAIL, "unlocking the encoder")?;
            }
            if unsafe { a.GetUINT32(&MF_SA_D3D11_AWARE) }.unwrap_or(0) != 0 {
                unsafe { transform.ProcessMessage(MFT_MESSAGE_SET_D3D_MANAGER, manager.as_raw() as usize) }
                    .ctx(FAIL, "giving the encoder the graphics device")?;
            } else if candidate.hardware {
                return Err(EngineError::new(FAIL, "the encoder does not take Direct3D 11 textures"));
            }
        }
        let controls: Option<ICodecAPI> = transform.cast().ok();
        let mut encoder = Encoder {
            name: candidate.name.clone(),
            hardware: candidate.hardware,
            codec: candidate.codec,
            asynchronous,
            transform,
            controls,
            activate: candidate.activate.clone(),
            own_output: true,
            output_size: 0,
        };
        encoder.tune(config);
        encoder.set_types(config)?;

        let info = unsafe { encoder.transform.GetOutputStreamInfo(0) }.ctx(FAIL, "reading the encoder's output")?;
        let provides = (MFT_OUTPUT_STREAM_PROVIDES_SAMPLES.0 | MFT_OUTPUT_STREAM_CAN_PROVIDE_SAMPLES.0) as u32;
        encoder.own_output = info.dwFlags & provides == 0;
        encoder.output_size = info.cbSize.max((config.width * config.height * 3 / 2) as u32);

        if asynchronous {
            let events: IMFMediaEventGenerator = encoder.transform.cast().ctx(FAIL, "listening to the encoder")?;
            let listener: IMFAsyncCallback = Listener { events: events.clone(), notify }.into();
            unsafe { events.BeginGetEvent(&listener, None) }.ctx(FAIL, "listening to the encoder")?;
        }
        unsafe {
            encoder.transform.ProcessMessage(MFT_MESSAGE_NOTIFY_BEGIN_STREAMING, 0).ctx(FAIL, "starting the encoder")?;
            encoder.transform.ProcessMessage(MFT_MESSAGE_NOTIFY_START_OF_STREAM, 0).ctx(FAIL, "starting the encoder")?;
        }
        Ok(encoder)
    }

    fn set_types(&self, c: &Config) -> Result<()> {
        let make = || unsafe { MFCreateMediaType() }.ctx(FAIL, "describing the video");
        let common = |t: &IMFMediaType, subtype: &GUID| -> windows::core::Result<()> {
            unsafe {
                t.SetGUID(&MF_MT_MAJOR_TYPE, &MFMediaType_Video)?;
                t.SetGUID(&MF_MT_SUBTYPE, subtype)?;
                t.SetUINT64(&MF_MT_FRAME_SIZE, ((c.width as u64) << 32) | c.height as u64)?;
                t.SetUINT64(&MF_MT_FRAME_RATE, ((c.fps as u64) << 32) | 1)?;
                t.SetUINT64(&MF_MT_PIXEL_ASPECT_RATIO, (1 << 32) | 1)?;
                t.SetUINT32(&MF_MT_INTERLACE_MODE, MFVideoInterlace_Progressive.0 as u32)?;
                t.SetUINT32(&MF_MT_VIDEO_PRIMARIES, MFVideoPrimaries_BT709.0 as u32)?;
                t.SetUINT32(&MF_MT_TRANSFER_FUNCTION, MFVideoTransFunc_709.0 as u32)?;
                t.SetUINT32(&MF_MT_YUV_MATRIX, MFVideoTransferMatrix_BT709.0 as u32)?;
                t.SetUINT32(&MF_MT_VIDEO_NOMINAL_RANGE, MFNominalRange_16_235.0 as u32)
            }
        };
        let output = make()?;
        let (subtype, profile) = match self.codec {
            Codec::H264 => (MFVideoFormat_H264, eAVEncH264VProfile_High.0),
            Codec::Hevc => (MFVideoFormat_HEVC, eAVEncH265VProfile_Main_420_8.0),
        };
        common(&output, &subtype).ctx(FAIL, "describing the encoded video")?;
        unsafe {
            output.SetUINT32(&MF_MT_AVG_BITRATE, c.peak / 3).ctx(FAIL, "describing the encoded video")?;
            output.SetUINT32(&MF_MT_MPEG2_PROFILE, profile as u32).ctx(FAIL, "describing the encoded video")?;
            self.transform.SetOutputType(0, &output, 0).ctx(FAIL, "setting the encoder's output type")?;
        }
        let input = make()?;
        common(&input, &MFVideoFormat_NV12).ctx(FAIL, "describing the captured video")?;
        unsafe { self.transform.SetInputType(0, &input, 0) }.ctx(FAIL, "setting the encoder's input type")
    }

    /// Sets one option; encoders are free to refuse any of them.
    fn set(&self, option: &GUID, value: impl Into<VARIANT>) -> bool {
        let value = value.into();
        self.controls.as_ref().is_some_and(|c| unsafe { c.SetValue(option, &value) }.is_ok())
    }

    /// Asks for everything that makes files smaller at the same quality. Set before the
    /// media types, because some encoders fix these options then.
    fn tune(&self, c: &Config) {
        let mut refused = Vec::new();
        let mut set = |name: &'static str, option: &GUID, value: VARIANT| {
            if !self.set(option, value) {
                refused.push(name);
            }
        };
        let quality = eAVEncCommonRateControlMode_Quality.0 as u32;
        set("RateControlMode=Quality", &CODECAPI_AVEncCommonRateControlMode, quality.into());
        set("Quality", &CODECAPI_AVEncCommonQuality, c.level.into());
        set("MaxBitRate", &CODECAPI_AVEncCommonMaxBitRate, c.peak.into());
        // In bytes, one second at the peak rate. Too much makes the encoder declare a
        // level that hardware players refuse.
        set("BufferSize", &CODECAPI_AVEncCommonBufferSize, (c.peak / 8).into());
        set("QualityVsSpeed", &CODECAPI_AVEncCommonQualityVsSpeed, if self.hardware { 100u32 } else { 33 }.into());
        // The caller asks for key frames by time; this only keeps the encoder's own,
        // counted in frames, from adding more.
        set("GOPSize", &CODECAPI_AVEncMPVGOPSize, (c.fps * 5).into());
        set("BPictureCount", &CODECAPI_AVEncMPVDefaultBPictureCount, 2u32.into());
        set("MaxNumRefFrame", &CODECAPI_AVEncVideoMaxNumRefFrame, 4u32.into());
        set("LowLatency", &CODECAPI_AVLowLatencyMode, false.into());
        if self.codec == Codec::H264 {
            set("CABAC", &CODECAPI_AVEncH264CABACEnable, true.into());
        }
        if !self.hardware {
            set("NumWorkerThreads", &CODECAPI_AVEncNumWorkerThreads, 2u32.into());
        }
        if !refused.is_empty() {
            ipc::log(&format!("{} goes without: {}", self.name, refused.join(", ")));
        }
    }

    /// Changes the constant-quality value of the frames still to come.
    pub fn set_level(&self, level: u32) -> bool {
        self.set(&CODECAPI_AVEncCommonQuality, level)
    }

    pub fn force_key_frame(&self) {
        self.set(&CODECAPI_AVEncVideoForceKeyFrame, 1u32);
    }

    pub fn input(&self, sample: &IMFSample) -> Result<()> {
        unsafe { self.transform.ProcessInput(0, sample, 0) }.ctx(FAIL, "encoding a frame")
    }

    /// Takes the next encoded frame. `None` when there is none ready.
    pub fn output(&self) -> Result<Option<Packet>> {
        // A second round only happens when the encoder announces a format change.
        for _ in 0..3 {
            let own = if self.own_output {
                let sample = unsafe { MFCreateSample() }.ctx(FAIL, "creating a sample")?;
                let buffer = unsafe { MFCreateMemoryBuffer(self.output_size) }.ctx(FAIL, "creating a buffer")?;
                unsafe { sample.AddBuffer(&buffer) }.ctx(FAIL, "creating a sample")?;
                Some(sample)
            } else {
                None
            };
            let mut output = [MFT_OUTPUT_DATA_BUFFER { pSample: ManuallyDrop::new(own), ..Default::default() }];
            let mut status = 0;
            let result = unsafe { self.transform.ProcessOutput(0, &mut output, &mut status) };
            // Both members are ours to release, whatever the result.
            let [buffer] = output;
            let sample = ManuallyDrop::into_inner(buffer.pSample);
            drop(ManuallyDrop::into_inner(buffer.pEvents));
            match result {
                Ok(()) => return sample.map(|s| packet(&s)).transpose(),
                Err(e) if e.code() == MF_E_TRANSFORM_NEED_MORE_INPUT => return Ok(None),
                Err(e) if e.code() == MF_E_TRANSFORM_STREAM_CHANGE => {
                    let next = unsafe { self.transform.GetOutputAvailableType(0, 0) }.ctx(FAIL, "changing the output type")?;
                    unsafe { self.transform.SetOutputType(0, &next, 0) }.ctx(FAIL, "changing the output type")?;
                }
                Err(e) => return Err(EngineError::os(FAIL, "reading an encoded frame", &e)),
            }
        }
        Ok(None)
    }

    pub fn drain(&self) -> Result<()> {
        unsafe {
            self.transform.ProcessMessage(MFT_MESSAGE_NOTIFY_END_OF_STREAM, 0).ctx(FAIL, "finishing the video")?;
            self.transform.ProcessMessage(MFT_MESSAGE_COMMAND_DRAIN, 0).ctx(FAIL, "finishing the video")
        }
    }

    /// Parameter sets, when the encoder publishes them outside the stream.
    pub fn header(&self) -> Vec<u8> {
        unsafe {
            let Ok(t) = self.transform.GetOutputCurrentType(0) else { return Vec::new() };
            let Ok(size) = t.GetBlobSize(&MF_MT_MPEG_SEQUENCE_HEADER) else { return Vec::new() };
            let mut data = vec![0; size as usize];
            match t.GetBlob(&MF_MT_MPEG_SEQUENCE_HEADER, &mut data, None) {
                Ok(()) => data,
                Err(_) => Vec::new(),
            }
        }
    }
}

impl Drop for Encoder {
    fn drop(&mut self) {
        // Breaks the reference cycle between the encoder and the listener.
        unsafe {
            if let Ok(s) = self.transform.cast::<IMFShutdown>() {
                let _ = s.Shutdown();
            }
            let _ = self.activate.ShutdownObject();
        }
    }
}

fn packet(sample: &IMFSample) -> Result<Packet> {
    unsafe {
        let pts = sample.GetSampleTime().ctx(FAIL, "reading a timestamp")?;
        let buffer = sample.ConvertToContiguousBuffer().ctx(FAIL, "reading an encoded frame")?;
        Ok(Packet { data: read_buffer(&buffer)?, pts })
    }
}

pub fn read_buffer(buffer: &IMFMediaBuffer) -> Result<Vec<u8>> {
    let (mut data, mut length) = (std::ptr::null_mut(), 0u32);
    unsafe {
        buffer.Lock(&mut data, None, Some(&mut length)).ctx(FAIL, "reading an encoded frame")?;
        // Valid for `length` bytes until Unlock.
        let copy = std::slice::from_raw_parts(data, length as usize).to_vec();
        let _ = buffer.Unlock();
        Ok(copy)
    }
}

/// The object that lets Media Foundation share our D3D11 device.
pub fn device_manager(gpu: &Gpu) -> Result<IMFDXGIDeviceManager> {
    let (mut token, mut manager) = (0, None);
    unsafe {
        MFCreateDXGIDeviceManager(&mut token, &mut manager).ctx(FAIL, "creating the device manager")?;
        let manager = manager.ok_or_else(|| EngineError::new(FAIL, "no device manager"))?;
        manager.ResetDevice(&gpu.device, token).ctx(FAIL, "sharing the graphics device")?;
        Ok(manager)
    }
}

pub fn describe_options() {
    let gpu = Gpu::new(None).expect("gpu");
    let manager = device_manager(&gpu).expect("manager");
    let options: &[(&str, GUID, Vec<u64>)] = &[
        ("RateControlMode", CODECAPI_AVEncCommonRateControlMode, vec![0, 1, 2, 3, 4, 5, 6]),
        ("Quality", CODECAPI_AVEncCommonQuality, vec![70]),
        ("QualityVsSpeed", CODECAPI_AVEncCommonQualityVsSpeed, vec![0, 33, 50, 100]),
        ("MeanBitRate", CODECAPI_AVEncCommonMeanBitRate, vec![8_000_000]),
        ("MaxBitRate", CODECAPI_AVEncCommonMaxBitRate, vec![60_000_000]),
        ("BufferSize", CODECAPI_AVEncCommonBufferSize, vec![60_000_000]),
        ("EncodeQP", CODECAPI_AVEncVideoEncodeQP, vec![24, 24 | 24 << 16 | 26 << 32]),
        ("EncodeFrameTypeQP", CODECAPI_AVEncVideoEncodeFrameTypeQP, vec![22 | 24 << 16 | 26 << 32]),
        ("MinQP", CODECAPI_AVEncVideoMinQP, vec![15]),
        ("MaxQP", CODECAPI_AVEncVideoMaxQP, vec![40]),
        ("GOPSize", CODECAPI_AVEncMPVGOPSize, vec![300]),
        ("GOPSizeMax", CODECAPI_AVEncMPVGOPSizeMax, vec![300]),
        ("MaxKeyframeDistance", CODECAPI_AVEncVideoMaxKeyframeDistance, vec![300]),
        ("GOPOpen", CODECAPI_AVEncMPVGOPOpen, vec![0]),
        ("BPictureCount", CODECAPI_AVEncMPVDefaultBPictureCount, vec![2, 1, 3, 4]),
        ("MaxNumRefFrame", CODECAPI_AVEncVideoMaxNumRefFrame, vec![4]),
        ("TemporalLayerCount", CODECAPI_AVEncVideoTemporalLayerCount, vec![1]),
        ("AdaptiveMode", CODECAPI_AVEncAdaptiveMode, vec![0]),
        ("CABAC", CODECAPI_AVEncH264CABACEnable, vec![1]),
        ("SceneDetection", CODECAPI_AVEncMPVSceneDetection, vec![1]),
        ("ContentType", CODECAPI_AVEncVideoContentType, vec![0]),
        ("LowLatency", CODECAPI_AVLowLatencyMode, vec![0]),
        ("CommonLowLatency", CODECAPI_AVEncCommonLowLatency, vec![0]),
        ("RealTime", CODECAPI_AVEncCommonRealTime, vec![0]),
        ("ForceKeyFrame", CODECAPI_AVEncVideoForceKeyFrame, vec![1]),
        ("MultipassMode", CODECAPI_AVEncCommonMultipassMode, vec![1, 2, 3]),
        ("LookAhead?RateControlParams", CODECAPI_AVEncVideoRateControlParams, vec![]),
        ("ROIEnabled", CODECAPI_AVEncVideoROIEnabled, vec![1]),
        ("DirtyRectEnabled", CODECAPI_AVEncVideoDirtyRectEnabled, vec![1]),
        ("LTRBufferControl", CODECAPI_AVEncVideoLTRBufferControl, vec![]),
        ("SupportedControls", CODECAPI_AVEncVideoSupportedControls, vec![]),
        ("GradualIntraRefresh", CODECAPI_AVEncVideoGradualIntraRefresh, vec![]),
        ("AllowFrameDrops", CODECAPI_AVEncCommonAllowFrameDrops, vec![0]),
        ("NumWorkerThreads", CODECAPI_AVEncNumWorkerThreads, vec![2]),
        ("LowPower", CODECAPI_AVEncLowPowerEncoder, vec![0]),
        ("OutputColorPrimaries", CODECAPI_AVEncVideoOutputColorPrimaries, vec![2]),
    ];
    for codec in [Codec::H264, Codec::Hevc] {
        for hardware in [true, false] {
            for c in candidates(codec, hardware, None) {
                println!("== {} {codec:?} hardware={hardware}", c.name);
                let config = Config { width: 1920, height: 1080, fps: 60, level: 70, peak: 60_000_000 };
                let e = match Encoder::open(&c, &manager, &config, Box::new(|_| {})) {
                    Ok(e) => e,
                    Err(e) => {
                        println!("   {}", e.message);
                        continue;
                    }
                };
                let Some(api) = &e.controls else { continue };
                for (name, id, values) in options {
                    unsafe {
                        let supported = api.IsSupported(id).is_ok();
                        let modifiable = api.IsModifiable(id).0;
                        let (mut lo, mut hi, mut step) = Default::default();
                        let range = api.GetParameterRange(id, &mut lo, &mut hi, &mut step).is_ok();
                        let default = api.GetDefaultValue(id);
                        let current = api.GetValue(id);
                        print!("   {name}: supported={supported} modifiable={modifiable}");
                        if range {
                            print!(" range={lo:?}..{hi:?}/{step:?}");
                        }
                        if let Ok(d) = default {
                            print!(" default={d:?}");
                        }
                        if let Ok(v) = current {
                            print!(" now={v:?}");
                        }
                        for v in values {
                            for value in [VARIANT::from(*v as u32), VARIANT::from(*v), VARIANT::from(*v != 0)] {
                                let r = api.SetValue(id, &value);
                                print!(" set({value:?})={:X}", r.map_err(|e| e.code().0).err().unwrap_or(0));
                            }
                        }
                        println!();
                    }
                }
            }
        }
    }
}
