//! Reads the text of a picture with the recognizer that is part of Windows: offline, nothing to install, and nothing of it
//! stays in memory once this process ends.

use crate::ipc::{self, EngineError, Json, OsContext, Result};
use crate::reading::{self, Line};
use std::io::Read;
use windows::Graphics::Imaging::{BitmapPixelFormat, SoftwareBitmap};
use windows::Media::Ocr::OcrEngine;
use windows::Storage::Streams::DataWriter;

/// More than any screen or scrolling screenshot has.
const MOST_PIXELS: usize = 100_000_000;
/// Up to this size the picture is read at twice its size: interface text is close to the smallest the recognizer reads.
const MOST_ENLARGED: usize = 12_000_000;
/// The recognizer takes 10,000 rows at most. Taller pictures go in parts, which overlap so that no line is cut in both.
const BAND: usize = 4000;
const OVERLAP: usize = 300;
const WIDEST: usize = 10_000;

pub fn run() -> bool {
    match read_input(std::io::stdin().lock()).and_then(recognize) {
        Ok(text) => {
            ipc::emit(Json::event("text").str("text", &text));
            true
        }
        Err(e) => {
            ipc::emit_error(&e);
            false
        }
    }
}

struct Picture {
    width: usize,
    height: usize,
    gray: Vec<u8>,
}

/// "FBT1", then width and height, then BGRA rows from the top with nothing between them. .NET puts a byte order mark before
/// all that when the console's code page is UTF-8.
fn read_input(mut input: impl Read) -> Result<Picture> {
    let failed = |e| EngineError::io("reading the picture", &e);
    let mut header = [0u8; 12];
    input.read_exact(&mut header).map_err(failed)?;
    if header.starts_with(&[0xEF, 0xBB, 0xBF]) {
        header.copy_within(3.., 0);
        input.read_exact(&mut header[9..]).map_err(failed)?;
    }
    let number = |at: usize| u32::from_le_bytes([header[at], header[at + 1], header[at + 2], header[at + 3]]) as usize;
    let (width, height) = (number(4), number(8));
    if &header[..4] != b"FBT1" || width == 0 || height == 0 || width > WIDEST || width.saturating_mul(height) > MOST_PIXELS {
        return Err(EngineError::new("invalid_args", "not a picture that can be read"));
    }
    let mut row = vec![0u8; width * 4];
    let mut gray = Vec::with_capacity(width * height);
    for _ in 0..height {
        input.read_exact(&mut row).map_err(failed)?;
        gray.extend(row.chunks_exact(4).map(|p| ((p[0] as u32 * 29 + p[1] as u32 * 150 + p[2] as u32 * 77) >> 8) as u8));
    }
    Ok(Picture { width, height, gray })
}

fn recognize(picture: Picture) -> Result<String> {
    let engine = recognizer()?;
    let enlarge = picture.width * picture.height <= MOST_ENLARGED && picture.width * 2 <= WIDEST;
    let picture = if enlarge { double(&picture) } else { picture };
    let mut lines = Vec::new();
    for (top, rows, keep) in bands(picture.height) {
        read_band(&engine, &picture, top, rows, |line| {
            if keep.contains(&((line.top + line.bottom) / 2.0)) {
                lines.push(line);
            }
        })?;
    }
    // Chinese and Japanese are written without spaces, but the recognizer puts one between every two characters.
    let tag = engine.RecognizerLanguage().and_then(|l| l.LanguageTag()).map(|t| t.to_string()).unwrap_or_default();
    if tag.starts_with("zh") || tag.starts_with("ja") {
        for line in &mut lines {
            line.text = reading::without_inner_spaces(&line.text);
        }
    }
    Ok(reading::compose(lines))
}

/// In the user's languages, or in any that Windows can read.
fn recognizer() -> Result<OcrEngine> {
    if let Ok(engine) = OcrEngine::TryCreateFromUserProfileLanguages() {
        return Ok(engine);
    }
    OcrEngine::AvailableRecognizerLanguages()
        .and_then(|all| all.GetAt(0))
        .and_then(|language| OcrEngine::TryCreateFromLanguage(&language))
        .map_err(|_| EngineError::new("no_language", "Windows has no language that it can read"))
}

/// First row, number of rows, and the rows whose lines count: every line belongs to exactly one part.
fn bands(height: usize) -> Vec<(usize, usize, std::ops::Range<f32>)> {
    let mut all = Vec::new();
    let mut top = 0;
    loop {
        let last = height - top <= BAND;
        let rows = if last { height - top } else { BAND };
        let from = if top == 0 { f32::MIN } else { (top + OVERLAP / 2) as f32 };
        let to = if last { f32::MAX } else { (top + rows - OVERLAP / 2) as f32 };
        all.push((top, rows, from..to));
        if last {
            return all;
        }
        top += BAND - OVERLAP;
    }
}

fn read_band(engine: &OcrEngine, p: &Picture, top: usize, rows: usize, mut found: impl FnMut(Line)) -> Result<()> {
    const FAILED: &str = "text_failed";
    let writer = DataWriter::new().ctx(FAILED, "making the bitmap")?;
    writer.WriteBytes(&p.gray[top * p.width..(top + rows) * p.width]).ctx(FAILED, "making the bitmap")?;
    let bitmap = writer
        .DetachBuffer()
        .and_then(|b| SoftwareBitmap::CreateCopyFromBuffer(&b, BitmapPixelFormat::Gray8, p.width as i32, rows as i32))
        .ctx(FAILED, "making the bitmap")?;
    let result = engine.RecognizeAsync(&bitmap).and_then(|r| r.join()).ctx(FAILED, "reading the text")?;
    for line in result.Lines().ctx(FAILED, "reading the lines")? {
        let mut out = Line { text: line.Text().ctx(FAILED, "reading a line")?.to_string(), left: f32::MAX, top: f32::MAX, right: 0.0, bottom: 0.0 };
        for word in line.Words().ctx(FAILED, "reading the words")? {
            let r = word.BoundingRect().ctx(FAILED, "reading a word")?;
            out.left = out.left.min(r.X);
            out.top = out.top.min(r.Y + top as f32);
            out.right = out.right.max(r.X + r.Width);
            out.bottom = out.bottom.max(r.Y + r.Height + top as f32);
        }
        if out.right > out.left && !out.text.trim().is_empty() {
            found(out);
        }
    }
    Ok(())
}

/// Twice the size, bilinear: every pixel is 9, 3, 3 and 1 parts of its four neighbors.
fn double(p: &Picture) -> Picture {
    let (w, h) = (p.width, p.height);
    let mut gray = vec![0u8; w * h * 4];
    for (y, out) in gray.chunks_exact_mut(w * 2).enumerate() {
        let near = &p.gray[y / 2 * w..][..w];
        let other = if y % 2 == 0 { (y / 2).saturating_sub(1) } else { (y / 2 + 1).min(h - 1) };
        let far = &p.gray[other * w..][..w];
        let column = |x: usize| near[x] as u32 * 3 + far[x] as u32;
        let (mut before, mut here) = (column(0), column(0));
        for x in 0..w {
            let after = if x + 1 < w { column(x + 1) } else { here };
            out[x * 2] = ((here * 3 + before + 8) / 16) as u8;
            out[x * 2 + 1] = ((here * 3 + after + 8) / 16) as u8;
            (before, here) = (here, after);
        }
    }
    Picture { width: w * 2, height: h * 2, gray }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn doubling_keeps_flat_areas_and_smooths_edges() {
        let flat = double(&Picture { width: 3, height: 2, gray: vec![200; 6] });
        assert_eq!((flat.width, flat.height), (6, 4));
        assert!(flat.gray.iter().all(|&v| v == 200));
        let edge = double(&Picture { width: 2, height: 1, gray: vec![0, 160] });
        assert_eq!(&edge.gray[..4], &[0, 40, 120, 160]);
    }

    #[test]
    fn reads_a_picture_with_or_without_a_byte_order_mark() {
        let mut bytes = b"\xEF\xBB\xBFFBT1\x02\0\0\0\x01\0\0\0".to_vec();
        bytes.extend([255, 255, 255, 0, 0, 0, 0, 0]);
        for input in [&bytes[..], &bytes[3..]] {
            let picture = read_input(input).ok().unwrap();
            assert_eq!((picture.width, picture.height, picture.gray), (2, 1, vec![255, 0]));
        }
        assert!(read_input(&bytes[3..20]).is_err(), "cut short");
        assert!(read_input(&b"FBT1\0\0\0\0\0\0\0\0"[..]).is_err(), "empty");
    }

    #[test]
    fn every_row_of_a_tall_picture_belongs_to_one_part() {
        for height in [1, BAND, BAND + 1, 2 * BAND, 25_000] {
            let all = bands(height);
            assert_eq!(all.last().map(|b| b.0 + b.1), Some(height));
            for y in 0..height {
                let inside: Vec<_> = all.iter().filter(|b| b.2.contains(&(y as f32))).collect();
                assert_eq!(inside.len(), 1, "row {y} of {height}");
                assert!(inside[0].0 <= y && y < inside[0].0 + inside[0].1);
            }
        }
    }
}
