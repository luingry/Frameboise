//! GIF, compressed while recording. Each image holds only what changed since the last
//! one: the smallest rectangle around it, with everything else in it transparent.
//!
//! GIF has no motion compensation, so a moving picture costs its whole area every time.
//! What keeps that in check is spending by how long something stays on screen:
//! - Colors may be replaced by similar ones that continue a known sequence, more where
//!   detail hides it and hardly at all in flat areas. While more is written than `BUDGET`
//!   that tolerance grows and images come at half the rate.
//! - Each picture waits for the one after it. What is about to change again may be late,
//!   and large changes get few colors, which makes every code shorter.
//! - What was written roughly is written again, finely, once the picture stands still.

use crate::args::{Quality, Rect};
use crate::ipc::{EngineError, Result};
use crate::mp4::Output;
use crate::palette::{channels, distance, Histogram, Palette};

/// Differences nobody sees, as squared distances (ten times the per-channel square).
/// Compared with what is on display, so they cannot add up over time: 3 levels off the
/// displayed color, or 2 off the color that was asked for when it was displayed.
const UNSEEN: i32 = 10 * 3 * 3;
const UNSEEN_SOURCE: i32 = 10 * 2 * 2;

/// Index reserved for "leave the pixel as it is" in the global table.
const CLEAR: u8 = 255;

/// The longest delay GIF can store, in hundredths of a second.
const LONGEST: u32 = 65_535;

pub struct Encoder<O: Output> {
    out: O,
    /// End of the last complete image.
    end: u64,
    w: i32,
    h: i32,
    dither: bool,
    /// Whether the budget applies.
    thrifty: bool,
    level: usize,
    halved: bool,
    /// Bytes written ahead of the budget.
    ahead: f32,
    /// Start of the newest image.
    newest: u32,
    /// What changed in pictures left out since the newest image, and when the last was.
    skipped: Option<(Rect, u32)>,
    /// What was left for the next picture to bring.
    late: Rect,
    /// Where the picture was written roughly, and when most of it last was.
    rough: Rect,
    rough_at: u32,
    /// What a viewer shows now, and the captured colors that led to it.
    shown: Vec<u32>,
    source: Vec<u32>,
    /// The table in the header, free for every image to use.
    global: Option<Palette>,
    /// The newest table that an image brought along.
    local: Option<Palette>,
    histogram: Histogram,
    changed: Vec<bool>,
    pixels: Vec<Choice>,
    /// The newest image, held back until its duration is known.
    waiting: Option<(Vec<u8>, u32)>,
    pub images: u64,
}

/// What a pixel may be written as.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
struct Choice {
    /// The index to prefer.
    best: u8,
    /// One that looks the same.
    same: u8,
    /// How far any other may be from `best`: a position in `Loss::limits`. 0 is not at all.
    slack: u8,
}

/// How much may be given up for size, in color levels.
struct Level {
    /// How far off a color may be where the picture is almost, but not exactly, flat.
    base: f32,
    /// How far off what is on display may be before a pixel has to be written.
    still: f32,
    /// Size of a palette made for one image. One less than a power of two, because the
    /// transparent index has to fit too, and the codes start at that width.
    colors: usize,
}

/// The first is for the better quality and for what stays on screen.
const LEVELS: [Level; 5] = [
    Level { base: 3.0, still: 3.0, colors: 255 },
    Level { base: 5.5, still: 6.0, colors: 63 },
    Level { base: 7.7, still: 9.0, colors: 127 },
    Level { base: 9.9, still: 11.0, colors: 63 },
    Level { base: 12.0, still: 13.0, colors: 63 },
];

/// The rate halves at the first level, and recovers below the second, so that it does
/// not flutter.
const HURRIED: usize = 3;
const CALM: usize = 2;

/// What a recording should stay under, in bytes per hundredth of a second.
const BUDGET: f32 = 3_600.0;

/// Being this far ahead of the budget, in hundredths of a second, asks for the last level.
const PATIENCE: f32 = 170.0;

/// Changed pixels that are worth a small table of their own, and its size at the better
/// quality.
const BUSY: usize = 20_000;
const FEWER: usize = 127;

/// How far off, in levels, a pixel that stays may be before it is written again.
const OFF: f32 = 7.0;

/// How far off the mean of a 4x4 area may be, in every channel, when it changes again in
/// the next picture. Less in the dark, where a difference shows more: this much on black,
/// and one more per 8 levels of brightness up to the most.
const LATE: i32 = 8;
const LATEST: i32 = 12;

/// Neighbors this close, in levels, are blended: grain that nobody misses in motion.
const GRAIN: f32 = 16.0;

/// Least time between images under pressure. Halves 20 and 25 per second, not 10.
const GAP: u32 = 6;

/// How long the picture has to stand still before what is rough gets refined, and how
/// long after the last image that shows.
const SETTLED: u32 = 30;
const REFINE: u32 = 10;

/// Similar colors, for the compressor.
struct Loss {
    effort: Effort,
    /// Squared distances by `Choice::slack`.
    limits: [i32; SLACKS],
    /// Between every two colors of the palette, 256 per row.
    apart: Vec<i32>,
    /// The colors closest to each one, closest first.
    near: Vec<[u8; NEAR]>,
    /// Brightness of the colors, in tenths of a level.
    light: [i32; 256],
    /// How far the running error may be from zero, by slack, in tenths of a level.
    drift: [i32; SLACKS],
}

const SLACKS: usize = 16;

/// Color levels of difference to the neighbors per step of slack, how much more each step
/// allows, and the most that is ever allowed.
const STEP: f32 = 1.5;
const GAIN: f32 = 2.2;
const MOST: f32 = 26.0;

/// How much more than that a single pixel may be off, as long as the ones around it make
/// up for it: from a normal distance the eye sees the mean.
const SINGLE: f32 = 1.5;

/// How much an error in color weighs next to one in brightness.
const CHROMA: f32 = 0.6;

const fn squared(levels: f32) -> i32 {
    (levels * levels * 10.0) as i32
}

impl Loss {
    fn new(level: &Level, effort: Effort, palette: &Palette) -> Loss {
        let (mut limits, mut drift) = ([0; SLACKS], [0; SLACKS]);
        // Any stray pixel shows on a perfectly flat area.
        limits[1] = (UNSEEN as f32 * CHROMA) as i32;
        for i in 2..SLACKS {
            let allowed = (level.base + GAIN * (i - 2) as f32).min(MOST);
            limits[i] = squared(allowed * SINGLE);
            drift[i] = (allowed * 10.0) as i32;
        }
        let mut light = [0; 256];
        for (l, &c) in light.iter_mut().zip(&palette.colors) {
            let [r, g, b] = channels(c);
            *l = 3 * r + 5 * g + 2 * b;
        }
        let mut apart = vec![i32::MAX; 256 * 256];
        for (i, (row, &a)) in apart.chunks_mut(256).zip(&palette.colors).enumerate() {
            for (j, (d, &b)) in row.iter_mut().zip(&palette.colors).enumerate() {
                let bright = (light[i] - light[j]).pow(2) / 10;
                *d = bright + ((distance(a, b) - bright) as f32 * CHROMA) as i32;
            }
        }
        let near = (0..256).map(|i| {
            let row = &apart[i * 256..][..256];
            let mut order: Vec<u8> = (0..=255).filter(|&j| j as usize != i).collect();
            order.select_nth_unstable_by_key(NEAR, |&j| row[j as usize]);
            order.truncate(NEAR);
            order.sort_unstable_by_key(|&j| row[j as usize]);
            std::array::from_fn(|n| order[n])
        });
        Loss { effort, near: near.collect(), limits, apart, light, drift }
    }

    /// The running error after writing `index` for a pixel, unless that is too much. It
    /// fades, so that errors have to even out nearby.
    #[inline]
    fn drift(&self, pixel: &Choice, index: u8, error: i32) -> Option<i32> {
        if pixel.slack < 2 || index == pixel.same && index != pixel.best {
            return Some(error / 2);
        }
        let error = error * 3 / 4 + self.light[index as usize] - self.light[pixel.best as usize];
        (index == pixel.best || error.abs() <= self.drift[pixel.slack as usize]).then_some(error)
    }

    /// Slack for a pixel this far from the closer one of its neighbors.
    fn slack(difference: i32) -> u8 {
        let steps = ((difference as f32 / 10.0).sqrt() / STEP).ceil() as usize;
        (steps + 1).min(SLACKS - 1) as u8
    }
}

impl<O: Output> Encoder<O> {
    pub fn new(mut out: O, w: i32, h: i32, dither: bool, quality: Quality) -> Result<Self> {
        let thrifty = quality == Quality::Balanced;
        out.truncate(0).map_err(|e| EngineError::io("preparing the file", &e))?;
        let count = (w * h) as usize;
        Ok(Encoder {
            out,
            end: 0,
            w,
            h,
            dither,
            thrifty,
            level: thrifty as usize,
            halved: false,
            ahead: 0.0,
            newest: 0,
            skipped: None,
            late: Rect::default(),
            rough: Rect::default(),
            rough_at: 0,
            shown: vec![0; count],
            source: vec![0; count],
            global: None,
            local: None,
            histogram: Histogram::new(),
            changed: Vec::new(),
            pixels: Vec::new(),
            waiting: None,
            images: 0,
        })
    }

    pub fn bytes(&self) -> u64 {
        self.end + self.waiting.as_ref().map_or(0, |w| w.0.len() as u64)
    }

    /// Shows `picture` (0x??RRGGBB, the whole canvas) from `start` on, in hundredths of a
    /// second. Only `dirty` may differ from the last picture. `next` is the one that
    /// follows within a moment, if any. Returns whether an image was needed; if not, the
    /// last one simply lasts longer.
    pub fn picture(&mut self, picture: &[u32], dirty: &Rect, start: u32, next: Option<&[u32]>) -> Result<bool> {
        let dirty = self.skipped.map_or(*dirty, |(area, _)| area.union(dirty));
        self.halved = self.thrifty && self.level >= if self.halved { CALM } else { HURRIED };
        if self.halved && self.images > 0 && start < self.newest + GAP {
            self.skipped = Some((dirty, start));
            return Ok(false);
        }
        self.skipped = None;
        // Something small may go on moving after the rest came to a stop.
        if !self.rough.is_empty() && self.level < CALM && start >= self.rough_at + SETTLED {
            let area = std::mem::take(&mut self.rough).union(&dirty);
            return self.write(picture, &area, start, true, None);
        }
        self.write(picture, &dirty, start, false, next)
    }

    /// Catches up before `picture`, which is still the last one, gives way to another at
    /// `next`: shows it if it was left out and stays for a while, and refines it.
    pub fn leave(&mut self, picture: &[u32], next: u32) -> Result<()> {
        if let Some((area, start)) = self.skipped.filter(|(_, start)| next >= start + GAP) {
            self.skipped = None;
            self.write(picture, &area, start, false, None)?;
        }
        if self.skipped.is_none() && !self.rough.is_empty() && next >= self.newest + SETTLED {
            let area = std::mem::take(&mut self.rough);
            self.level = 1;
            self.write(picture, &area, self.newest + REFINE, true, None)?;
        }
        Ok(())
    }

    /// Moves the level by how much was written since the newest image.
    fn balance(&mut self, bytes: usize, start: u32) {
        if !self.thrifty {
            return;
        }
        let passed = start.saturating_sub(self.newest) as f32;
        let most = BUDGET * PATIENCE * 1.5;
        self.ahead = (self.ahead - passed * BUDGET).max(0.0);
        // The first image is the price of any recording, not a sign of motion.
        if self.images > 0 {
            self.ahead = (self.ahead + bytes as f32).min(most);
        }
        let steps = (LEVELS.len() - 2) as f32;
        self.level = 1 + ((self.ahead / (BUDGET * PATIENCE) * steps) as usize).min(LEVELS.len() - 2);
    }

    fn write(&mut self, picture: &[u32], dirty: &Rect, start: u32, refine: bool, next: Option<&[u32]>) -> Result<bool> {
        let first = self.global.is_none();
        let whole = Rect::new(0, 0, self.w, self.h);
        let dirty = if first { whole } else { dirty.union(&std::mem::take(&mut self.late)).intersect(&whole) };
        let next = next.filter(|_| !first);
        let Some(area) = self.find_changes(picture, &dirty, first, refine, next) else { return Ok(false) };
        // What stays gets all there is to give.
        let level = if refine { 0 } else { self.level };

        // Colors of the changed pixels.
        self.histogram.clear();
        self.each_row(&area, |this, at, mask| {
            for x in 0..area.w as usize {
                if this.changed[mask + x] {
                    this.histogram.add(picture[at + x]);
                }
            }
        });
        let cells = &self.histogram.cells;
        let mut fresh_header = false;
        let global = self.global.get_or_insert_with(|| {
            fresh_header = true;
            // Leaves room for colors that appear later.
            Palette::build(cells, 240)
        });
        let mut palette = None;
        let colors = if level == 0 && next.is_some() { FEWER } else { LEVELS[level].colors };
        let busy = self.changed.iter().filter(|&&c| c).count() > BUSY;
        if !fresh_header && busy && next.is_some() && colors < global.colors.len() {
            let reuse = self.local.take().and_then(|mut p| (p.colors.len() <= colors && p.suits(cells)).then_some(p));
            palette = Some(reuse.unwrap_or_else(|| Palette::build(cells, colors)));
        } else if !fresh_header && !global.suits(cells) {
            // Colors the header has no match for. A few can still move in; the entries
            // that images already use never change.
            let room = CLEAR as usize - global.colors.len();
            let missing: Vec<u32> = cells
                .iter()
                .map(|c| c.color())
                .filter(|&c| {
                    let near = global.nearest(c);
                    distance(global.colors[near as usize], c) > UNSEEN
                })
                .take(room + 1)
                .collect();
            if missing.len() <= room {
                global.extend(missing.into_iter());
                fresh_header = true;
            } else {
                let reuse = self.local.take().and_then(|mut p| p.suits(cells).then_some(p));
                palette = Some(reuse.unwrap_or_else(|| Palette::build(cells, colors)));
            }
        }
        if fresh_header {
            self.write_header(first)?;
        }

        let image = match palette {
            Some(mut p) => {
                let image = self.compress(picture, &area, &mut p, true, level);
                self.local = Some(p);
                image
            }
            None => {
                let Some(mut p) = self.global.take() else { return Ok(false) };
                let image = self.compress(picture, &area, &mut p, false, level);
                self.global = Some(p);
                image
            }
        };
        let Some(image) = image else { return Ok(false) };
        self.release(start)?;
        if level >= CALM || busy && !refine && !first {
            self.rough = self.rough.union(&area);
            // Something small in it does not hold back the rest.
            if area.w * area.h * 2 >= self.rough.w * self.rough.h {
                self.rough_at = start;
            }
        }
        self.balance(image.len(), start);
        self.newest = start;
        self.waiting = Some((image, start));
        self.images += 1;
        Ok(true)
    }

    /// Marks the pixels that visibly changed, or with `refine` those that are visibly off,
    /// and returns their bounds.
    fn find_changes(&mut self, picture: &[u32], dirty: &Rect, first: bool, refine: bool, next: Option<&[u32]>) -> Option<Rect> {
        self.changed.clear();
        if first {
            self.changed.resize((dirty.w * dirty.h) as usize, true);
            return Some(*dirty);
        }
        let mut marks = vec![false; (dirty.w * dirty.h) as usize];
        for y in 0..dirty.h {
            let at = ((dirty.y + y) * self.w + dirty.x) as usize;
            let new = &picture[at..at + dirty.w as usize];
            let source = &self.source[at..at + dirty.w as usize];
            // Most rows are identical, and comparing them whole is very fast.
            if !refine && new == source {
                continue;
            }
            let shown = &self.shown[at..at + dirty.w as usize];
            let marks = &mut marks[(y * dirty.w) as usize..((y + 1) * dirty.w) as usize];
            for (((&n, &s), &d), mark) in new.iter().zip(source).zip(shown).zip(marks) {
                let same = if refine {
                    distance(n, d) <= if self.thrifty { const { squared(OFF) } } else { UNSEEN }
                } else {
                    n == s || distance(n, s) <= UNSEEN_SOURCE || (!self.dither && distance(n, d) <= UNSEEN)
                };
                *mark = !same;
            }
        }
        if let Some(next) = next.filter(|_| self.thrifty) {
            self.postpone(picture, next, dirty, &mut marks);
        }
        let (mut left, mut right, mut top, mut bottom) = (i32::MAX, 0, i32::MAX, 0);
        for (y, row) in (0..).zip(marks.chunks(dirty.w as usize)) {
            if let Some(from) = row.iter().position(|&m| m) {
                let to = row.iter().rposition(|&m| m).unwrap_or(from);
                (left, right) = (left.min(from as i32), right.max(to as i32 + 1));
                (top, bottom) = (top.min(y), y + 1);
            }
        }
        if right == 0 {
            return None;
        }
        // Keep only the marks inside the bounds.
        for y in top..bottom {
            let row = (y * dirty.w) as usize;
            self.changed.extend_from_slice(&marks[row + left as usize..row + right as usize]);
        }
        Some(Rect::new(dirty.x + left, dirty.y + top, right - left, bottom - top))
    }

    /// Unmarks 8x8 blocks that hardly look different from a normal distance and change
    /// again in the `next` picture, which then brings both changes at once.
    fn postpone(&mut self, picture: &[u32], next: &[u32], dirty: &Rect, marks: &mut [bool]) {
        const SIDE: i32 = 8;
        for y in (dirty.y / SIDE * SIDE..dirty.bottom()).step_by(SIDE as usize) {
            for x in (dirty.x / SIDE * SIDE..dirty.right()).step_by(SIDE as usize) {
                let block = Rect::new(x, y, SIDE, SIDE).intersect(dirty);
                let rows = |y: i32| {
                    let mark = ((y - dirty.y) * dirty.w + block.x - dirty.x) as usize;
                    ((y * self.w + block.x) as usize, mark..mark + block.w as usize)
                };
                let (mut changes, mut again) = (0, 0);
                for y in block.y..block.bottom() {
                    let (at, row) = rows(y);
                    for (i, _) in (at..).zip(&marks[row]).filter(|(_, &m)| m) {
                        changes += 1;
                        again += (next[i] != picture[i]) as i32;
                    }
                }
                if changes == 0 || again * 2 < changes {
                    continue;
                }
                // Difference to what is on display, by quarter and channel.
                let (mut off, mut bright) = ([[0; 3]; 4], 0);
                for y in block.y..block.bottom() {
                    for (x, i) in (block.x..block.right()).zip(rows(y).0..) {
                        let (new, old) = (channels(picture[i]), channels(self.shown[i]));
                        let quarter = &mut off[((y & 4) / 2 + (x & 4) / 4) as usize];
                        (0..3).for_each(|c| quarter[c] += new[c] - old[c]);
                        bright += new[1];
                    }
                }
                let most = (LATE + bright / (block.w * block.h) / 8).min(LATEST) * 16;
                if off.iter().flatten().all(|v| v.abs() <= most) {
                    for y in block.y..block.bottom() {
                        marks[rows(y).1].fill(false);
                    }
                    self.late = self.late.union(&block);
                }
            }
        }
    }

    /// Calls `f` with the canvas position and the mask position of each row of `area`.
    fn each_row(&mut self, area: &Rect, mut f: impl FnMut(&mut Self, usize, usize)) {
        for y in 0..area.h {
            let at = ((area.y + y) * self.w + area.x) as usize;
            f(self, at, (y * area.w) as usize);
        }
    }

    /// Chooses an index per pixel, updates what is on display and returns the encoded
    /// image, without its delay. `None` when no pixel ends up different.
    fn compress(&mut self, picture: &[u32], area: &Rect, palette: &mut Palette, own_table: bool, level: usize) -> Option<Vec<u8>> {
        let clear = if own_table { palette.colors.len() as u8 } else { CLEAR };
        // Dithering spreads an error of about the distance between palette colors.
        let strength = if self.dither { ((palette.fit.mean / 10.0).sqrt() * 3.0).min(40.0) } else { 0.0 };
        let mut pixels = std::mem::take(&mut self.pixels);
        pixels.clear();
        let mut any = false;
        let still = squared(LEVELS[level].still);
        let loss = Loss::new(&LEVELS[level], if level == 0 { QUICK } else { THOROUGH }, palette);
        self.each_row(area, |this, at, mask| {
            for x in 0..area.w as usize {
                let i = at + x;
                let color = if level > 0 && x > 0 && x + 1 < area.w as usize {
                    blended(picture[i - 1], picture[i], picture[i + 1])
                } else {
                    picture[i] & 0xff_ffff
                };
                let shown = this.shown[i];
                if this.changed[mask + x] {
                    let index = if strength > 0.0 {
                        palette.nearest(dithered(color, area.x as usize + x, (at - area.x as usize) / this.w as usize, strength))
                    } else {
                        palette.nearest(color)
                    };
                    let new = palette.colors[index as usize];
                    this.source[i] = picture[i];
                    // The first image has nothing under it to keep.
                    let keep = this.images > 0
                        && (new == shown || (!this.dither && distance(color, shown) <= distance(color, new)));
                    if !keep {
                        // Detail hides an error: the more a pixel differs from its
                        // neighbors, the more it may be off.
                        let left = if x > 0 { picture[i - 1] } else { picture[i] };
                        let up = if i >= this.w as usize { picture[i - this.w as usize] } else { picture[i] };
                        let difference = distance(color, left).min(distance(color, up));
                        let off = if difference == 0 { UNSEEN } else { still };
                        let same = if this.images > 0 && distance(color, shown) <= off { clear } else { index };
                        pixels.push(Choice { best: index, same, slack: Loss::slack(difference) });
                        any = true;
                        continue;
                    }
                }
                // Transparent, or the very color that is there: whichever compresses.
                let same = palette.nearest(shown);
                pixels.push(Choice { best: clear, same: if palette.colors[same as usize] == shown { same } else { clear }, slack: 0 });
            }
        });
        let mut image = None;
        if any {
            let mut b = Vec::with_capacity(1024 + pixels.len() / 8);
            b.push(0x2c);
            for v in [area.x, area.y, area.w, area.h] {
                b.extend((v as u16).to_le_bytes());
            }
            let mut depth = 8;
            if own_table {
                let entries = (palette.colors.len() + 1).next_power_of_two().max(4);
                depth = entries.trailing_zeros();
                b.push(0x80 | (depth - 1) as u8);
                put_colors(&mut b, &palette.colors, entries);
            } else {
                b.push(0);
            }
            let mut written = Vec::with_capacity(pixels.len());
            lzw(&mut b, &pixels, depth, Some(&loss), &mut written);
            let mut written = written.iter();
            self.each_row(area, |this, at, _| {
                for (shown, &index) in this.shown[at..at + area.w as usize].iter_mut().zip(&mut written) {
                    if index != clear {
                        *shown = palette.colors[index as usize];
                    }
                }
            });
            // The delay goes in front once it is known; the clear index is needed there.
            b.push(clear);
            image = Some(b);
        }
        self.pixels = pixels;
        image
    }

    fn write_header(&mut self, first: bool) -> Result<()> {
        let mut b = Vec::with_capacity(800);
        b.extend(b"GIF89a");
        b.extend((self.w as u16).to_le_bytes());
        b.extend((self.h as u16).to_le_bytes());
        b.extend([0xf7, 0, 0]); // a global table of 256 colors
        if let Some(p) = &self.global {
            put_colors(&mut b, &p.colors, 256);
        }
        // Repeat forever.
        b.extend(b"\x21\xff\x0bNETSCAPE2.0\x03\x01\x00\x00\x00");
        self.out.write_at(0, &b).map_err(|e| EngineError::io("writing the file", &e))?;
        if first {
            self.end = b.len() as u64;
        }
        Ok(())
    }

    /// Writes the image that was waiting, now that the next one starts at `next`.
    fn release(&mut self, next: u32) -> Result<()> {
        let Some((mut image, start)) = self.waiting.take() else { return Ok(()) };
        let clear = image.pop().unwrap_or(CLEAR);
        let mut left = next.saturating_sub(start).max(1);
        let mut b = Vec::with_capacity(image.len() + 32);
        control(&mut b, left.min(LONGEST), clear);
        b.append(&mut image);
        while left > LONGEST {
            // Over ten minutes without a change: repeat with an empty 1x1 image.
            left -= LONGEST;
            control(&mut b, left.min(LONGEST), 0);
            b.extend([0x2c, 0, 0, 0, 0, 1, 0, 1, 0, 0]);
            lzw(&mut b, &[Choice { best: 0, same: 0, slack: 0 }], 2, None, &mut Vec::new());
            self.images += 1;
        }
        self.out.write_at(self.end, &b).map_err(|e| {
            let _ = self.out.truncate(self.end);
            self.images -= 1;
            EngineError::io("writing the file", &e)
        })?;
        self.end += b.len() as u64;
        Ok(())
    }

    /// Ends the file, `duration` hundredths of a second long. `picture` is the last one.
    pub fn finish(mut self, picture: &[u32], duration: u32) -> (O, u64, u64, Option<EngineError>) {
        let mut error = self.leave(picture, duration).err();
        if let Some((area, start)) = self.skipped.take().filter(|_| error.is_none()) {
            error = self.write(picture, &area, start, false, None).err();
        }
        error = error.or(self.release(duration).err());
        if self.end > 0 {
            match self.out.write_at(self.end, &[0x3b]) {
                Ok(()) => self.end += 1,
                Err(e) => {
                    error.get_or_insert(EngineError::io("finishing the file", &e));
                }
            }
        }
        (self.out, self.images, self.end, error)
    }

    pub fn into_output(self) -> O {
        self.out
    }
}

/// Graphic control extension: keep the image, one transparent index, the delay.
fn control(b: &mut Vec<u8>, delay: u32, clear: u8) {
    b.extend([0x21, 0xf9, 4, 0b101]);
    b.extend((delay as u16).to_le_bytes());
    b.extend([clear, 0]);
}

fn put_colors(b: &mut Vec<u8>, colors: &[u32], entries: usize) {
    for i in 0..entries {
        let c = colors.get(i).copied().unwrap_or(0);
        b.extend([(c >> 16) as u8, (c >> 8) as u8, c as u8]);
    }
}

/// The color in the middle, mixed with the ones beside it that are almost the same.
fn blended(left: u32, color: u32, right: u32) -> u32 {
    // Beside an equal one it is a flat area or its edge, which stays crisp.
    if left == color || right == color {
        return color & 0xff_ffff;
    }
    let own = channels(color);
    let near = |c: u32| if distance(c, color) <= const { squared(GRAIN) } { channels(c) } else { own };
    let (left, right) = (near(left), near(right));
    (0..3).fold(0, |all, i| all << 8 | ((own[i] * 2 + left[i] + right[i] + 2) / 4) as u32)
}

/// Ordered dithering: the pattern depends only on the position, so still areas do not
/// shimmer from one image to the next.
fn dithered(color: u32, x: usize, y: usize, strength: f32) -> u32 {
    const BAYER: [[u8; 8]; 8] = [
        [0, 32, 8, 40, 2, 34, 10, 42],
        [48, 16, 56, 24, 50, 18, 58, 26],
        [12, 44, 4, 36, 14, 46, 6, 38],
        [60, 28, 52, 20, 62, 30, 54, 22],
        [3, 35, 11, 43, 1, 33, 9, 41],
        [51, 19, 59, 27, 49, 17, 57, 25],
        [15, 47, 7, 39, 13, 45, 5, 37],
        [63, 31, 55, 23, 61, 29, 53, 21],
    ];
    let shift = ((BAYER[y % 8][x % 8] as f32 + 0.5) / 64.0 - 0.5) * strength;
    let add = |c: u32| ((c & 255) as f32 + shift).round().clamp(0.0, 255.0) as u32;
    add(color >> 16) << 16 | add(color >> 8) << 8 | add(color)
}

const DICTIONARY: usize = 1 << 13;

/// No code; new codes start above 4.
const NONE: u16 = 0;

/// How hard to look for the longest sequence. More hardly makes anything smaller.
#[derive(Clone, Copy)]
struct Effort {
    /// Ways that are followed to their end.
    tries: usize,
    /// Similar colors to start with.
    starts: usize,
}

const THOROUGH: Effort = Effort { tries: 6, starts: 4 };

/// Finer images have shorter sequences, so many more searches.
const QUICK: Effort = Effort { tries: 3, starts: 2 };

/// Ways to go on that are kept.
const WAYS: usize = 6;

/// Similar colors that are looked at to find those.
const NEAR: usize = 12;

/// The sequences known so far, as a tree: each code continues another by one index.
struct Known {
    child: [u16; 4096],
    sibling: [u16; 4096],
    parent: [u16; 4096],
    first: [u8; 4096],
    last: [u8; 4096],
    /// The same by prefix and index. An entry is prefix code (12 bits), index (8), code
    /// (12), in open addressing; none is 0.
    table: Vec<u32>,
}

impl Known {
    fn new() -> Known {
        let mut last = [0; 4096];
        (0..256).for_each(|i| last[i] = i as u8);
        Known { child: [NONE; 4096], sibling: [NONE; 4096], parent: [NONE; 4096], first: last, last, table: vec![0; DICTIONARY] }
    }

    fn clear(&mut self) {
        self.child.fill(NONE);
        self.table.fill(0);
    }

    /// The code, or the free slot of the table.
    #[inline]
    fn find(&self, prefix: u16, index: u8) -> std::result::Result<u16, usize> {
        let key = (prefix as u32) << 8 | index as u32;
        let mut at = (key.wrapping_mul(0x9e37_79b1) >> 19) as usize;
        loop {
            match self.table[at] {
                0 => return Err(at),
                e if e >> 12 == key => return Ok((e & 0xfff) as u16),
                _ => at = (at + 1) % DICTIONARY,
            }
        }
    }

    fn add(&mut self, prefix: u16, index: u8, code: u16) {
        if let Err(slot) = self.find(prefix, index) {
            self.table[slot] = (prefix as u32) << 20 | (index as u32) << 12 | code as u32;
            self.sibling[code as usize] = self.child[prefix as usize];
            self.child[prefix as usize] = code;
            self.parent[code as usize] = prefix;
            self.first[code as usize] = self.first[prefix as usize];
            self.last[code as usize] = index;
        }
    }

    /// Appends the `length` indices that `code` stands for.
    fn spell(&self, mut code: u16, length: usize, to: &mut Vec<u8>) {
        let start = to.len();
        to.resize(start + length, 0);
        for index in to[start..].iter_mut().rev() {
            *index = self.last[code as usize];
            code = self.parent[code as usize];
        }
    }
}

/// A known sequence that looks like what comes next.
#[derive(Clone, Copy)]
struct Way {
    code: u16,
    length: usize,
    /// Running error in brightness.
    error: i32,
}

struct Search<'a> {
    pixels: &'a [Choice],
    loss: Option<&'a Loss>,
    ways: Vec<Way>,
}

impl Search<'_> {
    fn fits(&self, pixel: &Choice, index: u8) -> bool {
        index == pixel.best
            || index == pixel.same
            || pixel.slack > 0 && self.loss.is_some_and(|l| l.apart[pixel.best as usize * 256 + index as usize] <= l.limits[pixel.slack as usize])
    }

    /// The longest known sequence that looks like what starts at `at`.
    fn longest(&mut self, known: &Known, at: usize) -> (u16, usize) {
        let first = self.pixels[at];
        self.ways.clear();
        if let Some(loss) = self.loss.filter(|_| first.slack > 1) {
            let (row, limit) = (&loss.apart[first.best as usize * 256..][..256], loss.limits[first.slack as usize]);
            let near = loss.near[first.best as usize].iter().copied().take_while(|&index| row[index as usize] <= limit);
            for index in near.filter(|&index| index != first.same && known.child[index as usize] != NONE).take(loss.effort.starts) {
                let error = loss.light[index as usize] - loss.light[first.best as usize];
                self.ways.push(Way { code: index as u16, length: 1, error });
            }
            // The last one is followed first.
            self.ways.reverse();
        }
        if first.same != first.best {
            self.ways.push(Way { code: first.same as u16, length: 1, error: 0 });
        }
        let mut best = Way { code: first.best as u16, length: 1, error: 0 };
        self.ways.push(best);
        let (most, tries) = (self.ways.len() + WAYS, self.ways.len() + self.loss.map_or(QUICK, |l| l.effort).tries - 1);
        for _ in 0..tries {
            let Some(mut way) = self.ways.pop() else { break };
            // Follows one way to its end, noting the others on the go.
            while let Some(next) = self.pixels.get(at + way.length).and_then(|pixel| self.follow(known, way, pixel, most)) {
                way = next;
            }
            if way.length > best.length {
                best = way;
            }
        }
        (best.code, best.length)
    }

    /// Continues `way` with what is closest to `pixel`. Others that will do join `ways`.
    fn follow(&mut self, known: &Known, way: Way, pixel: &Choice, most: usize) -> Option<Way> {
        let length = way.length + 1;
        if pixel.slack == 0 && pixel.best == pixel.same {
            return known.find(way.code, pixel.best).ok().map(|code| Way { code, length, error: way.error / 2 });
        }
        let similar = self.loss.filter(|_| pixel.slack > 0).map(|l| (&l.apart[pixel.best as usize * 256..][..256], l.limits[pixel.slack as usize]));
        let (mut found, mut off) = (None, i32::MAX);
        let mut code = known.child[way.code as usize];
        while code != NONE {
            let index = known.last[code as usize];
            let d = match similar {
                _ if index == pixel.best => -1,
                _ if index == pixel.same => 0,
                Some((row, limit)) if row[index as usize] <= limit => row[index as usize],
                _ => i32::MAX,
            };
            if d < i32::MAX {
                if let Some(error) = self.loss.map_or(Some(0), |l| l.drift(pixel, index, way.error)) {
                    let mut other = Some(Way { code, length, error });
                    if d < off {
                        off = d;
                        std::mem::swap(&mut found, &mut other);
                    }
                    if let Some(other) = other.filter(|_| self.ways.len() < most) {
                        self.ways.push(other);
                    }
                }
            }
            code = known.sibling[code as usize];
        }
        found
    }
}

/// LZW in GIF's variable-width form. Of the known sequences that look like what comes
/// next, the longest is taken. `written` receives the indices it stands for.
fn lzw(out: &mut Vec<u8>, pixels: &[Choice], depth: u32, loss: Option<&Loss>, written: &mut Vec<u8>) {
    let depth = depth.max(2);
    out.push(depth as u8);
    let mut bits = Bits { out, block: Vec::with_capacity(255), hold: 0, held: 0 };
    let (clear, end) = (1u32 << depth, (1u32 << depth) + 1);
    let (mut width, mut next) = (depth + 1, end + 1);
    let mut known = Known::new();
    let mut search = Search { pixels, loss, ways: Vec::with_capacity(32) };
    let mut at = 0;
    // The code before, its length, and the code that its continuation gets.
    let mut previous: Option<(u16, usize, u16)> = None;
    bits.put(clear, width);
    while at < pixels.len() {
        let mut best = search.longest(&known, at);
        if let Some((code, length, entry)) = previous {
            // The entry that this very code completes: the one before and its first index.
            let again = known.first[code as usize];
            let start = written.len() - length;
            if length + 1 > best.1
                && at + length < pixels.len()
                && known.find(code, again).is_err()
                && (0..length).all(|i| search.fits(&pixels[at + i], written[start + i]))
                && search.fits(&pixels[at + length], again)
            {
                best = (entry, length + 1);
                known.add(code, again, entry);
            } else {
                known.add(code, known.first[best.0 as usize], entry);
            }
        }
        known.spell(best.0, best.1, written);
        bits.put(best.0 as u32, width);
        at += best.1;
        if at == pixels.len() {
            break;
        }
        if next < 4096 {
            previous = Some((best.0, best.1, next as u16));
            if next == 1 << width {
                width += 1;
            }
            next += 1;
        } else {
            bits.put(clear, width);
            known.clear();
            previous = None;
            (width, next) = (depth + 1, end + 1);
        }
    }
    // The decoder adds an entry after this code too, and may widen because of it.
    if next < 4096 && next == 1 << width {
        width += 1;
    }
    bits.put(end, width);
    bits.finish();
}

/// Packs codes, lowest bit first, into blocks of up to 255 bytes.
struct Bits<'a> {
    out: &'a mut Vec<u8>,
    block: Vec<u8>,
    hold: u32,
    held: u32,
}

impl Bits<'_> {
    #[inline]
    fn put(&mut self, code: u32, width: u32) {
        self.hold |= code << self.held;
        self.held += width;
        while self.held >= 8 {
            self.block.push(self.hold as u8);
            self.hold >>= 8;
            self.held -= 8;
            if self.block.len() == 255 {
                self.flush();
            }
        }
    }

    fn flush(&mut self) {
        if !self.block.is_empty() {
            self.out.push(self.block.len() as u8);
            self.out.append(&mut self.block);
        }
    }

    fn finish(mut self) {
        if self.held > 0 {
            self.block.push(self.hold as u8);
        }
        self.flush();
        self.out.push(0);
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::io;

    #[derive(Default)]
    struct Memory(Vec<u8>);

    impl Output for Memory {
        fn write_at(&mut self, offset: u64, data: &[u8]) -> io::Result<()> {
            let end = offset as usize + data.len();
            if self.0.len() < end {
                self.0.resize(end, 0);
            }
            self.0[offset as usize..end].copy_from_slice(data);
            Ok(())
        }

        fn truncate(&mut self, length: u64) -> io::Result<()> {
            self.0.truncate(length as usize);
            Ok(())
        }
    }

    struct Decoded {
        size: (usize, usize),
        /// Canvas after each image, and its delay.
        images: Vec<(Vec<u32>, u32)>,
        loops: bool,
        rects: Vec<Rect>,
    }

    /// A strict little decoder: panics on anything malformed.
    fn decode(d: &[u8]) -> Decoded {
        assert_eq!(&d[..6], b"GIF89a");
        let u16 = |at: usize| u16::from_le_bytes([d[at], d[at + 1]]) as usize;
        let size = (u16(6), u16(8));
        assert_eq!(d[10] & 0x87, 0x87);
        let table = |at: usize, n: usize| -> Vec<u32> {
            d[at..at + n * 3].chunks(3).map(|c| (c[0] as u32) << 16 | (c[1] as u32) << 8 | c[2] as u32).collect()
        };
        let global = table(13, 256);
        let mut at = 13 + 768;
        let mut out = Decoded { size, images: Vec::new(), loops: false, rects: Vec::new() };
        let mut canvas = vec![0x0100_0000u32; size.0 * size.1];
        let mut gce = None;
        loop {
            match d[at] {
                0x3b => {
                    assert_eq!(at + 1, d.len(), "data after the trailer");
                    return out;
                }
                0x21 if d[at + 1] == 0xf9 => {
                    assert_eq!((d[at + 2], d[at + 3], d[at + 7]), (4, 0b101, 0));
                    gce = Some((u16(at + 4) as u32, d[at + 6]));
                    at += 8;
                }
                0x21 => {
                    assert_eq!(&d[at + 2..at + 14], b"\x0bNETSCAPE2.0");
                    assert_eq!(&d[at + 14..at + 19], [3, 1, 0, 0, 0]);
                    out.loops = true;
                    at += 19;
                }
                0x2c => {
                    let (x, y, w, h, flags) = (u16(at + 1), u16(at + 3), u16(at + 5), u16(at + 7), d[at + 9]);
                    assert!(x + w <= size.0 && y + h <= size.1 && w > 0 && h > 0);
                    at += 10;
                    let colors = if flags & 0x80 != 0 {
                        let n = 2usize << (flags & 7);
                        at += n * 3;
                        table(at - n * 3, n)
                    } else {
                        global.clone()
                    };
                    let depth = d[at] as u32;
                    at += 1;
                    let mut data = Vec::new();
                    while d[at] != 0 {
                        data.extend(&d[at + 1..at + 1 + d[at] as usize]);
                        at += 1 + d[at] as usize;
                    }
                    at += 1;
                    let pixels = unlzw(&data, depth);
                    assert_eq!(pixels.len(), w * h);
                    let (delay, clear) = gce.take().expect("a control extension before each image");
                    for (i, p) in pixels.into_iter().enumerate() {
                        if p != clear {
                            canvas[(y + i / w) * size.0 + x + i % w] = colors[p as usize];
                        }
                    }
                    out.images.push((canvas.clone(), delay));
                    out.rects.push(Rect::new(x as i32, y as i32, w as i32, h as i32));
                }
                other => panic!("unknown block {other:#x} at {at}"),
            }
        }
    }

    fn unlzw(data: &[u8], depth: u32) -> Vec<u8> {
        let (clear, end) = (1usize << depth, (1usize << depth) + 1);
        let mut table: Vec<Vec<u8>> = Vec::new();
        let mut width = depth + 1;
        let (mut out, mut previous) = (Vec::new(), None::<Vec<u8>>);
        let mut bit = 0usize;
        loop {
            let mut code = 0usize;
            for i in 0..width as usize {
                code |= ((data[(bit + i) / 8] >> ((bit + i) % 8) & 1) as usize) << i;
            }
            bit += width as usize;
            if code == clear {
                table = (0..end + 1).map(|i| if i < clear { vec![i as u8] } else { vec![] }).collect();
                (width, previous) = (depth + 1, None);
                continue;
            }
            if code == end {
                assert_eq!(bit.div_ceil(8), data.len(), "unused data");
                return out;
            }
            let entry = match (&previous, table.get(code)) {
                (_, Some(e)) => e.clone(),
                (Some(p), None) if code == table.len() => [&p[..], &p[..1]].concat(),
                _ => panic!("bad code {code}"),
            };
            if let Some(mut p) = previous {
                if table.len() < 4096 {
                    p.push(entry[0]);
                    table.push(p);
                }
            }
            if table.len() == 1 << width && width < 12 {
                width += 1;
            }
            out.extend(&entry);
            previous = Some(entry);
        }
    }

    fn noise(seed: u32, count: usize, colors: u32) -> Vec<Choice> {
        let mut x = seed;
        (0..count)
            .map(|_| {
                x = x.wrapping_mul(1_664_525).wrapping_add(1_013_904_223);
                let v = ((x >> 16) % colors) as u8;
                Choice { best: v, same: v, slack: 0 }
            })
            .collect()
    }

    #[test]
    fn lzw_round_trip() {
        for depth in 2..=8 {
            // Every length up to where the dictionary restarts, to cover each border.
            for count in (1..300).chain([4000, 4093, 4094, 4095, 4096, 4097, 5000, 20_000, 70_000]) {
                for colors in [1, 3, 1 << depth] {
                    let pixels = noise(count as u32, count, colors);
                    let mut out = Vec::new();
                    lzw(&mut out, &pixels, depth, None, &mut Vec::new());
                    assert_eq!(out[0] as u32, depth);
                    let (mut at, mut data) = (1, Vec::new());
                    while out[at] != 0 {
                        data.extend(&out[at + 1..at + 1 + out[at] as usize]);
                        at += 1 + out[at] as usize;
                    }
                    assert_eq!(at + 1, out.len());
                    assert!(unlzw(&data, depth).iter().copied().eq(pixels.iter().map(|p| p.best)), "depth {depth}, {count} pixels");
                }
            }
        }
    }

    #[test]
    fn lzw_takes_the_alternative_that_compresses() {
        let plain: Vec<Choice> = noise(5, 40_000, 200);
        let free: Vec<Choice> = (0..40_000).map(|i| Choice { best: 7, same: if i % 2 == 0 { plain[i].best } else { 7 }, slack: 0 }).collect();
        let size = |p: &[Choice]| {
            let mut out = Vec::new();
            lzw(&mut out, p, 8, None, &mut Vec::new());
            out.len()
        };
        assert!(size(&free) * 10 < size(&plain));
    }

    const W: i32 = 64;
    const H: i32 = 48;
    const ALL: Rect = Rect { x: 0, y: 0, w: W, h: H };

    fn canvas(f: impl Fn(i32, i32) -> u32) -> Vec<u32> {
        (0..W * H).map(|i| f(i % W, i / W) | 0xff00_0000).collect()
    }

    fn encode(pictures: &[(Vec<u32>, u32)], end: u32, dither: bool) -> Decoded {
        encode_with(pictures, end, dither, |_| {}, Quality::High)
    }

    fn encode_with(pictures: &[(Vec<u32>, u32)], end: u32, dither: bool, before: impl Fn(&mut Encoder<Memory>), quality: Quality) -> Decoded {
        let mut e = Encoder::new(Memory::default(), W, H, dither, quality).unwrap();
        for (n, (p, start)) in pictures.iter().enumerate() {
            if n > 0 {
                e.leave(&pictures[n - 1].0, *start).unwrap();
            }
            before(&mut e);
            e.picture(p, &ALL, *start, pictures.get(n + 1).map(|p| &p.0[..])).unwrap();
        }
        let (out, images, bytes, error) = e.finish(&pictures[pictures.len() - 1].0, end);
        assert!(error.is_none());
        assert_eq!(bytes, out.0.len() as u64);
        let d = decode(&out.0);
        assert_eq!(d.images.len() as u64, images);
        d
    }

    #[test]
    fn exact_colors_tight_rectangles_and_delays() {
        let still = canvas(|x, y| if (x / 4 + y / 4) % 2 == 0 { 0x203040 } else { 0xe0d0c0 });
        let mut moved = still.clone();
        for (x, y) in [(10, 5), (13, 9)] {
            moved[(y * W + x) as usize] = 0xffff_0000;
        }
        let d = encode(&[(still.clone(), 0), (still.clone(), 5), (moved.clone(), 15), (moved.clone(), 20), (still.clone(), 33)], 40, false);
        assert_eq!((d.size, d.loops), ((W as usize, H as usize), true));
        // The repeated pictures became longer delays, and the total is exact.
        assert_eq!(d.images.iter().map(|i| i.1).collect::<Vec<_>>(), [15, 18, 7]);
        assert_eq!(d.rects, [ALL, Rect::new(10, 5, 4, 5), Rect::new(10, 5, 4, 5)]);
        for (image, expected) in d.images.iter().zip([&still, &moved, &still]) {
            assert!(image.0.iter().zip(expected.iter()).all(|(a, b)| *a == b & 0xff_ffff));
        }
    }

    #[test]
    fn many_colors_stay_close_over_time() {
        // Moving gradients with thousands of colors, which need new palettes on the way.
        let picture = |t: i32| canvas(move |x, y| {
            let hue = (t * 9) as u32;
            ((x * 4 + t) as u32 & 255) << 16 | ((y * 5) as u32 & 255) << 8 | (((x + y) * 2) as u32 + hue) & 255
        });
        for dither in [false, true] {
            let pictures: Vec<_> = (0..30).map(|t| (picture(t), t as u32 * 5)).collect();
            let d = encode(&pictures, 150, dither);
            assert_eq!(d.images.len(), 30);
            for (n, ((shown, _), (wanted, _))) in d.images.iter().zip(&pictures).enumerate() {
                let sum: f64 = shown.iter().zip(wanted).map(|(a, b)| distance(*a, *b) as f64 / 10.0).sum();
                let rms = (sum / shown.len() as f64).sqrt();
                assert!(rms < if dither { 24.0 } else { 14.0 }, "image {n}, dither {dither}: off by {rms:.1} levels");
            }
        }
    }

    #[test]
    fn unseen_noise_is_ignored_but_a_slow_fade_is_not() {
        let flat = |v: u32| canvas(move |_, _| v * 0x01_0101);
        let noisy = |t: i32| canvas(move |x, y| (100 + ((x * 7 + y * 3 + t * 5) % 3) as u32) * 0x01_0101);
        let pictures: Vec<_> = (0..20).map(|t| (noisy(t), t as u32 * 5)).collect();
        assert_eq!(encode(&pictures, 100, false).images.len(), 1);

        // One level per picture: each step is invisible, the sum is not.
        let pictures: Vec<_> = (0..60).map(|t| (flat(100 + t), t * 5)).collect();
        let d = encode(&pictures, 300, false);
        assert!(d.images.len() > 10);
        let mut time = 0;
        let mut shown = d.images.iter();
        let mut current = shown.next().unwrap();
        let mut until = current.1;
        for (p, start) in &pictures {
            while *start >= until {
                current = shown.next().unwrap();
                until += current.1;
            }
            assert!(distance(current.0[0], p[0]) <= UNSEEN, "at {start}");
            time = *start;
        }
        assert_eq!((time, d.images.iter().map(|i| i.1).sum::<u32>()), (295, 300));
    }

    fn error(shown: &[u32], wanted: &[u32]) -> f64 {
        let sum: f64 = shown.iter().zip(wanted).map(|(a, b)| distance(*a, *b) as f64 / 10.0).sum();
        (sum / shown.len() as f64).sqrt()
    }

    /// The same between the means of 4x4 areas, which is what the eye sees of fine detail.
    fn error_from_afar(shown: &[u32], wanted: &[u32]) -> f64 {
        let small = |p: &[u32]| -> Vec<u32> {
            let mean = |x: i32, y: i32, shift: u32| (0..16).map(|i| p[((y * 4 + i / 4) * W + x * 4 + i % 4) as usize] >> shift & 255).sum::<u32>() / 16;
            (0..W * H / 16).map(|i| (i % (W / 4), i / (W / 4))).map(|(x, y)| mean(x, y, 16) << 16 | mean(x, y, 8) << 8 | mean(x, y, 0)).collect()
        };
        error(&small(shown), &small(wanted))
    }

    #[test]
    fn similar_colors_make_it_smaller_and_stay_close() {
        let mut seed = 9u32;
        let mut grain = || {
            seed = seed.wrapping_mul(1_664_525).wrapping_add(1_013_904_223);
            (seed >> 16) % 12
        };
        let photo: Vec<u32> = (0..W * H).map(|i| ((i % W * 3) as u32 + grain()) * 0x01_0101).collect();
        let size = |level: usize| {
            let mut e = Encoder::new(Memory::default(), W, H, false, Quality::Balanced).unwrap();
            e.level = level;
            e.picture(&photo, &ALL, 0, None).unwrap();
            let (out, _, bytes, _) = e.finish(&photo, 5);
            (bytes, error(&decode(&out.0).images[0].0, &photo))
        };
        let (exact, coarse) = (size(0), size(4));
        assert!(coarse.0 * 10 < exact.0 * 9, "{exact:?} {coarse:?}");
        assert!(coarse.1 < 12.0, "{coarse:?}");
        // Flat areas keep their exact color at any level.
        let flat = canvas(|x, y| if (x / 9 + y / 7) % 2 == 0 { 0xf6f7fb } else { 0xffffff });
        let mut e = Encoder::new(Memory::default(), W, H, false, Quality::Balanced).unwrap();
        e.level = 4;
        e.picture(&flat, &ALL, 0, None).unwrap();
        assert!(error(&decode(&e.finish(&flat, 5).0 .0).images[0].0, &flat) < 1.0);
    }

    #[test]
    fn pressure_halves_the_rate_and_a_still_picture_gets_refined() {
        let picture = |t: i32| canvas(move |x, y| {
            let v = |a: i32, b: i32| (((x * a + y * b + t * 7) as f32 * 0.05).sin() * 100.0 + 120.0) as u32;
            v(3, 1) << 16 | v(1, 4) << 8 | v(2, 3)
        });
        let mut pictures: Vec<_> = (0..20).map(|t| (picture(t), t as u32 * 5)).collect();
        // The canvas is too small to ever reach the budget.
        let press = |e: &mut Encoder<Memory>| (e.level, e.ahead) = (4, BUDGET * PATIENCE);
        let d = encode_with(&pictures, 200, false, press, Quality::Balanced);
        let delays: Vec<_> = d.images.iter().map(|i| i.1).collect();
        assert!(delays[..delays.len() - 3].iter().all(|&d| d == 10), "{delays:?}");
        assert_eq!(delays.iter().sum::<u32>(), 200);
        let last = &d.images[d.images.len() - 1].0;
        let before = &d.images[d.images.len() - 2].0;
        assert!(error(last, &pictures[19].0) < error(before, &pictures[19].0));
        // The very last picture is shown even when the recording ends right after it.
        pictures.truncate(18);
        let d = encode_with(&pictures, 90, false, press, Quality::Balanced);
        let off = error_from_afar(&d.images[d.images.len() - 1].0, &pictures[17].0);
        assert!(off < 14.0, "off by {off:.1} levels");
        // The better quality leaves nothing out.
        assert_eq!(encode_with(&pictures, 90, false, press, Quality::High).images.len(), 18);
    }

    #[test]
    fn what_changes_again_waits_and_nothing_is_forgotten() {
        let grey = |v: u32| v * 0x01_0101;
        // The left half flickers a little and then stops; the right one changes once, by
        // the same little, together with the first flicker.
        let picture = |left: u32, right: u32| canvas(move |x, _| grey(if x < W / 2 { left } else { right }));
        let pictures = [(picture(100, 100), 0), (picture(108, 108), 5), (picture(100, 108), 10), (picture(140, 108), 15)];
        let d = encode_with(&pictures, 60, false, |_| {}, Quality::Balanced);
        // Only the right half was worth writing at once.
        assert_eq!(d.rects[1], Rect::new(W / 2, 0, W / 2, H));
        assert!(error(&d.images[d.images.len() - 1].0, &pictures[3].0) < 1.0);
        // The better quality writes everything when it happens.
        assert_eq!(encode_with(&pictures, 60, false, |_| {}, Quality::High).rects[1], ALL);
    }

    #[test]
    fn a_late_change_outside_the_next_dirty_area_still_arrives() {
        // Half of each block changes again, the other half does not, and only the first
        // half is reported as dirty.
        let picture = |even: u32, odd: u32| canvas(move |_, y| (if y % 2 == 0 { even } else { odd }) * 0x01_0101);
        let (a, b, c) = (picture(100, 100), picture(110, 110), picture(120, 110));
        let mut e = Encoder::new(Memory::default(), W, H, false, Quality::Balanced).unwrap();
        e.picture(&a, &ALL, 0, Some(&b)).unwrap();
        e.picture(&b, &ALL, 5, Some(&c)).unwrap();
        assert_eq!(e.images, 1);
        e.picture(&c, &Rect::new(0, 0, W, 1), 10, None).unwrap();
        let d = decode(&e.finish(&c, 15).0 .0);
        assert!(error(&d.images[d.images.len() - 1].0, &c) < 4.0);
    }

    #[test]
    fn edges_between_similar_flat_colors_are_not_blended() {
        let (a, b) = (0x202020, 0x282828);
        assert_eq!((blended(a, a, b), blended(a, b, b), blended(a, a, a)), (a, b, a));
        // Grain is, and a real edge is not.
        assert_eq!(blended(0x202020, 0x242424, 0x202020), 0x222222);
        assert_eq!(blended(0x202020, 0xf0f0f0, 0x202020), 0xf0f0f0);
    }

    #[test]
    fn very_long_stills_are_split() {
        let d = encode(&[(canvas(|_, _| 1), 0), (canvas(|_, _| 0xffffff), 200_000)], 200_005, false);
        assert_eq!(d.images.iter().map(|i| i.1).collect::<Vec<_>>(), [65_535, 65_535, 65_535, 3_395, 5]);
        assert_eq!(d.images[3].0[0], 1);
    }

    #[test]
    fn new_colors_join_the_header_when_there_is_room() {
        let mut e = Encoder::new(Memory::default(), W, H, false, Quality::High).unwrap();
        e.picture(&canvas(|_, _| 0x202020), &ALL, 0, None).unwrap();
        e.picture(&canvas(|x, _| if x < 9 { 0xff0000 } else { 0x202020 }), &ALL, 5, None).unwrap();
        assert_eq!(e.global.as_ref().unwrap().colors, [0x202020, 0xff0000]);
        assert!(e.local.is_none());
        let d = decode(&e.finish(&canvas(|x, _| if x < 9 { 0xff0000 } else { 0x202020 }), 10).0 .0);
        assert_eq!((d.images[1].0[0], d.images[1].0[20]), (0xff0000, 0x202020));
    }
}
