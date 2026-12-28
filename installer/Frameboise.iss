#ifndef AppVersion
  #error AppVersion must come from Directory.Build.props via scripts/build-installer.ps1
#endif
; Both names come from src/Frameboise.App/Program.cs; a test compares them.
#define AppMutexName "Local\Frameboise.SingleInstance"
#define HostTitle "Frameboise.Host"

[Setup]
AppId={{6E0C2B0B-5A0E-4B57-9C54-7F2D0B1F8A63}
AppName=Frameboise
AppVersion={#AppVersion}
VersionInfoVersion={#AppVersion}
AppPublisher=luingry
AppPublisherURL=https://github.com/luingry/Frameboise
DefaultDirName={localappdata}\Programs\Frameboise
DisableProgramGroupPage=yes
DisableDirPage=yes
DisableReadyPage=yes
DisableWelcomePage=yes
PrivilegesRequired=lowest
; frameboise-engine.exe is 64-bit.
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.14393
OutputDir=..\artifacts
OutputBaseFilename=Frameboise-Setup-{#AppVersion}
SetupIconFile=..\assets\brand\frameboise.ico
UninstallDisplayIcon={app}\Frameboise.exe
UninstallDisplayName=Frameboise
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
WizardImageFile=..\assets\brand\installer\wizard-164x314.bmp,..\assets\brand\installer\wizard-328x628.bmp
WizardSmallImageFile=..\assets\brand\installer\wizard-small-55x58.bmp,..\assets\brand\installer\wizard-small-110x116.bmp
CloseApplications=no
RestartApplications=no
AppMutex={#AppMutexName}

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "brazilianportuguese"; MessagesFile: "compiler:Languages\BrazilianPortuguese.isl"

[Files]
Source: "..\src\Frameboise.App\bin\Release\net48\Frameboise.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\src\Frameboise.App\bin\Release\net48\Frameboise.exe.config"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\src\Frameboise.App\bin\Release\net48\Frameboise.Module.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\src\Frameboise.App\bin\Release\net48\SwissTechKnife.Sdk.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\src\Frameboise.App\bin\Release\net48\frameboise-engine.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\LICENSE"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\Frameboise"; Filename: "{app}\Frameboise.exe"

[Run]
Filename: "{app}\Frameboise.exe"; Description: "{cm:LaunchProgram,Frameboise}"; Flags: nowait postinstall skipifsilent

[Registry]
; Created by the "Start with Windows" setting; removed with the app, and nothing else in the key is touched.
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueName: "Frameboise"; Flags: uninsdeletevalue dontcreatekey

[Code]
{ The app finishes a recording in progress before it leaves, so it gets some seconds. }
procedure CloseRunningApp();
var
  Window: HWND;
  Attempt: Integer;
begin
  Window := FindWindowByWindowName('{#HostTitle}');
  if Window <> 0 then
    PostMessage(Window, $0010, 0, 0);
  for Attempt := 1 to 80 do begin
    if not CheckForMutexes('{#AppMutexName}') then
      Exit;
    Sleep(100);
  end;
end;

{ Inno checks AppMutex right after these, so the app must leave first. If it did not, that check tells the user. }
function InitializeSetup(): Boolean;
begin
  CloseRunningApp();
  Result := True;
end;

function InitializeUninstall(): Boolean;
begin
  CloseRunningApp();
  Result := True;
end;
