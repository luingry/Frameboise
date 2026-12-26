//! AAC-LC through the encoder that comes with Windows.

use crate::ipc::{EngineError, OsContext, Result};
use crate::mp4::{AudioFormat, AUDIO_FRAME};
use crate::sound::{to_pcm, Frame, RATE};
use std::mem::ManuallyDrop;
use windows::Win32::Media::MediaFoundation::*;
use windows::Win32::System::Com::{CoCreateInstance, CLSCTX_INPROC_SERVER};

const FAIL: &str = "audio_failed";
/// 160 kbit/s, one of the four rates that the encoder offers.
const BYTES_PER_SECOND: u32 = 20_000;
/// Silence in front of the first real sample. The encoder adds none by itself, and then
/// the first frame decodes with artifacts because it has nothing to overlap with.
const PRIMING: u32 = 1024;

pub struct Aac {
    transform: IMFTransform,
    config: Vec<u8>,
    /// Samples given to the encoder.
    fed: i64,
    primed: bool,
}

impl Aac {
    pub fn new() -> Result<Aac> {
        let doing = "starting the AAC encoder";
        unsafe {
            let transform: IMFTransform = CoCreateInstance(&AACMFTEncoder, None, CLSCTX_INPROC_SERVER).ctx(FAIL, doing)?;
            let media = |subtype| {
                let t = MFCreateMediaType()?;
                t.SetGUID(&MF_MT_MAJOR_TYPE, &MFMediaType_Audio)?;
                t.SetGUID(&MF_MT_SUBTYPE, subtype)?;
                t.SetUINT32(&MF_MT_AUDIO_BITS_PER_SAMPLE, 16)?;
                t.SetUINT32(&MF_MT_AUDIO_SAMPLES_PER_SECOND, RATE)?;
                t.SetUINT32(&MF_MT_AUDIO_NUM_CHANNELS, 2)?;
                windows::core::Result::Ok(t)
            };
            let input = media(&MFAudioFormat_PCM).ctx(FAIL, doing)?;
            transform.SetInputType(0, &input, 0).ctx(FAIL, doing)?;
            let output = media(&MFAudioFormat_AAC).ctx(FAIL, doing)?;
            output.SetUINT32(&MF_MT_AUDIO_AVG_BYTES_PER_SECOND, BYTES_PER_SECOND).ctx(FAIL, doing)?;
            transform.SetOutputType(0, &output, 0).ctx(FAIL, doing)?;

            // HEAACWAVEINFO after its WAVEFORMATEX: 12 bytes, then AudioSpecificConfig.
            let output = transform.GetOutputCurrentType(0).ctx(FAIL, doing)?;
            let mut data = vec![0; output.GetBlobSize(&MF_MT_USER_DATA).ctx(FAIL, doing)? as usize];
            output.GetBlob(&MF_MT_USER_DATA, &mut data, None).ctx(FAIL, doing)?;
            // The first two bytes say it all; what may follow only signals extensions.
            let config = data.get(12..14).ok_or_else(|| EngineError::new(FAIL, "the AAC encoder gave no configuration"))?.to_vec();
            transform.ProcessMessage(MFT_MESSAGE_NOTIFY_BEGIN_STREAMING, 0).ctx(FAIL, doing)?;
            Ok(Aac { transform, config, fed: 0, primed: false })
        }
    }

    pub fn format(&self) -> AudioFormat {
        AudioFormat { config: self.config.clone(), bitrate: BYTES_PER_SECOND * 8, priming: PRIMING }
    }

    /// Encodes sound and passes on every finished AAC frame.
    pub fn encode(&mut self, frames: &[Frame], mut done: impl FnMut(Vec<u8>)) -> Result<()> {
        if !std::mem::replace(&mut self.primed, true) {
            self.feed(&[[0.0; 2]; PRIMING as usize], &mut done)?;
        }
        self.feed(frames, done)
    }

    fn feed(&mut self, frames: &[Frame], mut done: impl FnMut(Vec<u8>)) -> Result<()> {
        let doing = "encoding sound";
        unsafe {
            let sample = fill(&to_pcm(frames)).ctx(FAIL, doing)?;
            let time = |samples: i64| samples * crate::clock::SECOND / RATE as i64;
            sample.SetSampleTime(time(self.fed)).ctx(FAIL, doing)?;
            sample.SetSampleDuration(time(frames.len() as i64)).ctx(FAIL, doing)?;
            self.fed += frames.len() as i64;
            self.transform.ProcessInput(0, &sample, 0).ctx(FAIL, doing)?;
        }
        while let Some(data) = self.output()? {
            done(data);
        }
        Ok(())
    }

    /// Gets the last samples out: each one needs the frame after it to decode cleanly.
    pub fn finish(&mut self, mut done: impl FnMut(Vec<u8>)) -> Result<()> {
        self.encode(&[[0.0; 2]; PRIMING as usize], &mut done)?;
        unsafe {
            self.transform.ProcessMessage(MFT_MESSAGE_NOTIFY_END_OF_STREAM, 0).ctx(FAIL, "ending the sound")?;
            self.transform.ProcessMessage(MFT_MESSAGE_COMMAND_DRAIN, 0).ctx(FAIL, "ending the sound")?;
        }
        while let Some(data) = self.output()? {
            done(data);
        }
        Ok(())
    }

    fn output(&self) -> Result<Option<Vec<u8>>> {
        let doing = "reading encoded sound";
        unsafe {
            // More than an AAC frame of two channels can take.
            let buffer = MFCreateMemoryBuffer(AUDIO_FRAME * 4).ctx(FAIL, doing)?;
            let sample = MFCreateSample().ctx(FAIL, doing)?;
            sample.AddBuffer(&buffer).ctx(FAIL, doing)?;
            let mut out = [MFT_OUTPUT_DATA_BUFFER { pSample: ManuallyDrop::new(Some(sample)), ..Default::default() }];
            let mut status = 0;
            let result = self.transform.ProcessOutput(0, &mut out, &mut status);
            let [mut out] = out;
            ManuallyDrop::drop(&mut out.pSample);
            ManuallyDrop::drop(&mut out.pEvents);
            match result {
                Err(e) if e.code() == MF_E_TRANSFORM_NEED_MORE_INPUT => return Ok(None),
                other => other.ctx(FAIL, doing)?,
            }
            let (mut data, mut length) = (std::ptr::null_mut(), 0);
            buffer.Lock(&mut data, None, Some(&mut length)).ctx(FAIL, doing)?;
            // SAFETY: locked, and `length` bytes were written by the encoder.
            let copy = std::slice::from_raw_parts(data, length as usize).to_vec();
            let _ = buffer.Unlock();
            Ok(Some(copy))
        }
    }
}

fn fill(bytes: &[u8]) -> windows::core::Result<IMFSample> {
    unsafe {
        let buffer = MFCreateMemoryBuffer(bytes.len() as u32)?;
        let mut data = std::ptr::null_mut();
        buffer.Lock(&mut data, None, None)?;
        // SAFETY: the buffer was created with exactly this size.
        std::ptr::copy_nonoverlapping(bytes.as_ptr(), data, bytes.len());
        buffer.Unlock()?;
        buffer.SetCurrentLength(bytes.len() as u32)?;
        let sample = MFCreateSample()?;
        sample.AddBuffer(&buffer)?;
        Ok(sample)
    }
}
