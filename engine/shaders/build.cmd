@echo off
rem Compiles engine.hlsl with the Windows SDK compiler. Run after editing the shaders.
setlocal
set FXC=
for /d %%d in ("%ProgramFiles(x86)%\Windows Kits\10\bin\10.*") do if exist "%%d\x64\fxc.exe" set FXC=%%d\x64\fxc.exe
if not defined FXC echo fxc.exe not found, install the Windows SDK & exit /b 1
cd /d "%~dp0"
for %%s in (vs_cover) do "%FXC%" /nologo /O3 /Qstrip_debug /Qstrip_reflect /T vs_4_0 /E %%s /Fo %%s.cso engine.hlsl || exit /b 1
for %%s in (ps_rotate ps_scale ps_pointer) do "%FXC%" /nologo /O3 /Qstrip_debug /Qstrip_reflect /T ps_4_0 /E %%s /Fo %%s.cso engine.hlsl || exit /b 1
