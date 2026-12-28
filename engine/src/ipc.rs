//! The line protocol with the host: JSON events on stdout, commands on stdin.

use std::io::{self, BufRead, Write};
use std::sync::atomic::{AtomicBool, Ordering};

/// A failure the host can act on: a stable code plus a message for the log.
#[derive(Debug, Clone)]
pub struct EngineError {
    pub code: &'static str,
    pub message: String,
}

impl EngineError {
    pub fn new(code: &'static str, message: impl Into<String>) -> Self {
        Self { code, message: message.into() }
    }

    /// Wraps an OS error, saying what the engine was trying to do.
    pub fn os(code: &'static str, doing: &str, e: &windows::core::Error) -> Self {
        let text = e.message();
        let text = text.trim_end();
        Self::new(code, format!("{doing}: {text} (0x{:08X})", e.code().0 as u32))
    }

    /// Maps a file error, singling out a full disk.
    pub fn io(doing: &str, e: &io::Error) -> Self {
        // ERROR_HANDLE_DISK_FULL, ERROR_DISK_FULL
        let full = matches!(e.raw_os_error(), Some(39 | 112)) || e.kind() == io::ErrorKind::StorageFull;
        Self::new(if full { "disk_full" } else { "write_failed" }, format!("{doing}: {e}"))
    }
}

pub type Result<T> = std::result::Result<T, EngineError>;

/// Adds the code and the context to a `windows` error, in place of `?` on its own.
pub trait OsContext<T> {
    fn ctx(self, code: &'static str, doing: &str) -> Result<T>;
}

impl<T> OsContext<T> for windows::core::Result<T> {
    fn ctx(self, code: &'static str, doing: &str) -> Result<T> {
        self.map_err(|e| EngineError::os(code, doing, &e))
    }
}

/// Builds one JSON object on one line.
pub struct Json(String);

impl Json {
    pub fn event(name: &str) -> Self {
        Json(String::from("{")).str("event", name)
    }

    pub fn object() -> Self {
        Json(String::from("{"))
    }

    fn key(&mut self, key: &str) {
        if self.0.len() > 1 {
            self.0.push(',');
        }
        self.0.push('"');
        self.0.push_str(key);
        self.0.push_str("\":");
    }

    pub fn str(mut self, key: &str, value: &str) -> Self {
        self.key(key);
        self.0.push('"');
        escape(value, &mut self.0);
        self.0.push('"');
        self
    }

    pub fn num(mut self, key: &str, value: impl Into<i128>) -> Self {
        self.key(key);
        self.0.push_str(&value.into().to_string());
        self
    }

    pub fn bool(mut self, key: &str, value: bool) -> Self {
        self.key(key);
        self.0.push_str(if value { "true" } else { "false" });
        self
    }

    /// Adds an array of objects that are already serialized.
    pub fn array(mut self, key: &str, items: &[String]) -> Self {
        self.key(key);
        self.0.push('[');
        self.0.push_str(&items.join(","));
        self.0.push(']');
        self
    }

    pub fn finish(mut self) -> String {
        self.0.push('}');
        self.0
    }
}

fn escape(text: &str, out: &mut String) {
    for c in text.chars() {
        match c {
            '"' => out.push_str("\\\""),
            '\\' => out.push_str("\\\\"),
            '\n' => out.push_str("\\n"),
            '\r' => out.push_str("\\r"),
            '\t' => out.push_str("\\t"),
            // U+2028 and U+2029 count as line breaks for some readers.
            c if (c as u32) < 0x20 || c == '\u{2028}' || c == '\u{2029}' || c == '\u{7f}' => {
                out.push_str(&format!("\\u{:04x}", c as u32))
            }
            c => out.push(c),
        }
    }
}

/// Writes one event and flushes it. A closed stdout is ignored: the host is gone, and
/// what matters then is finishing the file.
pub fn emit(json: Json) {
    let mut line = json.finish();
    line.push('\n');
    let mut out = io::stdout().lock();
    let _ = out.write_all(line.as_bytes());
    let _ = out.flush();
}

pub fn emit_error(e: &EngineError) {
    emit(Json::event("error").str("code", e.code).str("message", &e.message));
}

pub fn warn(code: &str, message: &str) {
    emit(Json::event("warning").str("code", code).str("message", message));
}

static LOGGING: AtomicBool = AtomicBool::new(false);

/// Only while recording: the output of the other commands is one answer, or pixels.
pub fn start_log() {
    LOGGING.store(true, Ordering::Relaxed);
}

/// A line for the host's log file: what was found and chosen, so that a failure on a
/// computer out of reach can be understood. Never for something that happens every frame.
pub fn log(message: &str) {
    if LOGGING.load(Ordering::Relaxed) {
        emit(Json::event("log").str("message", message));
    }
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Command {
    Stop,
    Pause,
    Resume,
    Discard,
}

pub fn parse_command(line: &str) -> Option<Command> {
    match line.trim_matches(|c: char| c.is_whitespace() || c == '\u{feff}' || c == '\0') {
        "stop" => Some(Command::Stop),
        "pause" => Some(Command::Pause),
        "resume" => Some(Command::Resume),
        "discard" => Some(Command::Discard),
        _ => None,
    }
}

/// Reads commands until stdin closes, which counts as `stop`: the host exited or crashed.
pub fn read_commands(mut handle: impl FnMut(Command)) {
    let mut input = io::stdin().lock();
    let mut line = Vec::new();
    loop {
        line.clear();
        match input.read_until(b'\n', &mut line) {
            Ok(0) | Err(_) => return handle(Command::Stop),
            Ok(_) => {
                if let Some(command) = parse_command(&String::from_utf8_lossy(&line)) {
                    handle(command);
                }
            }
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn json_escapes_paths_and_control_characters() {
        let line = Json::event("stopped")
            .str("path", "C:\\V\u{ed}deos\\a \"b\"\n\u{1}\u{2028}.mp4")
            .num("ms", 12i64)
            .bool("ok", true)
            .array("list", &["1".into(), "2".into()])
            .finish();
        assert_eq!(
            line,
            "{\"event\":\"stopped\",\"path\":\"C:\\\\V\u{ed}deos\\\\a \\\"b\\\"\\n\\u0001\\u2028.mp4\",\"ms\":12,\"ok\":true,\"list\":[1,2]}"
        );
        assert_eq!(Json::object().num("x", -1i32).finish(), "{\"x\":-1}");
    }

    #[test]
    fn commands_tolerate_line_endings_and_a_bom() {
        assert_eq!(parse_command("stop\r\n"), Some(Command::Stop));
        assert_eq!(parse_command("\u{feff}pause\n"), Some(Command::Pause));
        assert_eq!(parse_command("resume"), Some(Command::Resume));
        assert_eq!(parse_command("discard\n"), Some(Command::Discard));
        assert_eq!(parse_command("stopp"), None);
    }

    #[test]
    fn full_disk_has_its_own_code() {
        assert_eq!(EngineError::io("x", &io::Error::from_raw_os_error(112)).code, "disk_full");
        assert_eq!(EngineError::io("x", &io::Error::from_raw_os_error(5)).code, "write_failed");
    }
}
