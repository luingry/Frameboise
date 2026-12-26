//! The mouse pointer, which duplication reports apart from the picture.

use crate::args::Rect;
use crate::gpu::{Draw, Gpu, Painter, Pass};
use crate::ipc::Result;
use windows::Win32::Graphics::Direct3D11::*;
use windows::Win32::Graphics::Dxgi::Common::DXGI_FORMAT_B8G8R8A8_UNORM;
use windows::Win32::Graphics::Dxgi::*;

/// A shape as BGRA pixels, ready for `ps_pointer`.
#[derive(Debug, Clone, PartialEq)]
pub struct Shape {
    pub w: i32,
    pub h: i32,
    pub pixels: Vec<u8>,
    /// `false`: blend by alpha. `true`: alpha 0 replaces what is under the pixel and
    /// alpha 255 inverts it by XOR.
    pub masked: bool,
}

/// Converts what `GetFramePointerShape` returns. `None` if the data does not add up.
pub fn decode(info: &DXGI_OUTDUPL_POINTER_SHAPE_INFO, data: &[u8]) -> Option<Shape> {
    let (w, pitch) = (info.Width as usize, info.Pitch as usize);
    let monochrome = info.Type == DXGI_OUTDUPL_POINTER_SHAPE_TYPE_MONOCHROME.0 as u32;
    // A monochrome shape stacks two bitmaps: the AND mask, then the XOR mask.
    let h = info.Height as usize / if monochrome { 2 } else { 1 };
    if w == 0 || h == 0 || w > 1024 || h > 1024 || data.len() < pitch * info.Height as usize {
        return None;
    }
    let mut pixels = Vec::with_capacity(w * h * 4);
    if monochrome {
        if pitch * 8 < w {
            return None;
        }
        for y in 0..h {
            for x in 0..w {
                let bit = |row: usize| data[row * pitch + x / 8] >> (7 - x % 8) & 1 != 0;
                let (and, xor) = (bit(y), bit(y + h));
                let c = if xor { 255 } else { 0 };
                pixels.extend([c, c, c, if and { 255 } else { 0 }]);
            }
        }
    } else {
        if pitch < w * 4 {
            return None;
        }
        data.chunks(pitch).take(h).for_each(|row| pixels.extend(&row[..w * 4]));
    }
    let masked = info.Type != DXGI_OUTDUPL_POINTER_SHAPE_TYPE_COLOR.0 as u32;
    Some(Shape { w: w as i32, h: h as i32, pixels, masked })
}

/// The pointer as last reported, in coordinates of the recorded region.
#[derive(Default)]
pub struct Pointer {
    pub visible: bool,
    pub x: i32,
    pub y: i32,
    shape: Option<(ID3D11Texture2D, i32, i32, bool)>,
}

impl Pointer {
    pub fn set_shape(&mut self, gpu: &Gpu, s: &Shape) -> Result<()> {
        let texture = gpu.texture(s.w, s.h, DXGI_FORMAT_B8G8R8A8_UNORM, D3D11_BIND_SHADER_RESOURCE, D3D11_USAGE_IMMUTABLE, Some(&s.pixels))?;
        self.shape = Some((texture, s.w, s.h, s.masked));
        Ok(())
    }

    /// Where it is drawn; empty when hidden.
    pub fn area(&self) -> Rect {
        match &self.shape {
            Some((_, w, h, _)) if self.visible => Rect::new(self.x, self.y, *w, *h),
            _ => Rect::default(),
        }
    }

    /// Draws onto `target`, which already holds a copy of `under`.
    pub fn draw(&self, painter: &Painter, under: &ID3D11Texture2D, target: &ID3D11Texture2D) -> Result<()> {
        let Some((shape, ..)) = &self.shape else { return Ok(()) };
        painter.draw(&Draw {
            pass: Pass::Pointer,
            target,
            source: under,
            pointer: Some(shape),
            dest: self.area(),
            from: Rect::default(),
            clip: None,
            size: (0, 0),
            mode: self.shape.as_ref().is_some_and(|s| s.3) as i32,
        })
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn info(kind: DXGI_OUTDUPL_POINTER_SHAPE_TYPE, w: u32, h: u32, pitch: u32) -> DXGI_OUTDUPL_POINTER_SHAPE_INFO {
        DXGI_OUTDUPL_POINTER_SHAPE_INFO { Type: kind.0 as u32, Width: w, Height: h, Pitch: pitch, ..Default::default() }
    }

    #[test]
    fn monochrome_masks() {
        // One row, four pixels: AND 0011, XOR 0101.
        let i = info(DXGI_OUTDUPL_POINTER_SHAPE_TYPE_MONOCHROME, 4, 2, 4);
        let s = decode(&i, &[0b0011_0000, 0, 0, 0, 0b0101_0000, 0, 0, 0]).unwrap();
        assert!(s.masked);
        assert_eq!((s.w, s.h), (4, 1));
        // Black, white, untouched, inverted.
        assert_eq!(s.pixels, [0, 0, 0, 0, 255, 255, 255, 0, 0, 0, 0, 255, 255, 255, 255, 255]);
    }

    #[test]
    fn color_rows_lose_their_padding() {
        let i = info(DXGI_OUTDUPL_POINTER_SHAPE_TYPE_COLOR, 1, 2, 8);
        let s = decode(&i, &[1, 2, 3, 4, 9, 9, 9, 9, 5, 6, 7, 8, 9, 9, 9, 9]).unwrap();
        assert!(!s.masked);
        assert_eq!(s.pixels, [1, 2, 3, 4, 5, 6, 7, 8]);
        assert!(decode(&info(DXGI_OUTDUPL_POINTER_SHAPE_TYPE_MASKED_COLOR, 1, 1, 4), &[0; 4]).unwrap().masked);
    }

    #[test]
    fn truncated_shapes_are_refused() {
        assert!(decode(&info(DXGI_OUTDUPL_POINTER_SHAPE_TYPE_COLOR, 32, 32, 128), &[0; 100]).is_none());
        assert!(decode(&info(DXGI_OUTDUPL_POINTER_SHAPE_TYPE_COLOR, 32, 32, 64), &[0; 4096]).is_none());
        assert!(decode(&info(DXGI_OUTDUPL_POINTER_SHAPE_TYPE_COLOR, 0, 0, 0), &[]).is_none());
    }
}
