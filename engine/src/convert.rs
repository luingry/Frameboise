//! BGRA to NV12 on the GPU, through the D3D11 video processor.

use crate::gpu::Gpu;
use crate::ipc::{EngineError, OsContext, Result};
use std::mem::ManuallyDrop;
use windows::core::Interface;
use windows::Win32::Graphics::Direct3D11::*;
use windows::Win32::Graphics::Dxgi::Common::*;

const FAIL: &str = "encoder_failed";

pub struct Converter {
    device: ID3D11VideoDevice,
    context: ID3D11VideoContext,
    enumerator: ID3D11VideoProcessorEnumerator,
    processor: ID3D11VideoProcessor,
}

impl Converter {
    pub fn new(gpu: &Gpu, w: i32, h: i32, fps: u32) -> Result<Converter> {
        let device: ID3D11VideoDevice = gpu.device.cast().ctx(FAIL, "opening the video processor")?;
        let context: ID3D11VideoContext = gpu.context.cast().ctx(FAIL, "opening the video processor")?;
        let rate = DXGI_RATIONAL { Numerator: fps, Denominator: 1 };
        let desc = D3D11_VIDEO_PROCESSOR_CONTENT_DESC {
            InputFrameFormat: D3D11_VIDEO_FRAME_FORMAT_PROGRESSIVE,
            InputFrameRate: rate,
            InputWidth: w as u32,
            InputHeight: h as u32,
            OutputFrameRate: rate,
            OutputWidth: w as u32,
            OutputHeight: h as u32,
            Usage: D3D11_VIDEO_USAGE_OPTIMAL_SPEED,
        };
        let enumerator = unsafe { device.CreateVideoProcessorEnumerator(&desc) }.ctx(FAIL, "opening the video processor")?;
        let processor = unsafe { device.CreateVideoProcessor(&enumerator, 0) }.ctx(FAIL, "opening the video processor")?;
        unsafe {
            context.VideoProcessorSetStreamFrameFormat(&processor, 0, D3D11_VIDEO_FRAME_FORMAT_PROGRESSIVE);
            // No vendor "enhancements": the file must look like the screen.
            context.VideoProcessorSetStreamAutoProcessingMode(&processor, 0, false);
            if let Ok(c) = context.cast::<ID3D11VideoContext1>() {
                c.VideoProcessorSetStreamColorSpace1(&processor, 0, DXGI_COLOR_SPACE_RGB_FULL_G22_NONE_P709);
                c.VideoProcessorSetOutputColorSpace1(&processor, DXGI_COLOR_SPACE_YCBCR_STUDIO_G22_LEFT_P709);
            } else {
                // Bit fields: 0x20 is a full-range input; 0x04 is the BT.709 matrix and
                // 0x10 a 16-235 output.
                let input = D3D11_VIDEO_PROCESSOR_COLOR_SPACE { _bitfield: 0x20 };
                let output = D3D11_VIDEO_PROCESSOR_COLOR_SPACE { _bitfield: 0x14 };
                context.VideoProcessorSetStreamColorSpace(&processor, 0, &input);
                context.VideoProcessorSetOutputColorSpace(&processor, &output);
            }
        }
        Ok(Converter { device, context, enumerator, processor })
    }

    /// Converts `source` into slice `slice` of the NV12 texture `target`.
    pub fn convert(&self, source: &ID3D11Texture2D, target: &ID3D11Texture2D, slice: u32) -> Result<()> {
        let missing = || EngineError::new(FAIL, "the video processor returned no view");
        let input_desc = D3D11_VIDEO_PROCESSOR_INPUT_VIEW_DESC {
            FourCC: 0,
            ViewDimension: D3D11_VPIV_DIMENSION_TEXTURE2D,
            Anonymous: D3D11_VIDEO_PROCESSOR_INPUT_VIEW_DESC_0 { Texture2D: D3D11_TEX2D_VPIV { MipSlice: 0, ArraySlice: 0 } },
        };
        let mut texture = D3D11_TEXTURE2D_DESC::default();
        unsafe { target.GetDesc(&mut texture) };
        let output_desc = if texture.ArraySize > 1 {
            D3D11_VIDEO_PROCESSOR_OUTPUT_VIEW_DESC {
                ViewDimension: D3D11_VPOV_DIMENSION_TEXTURE2DARRAY,
                Anonymous: D3D11_VIDEO_PROCESSOR_OUTPUT_VIEW_DESC_0 {
                    Texture2DArray: D3D11_TEX2D_ARRAY_VPOV { MipSlice: 0, FirstArraySlice: slice, ArraySize: 1 },
                },
            }
        } else {
            D3D11_VIDEO_PROCESSOR_OUTPUT_VIEW_DESC {
                ViewDimension: D3D11_VPOV_DIMENSION_TEXTURE2D,
                Anonymous: D3D11_VIDEO_PROCESSOR_OUTPUT_VIEW_DESC_0 { Texture2D: D3D11_TEX2D_VPOV { MipSlice: 0 } },
            }
        };
        let (mut input, mut output) = (None, None);
        unsafe {
            self.device
                .CreateVideoProcessorInputView(source, &self.enumerator, &input_desc, Some(&mut input))
                .ctx(FAIL, "reading the captured frame")?;
            self.device
                .CreateVideoProcessorOutputView(target, &self.enumerator, &output_desc, Some(&mut output))
                .ctx(FAIL, "writing the converted frame")?;
            let mut stream = D3D11_VIDEO_PROCESSOR_STREAM {
                Enable: true.into(),
                pInputSurface: ManuallyDrop::new(input),
                ..Default::default()
            };
            let result = self.context.VideoProcessorBlt(
                &self.processor,
                &output.ok_or_else(missing)?,
                0,
                std::slice::from_ref(&stream),
            );
            ManuallyDrop::drop(&mut stream.pInputSurface);
            result.ctx(FAIL, "converting a frame")
        }
    }
}
