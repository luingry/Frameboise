//! Frameboise's recorder. One process per recording, started by the module and gone when
//! the file is closed. The host talks to it over stdin and stdout; see ipc.rs.

mod aac;
mod args;
mod audio;
mod capture;
mod clock;
mod control;
mod convert;
mod encode;
mod gif;
mod gif_sink;
mod governor;
mod gpu;
mod ipc;
mod mp4;
mod nal;
mod nvenc;
mod palette;
mod pointer;
mod reading;
mod record;
mod shot;
mod sound;
mod synthetic;
mod text;
mod video;
mod wgc;

// The `implement` macro of the `windows` crate writes paths that start with
// `::windows_core`. This crate depends on `windows` alone, so it plays that role itself.
extern crate self as windows_core;
#[allow(unused_imports)]
use windows::core::*;

use args::Invocation;
use ipc::{EngineError, OsContext};
use std::process::ExitCode;
use windows::Win32::Media::MediaFoundation::{MFStartup, MFSTARTUP_LITE, MF_VERSION};
use windows::Win32::System::Com::{CoInitializeEx, COINIT_MULTITHREADED};
use windows::Win32::UI::HiDpi::{SetProcessDpiAwarenessContext, DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2};

fn main() -> ExitCode {
    let args: Vec<String> = std::env::args_os().skip(1).map(|a| a.to_string_lossy().into_owned()).collect();
    let invocation = match args::parse(&args) {
        Ok(i) => i,
        Err(message) => {
            let e = EngineError::new("invalid_args", message);
            // The stdout of `shot` carries pixels only.
            if args.first().is_some_and(|a| a == "shot") {
                shot::report(&e);
            } else {
                ipc::emit_error(&e);
            }
            return ExitCode::FAILURE;
        }
    };
    if let Err(e) = prepare(&invocation) {
        match invocation {
            Invocation::Shot { .. } => shot::report(&e),
            _ => ipc::emit_error(&e),
        }
        return ExitCode::FAILURE;
    }
    let ok = match &invocation {
        Invocation::Record(r) => {
            ipc::start_log();
            record::run(r)
        }
        Invocation::Shot { monitor } => shot::run(monitor),
        Invocation::Probe => shot::probe(),
        Invocation::Text => text::run(),
        Invocation::EncoderInfo => {
            encode::describe_options();
            true
        }
    };
    // Exits without unloading the graphics driver piece by piece. Files are closed.
    if ok {
        ExitCode::SUCCESS
    } else {
        ExitCode::FAILURE
    }
}

fn prepare(invocation: &Invocation) -> ipc::Result<()> {
    unsafe {
        // Monitor sizes in physical pixels. Fails harmlessly if a manifest already says so.
        let _ = SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
        CoInitializeEx(None, COINIT_MULTITHREADED).ok().ctx("start_failed", "starting COM")?;
        if matches!(invocation, Invocation::Text) {
            return Ok(()); // no video in it, and Media Foundation takes time to start
        }
        MFStartup(MF_VERSION, MFSTARTUP_LITE).ctx("start_failed", "starting Media Foundation")
    }
}
