#define MyAppName "DayZ-Map.ru Companion"
#define MyAppPublisher "DayZ-Map.ru"
#define MyAppExeName "DayZMapCompanion.exe"
#define MyAppVersion GetEnv("DAYZ_COMPANION_VERSION")
#define OcrPublishDir AddBackslash(SourcePath) + "..\artifacts\publish\ocr\"

#if !FileExists(OcrPublishDir + "tesseract.exe") || !FileExists(OcrPublishDir + "tessdata\eng.traineddata") || !FileExists(OcrPublishDir + "tessdata\rus.traineddata")
  #error Run Stage-BundledOcr.ps1 for artifacts\publish before compiling the installer.
#endif

#if MyAppVersion == ""
  #define MyAppVersion "0.11.1"
#endif

[Setup]
AppId={{7E8F9DF7-7C0A-4D93-9DA8-4B4C6D40F23F}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
DefaultDirName={autopf}\{#MyAppName}
UsePreviousAppDir=yes
DisableDirPage=no
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
UninstallDisplayIcon={app}\{#MyAppExeName}
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=admin
OutputDir=..\artifacts\installer
OutputBaseFilename=DayZ-Map-ru-Companion-Setup-{#MyAppVersion}
SetupIconFile=..\assets\dayz-map-companion.ico
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
RestartApplications=no
CloseApplicationsFilter={#MyAppExeName}

[Languages]
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "..\artifacts\publish\{#MyAppExeName}"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\artifacts\publish\*"; Excludes: "{#MyAppExeName}"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Registry]
Root: HKLM64; Subkey: "Software\DayZMapRuCompanion"; ValueType: string; ValueName: "InstallDir"; ValueData: "{app}"; Flags: uninsdeletevalue uninsdeletekeyifempty

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[InstallDelete]
Type: files; Name: "{app}\{#MyAppExeName}"
Type: files; Name: "{app}\Crosslay.exe"

[Code]
procedure StopProcess(const ExeName: String);
var
  ResultCode: Integer;
begin
  Exec(ExpandConstant('{cmd}'), '/c taskkill /IM "' + ExeName + '" /T >nul 2>nul', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Sleep(3000);
  Exec(ExpandConstant('{cmd}'), '/c taskkill /IM "' + ExeName + '" /T /F >nul 2>nul', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
end;

procedure StopRunningApp();
begin
  StopProcess('{#MyAppExeName}');
  StopProcess('Crosslay.exe');
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  BootstrapDir, BootstrapExe: String;
  ResultCode: Integer;
begin
  StopRunningApp();
  Result := '';
  ExtractTemporaryFile('{#MyAppExeName}');
  BootstrapDir := ExpandConstant('{autopf}\{#MyAppName} Upgrade');
  BootstrapExe := BootstrapDir + '\{#MyAppExeName}';
  if not ForceDirectories(BootstrapDir) or not CopyFile(ExpandConstant('{tmp}\{#MyAppExeName}'), BootstrapExe, False) then
  begin
    Result := 'Не удалось подготовить перенос прежней установки.';
    Exit;
  end;
  try
    if not ExecAsOriginalUser(BootstrapExe, '--prepare-legacy-upgrade', BootstrapDir, SW_HIDE, ewWaitUntilTerminated, ResultCode) or (ResultCode <> 0) then
      Result := 'Не удалось удалить прежнюю установку Companion. Настройки сохранены. Закройте Companion и запустите установщик обычным двойным щелчком, без команды «Запуск от имени администратора».';
  finally
    DeleteFile(BootstrapExe);
    RemoveDir(BootstrapDir);
  end;
end;

function InitializeUninstall(): Boolean;
begin
  StopRunningApp();
  Result := True;
end;

[Run]
Filename: "{app}\{#MyAppExeName}"; Parameters: "--finish-legacy-upgrade"; Flags: runhidden runasoriginaluser waituntilterminated
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(MyAppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent runasoriginaluser

[UninstallRun]
Filename: "{app}\{#MyAppExeName}"; Parameters: "--remove-performance-tasks"; Flags: runhidden waituntilterminated; RunOnceId: "RemovePerformanceTasks"
