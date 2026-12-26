//! Choosing and using up to 255 colors for a set of pixels.

/// Colors are 0x00RRGGBB; the top byte is ignored.
pub fn channels(c: u32) -> [i32; 3] {
    [(c >> 16 & 255) as i32, (c >> 8 & 255) as i32, (c & 255) as i32]
}

/// How much each channel matters to the eye, in tenths.
const WEIGHTS: [i32; 3] = [3, 5, 2];

/// Squared distance, ten times the one of an equal difference in every channel.
#[inline]
pub fn distance(a: u32, b: u32) -> i32 {
    let (a, b) = (channels(a), channels(b));
    let (r, g, b) = (a[0] - b[0], a[1] - b[1], a[2] - b[2]);
    WEIGHTS[0] * r * r + WEIGHTS[1] * g * g + WEIGHTS[2] * b * b
}

/// Pixels of one color, or of one small cell of colors when there are too many.
#[derive(Clone, Copy, Default)]
pub struct Cell {
    pub count: u32,
    key: u32,
    sum: [u32; 3],
}

impl Cell {
    pub fn color(&self) -> u32 {
        let mean = |s: u32| (s + self.count / 2) / self.count;
        mean(self.sum[0]) << 16 | mean(self.sum[1]) << 8 | mean(self.sum[2])
    }
}

/// Counts colors. Exact while there are few; coarser, 1 bit per channel at a time, when
/// there are more than `LIMIT`.
pub struct Histogram {
    slots: Vec<u32>,
    pub cells: Vec<Cell>,
    mask: u32,
    last: usize,
}

const SLOTS: usize = 1 << 16;
const LIMIT: usize = 1 << 15;

fn hash(key: u32) -> usize {
    (key.wrapping_mul(0x9e37_79b1) >> 16) as usize
}

impl Histogram {
    pub fn new() -> Histogram {
        Histogram { slots: vec![0; SLOTS], cells: Vec::new(), mask: 0xff_ffff, last: 0 }
    }

    pub fn clear(&mut self) {
        // Only the used slots, so that a tiny frame costs a tiny amount.
        if self.cells.len() < 2048 {
            for c in &self.cells {
                let mut at = hash(c.key);
                while self.slots[at] != 0 {
                    self.slots[at] = 0;
                    at = (at + 1) % SLOTS;
                }
            }
        } else {
            self.slots.fill(0);
        }
        self.cells.clear();
        self.mask = 0xff_ffff;
        self.last = usize::MAX;
    }

    #[inline]
    pub fn add(&mut self, color: u32) {
        let key = color & self.mask;
        // Neighbors are usually equal.
        if let Some(c) = self.cells.get_mut(self.last).filter(|c| c.key == key) {
            c.count += 1;
            (0..3).for_each(|i| c.sum[i] += channels(color)[i] as u32);
            return;
        }
        let c = channels(color).map(|v| v as u32);
        self.merge(Cell { count: 1, key, sum: c });
        if self.cells.len() > LIMIT {
            self.coarsen();
        }
    }

    fn merge(&mut self, cell: Cell) {
        let mut at = hash(cell.key);
        loop {
            match self.slots[at] {
                0 => {
                    self.cells.push(cell);
                    self.slots[at] = self.cells.len() as u32;
                    self.last = self.cells.len() - 1;
                    return;
                }
                n => {
                    let found = &mut self.cells[n as usize - 1];
                    if found.key == cell.key {
                        found.count += cell.count;
                        (0..3).for_each(|i| found.sum[i] += cell.sum[i]);
                        self.last = n as usize - 1;
                        return;
                    }
                }
            }
            at = (at + 1) % SLOTS;
        }
    }

    fn coarsen(&mut self) {
        self.mask = (self.mask << 1) & self.mask & 0xfe_fefe;
        self.slots.fill(0);
        for mut c in std::mem::take(&mut self.cells) {
            c.key &= self.mask;
            self.merge(c);
        }
    }
}

/// How well a palette shows a set of pixels.
#[derive(Clone, Copy, Debug, Default)]
pub struct Fit {
    /// Mean squared distance.
    pub mean: f32,
    /// Share of pixels with an error that shows.
    pub visible: f32,
    /// Pixels with a plainly wrong color.
    pub wrong: u32,
}

/// Squared distances: 7 levels off in every channel, and 24.
const VISIBLE: i32 = 10 * 7 * 7;
const WRONG: i32 = 10 * 24 * 24;

pub struct Palette {
    pub colors: Vec<u32>,
    /// Quality on the pixels that it was made for.
    pub fit: Fit,
    /// Indices by ascending green, which makes the search short.
    order: Vec<(i32, u8)>,
    /// Direct-mapped: color + 1 in the high bits, index in the low ones.
    cache: Vec<u64>,
}

const CACHE: usize = 1 << 14;

impl Palette {
    pub fn from_colors(colors: Vec<u32>) -> Palette {
        assert!(!colors.is_empty() && colors.len() <= 256);
        let mut p = Palette { colors, fit: Fit::default(), order: Vec::new(), cache: vec![0; CACHE] };
        p.index();
        p
    }

    fn index(&mut self) {
        self.order = self.colors.iter().enumerate().map(|(i, &c)| (channels(c)[1], i as u8)).collect();
        self.order.sort_unstable();
        self.cache.fill(0);
    }

    pub fn extend(&mut self, colors: impl Iterator<Item = u32>) {
        self.colors.extend(colors);
        self.index();
    }

    /// Index of the closest color.
    #[inline]
    pub fn nearest(&mut self, color: u32) -> u8 {
        let color = color & 0xff_ffff;
        let slot = hash(color) >> 2;
        let entry = self.cache[slot];
        if entry >> 8 == color as u64 + 1 {
            return entry as u8;
        }
        let index = self.search(color);
        self.cache[slot] = (color as u64 + 1) << 8 | index as u64;
        index
    }

    fn search(&self, color: u32) -> u8 {
        let g = channels(color)[1];
        let start = self.order.partition_point(|o| o.0 < g);
        let (mut below, mut above) = (start, start);
        let (mut best, mut index) = (i32::MAX, 0);
        // Walks away from the color's green in both directions until green alone is
        // farther than the best match.
        loop {
            let mut moved = false;
            if above < self.order.len() {
                let (og, i) = self.order[above];
                if WEIGHTS[1] * (og - g) * (og - g) < best {
                    let d = distance(color, self.colors[i as usize]);
                    if d < best {
                        (best, index) = (d, i);
                    }
                    above += 1;
                    moved = true;
                } else {
                    above = self.order.len();
                }
            }
            if below > 0 {
                let (og, i) = self.order[below - 1];
                if WEIGHTS[1] * (og - g) * (og - g) < best {
                    let d = distance(color, self.colors[i as usize]);
                    if d < best {
                        (best, index) = (d, i);
                    }
                    below -= 1;
                    moved = true;
                } else {
                    below = 0;
                }
            }
            if !moved {
                return index;
            }
        }
    }

    pub fn measure(&mut self, cells: &[Cell]) -> Fit {
        let (mut total, mut sum, mut visible, mut wrong) = (0u64, 0f64, 0u64, 0u32);
        for c in cells {
            let color = c.color();
            let index = self.nearest(color);
            let d = distance(color, self.colors[index as usize]);
            total += c.count as u64;
            sum += d as f64 * c.count as f64;
            if d > VISIBLE {
                visible += c.count as u64;
            }
            if d > WRONG {
                wrong = wrong.saturating_add(c.count);
            }
        }
        let total = total.max(1) as f64;
        Fit { mean: (sum / total) as f32, visible: (visible as f64 / total) as f32, wrong }
    }

    /// Whether these pixels look as good with this palette as the ones it was made for.
    pub fn suits(&mut self, cells: &[Cell]) -> bool {
        let f = self.measure(cells);
        // Below 2 levels on average nobody can tell.
        f.mean <= (self.fit.mean * 1.3).max(40.0) && f.visible <= (self.fit.visible * 1.3).max(0.002) && f.wrong <= (self.fit.wrong * 2).max(8)
    }

    /// Makes the best palette of at most `size` colors for the cells.
    pub fn build(cells: &[Cell], size: usize) -> Palette {
        if cells.len() <= size {
            // Few colors: nothing to approximate.
            return Palette::from_colors(cells.iter().map(|c| c.color()).collect());
        }
        let mut points: Vec<Point> = cells
            .iter()
            .map(|c| Point { at: channels(c.color()).map(|v| v as f32), weight: (c.count as f32).powf(EMPHASIS) })
            .collect();
        let mut boxes = vec![Group::new(&points, 0, points.len())];
        while boxes.len() < size {
            let Some((worst, _)) = boxes
                .iter()
                .enumerate()
                .filter(|(_, b)| b.error > 0.0)
                .max_by(|a, b| a.1.error.total_cmp(&b.1.error))
            else {
                break;
            };
            let b = boxes.swap_remove(worst);
            let middle = b.split(&mut points);
            boxes.push(Group::new(&points, b.from, middle));
            boxes.push(Group::new(&points, middle, b.to));
        }
        let round = |m: [f32; 3]| m.map(|v| (v + 0.5) as u32).iter().fold(0, |all, v| all << 8 | v.min(&255));
        let mut palette = Palette::from_colors(boxes.iter().map(|b| round(b.mean)).collect());

        // Splitting leaves the borders between groups slightly off; two rounds of
        // k-means settle them.
        for _ in 0..2 {
            let mut sums = vec![([0f32; 3], 0f32); palette.colors.len()];
            for p in &points {
                let color = p.at.iter().fold(0, |all, v| all << 8 | *v as u32);
                let s = &mut sums[palette.nearest(color) as usize];
                (0..3).for_each(|i| s.0[i] += p.at[i] * p.weight);
                s.1 += p.weight;
            }
            for (color, (sum, weight)) in palette.colors.iter_mut().zip(sums) {
                if weight > 0.0 {
                    *color = round(sum.map(|v| v / weight));
                }
            }
            palette.index();
        }
        palette.fit = palette.measure(cells);
        palette
    }
}

/// Below 1, small details get more of the palette than their area alone would earn.
const EMPHASIS: f32 = 0.8;

struct Point {
    at: [f32; 3],
    weight: f32,
}

/// A run of `points` that will share one color.
struct Group {
    from: usize,
    to: usize,
    mean: [f32; 3],
    /// Total squared error, and the channel that contributes most to it.
    error: f32,
    axis: usize,
}

impl Group {
    fn new(points: &[Point], from: usize, to: usize) -> Group {
        let (mut sum, mut square, mut weight) = ([0f64; 3], [0f64; 3], 0f64);
        for p in &points[from..to] {
            let w = p.weight as f64;
            weight += w;
            for i in 0..3 {
                sum[i] += p.at[i] as f64 * w;
                square[i] += (p.at[i] as f64).powi(2) * w;
            }
        }
        let mean = sum.map(|s| s / weight.max(1e-9));
        let spread: [f64; 3] =
            std::array::from_fn(|i| ((square[i] - mean[i] * sum[i]) * WEIGHTS[i] as f64).max(0.0));
        let axis = (0..3).fold(0, |a, i| if spread[i] > spread[a] { i } else { a });
        let single = to - from < 2;
        Group { from, to, mean: mean.map(|m| m as f32), error: if single { 0.0 } else { spread.iter().sum::<f64>() as f32 }, axis }
    }

    /// Partitions the run at the mean of its widest channel and returns the border.
    fn split(&self, points: &mut [Point]) -> usize {
        let run = &mut points[self.from..self.to];
        let (mut left, mut right) = (0, run.len());
        while left < right {
            if run[left].at[self.axis] <= self.mean[self.axis] {
                left += 1;
            } else {
                right -= 1;
                run.swap(left, right);
            }
        }
        // Rounding can put everything on one side.
        self.from + left.clamp(1, run.len() - 1)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn histogram(colors: impl Iterator<Item = u32>) -> Histogram {
        let mut h = Histogram::new();
        h.clear();
        colors.for_each(|c| h.add(c));
        h
    }

    #[test]
    fn few_colors_are_kept_exactly() {
        let h = histogram((0..3000).map(|i| [0x102030, 0xffffff, 0x000001][i % 3]));
        assert_eq!(h.cells.iter().map(|c| (c.color(), c.count)).collect::<Vec<_>>(), [(0x102030, 1000), (0xffffff, 1000), (1, 1000)]);
        let mut p = Palette::build(&h.cells, 255);
        assert_eq!(p.colors.len(), 3);
        assert_eq!(p.measure(&h.cells).mean, 0.0);
    }

    #[test]
    fn many_colors_stay_close() {
        // A photo-like cloud of 200 thousand different colors.
        let mut x = 1u32;
        let mut next = || {
            x = x.wrapping_mul(1_664_525).wrapping_add(1_013_904_223);
            x >> 8
        };
        let colors: Vec<u32> = (0..200_000).map(|_| next() & 0x7f_3f7f).collect();
        let h = histogram(colors.iter().copied());
        assert!(h.cells.len() <= LIMIT);
        assert_eq!(h.cells.iter().map(|c| c.count).sum::<u32>(), 200_000);
        let mut p = Palette::build(&h.cells, 255);
        assert_eq!(p.colors.len(), 255);
        assert!(p.fit.mean < 10.0 * 81.0, "{:?}", p.fit);
        assert!(p.suits(&h.cells));
    }

    #[test]
    fn a_small_detail_gets_its_color() {
        // 40 red pixels in a large smooth gradient.
        let gradient = (0..300_000u32).map(|i| (((i % 256) * 0x01_0101) & 0xfc_fffe) | ((i % 7) << 1));
        let h = histogram(gradient.chain(std::iter::repeat_n(0xff0000, 40)));
        let mut p = Palette::build(&h.cells, 255);
        let i = p.nearest(0xff0000);
        assert!(distance(p.colors[i as usize], 0xff0000) < VISIBLE, "{:06x}", p.colors[i as usize]);
    }

    #[test]
    fn nearest_agrees_with_a_full_search() {
        let colors: Vec<u32> = (0..200u32).map(|i| i.wrapping_mul(0x9e37_79b1) >> 8).collect();
        let mut p = Palette::from_colors(colors.clone());
        for i in 0..5000u32 {
            let c = i.wrapping_mul(0x85eb_ca77) >> 8;
            let best = colors.iter().map(|&o| distance(o, c)).min().unwrap();
            for _ in 0..2 {
                let found = p.nearest(c);
                assert_eq!(distance(colors[found as usize], c), best);
            }
        }
    }

    #[test]
    fn a_new_color_does_not_suit() {
        let mut p = Palette::build(&histogram((0..1000).map(|i| i % 200)).cells, 255);
        assert!(p.suits(&histogram((0..1000).map(|i| i % 100)).cells));
        assert!(!p.suits(&histogram((0..1000).map(|i| if i < 50 { 0xff0000 } else { 3 })).cells));
    }
}
