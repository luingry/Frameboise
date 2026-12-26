# Errors and solutions

## 2026-12-26: `error calling dlltool 'dlltool.exe': program not found` building the `windows` crate

- **Symptom:** `cargo build` fails in `windows-threading`, `windows-result` and `windows-strings`. With the toolchain's own `dlltool` on `PATH`, it fails with `dlltool could not create import library ... CreateProcess`.
- **Cause:** this PC's default Rust toolchain is `stable-x86_64-pc-windows-gnu`, whose bundled MinGW tools are incomplete. The `windows` crate needs a working `dlltool` on the GNU target.
- **Fix:** build with `stable-x86_64-pc-windows-msvc`, which is installed along with the VS 2022 Build Tools. Verified with a probe on `windows` 0.62.2.
- **Prevention:** pin the MSVC toolchain in `engine/rust-toolchain.toml` instead of relying on the machine default.
