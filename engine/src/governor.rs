//! Holds the bit rate under the peak at constant quality. Encoders accept a peak limit
//! and may ignore it: with NVIDIA's, a grainy full-screen scene reached five times ours,
//! which players cannot follow. Everything else never gets near it and is left alone.

use crate::clock::SECOND;

/// How often the rate is looked at.
const WINDOW: i64 = SECOND / 4;

/// How much the value goes down for each doubling over the peak. In NVIDIA's scale, about
/// 3.6 is one step of QP (3.2 in `quantizer`), and four steps halve the rate.
const PER_DOUBLING: f64 = 14.0;

/// The most it goes down in one window. Fine grain vanishes all at once below some value,
/// and a longer step would fall past it.
const STEP: f64 = 6.0;

/// How fast it comes back, per window, once there is room: slowly, so that the picture
/// does not pump between two qualities.
const RECOVERY: f64 = 2.0;

/// Below this part of the peak there is room.
const ROOM: f64 = 0.75;

pub struct Governor {
    /// The value asked for, never exceeded, and the lowest it may go to.
    asked: f64,
    floor: f64,
    peak: f64,
    level: f64,
    set: u32,
    since: Option<i64>,
    bits: f64,
}

impl Governor {
    pub fn new(asked: u32, floor: u32, peak: u32) -> Governor {
        let asked_f = asked as f64;
        Governor { asked: asked_f, floor: asked_f.min(floor as f64), peak: peak as f64, level: asked_f, set: asked, since: None, bits: 0.0 }
    }

    /// Counts an encoded frame shown at `time`. Returns the new value when it changes.
    pub fn frame(&mut self, bytes: usize, time: i64) -> Option<u32> {
        let since = *self.since.get_or_insert(time);
        let elapsed = time - since;
        if elapsed >= WINDOW {
            let load = self.bits * SECOND as f64 / elapsed as f64 / self.peak;
            if load > 1.0 {
                self.level -= (PER_DOUBLING * load.log2()).min(STEP);
            } else if load < ROOM {
                self.level += RECOVERY;
            }
            self.level = self.level.clamp(self.floor, self.asked);
            self.since = Some(time);
            self.bits = 0.0;
        }
        self.bits += bytes as f64 * 8.0;
        let level = self.level.round() as u32;
        (level != self.set).then(|| {
            self.set = level;
            level
        })
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    const PEAK: u32 = 60_000_000;

    /// Feeds `seconds` at 60 fps, with a picture that costs `rate` at the value asked for,
    /// and returns the rate of the last second.
    fn run(g: &mut Governor, start: i64, seconds: i64, rate: f64) -> f64 {
        let mut last = 0.0;
        for i in 0..seconds * 60 {
            let now = rate * 2f64.powf((g.set as f64 - g.asked) / PER_DOUBLING);
            g.frame((now / 60.0 / 8.0) as usize, start + i * SECOND / 60);
            if i >= (seconds - 1) * 60 {
                last += now / 60.0;
            }
        }
        last
    }

    #[test]
    fn an_ordinary_recording_keeps_the_value() {
        let mut g = Governor::new(90, 55, PEAK);
        run(&mut g, 0, 5, 40e6);
        assert_eq!(g.set, 90);
    }

    #[test]
    fn one_large_key_frame_is_not_a_reason() {
        let mut g = Governor::new(90, 55, PEAK);
        assert_eq!(g.frame(900_000, 0), None);
        for i in 1..120 {
            assert_eq!(g.frame(500, i * SECOND / 60), None);
        }
    }

    #[test]
    fn a_heavy_scene_comes_under_the_peak_and_the_value_returns_after_it() {
        let mut g = Governor::new(90, 55, PEAK);
        let rate = run(&mut g, 0, 4, 200e6);
        assert!(rate <= PEAK as f64 * 1.05, "{rate}");
        assert!(rate >= PEAK as f64 * 0.6, "{rate}");
        run(&mut g, 4 * SECOND, 12, 5e6);
        assert_eq!(g.set, 90);
    }

    #[test]
    fn never_below_the_floor_nor_above_what_was_asked() {
        let mut g = Governor::new(90, 55, PEAK);
        run(&mut g, 0, 5, 1e10);
        assert_eq!(g.set, 55);
        let mut low = Governor::new(40, 55, PEAK);
        run(&mut low, 0, 5, 1e10);
        assert_eq!(low.set, 40);
    }
}
