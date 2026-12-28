//! What the threads of a recording share: its clock, how it should end, and counters.

use crate::clock::{self, Clock};
use crate::ipc::EngineError;
use std::sync::atomic::{AtomicU64, Ordering};
use std::sync::{Condvar, Mutex, MutexGuard, PoisonError};
use std::time::Duration;

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum End {
    Stop,
    Discard,
}

#[derive(Default)]
pub struct State {
    pub clock: Clock,
    pub end: Option<End>,
    pub paused: bool,
    /// Duration of the file, known once the last frame was sent. The sound ends there.
    pub length: Option<i64>,
    /// The first failure, which also ends the recording.
    pub error: Option<EngineError>,
}

#[derive(Default)]
pub struct Control {
    state: Mutex<State>,
    wake: Condvar,
    /// Changes that the screen reported, in the region or not.
    pub updates: AtomicU64,
    pub frames: AtomicU64,
    pub dropped: AtomicU64,
    pub bytes: AtomicU64,
}

impl Control {
    pub fn state(&self) -> MutexGuard<'_, State> {
        self.state.lock().unwrap_or_else(PoisonError::into_inner)
    }

    pub fn end(&self, how: End) {
        let mut s = self.state();
        // A discard after a stop still counts: the file is not reported yet.
        if s.end.is_none() || how == End::Discard {
            s.end = Some(how);
        }
        s.clock.end(clock::now());
        drop(s);
        self.wake.notify_all();
    }

    pub fn fail(&self, e: EngineError) {
        self.state().error.get_or_insert(e);
        self.end(End::Stop);
    }

    pub fn pause(&self) -> bool {
        let mut s = self.state();
        let changed = s.end.is_none() && s.clock.pause(clock::now());
        s.paused |= changed;
        changed
    }

    pub fn resume(&self) -> bool {
        let mut s = self.state();
        let changed = s.clock.resume(clock::now());
        if changed {
            s.paused = false;
        }
        drop(s);
        self.wake.notify_all();
        changed
    }

    /// Sleeps, but wakes early when the recording ends or resumes.
    pub fn sleep(&self, time: Duration) {
        let s = self.state();
        if s.end.is_none() {
            let _ = self.wake.wait_timeout(s, time);
        }
    }

    pub fn count(counter: &AtomicU64) {
        counter.fetch_add(1, Ordering::Relaxed);
    }

    pub fn read(counter: &AtomicU64) -> u64 {
        counter.load(Ordering::Relaxed)
    }
}
