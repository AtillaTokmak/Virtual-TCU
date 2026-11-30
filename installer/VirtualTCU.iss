; Virtual TCU — Inno Setup 6 Installer Script
; Target: Windows x64, Self-Contained .NET 8 Release

#define MyAppName "Virtual TCU"
#define MyAppVersion "1.0.0"
#define MyAppPublisher "Virtual TCU Contributors"
#define MyAppURL "https://github.com/AtillaTokmak/Virtual-TCU"
#define MyAppExeName "VirtualTCU.exe"
#define ExpectedPluginSha256 "357b97adafa8a3f9648e155fa4b07bba43a4d610d3e15b229d2cac102a817371"

[Setup]
AppId={{8D4F6C2B-3B7B-4E7C-9D5E-1A2B3C4D5E6F}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppPublisherURL={#MyAppURL}
AppSupportURL={#MyAppURL}
AppUpdatesURL={#MyAppURL}
DefaultDirName={autopf}\{#MyAppName}
DefaultGroupName={#MyAppName}
AllowNoIcons=yes
LicenseFile=..\LICENSE
OutputDir=..\dist
OutputBaseFilename=VirtualTCU-Setup-{#MyAppVersion}-win-x64
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
UsePreviousTasks=no
UninstallDisplayIcon={app}\{#MyAppExeName}
VersionInfoVersion=1.0.0.0
VersionInfoCompany={#MyAppPublisher}
VersionInfoDescription=Virtual TCU Installer for Euro Truck Simulator 2
VersionInfoProductName={#MyAppName}

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked
Name: "installtelemetryplugin"; Description: "Install optional ETS2 Telemetry Plugin (scs_telemetry_hub.dll)"; GroupDescription: "Euro Truck Simulator 2 Integration:"; Flags: unchecked

[Files]
; Self-contained .NET 8 win-x64 application
Source: "..\dist\win-x64\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

; Bundled optional telemetry plugin (never copied to ETS2 unless user opts in)
Source: "..\prototypes\staging\scs_telemetry_hub.dll"; DestDir: "{app}\plugins"; Flags: ignoreversion

; Reference config & legal notices
Source: "..\config\virtualtcu.example.json"; DestDir: "{app}\config"; Flags: ignoreversion
Source: "..\LICENSE"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\THIRD_PARTY_NOTICES.md"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{group}\{#MyAppName} (Dry-Run Mode)"; Filename: "{app}\{#MyAppExeName}"; Parameters: "--dry-run"
Name: "{group}\{cm:UninstallProgram,{#MyAppName}}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(MyAppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent

[UninstallDelete]
; Preserve user config/profiles in %AppData%\VirtualTCU and never delete ETS2 plugins.
Type: dirifempty; Name: "{app}\plugins"
Type: dirifempty; Name: "{app}\config"
Type: dirifempty; Name: "{app}"

[Code]
var
  Ets2DirPage: TInputDirWizardPage;

procedure ExitProcess(uExitCode: UINT);
  external 'ExitProcess@kernel32.dll stdcall';

function DetectEts2InstallDir(): String;
var
  SteamPath: String;
  Candidate: String;
begin
  Result := '';
  if RegQueryStringValue(HKCU, 'Software\Valve\Steam', 'SteamPath', SteamPath) then
  begin
    StringChangeEx(SteamPath, '/', '\', True);
    Candidate := AddBackslash(SteamPath) + 'steamapps\common\Euro Truck Simulator 2';
    if DirExists(AddBackslash(Candidate) + 'bin\win_x64') then
    begin
      Result := Candidate;
      Exit;
    end;
  end;

  Candidate := 'C:\Program Files (x86)\Steam\steamapps\common\Euro Truck Simulator 2';
  if DirExists(AddBackslash(Candidate) + 'bin\win_x64') then begin Result := Candidate; Exit; end;

  Candidate := 'D:\SteamLibrary\steamapps\common\Euro Truck Simulator 2';
  if DirExists(AddBackslash(Candidate) + 'bin\win_x64') then begin Result := Candidate; Exit; end;

  Candidate := 'E:\SteamLibrary\steamapps\common\Euro Truck Simulator 2';
  if DirExists(AddBackslash(Candidate) + 'bin\win_x64') then begin Result := Candidate; Exit; end;
end;

procedure InitializeWizard();
var
  OverrideDir: String;
begin
  Ets2DirPage := CreateInputDirPage(
    wpSelectTasks,
    'Select Euro Truck Simulator 2 Installation Folder',
    'Optional Telemetry Plugin Setup (scs_telemetry_hub.dll)',
    'Select your Euro Truck Simulator 2 root folder (must contain bin\win_x64). ' +
    'Only scs_telemetry_hub.dll will be copied to bin\win_x64\plugins. ' +
    'TruckyTelemetry.dll and controls.sii will never be modified.',
    False,
    ''
  );
  Ets2DirPage.Add('Euro Truck Simulator 2 folder:');
  OverrideDir := Trim(ExpandConstant('{param:ETS2DIR|}'));
  if OverrideDir <> '' then
    Ets2DirPage.Values[0] := OverrideDir
  else
    Ets2DirPage.Values[0] := DetectEts2InstallDir();
end;

function ShouldSkipPage(PageID: Integer): Boolean;
begin
  Result := False;
  if PageID = Ets2DirPage.ID then
    Result := not WizardIsTaskSelected('installtelemetryplugin');
end;

function NextButtonClick(CurPageID: Integer): Boolean;
var
  SelectedDir: String;
begin
  Result := True;
  if CurPageID = Ets2DirPage.ID then
  begin
    SelectedDir := Trim(Ets2DirPage.Values[0]);
    if (SelectedDir = '') or (not DirExists(AddBackslash(SelectedDir) + 'bin\win_x64')) then
    begin
      SuppressibleMsgBox(
        'The selected folder does not contain "bin\win_x64".' + #13#10 +
        'Please select your Euro Truck Simulator 2 root directory.',
        mbError, MB_OK, IDOK
      );
      Result := False;
    end;
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  SelectedDir: String;
begin
  Result := '';
  if WizardIsTaskSelected('installtelemetryplugin') then
  begin
    SelectedDir := Trim(Ets2DirPage.Values[0]);
    if (SelectedDir = '') or (not DirExists(AddBackslash(SelectedDir) + 'bin\win_x64')) then
    begin
      if WizardSilent() then
        ExitProcess(5);
      Result := 'Invalid Euro Truck Simulator 2 folder: "' + SelectedDir + '". Expected "bin\win_x64" subfolder was not found.';
    end;
  end;
end;

procedure InstallOptionalTelemetryPlugin();
var
  SelectedDir, SrcDll, DestDir, DestDll, SrcHash, DestHash: String;
  Answer: Integer;
begin
  SelectedDir := Trim(Ets2DirPage.Values[0]);
  if (SelectedDir = '') or (not DirExists(AddBackslash(SelectedDir) + 'bin\win_x64')) then
  begin
    SuppressibleMsgBox(
      'Invalid Euro Truck Simulator 2 folder: "' + SelectedDir + '"' + #13#10 +
      'Expected "bin\win_x64" subfolder was not found. Optional telemetry plugin installation aborted.',
      mbError, MB_OK, IDOK
    );
    Exit;
  end;

  SrcDll := ExpandConstant('{app}\plugins\scs_telemetry_hub.dll');
  if not FileExists(SrcDll) then
  begin
    MsgBox('Bundled scs_telemetry_hub.dll was not found. Optional plugin installation aborted.', mbError, MB_OK);
    Exit;
  end;

  SrcHash := Lowercase(GetSHA256OfFile(SrcDll));
  if SrcHash <> '{#ExpectedPluginSha256}' then
  begin
    MsgBox(
      'SHA-256 verification failed for bundled scs_telemetry_hub.dll!' + #13#10 +
      'Expected: {#ExpectedPluginSha256}' + #13#10 +
      'Actual:   ' + SrcHash + #13#10#13#10 +
      'Optional telemetry plugin installation has been aborted for safety.',
      mbError, MB_OK
    );
    Exit;
  end;

  DestDir := AddBackslash(SelectedDir) + 'bin\win_x64\plugins';
  if not ForceDirectories(DestDir) then
  begin
    MsgBox('Failed to create ETS2 plugins directory: ' + DestDir, mbError, MB_OK);
    Exit;
  end;

  DestDll := AddBackslash(DestDir) + 'scs_telemetry_hub.dll';
  if FileExists(DestDll) then
  begin
    DestHash := Lowercase(GetSHA256OfFile(DestDll));
    if DestHash = SrcHash then
    begin
      { Identical file already present; skip copy }
      Exit;
    end;

    Answer := SuppressibleMsgBox(
      'An existing scs_telemetry_hub.dll with a different SHA-256 hash was found in:' + #13#10 +
      DestDll + #13#10#13#10 +
      'Do you want to replace it with the verified v0.1.3 plugin? Choose No to preserve the existing file.',
      mbConfirmation, MB_YESNO or MB_DEFBUTTON2, IDNO
    );
    if Answer <> IDYES then
      Exit;
  end;

  if not CopyFile(SrcDll, DestDll, False) then
    MsgBox('Failed to copy scs_telemetry_hub.dll to ' + DestDll, mbError, MB_OK);
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if (CurStep = ssPostInstall) and WizardIsTaskSelected('installtelemetryplugin') then
    InstallOptionalTelemetryPlugin();
end;
