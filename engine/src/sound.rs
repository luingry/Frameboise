//! Sound without devices: sample formats, resampling to 48 kHz and placing what each
//! device delivers on the timeline of the recording.

use crate::clock::{Clock, SECOND};

pub const RATE: u32 = 48_000;
pub type Frame = [f32; 2];

/// 100 ns units to a position in samples.
pub fn position(hns: i64) -> f64 {
    hns as f64 * RATE as f64 / SECOND as f64
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Sample {
    Float,
    /// Signed integers of 2, 3 or 4 bytes.
    Integer(usize),
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct Format {
    pub sample: Sample,
    pub channels: usize,
    pub rate: u32,
    /// Speaker of each channel, as SPEAKER_* bits; 0 when unknown.
    pub speakers: u32,
}

impl Format {
    pub fn frame_bytes(&self) -> usize {
        self.channels * if let Sample::Integer(n) = self.sample { n } else { 4 }
    }

    /// How much each channel adds to the left and to the right.
    fn gains(&self) -> Vec<Frame> {
        const HALF: f32 = std::f32::consts::FRAC_1_SQRT_2;
        if self.channels == 1 {
            return vec![[1.0, 1.0]];
        }
        let known = self.speakers.count_ones() as usize == self.channels;
        let mut bits = (0..32).filter(|b| self.speakers >> b & 1 == 1);
        let mut gains: Vec<Frame> = (0..self.channels)
            .map(|c| match if known { bits.next() } else { Some(c as u32).filter(|&c| c < 2) } {
                Some(0) => [1.0, 0.0],              // front left
                Some(1) => [0.0, 1.0],              // front right
                Some(2 | 8) => [HALF, HALF],        // front and back center
                Some(4 | 6 | 9) => [HALF, 0.0],     // back left, front left of center, side left
                Some(5 | 7 | 10) => [0.0, HALF],    // the same on the right
                _ => [0.0, 0.0],                    // subwoofer, height channels
            })
            .collect();
        // Never louder than the loudest channel could be.
        let total = gains.iter().map(|g| g[0]).sum::<f32>().max(gains.iter().map(|g| g[1]).sum());
        if total > 1.0 {
            gains.iter_mut().flatten().for_each(|g| *g /= total);
        }
        gains
    }

    /// Reads interleaved samples as stereo.
    pub fn stereo(&self, data: &[u8]) -> Vec<Frame> {
        let gains = self.gains();
        let size = self.frame_bytes() / self.channels;
        let read = |b: &[u8]| match self.sample {
            Sample::Float => f32::from_le_bytes([b[0], b[1], b[2], b[3]]),
            Sample::Integer(2) => i16::from_le_bytes([b[0], b[1]]) as f32 / 32_768.0,
            Sample::Integer(3) => (i32::from_le_bytes([0, b[0], b[1], b[2]]) >> 8) as f32 / 8_388_608.0,
            Sample::Integer(_) => i32::from_le_bytes([b[0], b[1], b[2], b[3]]) as f32 / 2_147_483_648.0,
        };
        data.chunks_exact(self.frame_bytes())
            .map(|frame| {
                let mut out = [0.0; 2];
                for (b, g) in frame.chunks_exact(size).zip(&gains) {
                    let v = read(b);
                    out[0] += v * g[0];
                    out[1] += v * g[1];
                }
                out
            })
            .collect()
    }
}

/// The part of a packet that belongs to the recording: frames to skip, frames to keep,
/// and the position on the timeline of the first one kept. `at` is when the packet was
/// captured. Cuts at the start, at pauses and at the end, to the millisecond.
pub fn keep(clock: &Clock, at: i64, frames: usize, rate: u32) -> Option<(usize, usize, i64)> {
    let time = |frame: usize| at + frame as i64 * SECOND / rate as i64;
    let step = (rate as usize / 1000).max(1);
    let mut kept = (0..frames).step_by(step).skip_while(|&f| clock.map(time(f)).is_none());
    let first = kept.next()?;
    let start = clock.map(time(first))?;
    let end = kept.find(|&f| clock.map(time(f)).is_none()).unwrap_or(frames);
    Some((first, end - first, start))
}

/// The mix so far. Whatever nothing was added to is silent.
#[derive(Default)]
pub struct Timeline {
    /// Position of the first sample that was not taken yet.
    pub start: i64,
    data: Vec<Frame>,
}

impl Timeline {
    fn add(&mut self, at: i64, frame: Frame) {
        // Too late when it was already taken.
        let Ok(i) = usize::try_from(at - self.start) else { return };
        if i >= self.data.len() {
            self.data.resize(i + 1, [0.0; 2]);
        }
        self.data[i][0] += frame[0];
        self.data[i][1] += frame[1];
    }

    pub fn take(&mut self, count: usize) -> Vec<Frame> {
        let rest = self.data.split_off(count.min(self.data.len()));
        let mut taken = std::mem::replace(&mut self.data, rest);
        taken.resize(count, [0.0; 2]);
        self.start += count as i64;
        taken
    }
}

/// Input samples on each side of an output sample that shape it, at 48 kHz or less.
const REACH: usize = 24;
const PHASES: usize = 256;

/// A device whose clock differs from the computer's by more than this is brought back
/// slowly, by up to a thousandth of the speed, which cannot be heard. In samples.
const DRIFT: f64 = 240.0;
const DRIFT_OVER: f64 = 24.0;
const CORRECTION: f64 = 0.001;
/// Farther than this it is not drift but a gap: nothing was playing, or a new device.
const JUMP: f64 = 960.0;

/// The sound of one device on its way to the timeline.
pub struct Lane {
    /// Input samples per output sample.
    base: f64,
    reach: usize,
    /// Windowed sinc, `2 * reach` weights for each of `PHASES + 1` fractions.
    kernel: Vec<f32>,
    input: Vec<Frame>,
    /// Place in `input` of the next output sample, which is `next` on the timeline.
    at: f64,
    next: i64,
    /// Everything before this is on the timeline already.
    pub written: i64,
    running: bool,
    late: f64,
    correcting: bool,
}

impl Lane {
    pub fn new(rate: u32, written: i64) -> Lane {
        let base = rate as f64 / RATE as f64;
        // Going down in rate, the filter also has to remove what 48 kHz cannot hold.
        let reach = REACH * base.ceil().max(1.0) as usize;
        let cutoff = 0.93 * (1.0 / base).min(1.0);
        let mut kernel = Vec::with_capacity((PHASES + 1) * reach * 2);
        for phase in 0..=PHASES {
            let from = kernel.len();
            for tap in 0..reach * 2 {
                let x = tap as f64 - (reach as f64 - 1.0) - phase as f64 / PHASES as f64;
                let angle = std::f64::consts::PI * x * cutoff;
                let sinc = if angle.abs() < 1e-9 { 1.0 } else { angle.sin() / angle };
                kernel.push((sinc * kaiser(x / reach as f64)) as f32);
            }
            let sum: f32 = kernel[from..].iter().sum();
            kernel[from..].iter_mut().for_each(|k| *k /= sum);
        }
        Lane { base, reach, kernel, input: Vec::new(), at: 0.0, next: 0, written, running: false, late: 0.0, correcting: false }
    }

    /// Adds captured sound. `target` is where it belongs on the timeline, in samples, or
    /// `None` when the device did not know.
    pub fn push(&mut self, target: Option<f64>, frames: &[Frame], out: &mut Timeline) {
        if let Some(target) = target {
            let arriving = self.next as f64 + (self.input.len() as f64 - self.at) / self.base;
            let late = target - arriving;
            if !self.running || late.abs() > JUMP {
                self.flush(out);
                self.input = vec![[0.0; 2]; self.reach];
                self.at = self.reach as f64;
                self.next = target.round() as i64;
                (self.running, self.late, self.correcting) = (true, 0.0, false);
            } else {
                // Averaged over some 20 packets, because single reports jitter.
                self.late += (late - self.late) * 0.05;
                let limit = if self.correcting { DRIFT_OVER } else { DRIFT };
                self.correcting = self.late.abs() > limit;
            }
        } else if !self.running {
            return;
        }
        self.input.extend_from_slice(frames);
        self.run(out);
    }

    /// Lets the last input samples through, as if silence followed.
    pub fn flush(&mut self, out: &mut Timeline) {
        if self.running {
            self.input.resize(self.input.len() + self.reach, [0.0; 2]);
            self.run(out);
            self.running = false;
        }
    }

    fn run(&mut self, out: &mut Timeline) {
        let step = if self.correcting { self.base * (1.0 - CORRECTION.copysign(self.late)) } else { self.base };
        while self.at as usize + self.reach < self.input.len() {
            let whole = self.at as usize;
            let part = self.at - whole as f64;
            let frame = if part == 0.0 && self.base == 1.0 { self.input[whole] } else { self.interpolate(whole, part) };
            // Two streams of one device may overlap for a moment; the first one wins.
            if self.next >= self.written {
                out.add(self.next, frame);
                self.written = self.next + 1;
            }
            self.next += 1;
            self.at += step;
        }
        let used = (self.at as usize + 1).saturating_sub(self.reach).min(self.input.len());
        self.input.drain(..used);
        self.at -= used as f64;
    }

    fn interpolate(&self, whole: usize, part: f64) -> Frame {
        let taps = self.reach * 2;
        let phase = part * PHASES as f64;
        let (row, mix) = (phase as usize, phase.fract() as f32);
        let near = &self.kernel[row * taps..(row + 1) * taps];
        let far = &self.kernel[(row + 1).min(PHASES) * taps..][..taps];
        let mut sum = [0.0f32; 2];
        for ((frame, a), b) in self.input[whole + 1 - self.reach..][..taps].iter().zip(near).zip(far) {
            let k = a + (b - a) * mix;
            sum[0] += frame[0] * k;
            sum[1] += frame[1] * k;
        }
        sum
    }
}

/// Kaiser window for about 80 dB of rejection, over -1..1.
fn kaiser(x: f64) -> f64 {
    const BETA: f64 = 8.0;
    let bessel = |x: f64| {
        let (mut sum, mut term) = (1.0, 1.0);
        for k in 1..30 {
            term *= (x / 2.0 / k as f64).powi(2);
            sum += term;
        }
        sum
    };
    if x.abs() >= 1.0 { 0.0 } else { bessel(BETA * (1.0 - x * x).sqrt()) / bessel(BETA) }
}

/// To 16 bits. Peaks above full scale, which mixing two sources can produce, are bent
/// instead of cut.
pub fn to_pcm(frames: &[Frame]) -> Vec<u8> {
    const KNEE: f32 = 0.9;
    frames
        .iter()
        .flatten()
        .flat_map(|&v| {
            let a = v.abs();
            let a = if a <= KNEE { a } else { KNEE + (1.0 - KNEE) * ((a - KNEE) / (1.0 - KNEE)).tanh() };
            ((a.copysign(v) * 32_767.0).round() as i16).to_le_bytes()
        })
        .collect()
}

#[cfg(test)]
mod tests {
    use super::*;

    fn tone(rate: u32, hz: f64, count: usize) -> Vec<Frame> {
        (0..count).map(|i| [(i as f64 * hz * std::f64::consts::TAU / rate as f64).sin() as f32 * 0.5; 2]).collect()
    }

    #[test]
    fn formats_become_stereo() {
        let f = Format { sample: Sample::Integer(2), channels: 2, rate: 48_000, speakers: 3 };
        assert_eq!(f.stereo(&[0, 0x40, 0, 0xc0]), [[0.5, -0.5]]);
        let f = Format { sample: Sample::Integer(3), channels: 1, rate: 48_000, speakers: 4 };
        assert_eq!(f.stereo(&[0, 0, 0xc0]), [[-0.5, -0.5]]);
        // 5.1: a sound in the center reaches both sides, the subwoofer neither.
        let f = Format { sample: Sample::Float, channels: 6, rate: 48_000, speakers: 0x3f };
        let bytes = |v: [f32; 6]| v.iter().flat_map(|v| v.to_le_bytes()).collect::<Vec<_>>();
        let center = f.stereo(&bytes([0.0, 0.0, 1.0, 0.0, 0.0, 0.0]))[0];
        assert!(center[0] == center[1] && center[0] > 0.2);
        assert_eq!(f.stereo(&bytes([0.0, 0.0, 0.0, 1.0, 0.0, 0.0])), [[0.0; 2]]);
        assert!(f.stereo(&bytes([1.0; 6]))[0][0] <= 1.0001);
        // Unknown layout: the first two channels.
        let f = Format { sample: Sample::Float, channels: 4, rate: 48_000, speakers: 0 };
        assert_eq!(f.stereo(&[0.5f32, 0.25, 1.0, 1.0].iter().flat_map(|v| v.to_le_bytes()).collect::<Vec<_>>()), [[0.5, 0.25]]);
    }

    #[test]
    fn resampling_keeps_the_tone_and_its_place() {
        for rate in [44_100, 48_000, 96_000, 192_000, 16_000] {
            let (mut lane, mut out) = (Lane::new(rate, 0), Timeline::default());
            let packet = rate as usize / 100;
            for (n, p) in tone(rate, 997.0, rate as usize).chunks(packet).enumerate() {
                lane.push(Some(n as f64 * 480.0), p, &mut out);
            }
            lane.flush(&mut out);
            assert!((lane.written - 48_000).abs() <= 1, "{rate}: {}", lane.written);
            let got = out.take(48_000);
            let expected = tone(48_000, 997.0, 48_000);
            // The edges, where the tone starts and stops abruptly, are different.
            let error = (100..47_900).map(|i| (got[i][0] - expected[i][0]).abs()).fold(0.0, f32::max);
            assert!(error < 0.001, "{rate}: off by {error}");
        }
    }

    #[test]
    fn what_48_khz_cannot_hold_is_removed() {
        let (mut lane, mut out) = (Lane::new(96_000, 0), Timeline::default());
        lane.push(Some(0.0), &tone(96_000, 30_000.0, 96_000), &mut out);
        let peak = out.take(47_000)[200..].iter().map(|f| f[0].abs()).fold(0.0, f32::max);
        assert!(peak < 0.001, "{peak}");
    }

    #[test]
    fn gaps_are_silent_and_late_sound_is_dropped() {
        let (mut lane, mut out) = (Lane::new(48_000, 0), Timeline::default());
        let one = vec![[0.25f32; 2]; 480];
        lane.push(Some(0.0), &one, &mut out);
        // Nothing played for half a second.
        lane.push(Some(24_000.0), &one, &mut out);
        lane.flush(&mut out);
        let got = out.take(30_000);
        for (i, f) in got.iter().enumerate() {
            let sounding = i < 480 || (24_000..24_480).contains(&i);
            assert_eq!(f[0], if sounding { 0.25 } else { 0.0 }, "sample {i}");
        }
        // The mix moved on to 30000: what belongs before that is lost, not shifted.
        lane.push(Some(29_800.0), &one, &mut out);
        lane.flush(&mut out);
        let got = out.take(480);
        assert_eq!(got.iter().filter(|f| f[0] == 0.25).count(), 280);
        assert_eq!(got[279][0], 0.25);
    }

    #[test]
    fn two_devices_are_added() {
        let mut out = Timeline::default();
        let (mut a, mut b) = (Lane::new(48_000, 0), Lane::new(48_000, 0));
        a.push(Some(0.0), &[[0.5, 0.0]; 480], &mut out);
        b.push(Some(100.0), &[[0.25, 0.25]; 480], &mut out);
        a.flush(&mut out);
        b.flush(&mut out);
        let got = out.take(600);
        assert_eq!((got[50], got[200], got[500], got[590]), ([0.5, 0.0], [0.75, 0.25], [0.25, 0.25], [0.0, 0.0]));
    }

    #[test]
    fn a_device_with_a_slow_clock_stays_in_place() {
        // Delivers 0.02% too few samples, for five minutes, with jittery reports.
        let (mut lane, mut out) = (Lane::new(48_000, 0), Timeline::default());
        let mut time = 0.0;
        let mut worst = 0f64;
        for n in 0..30_000 {
            let jitter = ((n * 7919) % 97) as f64 - 48.0;
            lane.push(Some(time + jitter), &[[0.1; 2]; 480], &mut out);
            time += 480.0 * 1.0002;
            worst = worst.max((lane.written as f64 + REACH as f64 - time).abs());
            out.take((lane.written - out.start) as usize);
        }
        assert!(worst < 400.0, "{worst} samples away");
    }

    #[test]
    fn packets_are_cut_at_pauses() {
        let ms = SECOND / 1000;
        let mut c = Clock::default();
        assert_eq!(keep(&c, 0, 480, 48_000), None);
        c.start(100 * ms);
        assert_eq!(keep(&c, 0, 480, 48_000), None);
        assert_eq!(keep(&c, 95 * ms, 480, 48_000), Some((240, 240, 0)));
        assert_eq!(keep(&c, 150 * ms, 480, 48_000), Some((0, 480, 50 * ms)));
        c.pause(204 * ms);
        assert_eq!(keep(&c, 200 * ms, 480, 48_000), Some((0, 192, 100 * ms)));
        c.resume(304 * ms);
        assert_eq!(keep(&c, 300 * ms, 480, 48_000), Some((192, 288, 104 * ms)));
        c.end(355 * ms);
        assert_eq!(keep(&c, 400 * ms, 480, 48_000), None);
    }

    #[test]
    fn loud_mixes_bend() {
        let pcm = to_pcm(&[[2.0, -2.0], [0.5, 0.0]]);
        let v: Vec<i16> = pcm.chunks(2).map(|b| i16::from_le_bytes([b[0], b[1]])).collect();
        assert!(v[0] > 32_700 && v[1] == -v[0]);
        assert_eq!(&v[2..], [16_384, 0]);
    }
}
