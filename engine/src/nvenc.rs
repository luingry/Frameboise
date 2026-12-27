//! H.264 and HEVC through NVIDIA's own interface, `nvEncodeAPI64.dll`, which comes with
//! the driver. Media Foundation refuses what makes files small on the same chip: frames
//! predicted from both sides, and more care for what stays on the screen for longer.
//!
//! Only the documented interface is used, declared here after NVIDIA's MIT-licensed
//! `nvEncodeAPI.h` 13.0. Older drivers and other cards go through `encode.rs`.

use crate::args::Codec;
use crate::encode::Packet;
use crate::gpu::Gpu;
use crate::ipc::{EngineError, Result};
use std::collections::VecDeque;
use std::ffi::{c_char, c_void, CStr};
use std::ptr::null_mut;
use windows::core::{s, w, Interface, GUID};
use windows::Win32::Graphics::Direct3D11::ID3D11Texture2D;
use windows::Win32::System::LibraryLoader::{GetProcAddress, LoadLibraryExW, LOAD_LIBRARY_SEARCH_SYSTEM32};

const FAIL: &str = "encoder_failed";

type Handle = *mut c_void;
type Status = u32;

const SUCCESS: Status = 0;
const NEED_MORE_INPUT: Status = 17;

const API: u32 = 13;

/// Version tag of a structure; `NEWER` marks those whose header says so.
const fn version(n: u32) -> u32 {
    API | n << 16 | 7 << 28
}
const NEWER: u32 = 1 << 31;

const CODEC_H264: GUID = GUID::from_u128(0x6bc82762_4e63_4ca4_aa85_1e50f321f6bf);
const CODEC_HEVC: GUID = GUID::from_u128(0x790cdc88_4522_4d7b_9425_bda9975f7603);
const PROFILE_HIGH: GUID = GUID::from_u128(0xe7cbc309_4f7a_4b89_af2a_d537c92be310);
const PROFILE_MAIN: GUID = GUID::from_u128(0xb514c39a_b55b_40fa_878f_f1253b4dfdec);
/// The slowest and best of the chip's presets, still several times faster than needed.
const PRESET_P7: GUID = GUID::from_u128(0x84848c12_6f71_4c13_931b_53e283f57974);

const TUNING_HIGH_QUALITY: u32 = 1;
const FORMAT_NV12: u32 = 1;
const FLAG_FORCE_IDR: u32 = 2;
const FLAG_HEADERS: u32 = 4;
const FLAG_END: u32 = 8;
const MAP_DELTA: u32 = 2;
const REFERENCE_MIDDLE: u32 = 2;

const CAPS_MAX_B: u32 = 0;
const CAPS_WIDTH_MAX: u32 = 16;
const CAPS_HEIGHT_MAX: u32 = 17;
const CAPS_TEMPORAL_AQ: u32 = 38;
const CAPS_B_REFERENCE: u32 = 43;

/// `NV_ENC_RC_PARAMS`.
#[repr(C)]
#[derive(Clone, Copy)]
struct RateControl {
    version: u32,
    mode: u32,
    /// For P, B and I frames.
    qp: [u32; 3],
    /// Average, peak, buffer size and initial delay.
    rates: [u32; 4],
    flags: u32,
    min_qp: [u32; 3],
    max_qp: [u32; 3],
    initial_qp: [u32; 3],
    layer_mask: u32,
    layer_qp: [u8; 8],
    target: [u8; 2],
    lookahead: u16,
    offsets: [i8; 4],
    map_mode: u32,
    multi_pass: u32,
    alpha_ratio: u32,
    chroma_offsets: [i8; 4],
    lookahead_level: u32,
    views: [u32; 3],
}

const RC_LOOKAHEAD: u32 = 1 << 5;
const RC_AQ: u32 = 1 << 3;
const RC_TEMPORAL_AQ: u32 = 1 << 8;

/// `NV_ENC_CONFIG`. The codec's part is a union, addressed by 32-bit words.
#[repr(C)]
#[derive(Clone, Copy)]
struct Settings {
    version: u32,
    profile: GUID,
    gop: u32,
    /// 1 without B-frames, 4 with three in a row.
    interval: i32,
    monochrome: u32,
    field_mode: u32,
    precision: u32,
    rate: RateControl,
    codec: [u32; 448],
    reserved: [u32; 278],
    reserved2: [Handle; 64],
}

/// Words of `Settings::codec` for one codec.
struct Words {
    idr_period: usize,
    vui: usize,
    chroma: Option<usize>,
    b_reference: usize,
}
const H264: Words = Words { idr_period: 2, vui: 18, chroma: Some(48), b_reference: 50 };
const HEVC: Words = Words { idr_period: 5, vui: 16, chroma: None, b_reference: 45 };

/// `NV_ENC_PRESET_CONFIG`.
#[repr(C)]
struct Preset {
    version: u32,
    reserved: u32,
    settings: Settings,
    reserved1: [u32; 256],
    reserved2: [Handle; 64],
}

/// `NV_ENC_INITIALIZE_PARAMS`.
#[repr(C)]
struct Initialize {
    version: u32,
    codec: GUID,
    preset: GUID,
    size: [u32; 2],
    aspect: [u32; 2],
    rate: [u32; 2],
    asynchronous: u32,
    /// The encoder chooses the types of the frames.
    decides: u32,
    flags: u32,
    private_size: u32,
    reserved: u32,
    private: Handle,
    settings: *mut Settings,
    largest: [u32; 2],
    hints: [u32; 8],
    tuning: u32,
    format: u32,
    states: u32,
    stats: u32,
    reserved1: [u32; 284],
    reserved2: [Handle; 64],
}

/// `NV_ENC_OPEN_ENCODE_SESSION_EX_PARAMS`.
#[repr(C)]
struct Open {
    version: u32,
    kind: u32,
    device: Handle,
    reserved: Handle,
    api: u32,
    reserved1: [u32; 253],
    reserved2: [Handle; 64],
}

/// `NV_ENC_CAPS_PARAM`.
#[repr(C)]
struct Caps {
    version: u32,
    query: u32,
    reserved: [u32; 62],
}

/// `NV_ENC_CREATE_BITSTREAM_BUFFER`.
#[repr(C)]
struct Bitstream {
    version: u32,
    unused: [u32; 3],
    buffer: Handle,
    pointer: Handle,
    reserved1: [u32; 58],
    reserved2: [Handle; 64],
}

/// `NV_ENC_REGISTER_RESOURCE`.
#[repr(C)]
struct Register {
    version: u32,
    kind: u32,
    size: [u32; 2],
    pitch: u32,
    subresource: u32,
    resource: Handle,
    registered: Handle,
    format: u32,
    usage: u32,
    fence: Handle,
    chroma: [u32; 4],
    reserved1: [u32; 244],
    reserved2: [Handle; 61],
}

/// `NV_ENC_MAP_INPUT_RESOURCE`.
#[repr(C)]
struct MapInput {
    version: u32,
    subresource: u32,
    resource: Handle,
    registered: Handle,
    mapped: Handle,
    format: u32,
    reserved1: [u32; 251],
    reserved2: [Handle; 63],
}

/// `NV_ENC_PIC_PARAMS`.
#[repr(C)]
struct Picture {
    version: u32,
    size: [u32; 2],
    pitch: u32,
    flags: u32,
    index: u32,
    time: u64,
    duration: u64,
    input: Handle,
    output: Handle,
    event: Handle,
    format: u32,
    structure: u32,
    kind: u32,
    codec: [u64; 193],
    hint_counts: [u32; 8],
    hints: Handle,
    reserved2: [u32; 7],
    reserved5: [Handle; 2],
    map: *const i8,
    map_size: u32,
    bits: u32,
    distances: [u16; 2],
    reserved4: u32,
    alpha: Handle,
    block_hints: Handle,
    block_hint_count: u32,
    state: u32,
    recon: Handle,
    reserved3: [u32; 284],
    reserved6: [Handle; 57],
}

/// `NV_ENC_LOCK_BITSTREAM`.
#[repr(C)]
struct Lock {
    version: u32,
    /// Bit 0: do not wait.
    flags: u32,
    buffer: Handle,
    slices: *mut u32,
    index: u32,
    status: u32,
    slice_count: u32,
    size: u32,
    time: u64,
    duration: u64,
    data: *const u8,
    kind: u32,
    structure: u32,
    average_qp: u32,
    numbers: [u32; 11],
    stats: Handle,
    display_index: u32,
    reserved1: [u32; 219],
    reserved2: [Handle; 63],
    reserved3: [u32; 8],
}

// What the C compiler makes of the header. A wrong size would be refused by the driver at
// best, and write past the end at worst.
const _: () = {
    assert!(size_of::<RateControl>() == 128);
    assert!(size_of::<Settings>() == 3584);
    assert!(size_of::<Preset>() == 5128);
    assert!(size_of::<Initialize>() == 1800);
    assert!(size_of::<Open>() == 1552);
    assert!(size_of::<Caps>() == 256);
    assert!(size_of::<Bitstream>() == 776);
    assert!(size_of::<Register>() == 1536);
    assert!(size_of::<MapInput>() == 1544);
    assert!(size_of::<Picture>() == 3360);
    assert!(size_of::<Lock>() == 1544);
    assert!(size_of::<Functions>() == 2552);
};

/// `NV_ENCODE_API_FUNCTION_LIST`: addresses in a fixed order.
#[repr(C)]
struct Functions {
    version: u32,
    reserved: u32,
    list: [Handle; 318],
}

/// Reads one function out of the list. The type has to match the header.
macro_rules! function {
    ($api:expr, $index:literal, $($argument:ty),*) => {
        // SAFETY: the driver filled the list in, and `Api::load` checked that every entry
        // used here is present; the signatures are those of the header.
        std::mem::transmute::<Handle, unsafe extern "system" fn($($argument),*) -> Status>($api.list[$index])
    };
}

struct Api(Functions);

/// The entries used below.
const USED: [usize; 14] = [7, 11, 14, 15, 16, 17, 18, 25, 26, 27, 29, 30, 31, 39];

impl Api {
    fn load() -> Result<Api> {
        let missing = |what: &str| EngineError::new(FAIL, format!("NVIDIA's encoder interface: {what}"));
        unsafe {
            // From the system folder only. It stays loaded: the driver keeps threads in it.
            let library = LoadLibraryExW(w!("nvEncodeAPI64.dll"), None, LOAD_LIBRARY_SEARCH_SYSTEM32)
                .map_err(|_| missing("not installed"))?;
            let newest = GetProcAddress(library, s!("NvEncodeAPIGetMaxSupportedVersion")).ok_or_else(|| missing("incomplete"))?;
            let create = GetProcAddress(library, s!("NvEncodeAPICreateInstance")).ok_or_else(|| missing("incomplete"))?;
            let newest: unsafe extern "system" fn(*mut u32) -> Status = std::mem::transmute(newest);
            let create: unsafe extern "system" fn(*mut Functions) -> Status = std::mem::transmute(create);
            let mut supported = 0;
            // Major version in the high bits, minor in the low four.
            if newest(&mut supported) != SUCCESS || supported >> 4 < API {
                return Err(missing("the driver is too old"));
            }
            let mut functions = Functions { version: version(2), reserved: 0, list: [null_mut(); 318] };
            if create(&mut functions) != SUCCESS || USED.iter().any(|&i| functions.list[i].is_null()) {
                return Err(missing("the driver refused it"));
            }
            Ok(Api(functions))
        }
    }
}

fn zeroed<T>() -> Box<T> {
    // SAFETY: only used for the structures above: integers and raw pointers, for which
    // zero is valid and what the header asks for in everything unset.
    unsafe { Box::new(std::mem::zeroed()) }
}

pub struct Options {
    pub codec: Codec,
    pub width: i32,
    pub height: i32,
    pub fps: u32,
    /// Constant quality, as the QP of the frames that others are predicted from.
    pub qp: u32,
}

/// A texture that waits for its turn or is being encoded.
struct Slot {
    registered: Handle,
    mapped: Handle,
    bitstream: Handle,
    /// The driver may read it until the frame is done.
    map: Vec<i8>,
}

pub struct Encoder {
    api: Api,
    session: Handle,
    options: Options,
    slots: Vec<Slot>,
    /// Frames the encoder holds back because a later one has to come first.
    held: VecDeque<usize>,
    /// Frames whose output can be asked for, in the order it comes in, and whether the
    /// last of a group. The buffers are filled in the order of decoding but the textures
    /// went in in the order of showing, so a group is only free once it is out as a whole.
    ready: VecDeque<(usize, bool)>,
    /// Slots of the group that is coming out.
    done: Vec<usize>,
    ending: bool,
    index: u32,
}

// SAFETY: the session may be used from any thread, one at a time, and `Encoder` has one
// owner; the Direct3D device under it is set to multithread protection.
unsafe impl Send for Encoder {}

/// Outputs that may be left on the chip while more frames are waiting to go in.
const DEPTH: usize = 3;

/// Frames between two that are predicted only from the past. Seven were no smaller at the
/// same quality.
const B_FRAMES: i32 = 3;

/// How much worse they are. They cost the least where they lose the most, and errors in
/// them end with them, but at more than this, fast effects flickered between sharp and soft.
const B_OFFSET: u32 = 4;

/// How much better key frames are: everything after them starts from their picture.
const KEY_OFFSET: u32 = 3;

/// Textures for the largest number of frames in here at once (a group held back, `DEPTH`
/// outputs left on the chip and the group that made it too many), and two to fill.
pub const SLOTS: usize = 3 + DEPTH + 4 + 2;

impl Encoder {
    pub fn open(gpu: &Gpu, textures: &[ID3D11Texture2D], options: Options) -> Result<Encoder> {
        let api = Api::load()?;
        let mut open = zeroed::<Open>();
        open.version = version(1);
        open.device = gpu.device.as_raw();
        open.api = API;
        let mut session = null_mut();
        let status = unsafe { function!(api.0, 29, *mut Open, *mut Handle)(&mut *open, &mut session) };
        // From here on, dropping it closes the session, as the header asks for even when
        // opening it failed.
        let mut encoder = Encoder {
            api,
            session,
            options,
            slots: Vec::new(),
            held: VecDeque::new(),
            ready: VecDeque::new(),
            done: Vec::new(),
            ending: false,
            index: 0,
        };
        encoder.check(status, "opening")?;
        encoder.initialize()?;
        for texture in textures {
            encoder.add(texture)?;
        }
        Ok(encoder)
    }

    fn check(&self, status: Status, doing: &str) -> Result<()> {
        if status == SUCCESS {
            return Ok(());
        }
        let mut detail = String::new();
        if !self.session.is_null() && !self.api.0.list[37].is_null() {
            // SAFETY: entry 37 returns a string that lives as long as the session.
            unsafe {
                let last: unsafe extern "system" fn(Handle) -> *const c_char = std::mem::transmute(self.api.0.list[37]);
                let text = last(self.session);
                if !text.is_null() {
                    detail = CStr::from_ptr(text).to_string_lossy().into_owned();
                }
            }
        }
        Err(EngineError::new(FAIL, format!("NVIDIA's encoder, {doing}: status {status} {detail}")))
    }

    fn codec(&self) -> GUID {
        if self.options.codec == Codec::H264 {
            CODEC_H264
        } else {
            CODEC_HEVC
        }
    }

    fn caps(&self, query: u32) -> i32 {
        let mut caps = zeroed::<Caps>();
        (caps.version, caps.query) = (version(1), query);
        let mut value = 0;
        let status = unsafe { function!(self.api.0, 7, Handle, GUID, *mut Caps, *mut i32)(self.session, self.codec(), &mut *caps, &mut value) };
        if status == SUCCESS {
            value
        } else {
            0
        }
    }

    fn initialize(&mut self) -> Result<()> {
        let o = &self.options;
        if o.width > self.caps(CAPS_WIDTH_MAX) || o.height > self.caps(CAPS_HEIGHT_MAX) {
            return Err(EngineError::new(FAIL, "the area is too large for NVIDIA's encoder"));
        }
        let mut preset = zeroed::<Preset>();
        preset.version = version(5) | NEWER;
        preset.settings.version = version(9) | NEWER;
        let status = unsafe {
            function!(self.api.0, 39, Handle, GUID, GUID, u32, *mut Preset)(self.session, self.codec(), PRESET_P7, TUNING_HIGH_QUALITY, &mut *preset)
        };
        self.check(status, "reading its preset")?;

        let mut c = Box::new(preset.settings);
        let (words, profile) = if o.codec == Codec::H264 { (H264, PROFILE_HIGH) } else { (HEVC, PROFILE_MAIN) };
        c.version = version(9) | NEWER;
        c.profile = profile;
        // Key frames come when the caller asks: a still screen makes one frame a second.
        c.gop = u32::MAX;
        c.codec[words.idr_period] = u32::MAX;
        let b = self.caps(CAPS_MAX_B).min(B_FRAMES);
        c.interval = b + 1;
        c.codec[words.b_reference] = if b > 1 && self.caps(CAPS_B_REFERENCE) & REFERENCE_MIDDLE as i32 != 0 { REFERENCE_MIDDLE } else { 0 };
        // BT.709 in the 16 to 235 range, as `convert.rs` writes it.
        let vui = words.vui;
        for (at, value) in [(2, 1), (3, 5), (4, 0), (5, 1), (6, 1), (7, 1), (8, 1)] {
            c.codec[vui + at] = value;
        }
        if let Some(chroma) = words.chroma {
            c.codec[chroma] = 1;
        }
        let r = &mut c.rate;
        r.mode = 0; // constant quality, moved by the map
        r.qp = [o.qp, (o.qp + B_OFFSET).min(51), o.qp.saturating_sub(KEY_OFFSET)];
        r.map_mode = MAP_DELTA;
        r.multi_pass = 0;
        r.flags &= !(RC_AQ | RC_LOOKAHEAD | RC_TEMPORAL_AQ);
        r.lookahead = 0;
        // What stands still gets more quality: it can be examined, and the frames after it
        // get it for free. Its counterpart within a frame only made files larger.
        if self.caps(CAPS_TEMPORAL_AQ) != 0 {
            r.flags |= RC_TEMPORAL_AQ;
        }

        let mut i = zeroed::<Initialize>();
        i.version = version(7) | NEWER;
        i.codec = self.codec();
        i.preset = PRESET_P7;
        i.size = [o.width as u32, o.height as u32];
        i.aspect = i.size;
        i.rate = [o.fps, 1];
        i.decides = 1;
        i.tuning = TUNING_HIGH_QUALITY;
        i.settings = &mut *c;
        i.largest = i.size;
        let status = unsafe { function!(self.api.0, 11, Handle, *mut Initialize)(self.session, &mut *i) };
        self.check(status, "starting")
    }

    fn add(&mut self, texture: &ID3D11Texture2D) -> Result<()> {
        let mut slot = Slot { registered: null_mut(), mapped: null_mut(), bitstream: null_mut(), map: Vec::new() };
        let mut r = zeroed::<Register>();
        r.version = version(5);
        r.size = [self.options.width as u32, self.options.height as u32];
        r.resource = texture.as_raw();
        r.format = FORMAT_NV12;
        let status = unsafe { function!(self.api.0, 30, Handle, *mut Register)(self.session, &mut *r) };
        self.check(status, "taking a texture")?;
        slot.registered = r.registered;
        let mut b = zeroed::<Bitstream>();
        b.version = version(1);
        let status = unsafe { function!(self.api.0, 14, Handle, *mut Bitstream)(self.session, &mut *b) };
        slot.bitstream = b.buffer;
        self.slots.push(slot);
        self.check(status, "creating a buffer")
    }

    /// Blocks in the quality map.
    fn blocks(&self) -> usize {
        let side = if self.options.codec == Codec::H264 { 16 } else { 32 };
        let up = |v: i32| (v + side - 1) / side;
        (up(self.options.width) * up(self.options.height)) as usize
    }

    /// Encodes the texture of `slot`, which is ours until `output` returns it. `shift` moves
    /// its QP, without the restart that new settings may cost.
    pub fn input(&mut self, slot: usize, time: i64, key: bool, shift: i8) -> Result<()> {
        let mut m = zeroed::<MapInput>();
        m.version = version(4);
        m.registered = self.slots[slot].registered;
        let status = unsafe { function!(self.api.0, 25, Handle, *mut MapInput)(self.session, &mut *m) };
        self.check(status, "opening a texture")?;
        self.slots[slot].mapped = m.mapped;
        self.slots[slot].map = vec![shift; self.blocks()];

        let mut p = zeroed::<Picture>();
        p.version = version(7) | NEWER;
        p.size = [self.options.width as u32, self.options.height as u32];
        p.pitch = p.size[0];
        p.flags = if key { FLAG_FORCE_IDR | FLAG_HEADERS } else { 0 };
        p.index = self.index;
        p.time = time as u64;
        p.input = m.mapped;
        p.output = self.slots[slot].bitstream;
        p.format = m.format;
        p.structure = 1;
        p.map = self.slots[slot].map.as_ptr();
        p.map_size = self.slots[slot].map.len() as u32;
        self.index = self.index.wrapping_add(1);
        self.held.push_back(slot);
        self.send(&mut p)
    }

    fn send(&mut self, p: &mut Picture) -> Result<()> {
        match unsafe { function!(self.api.0, 16, Handle, *mut Picture)(self.session, p) } {
            // The buffers of all frames so far get filled, in the order of decoding.
            SUCCESS => self.promise(),
            NEED_MORE_INPUT => {}
            status => return self.check(status, "encoding a frame"),
        }
        Ok(())
    }

    fn promise(&mut self) {
        let last = self.held.len();
        self.ready.extend(self.held.drain(..).enumerate().map(|(i, slot)| (slot, i + 1 == last)));
    }

    /// Whether the chip has enough to do for now.
    pub fn full(&self) -> bool {
        self.ready.len() > DEPTH
    }

    /// Takes the next encoded frame and the slots that are free again. `None` when it
    /// holds everything back. Waits for the chip, a few milliseconds at most.
    pub fn output(&mut self) -> Result<Option<(Packet, Vec<usize>)>> {
        let Some(&(slot, last)) = self.ready.front() else { return Ok(None) };
        let mut l = zeroed::<Lock>();
        l.version = version(2) | NEWER;
        l.buffer = self.slots[slot].bitstream;
        let status = unsafe { function!(self.api.0, 17, Handle, *mut Lock)(self.session, &mut *l) };
        self.check(status, "reading a frame")?;
        // SAFETY: valid for `size` bytes until it is unlocked.
        let data = unsafe { std::slice::from_raw_parts(l.data, l.size as usize) }.to_vec();
        let status = unsafe { function!(self.api.0, 18, Handle, Handle)(self.session, l.buffer) };
        self.check(status, "reading a frame")?;
        self.ready.pop_front();
        self.done.push(slot);
        let mut free = Vec::new();
        if last {
            free = std::mem::take(&mut self.done);
            for &slot in &free {
                let mapped = std::mem::replace(&mut self.slots[slot].mapped, null_mut());
                self.unmap(mapped);
            }
        }
        Ok(Some((Packet { data, pts: l.time as i64 }, free)))
    }

    fn unmap(&self, mapped: Handle) {
        if !mapped.is_null() {
            unsafe { function!(self.api.0, 26, Handle, Handle)(self.session, mapped) };
        }
    }

    /// Lets go of the frames held back. `output` returns the rest from here on.
    pub fn drain(&mut self) -> Result<()> {
        let mut p = zeroed::<Picture>();
        p.version = version(7) | NEWER;
        p.flags = FLAG_END;
        self.ending = true;
        self.send(&mut p)?;
        self.promise();
        Ok(())
    }
}

impl Drop for Encoder {
    fn drop(&mut self) {
        if self.session.is_null() {
            return;
        }
        if !self.ending {
            let _ = self.drain();
        }
        for slot in &self.slots {
            self.unmap(slot.mapped);
            unsafe {
                if !slot.registered.is_null() {
                    function!(self.api.0, 31, Handle, Handle)(self.session, slot.registered);
                }
                if !slot.bitstream.is_null() {
                    function!(self.api.0, 15, Handle, Handle)(self.session, slot.bitstream);
                }
            }
        }
        unsafe { function!(self.api.0, 27, Handle)(self.session) };
    }
}
