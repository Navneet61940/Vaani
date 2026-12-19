; Vaani - Windows installer (Inno Setup 6.7), per-user, no admin, FULLY OFFLINE. Built by installer\Build-Installer.ps1 (passes /DStage
; /DAppVersion /DOutDir /DArtDir and the payload defines /DWhisper* /DAvatar* /DSelfbrain*). Owner 2026-12-13: everything is in the installer,
; nothing is downloaded at install time or at first run. Layout: disk spanning with one big slice (Vaani-Setup-<v>.exe + Vaani-Setup-<v>-1.bin,
; keep them side by side), already-compressed models stored with nocompression.
; Payload: the Whisper model -> <models>, the avatar VRM -> <data>\avatar, the self brain GGUF -> <models>\selfbrain (all three are user
; data: kept on uninstall, skipped when the same file - size + sha256 - is already there), llama.cpp CPU llama-server -> {app}\selfbrain\llama,
; the voicemic payload -> {app}\voicemic-setup\payload, payload-manifest.json (sizes + sha256) + Verify-Payload.ps1 next to Vaani.exe.
; Live speech engine (voicemic): a wizard page with a tick box (default ticked; /VOICEMIC=1 or 0 on the command line; OFF for silent installs
; unless /VOICEMIC=1). After the copy it runs {app}\voicemic-setup\Setup-Voicemic.ps1 AS THE USER: a local file copy into %USERPROFILE%\.voicemic
; (private Python 3.12 + venv + packages + Shruti model) and the engine library into cactus' cache, then an offline self-test. No internet, no
; UAC, no winget, no registry change. Any failure skips voicemic with an honest message; Vaani itself is installed either way and uses Whisper.
; Test hook (never needed by people): /VOICEMICDRYRUN=1 only checks the voicemic payload (changes nothing in the user profile).
#ifndef Stage
  #error Pass /DStage=<folder> (use Build-Installer.ps1)
#endif
#ifndef AppVersion
  #error Pass /DAppVersion=<x.y.z> (the one source is Directory.Build.props)
#endif
#ifndef OutDir
  #define OutDir "."
#endif
#ifndef ArtDir
  #define ArtDir SourcePath + "\art"
#endif
#ifndef WhisperModel
  #error Pass the payload defines (use Build-Installer.ps1): WhisperModel/Name/Bytes/Sha, AvatarVrm/Name/Bytes/Sha, SelfbrainModel/Name/Bytes/Sha, TriageModel/Name/Bytes/Sha
#endif
#ifndef IconFile
  #define IconFile SourcePath + "\..\src\VAANI.Shell\Assets\vaani.ico"
#endif

[Setup]
AppId={{31D1BCB3-B8A1-453A-A641-2F427597BF98}
AppName=Vaani
AppVersion={#AppVersion}
AppVerName=Vaani {#AppVersion}
AppPublisher=Vaani contributors
VersionInfoVersion={#AppVersion}
VersionInfoCompany=Vaani contributors
VersionInfoDescription=Vaani Setup
DefaultDirName={localappdata}\Programs\Vaani
DefaultGroupName=Vaani
DisableProgramGroupPage=yes
UsePreviousAppDir=yes
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=commandline
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
WizardStyle=modern
SetupIconFile={#IconFile}
WizardImageFile={#ArtDir}\wizard-side.bmp
WizardSmallImageFile={#ArtDir}\wizard-small.bmp
UninstallDisplayIcon={app}\Vaani.exe
UninstallDisplayName=Vaani
OutputDir={#OutDir}
OutputBaseFilename=Vaani-Setup-{#AppVersion}
Compression=lzma2/normal
SolidCompression=yes
LZMAUseSeparateProcess=yes
; ~2.1 GB compressed in all: disk spanning keeps Vaani-Setup.exe small (fast start; Windows scans a huge exe slowly), one slice holds the rest.
DiskSpanning=yes
DiskSliceSize=max
SlicesPerDisk=1
; voicemic unpacks about 300 MB into %USERPROFILE%\.voicemic after the copy
ExtraDiskSpaceRequired=330000000
CloseApplications=yes
RestartApplications=no
ShowLanguageDialog=no

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"

[Messages]
WelcomeLabel1=Welcome to Vaani
WelcomeLabel2=Vaani {#AppVersion} is a personal AI companion for Windows: you talk to her, she listens, answers and helps.%n%nThis installs for your user account only (no administrator rights needed) and needs NO internet: everything is inside this setup (speech model, avatar, live speech engine, offline brain files). Keep the file Vaani-Setup-{#AppVersion}-1.bin next to this setup file.%n%nAbout 3 GB of disk space is used: the program in %LOCALAPPDATA%\Programs\Vaani, the models in %LOCALAPPDATA%\Vaani.%n%nTo use a cloud brain (OpenRouter, Gemini, Claude or OpenAI), open Settings > Brain and paste your key.
FinishedHeadingLabel=Vaani is installed

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; GroupDescription: "Shortcuts:"
Name: "autostart"; Description: "Start Vaani when I sign in to Windows"; GroupDescription: "Start-up:"; Flags: unchecked

[Files]
Source: "{#Stage}\*"; DestDir: "{app}"; Excludes: "\voicemic-setup\payload\*.zip,\voicemic-setup\payload\*.cact"; Flags: recursesubdirs createallsubdirs ignoreversion
; already compressed: stored as they are (LZMA would only cost time)
Source: "{#Stage}\voicemic-setup\payload\*.zip"; DestDir: "{app}\voicemic-setup\payload"; Flags: ignoreversion nocompression
Source: "{#Stage}\voicemic-setup\payload\*.cact"; DestDir: "{app}\voicemic-setup\payload"; Flags: ignoreversion nocompression
; user data (kept on uninstall unless the person says Yes to deleting the data folder); skipped when the same file is already there
Source: "{#WhisperModel}"; DestDir: "{code:ModelsDir}"; DestName: "{#WhisperName}"; Flags: ignoreversion nocompression uninsneveruninstall; Check: PayloadNeeded('whisper')
Source: "{#AvatarVrm}"; DestDir: "{code:AvatarDir}"; DestName: "{#AvatarName}"; Flags: ignoreversion nocompression uninsneveruninstall; Check: PayloadNeeded('avatar')
Source: "{#SelfbrainModel}"; DestDir: "{code:SelfbrainDir}"; DestName: "{#SelfbrainName}"; Flags: ignoreversion nocompression uninsneveruninstall; Check: PayloadNeeded('selfbrain')
Source: "{#TriageModel}"; DestDir: "{code:SelfbrainDir}"; DestName: "{#TriageName}"; Flags: ignoreversion nocompression uninsneveruninstall; Check: PayloadNeeded('triage')

[Icons]
Name: "{group}\Vaani"; Filename: "{app}\Vaani.exe"; WorkingDir: "{app}"
Name: "{group}\Vaani - Set up live speech"; Filename: "{sys}\WindowsPowerShell\v1.0\powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -File ""{app}\voicemic-setup\Setup-Voicemic.ps1"" -Source startmenu"; WorkingDir: "{app}\voicemic-setup"; IconFilename: "{app}\Vaani.exe"; Comment: "Set up the voicemic live speech engine from the files in the install folder (no internet, no permission prompt)"
Name: "{group}\Vaani - Export diagnostics"; Filename: "{app}\Vaani.exe"; Parameters: "--diagnostics"; WorkingDir: "{app}"; Comment: "Write a support zip (no secrets) to your Desktop"
Name: "{group}\Vaani - Check installed files"; Filename: "{sys}\WindowsPowerShell\v1.0\powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -NoExit -File ""{app}\Verify-Payload.ps1"""; WorkingDir: "{app}"; IconFilename: "{app}\Vaani.exe"; Comment: "Check every bundled file (size + sha256) against payload-manifest.json"
Name: "{group}\Vaani - Health check"; Filename: "{app}\Vaani.exe"; Parameters: "--health-check"; WorkingDir: "{app}"; Comment: "Check microphone, speech model, network and sign-in"
Name: "{group}\Uninstall Vaani"; Filename: "{uninstallexe}"
Name: "{autodesktop}\Vaani"; Filename: "{app}\Vaani.exe"; WorkingDir: "{app}"; Tasks: desktopicon

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "Vaani"; ValueData: """{app}\Vaani.exe"""; Flags: uninsdeletevalue; Tasks: autostart

[Run]
Filename: "{app}\Vaani.exe"; Description: "Start Vaani now"; WorkingDir: "{app}"; Flags: nowait postinstall skipifsilent

[Code]
function DataRoot(): String;
begin
  Result := GetEnv('VAANI_DATA_DIR');
  if Result = '' then Result := ExpandConstant('{localappdata}\Vaani');
end;

function ModelsDir(Param: String): String;
begin
  Result := GetEnv('VAANI_MODELS_DIR');
  if Result = '' then Result := AddBackslash(DataRoot()) + 'models';
end;

function SelfbrainDir(Param: String): String;
begin
  Result := AddBackslash(ModelsDir('')) + 'selfbrain';
end;

function SameSize(A, B: String): Boolean;
var SA, SB: Int64;
begin
  Result := FileSize64(A, SA) and FileSize64(B, SB) and (SA = SB);
end;

function AvatarDir(Param: String): String;
begin
  Result := AddBackslash(DataRoot()) + 'avatar';
end;

{ ---------------------------------------------------------------- bundled big files: skip the copy when the same file is there ---------------------------------------------------------------- }
var
  PayloadAsked: String;

{ True = copy it. False only when the destination already has the same size AND sha256 (checked once per file, the answer is cached). }
function PayloadNeeded(Id: String): Boolean;
var
  Path, Sha: String;
  Bytes, Have: Int64;
  P: Integer;
begin
  P := Pos('|' + Id + '=', PayloadAsked);
  if P > 0 then begin Result := Copy(PayloadAsked, P + Length(Id) + 2, 1) = '1'; Exit; end;
  if Id = 'whisper' then begin Path := AddBackslash(ModelsDir('')) + '{#WhisperName}'; Bytes := {#WhisperBytes}; Sha := '{#WhisperSha}'; end
  else if Id = 'avatar' then begin Path := AddBackslash(AvatarDir('')) + '{#AvatarName}'; Bytes := {#AvatarBytes}; Sha := '{#AvatarSha}'; end
  else if Id = 'triage' then begin Path := AddBackslash(SelfbrainDir('')) + '{#TriageName}'; Bytes := {#TriageBytes}; Sha := '{#TriageSha}'; end
  else begin Path := AddBackslash(SelfbrainDir('')) + '{#SelfbrainName}'; Bytes := {#SelfbrainBytes}; Sha := '{#SelfbrainSha}'; end;
  Result := True;
  if FileExists(Path) and FileSize64(Path, Have) and (Have = Bytes) then
  begin
    try
      if WizardForm <> nil then WizardForm.StatusLabel.Caption := 'Checking the file already on this PC: ' + ExtractFileName(Path) + ' ...';
      Result := LowerCase(GetSHA256OfFile(Path)) <> Sha;
    except
      Result := True;
    end;
  end;
  if Result then PayloadAsked := PayloadAsked + '|' + Id + '=1' else PayloadAsked := PayloadAsked + '|' + Id + '=0';
  if Result then Log('payload ' + Id + ': copying') else Log('payload ' + Id + ': the same file is already there (size + sha256), skipped');
end;

{ copies EXTRA files matching Pattern that sit next to the setup file into Dst (another Whisper model, another avatar); skips a file already there
  with the same size. Nothing is ever downloaded. The bundled model and avatar come from [Files]. }
procedure CopyNextToSetup(Pattern, Dst, What: String);
var
  SrcDir, SrcFile, DstFile, Copied: String;
  FR: TFindRec;
  N: Integer;
begin
  SrcDir := AddBackslash(ExtractFilePath(ExpandConstant('{srcexe}')));
  N := 0; Copied := '';
  if FindFirst(SrcDir + Pattern, FR) then
  try
    repeat
      if (FR.Attributes and FILE_ATTRIBUTE_DIRECTORY) = 0 then
      begin
        SrcFile := SrcDir + FR.Name;
        DstFile := AddBackslash(Dst) + FR.Name;
        if FileExists(DstFile) and (SameSize(SrcFile, DstFile)) then
          Log(What + ' already present, skipped: ' + FR.Name)
        else
        begin
          ForceDirectories(Dst);
          WizardForm.StatusLabel.Caption := 'Copying ' + What + ' ' + FR.Name + ' ...';
          if FileCopy(SrcFile, DstFile, False) then begin N := N + 1; Copied := Copied + FR.Name + ' '; end
          else Log(What + ' copy FAILED: ' + FR.Name);
        end;
      end;
    until not FindNext(FR);
  finally
    FindClose(FR);
  end;
  Log(What + ' files copied: ' + IntToStr(N) + ' ' + Copied);
end;

{ ---------------------------------------------------------------- live speech engine (voicemic) ---------------------------------------------------------------- }
var
  VmPage: TWizardPage;
  VmCheck: TNewCheckBox;
  VmMemo: TNewMemo;
  VmSkip: TNewButton;
  VmCancelFile, VmResultJson, VmLogFile, VmOutcome, PayloadOutcome: String;
  VmSkipped: Boolean;

{ /VOICEMIC=1 or 0 decides; without it: ticked in the wizard, OFF for silent installs (an unattended install leaves the user profile alone unless asked). }
function VoicemicDefault(): Boolean;
var P: String;
begin
  P := ExpandConstant('{param:VOICEMIC|}');
  if P = '1' then Result := True
  else if P = '0' then Result := False
  else Result := not WizardSilent();
end;

function VoicemicChosen(): Boolean;
begin
  if VmCheck = nil then Result := VoicemicDefault() else Result := VmCheck.Checked;
end;

function VoicemicDryRun(): Boolean;
begin
  Result := ExpandConstant('{param:VOICEMICDRYRUN|0}') = '1';
end;

function VmExplanation(): String;
begin
  Result :=
    'What it does: Vaani can write your words on the screen WHILE you speak (live), in Hindi, English and Hinglish, with the free voicemic speech engine. ' +
    'Without it Vaani uses Whisper (included as well), which writes the whole sentence after you stop speaking.' + #13#10 + #13#10 +
    'Everything it needs is INSIDE this setup: no internet, no download, no Windows permission prompt. If the box is ticked, after Vaani is installed:' + #13#10 +
    '- a private Python 3.12 and the voicemic packages are unpacked into %USERPROFILE%\.voicemic (about 300 MB on disk; your other Python, if any, is not touched)' + #13#10 +
    '- the Shruti speech model (about 30 MB) is copied there, the speech engine library (about 2 MB) into %USERPROFILE%\.cache\cactus' + #13#10 +
    '- a short offline test makes live text from a test sentence spoken by a Windows voice (under a minute in all).' + #13#10 +
    'Your audio never leaves this PC. If something fails, Vaani is still installed and works with Whisper. You can do it later from the Start Menu: "Vaani - Set up live speech" (also offline).' + #13#10 + #13#10 +
    'Hinglish: Yeh kya karta hai: Vaani aapke bolte-bolte hi aapke shabd screen par likh sakti hai (live), Hindi, English aur Hinglish mein, free voicemic speech engine se. ' +
    'Iske bina Vaani Whisper use karti hai (woh bhi included hai), jo aapke rukne ke baad poora sentence likhta hai.' + #13#10 +
    'Sab kuch isi setup ke andar hai: internet nahi chahiye, koi download nahi, Windows ka permission (UAC) prompt nahi. Box tick ho to Vaani install hone ke baad ' +
    'ek private Python 3.12 aur voicemic ke parts %USERPROFILE%\.voicemic mein khulte hain (lagbhag 300 MB), Shruti model wahan copy hota hai, aur ek chhota offline test hota hai. ' +
    'Aapki awaaz is PC se bahar nahi jaati. Kuch fail ho to bhi Vaani install hogi aur Whisper ke saath chalegi; baad mein Start Menu se "Vaani - Set up live speech" chala sakte hain (woh bhi offline).';
end;

procedure VmSkipClick(Sender: TObject);
begin
  VmSkipped := True;
  if VmCancelFile <> '' then SaveStringToFile(VmCancelFile, 'cancel', False);
  VmSkip.Enabled := False;
  VmSkip.Caption := 'Stopping ...';
  WizardForm.StatusLabel.Caption := 'Live speech engine: stopping the setup (Vaani itself is installed) ...';
end;

procedure InitializeWizard();
begin
  VmPage := CreateCustomPage(wpSelectTasks, 'Live speech engine (voicemic)', 'Optional: words appear while you speak (Hindi, English, Hinglish). Live text, bolte-bolte.');
  VmCheck := TNewCheckBox.Create(VmPage);
  VmCheck.Parent := VmPage.Surface;
  VmCheck.Left := 0;
  VmCheck.Top := 0;
  VmCheck.Width := VmPage.SurfaceWidth;
  VmCheck.Height := ScaleY(20);
  VmCheck.Caption := 'Set up the live speech engine (voicemic) now';
  VmCheck.Checked := VoicemicDefault();
  VmMemo := TNewMemo.Create(VmPage);
  VmMemo.Parent := VmPage.Surface;
  VmMemo.Left := 0;
  VmMemo.Top := VmCheck.Top + VmCheck.Height + ScaleY(6);
  VmMemo.Width := VmPage.SurfaceWidth;
  VmMemo.Height := VmPage.SurfaceHeight - VmMemo.Top;
  VmMemo.ReadOnly := True;
  VmMemo.ScrollBars := ssVertical;
  VmMemo.WordWrap := True;
  VmMemo.Lines.Text := VmExplanation();

  VmSkip := TNewButton.Create(WizardForm);
  VmSkip.Parent := WizardForm.InstallingPage;
  VmSkip.Left := WizardForm.ProgressGauge.Left;
  VmSkip.Top := WizardForm.ProgressGauge.Top + WizardForm.ProgressGauge.Height + ScaleY(16);
  VmSkip.Width := ScaleX(200);
  VmSkip.Height := ScaleY(25);
  VmSkip.Caption := 'Skip the speech setup';
  VmSkip.Visible := False;
  VmSkip.OnClick := @VmSkipClick;
end;

function UpdateReadyMemo(Space, NewLine, MemoUserInfoInfo, MemoDirInfo, MemoTypeInfo, MemoComponentsInfo, MemoGroupInfo, MemoTasksInfo: String): String;
begin
  Result := '';
  if MemoUserInfoInfo <> '' then Result := Result + MemoUserInfoInfo + NewLine + NewLine;
  if MemoDirInfo <> '' then Result := Result + MemoDirInfo + NewLine + NewLine;
  if MemoTypeInfo <> '' then Result := Result + MemoTypeInfo + NewLine + NewLine;
  if MemoComponentsInfo <> '' then Result := Result + MemoComponentsInfo + NewLine + NewLine;
  if MemoGroupInfo <> '' then Result := Result + MemoGroupInfo + NewLine + NewLine;
  if MemoTasksInfo <> '' then Result := Result + MemoTasksInfo + NewLine + NewLine;
  Result := Result + 'Live speech engine (voicemic):' + NewLine + Space;
  if VoicemicChosen() then
    Result := Result + 'set it up after the install (offline, from the files in this setup; no permission prompt)'
  else
    Result := Result + 'not now (Start Menu > Vaani - Set up live speech, any time later, offline)';
  Result := Result + NewLine + NewLine + 'Included (no download): Whisper speech model, avatar, offline brain files (llama.cpp + the fine-tuned Qwen3.5-2B screen brain: window work by voice, screen mode on by default).';
end;

function VmNowIso(): String;
begin
  Result := GetDateTimeString('yyyy-mm-dd', '-', ':') + 'T' + GetDateTimeString('hh:nn:ss', '-', ':');
end;

{ The state file Vaani's diagnostics read: state + step + code + time only (no text, no paths). }
procedure VmWriteResult(State, Step: String; Code: Integer);
begin
  if VmResultJson = '' then Exit;
  ForceDirectories(ExtractFileDir(VmResultJson));
  SaveStringToFile(VmResultJson, '{"state":"' + State + '","step":"' + Step + '","exit_code":' + IntToStr(Code) + ',"at":"' + VmNowIso() + '","source":"installer"}', False);
end;

procedure VmOnLog(const S: String; const Error, FirstLine: Boolean);
begin
  Log('voicemic: ' + S);
  if Pos('STATUS: ', S) = 1 then
    WizardForm.StatusLabel.Caption := 'Live speech engine: ' + Copy(S, 9, 200);
end;

function VmStepText(Code: Integer): String;
begin
  case Code of
    2: Result := 'bad setup parameters';
    11: Result := 'the speech engine files in the install folder are missing or damaged (run this setup again)';
    12: Result := 'the private Python could not be unpacked or does not start';
    13: Result := 'the voicemic packages could not be unpacked';
    14: Result := 'the user folder path is too long for the speech engine files';
    15: Result := 'the Shruti model could not be copied';
    16: Result := 'the speech engine library could not be placed';
    17: Result := 'the offline test of the engine failed';
    30: Result := 'you skipped it';
    31: Result := 'it took too long and was stopped';
  else
    Result := 'unexpected error (code ' + IntToStr(Code) + ')';
  end;
end;

procedure VmFinish(Ok: Boolean; Why: String);
begin
  if Ok then
    VmOutcome := 'Live speech engine (voicemic) is ready. Vaani will ask once whether to use it for the microphone.'
  else
    VmOutcome := 'Live speech engine (voicemic) was NOT set up: ' + Why + '. Vaani is installed and works with Whisper. ' +
      'You can try again any time (offline): Start Menu > "Vaani - Set up live speech". Log: ' + VmLogFile;
  Log('voicemic outcome: ' + VmOutcome);
end;

procedure RunVoicemicSetup();
var
  Ps, SetupDir, LogDir, Stamp, StatusFile, UParams: String;
  Rc: Integer;
  Started: Boolean;
begin
  SetupDir := ExpandConstant('{app}\voicemic-setup');
  Ps := ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe');
  LogDir := AddBackslash(DataRoot()) + 'logs';
  ForceDirectories(LogDir);
  Stamp := GetDateTimeString('yyyymmdd-hhnnss', '-', ':');
  VmLogFile := LogDir + '\voicemic-setup-' + Stamp + '.log';
  VmResultJson := LogDir + '\voicemic-setup-result.json';
  if not VoicemicChosen() then
  begin
    if not FileExists(VmResultJson) then VmWriteResult('skipped', 'not_chosen', 0);
    Log('voicemic: not chosen (Start Menu > Vaani - Set up live speech does it later, offline)');
    Exit;
  end;
  if not FileExists(SetupDir + '\Setup-Voicemic.ps1') then
  begin
    VmWriteResult('failed', 'files', 11);
    VmFinish(False, 'the setup files are missing from the install folder');
    Exit;
  end;
  StatusFile := ExpandConstant('{tmp}\vm-status.txt');
  VmCancelFile := ExpandConstant('{tmp}\vm-cancel.flag');
  WizardForm.ProgressGauge.Style := npbstMarquee;
  WizardForm.FilenameLabel.Caption := '';
  VmSkip.Visible := True;
  try
    { as the person who runs Setup (per-user install, no elevation): local copy + venv + offline self-test }
    WizardForm.StatusLabel.Caption := 'Live speech engine: setting it up from the files in this setup (no internet) ...';
    UParams := '-NoProfile -ExecutionPolicy Bypass -File "' + SetupDir + '\Setup-Voicemic.ps1" -Silent -Source installer -LogFile "' + VmLogFile +
      '" -StatusFile "' + StatusFile + '" -ResultFile "' + VmResultJson + '" -CancelFile "' + VmCancelFile + '"';
    if VoicemicDryRun() then UParams := UParams + ' -DryRun';
    if IsAdminInstallMode() then
      Started := ExecAsOriginalUser(Ps, UParams, SetupDir, SW_HIDE, ewWaitUntilTerminated, Rc)
    else
      Started := ExecAndLogOutput(Ps, UParams, SetupDir, SW_HIDE, ewWaitUntilTerminated, Rc, @VmOnLog);
    if not Started then
    begin
      VmWriteResult('failed', 'start', Rc);
      VmFinish(False, 'PowerShell could not start (code ' + IntToStr(Rc) + ')');
    end
    else if (Rc = 0) and VoicemicDryRun() then
      VmOutcome := 'Live speech engine (voicemic): dry run only, the files were checked and nothing was set up.'
    else if Rc = 0 then VmFinish(True, '')
    else VmFinish(False, VmStepText(Rc));
  finally
    VmSkip.Visible := False;
    WizardForm.ProgressGauge.Style := npbstNormal;
    DeleteFile(VmCancelFile);
  end;
end;

{ Checks every bundled file (size + sha256) against payload-manifest.json; writes logs\payload-verify-result.json (ids only) for the diagnostics. }
procedure RunPayloadVerify();
var
  Ps, Params: String;
  Rc: Integer;
begin
  Ps := ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe');
  WizardForm.StatusLabel.Caption := 'Checking the installed files (size + sha256, about 2.4 GB) ...';
  WizardForm.FilenameLabel.Caption := '';
  Params := '-NoProfile -ExecutionPolicy Bypass -File "' + ExpandConstant('{app}\Verify-Payload.ps1') + '" -Source installer -DataDir "' + DataRoot() +
    '" -ModelsDir "' + ModelsDir('') + '" -AvatarDir "' + AvatarDir('') + '"';
  if not ExecAndLogOutput(Ps, Params, ExpandConstant('{app}'), SW_HIDE, ewWaitUntilTerminated, Rc, nil) then
    PayloadOutcome := 'The installed files could not be checked (PowerShell did not start, code ' + IntToStr(Rc) + ').'
  else if Rc <> 0 then
    PayloadOutcome := 'Some installed files are missing or damaged (see the setup log or run Start Menu > "Vaani - Check installed files"). Run this setup again.'
  else
    PayloadOutcome := '';
  Log('payload verify exit ' + IntToStr(Rc));
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then
  begin
    CopyNextToSetup('ggml-*.bin', ModelsDir(''), 'speech model');
    CopyNextToSetup('*.vrm', AvatarDir(''), 'avatar model');
    RunPayloadVerify();
    RunVoicemicSetup();
  end;
end;

procedure CurPageChanged(CurPageID: Integer);
begin
  if (CurPageID = wpFinished) and ((VmOutcome <> '') or (PayloadOutcome <> '')) then
  begin
    if PayloadOutcome <> '' then WizardForm.FinishedLabel.Caption := WizardForm.FinishedLabel.Caption + #13#10#13#10 + PayloadOutcome;
    if VmOutcome <> '' then WizardForm.FinishedLabel.Caption := WizardForm.FinishedLabel.Caption + #13#10#13#10 + VmOutcome;
    WizardForm.FinishedLabel.AdjustHeight();
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Data, Vm: String;
begin
  if CurUninstallStep <> usPostUninstall then Exit;
  Data := DataRoot();
  { default and silent: KEEP. The data folder (logs, settings, secrets, models) is only removed after an explicit Yes (default button is No). }
  if DirExists(Data) then
    if SuppressibleMsgBox('Also delete your Vaani data (settings, logs, saved sign-in, speech / avatar / brain models, about 1.9 GB) in' + #13#10 + Data + ' ?' + #13#10 + #13#10 + 'Choose No to keep it for a later install.', mbConfirmation, MB_YESNO or MB_DEFBUTTON2, IDNO) = IDYES then
      DelTree(Data, True, True, True);
  { the live speech engine (venv + model) is user data too: kept unless the person says Yes (default No; a silent uninstall keeps it) }
  Vm := ExpandConstant('{%USERPROFILE}\.voicemic');
  if DirExists(Vm) then
    if SuppressibleMsgBox('Also delete the live speech engine (voicemic: private Python, venv and the Shruti model, about 300 MB) in' + #13#10 + Vm + ' ?' + #13#10 + #13#10 + 'Choose No to keep it (another program or a later Vaani install can use it).', mbConfirmation, MB_YESNO or MB_DEFBUTTON2, IDNO) = IDYES then
      DelTree(Vm, True, True, True);
end;
