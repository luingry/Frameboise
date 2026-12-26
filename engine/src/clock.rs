//! Recording time. Every timestamp of the engine comes from the performance counter
//! and is mapped here to the timeline of the file, with the pauses taken out.
//! Units are 100 ns ("hns"), as in DXGI, WASAPI and Media Foundation.

use std::sync::OnceLock;
use windows::Win32::System::Performance::{QueryPerformanceCounter, QueryPerformanceFrequency};

pub const SECOND: i64 = 10_000_000;

fn frequency() -> i64 {
    static FREQUENCY: OnceLock<i64> = OnceLock::new();
    *FREQUENCY.get_or_init(|| {
        let mut f = 0;
        // Documented to never fail since Windows XP.
        let _ = unsafe { QueryPerformanceFrequency(&mut f) };
        f.max(1)
    })
}

/// Converts raw performance counter ticks, as DXGI reports them.
pub fn from_ticks(ticks: i64) -> i64 {
    (ticks as i128 * SECOND as i128 / frequency() as i128) as i64
}

pub fn now() -> i64 {
    let mut t = 0;
    let _ = unsafe { QueryPerformanceCounter(&mut t) };
    from_ticks(t)
}

/// The timeline of one recording: starts at the first frame, stands still while paused
/// and ends at the stop command.
#[derive(Default, Clone, Debug)]
pub struct Clock {
    start: Option<i64>,
    end: Option<i64>,
    /// Finished pauses, in order.
    pauses: Vec<(i64, i64)>,
    paused_since: Option<i64>,
}

impl Clock {
    pub fn start(&mut self, at: i64) {
        self.start.get_or_insert(at);
    }

    pub fn started(&self) -> bool {
        self.start.is_some()
    }

    pub fn pause(&mut self, at: i64) -> bool {
        if self.paused_since.is_some() || self.end.is_some() {
            return false;
        }
        self.paused_since = Some(at);
        true
    }

    pub fn resume(&mut self, at: i64) -> bool {
        match self.paused_since.take() {
            Some(since) => {
                self.pauses.push((since, at.max(since)));
                true
            }
            None => false,
        }
    }

    pub fn end(&mut self, at: i64) {
        self.end.get_or_insert(at);
    }

    /// Position on the timeline, or `None` when nothing is recorded at that moment.
    pub fn map(&self, at: i64) -> Option<i64> {
        let start = self.start?;
        if at < start || self.end.is_some_and(|e| at > e) || self.paused_since.is_some_and(|p| at >= p) {
            return None;
        }
        if self.pauses.iter().any(|&(a, b)| at >= a && at < b) {
            return None;
        }
        Some(self.elapsed(at))
    }

    /// Like `map`, but clamps instead of rejecting: during a pause it is the time at
    /// which the pause began.
    pub fn elapsed(&self, at: i64) -> i64 {
        let Some(start) = self.start else { return 0 };
        let at = self.end.map_or(at, |e| at.min(e));
        let at = self.paused_since.map_or(at, |p| at.min(p));
        let paused: i64 =
            self.pauses.iter().map(|&(a, b)| (b.min(at) - a.max(start)).max(0)).sum();
        (at - start - paused).max(0)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn pauses_are_removed_from_the_timeline() {
        let mut c = Clock::default();
        assert_eq!(c.map(5), None);
        c.start(100);
        assert_eq!(c.map(99), None);
        assert_eq!(c.map(150), Some(50));
        assert!(c.pause(200));
        assert!(!c.pause(210));
        assert_eq!(c.map(205), None);
        assert_eq!(c.elapsed(205), 100);
        assert!(c.resume(300));
        assert!(!c.resume(310));
        assert_eq!(c.map(250), None);
        assert_eq!(c.map(300), Some(100));
        // A late report about something from before the pause still lands in place.
        assert_eq!(c.map(150), Some(50));
        c.pause(400);
        c.end(500);
        assert_eq!(c.elapsed(600), 200);
        assert_eq!(c.map(399), Some(199));
    }

    #[test]
    fn a_pause_before_the_first_frame_does_not_count() {
        let mut c = Clock::default();
        c.pause(10);
        c.resume(50);
        c.start(60);
        assert_eq!(c.map(70), Some(10));
    }
}
