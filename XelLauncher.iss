; Inno Setup Script for XelLauncher
; Compile with Inno Setup 6.x

#ifdef Beta
#define MyAppName "XelLauncherBeta"
#else
#define MyAppName "XelLauncher"
#endif
#ifndef MyAppVersion
  #error Build with Tools/Pack-Velopack.ps1
#endif
#ifndef PortableDir
  #error PortableDir is required
#endif
#define MyAppPublisher "Tinch"
#define MyAppURL "https://github.com/lTinchl/Xel-Launcher"
#define MyAppExeName "XelLauncher.exe"

[Setup]
#ifdef Beta
AppId=XelLauncherBeta
#else
AppId={{8A7E3C2D-1B4F-4E9A-8C5D-6F1E3A2B4D7C}
#endif
AppName={#MyAppName}
AppVerName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppPublisherURL={#MyAppURL}
AppSupportURL={#MyAppURL}
AppUpdatesURL={#MyAppURL}
DefaultDirName={autopf}\{#MyAppName}
DefaultGroupName={#MyAppName}
AllowNoIcons=yes
OutputDir=output
#ifdef Beta
OutputBaseFilename=XelLauncherBeta-beta-Setup
#else
OutputBaseFilename=XelLauncher-{#MyAppVersion}-Setup
#endif
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
PrivilegesRequired=lowest
MinVersion=10.0
ArchitecturesAllowed=x64
ArchitecturesInstallIn64BitMode=x64
UninstallDisplayIcon={app}\{#MyAppExeName}
UninstallDisplayName={#MyAppName}

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "chinesesimplified"; MessagesFile: "compiler:Languages\ChineseSimplified.isl"

[CustomMessages]
english.RemoveProfile=Also delete {#MyAppName} user data?%n%n%1%n%nThis permanently removes settings, account backups, playtime and custom images. Choose No to keep them.
chinesesimplified.RemoveProfile=是否同时删除 {#MyAppName} 的用户数据？%n%n%1%n%n选择“是”将永久删除配置、账号备份、游玩时长和自定义图片。选择“否”将保留这些数据。
english.ProfileLeft=Some files could not be removed. Please check %1.
chinesesimplified.ProfileLeft=仍有文件未删除，请检查 %1。


[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#PortableDir}\*"; DestDir: "{app}"; Excludes: "\Data\*"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "{#PortableDir}\Data\load\*"; DestDir: "{app}\Data\load"; Excludes: "\EndSteam\*"; Flags: onlyifdoesntexist recursesubdirs uninsneveruninstall
Source: "{#PortableDir}\Data\load\EndSteam\*"; DestDir: "{app}\current\EndSteam"; Flags: ignoreversion recursesubdirs

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{group}\{cm:UninstallProgram,{#MyAppName}}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(MyAppName, '&', '&&')}}"; Flags: postinstall nowait skipifsilent

[UninstallDelete]
Type: dirifempty; Name: "{app}"

[Code]
var
  HasPortableLayout: Boolean;

function IsWindows10Version22H2OrLater: Boolean;
var
  Version: TWindowsVersion;
begin
  GetWindowsVersionEx(Version);
  Result :=
    (Version.Major > 10) or
    ((Version.Major = 10) and
      ((Version.Minor > 0) or
      ((Version.Minor = 0) and (Version.Build >= 19045))));
end;

function InitializeSetup: Boolean;
begin
  Result := True;
  if not IsWindows10Version22H2OrLater then
  begin
    MsgBox(
      'XelLauncher requires Windows 10 version 22H2 (build 19045) or later.' + #13#10#13#10 +
      'Please upgrade Windows before installing.',
      mbCriticalError,
      MB_OK);
    Result := False;
  end;
end;

function AttributesOf(Path: String): Integer;
  external 'GetFileAttributesW@kernel32.dll stdcall';

function PlainDir(const Path: String): Boolean;
var
  Attr: Integer;
begin
  Attr := AttributesOf(Path);
  Result := (Attr <> -1) and ((Attr and $410) = $10);
end;

function InList(const Name, Items: String): Boolean;
begin
  Result := (Pos('|', Name) = 0) and
    (Pos('|' + Lowercase(Name) + '|', '|' + Items + '|') > 0);
end;

function IsRuntimeFile(const Name: String): Boolean;
begin
  Result := InList(ExtractFileExt(Name),
    '.dll|.exe|.bin|.gryph|.dat|.pak|.db|.meta|.assets|.info|.xml|.json|.so|.ico|.svg') or
    InList(Name, 'steam_appid.txt|game_files|globalgamemanagers') or
    (Pos('game_files_', Name) = 1) or
    (InList(ExtractFileExt(Name), '.png|.webp|.tmp') and
      (Length(Name) > 40) and (Copy(Name, 7, 1) = '-') and
      (StrToIntDef(Copy(Name, 1, 6), -1) >= 0));
end;

// Never recurse through a junction, symbolic link or an unrecognized root.
procedure RemoveManagedTree(const Path: String; UserConfirmed: Boolean);
var
  F: TFindRec;
  Child: String;
begin
  if not PlainDir(Path) then Exit;
  if FindFirst(Path + '\*', F) then
  try
    repeat
      if (F.Name <> '.') and (F.Name <> '..') and ((F.Attributes and $400) = 0) then
      begin
        Child := Path + '\' + F.Name;
        if (F.Attributes and $10) <> 0 then
          RemoveManagedTree(Child, UserConfirmed)
        else if UserConfirmed or IsRuntimeFile(F.Name) then
          if not DeleteFile(Child) then Log('Could not delete ' + Child);
      end;
    until not FindNext(F);
  finally
    FindClose(F);
  end;
  RemoveDir(Path);
end;

procedure RemoveSelected(const Path, Dirs, Files: String; UserConfirmed: Boolean);
var
  F: TFindRec;
  Child: String;
begin
  if not PlainDir(Path) then Exit;
  if FindFirst(Path + '\*', F) then
  try
    repeat
      Child := Path + '\' + F.Name;
      if (F.Attributes and $400) = 0 then
      begin
        if ((F.Attributes and $10) <> 0) and InList(F.Name, Dirs) then
          RemoveManagedTree(Child, UserConfirmed)
        else if ((F.Attributes and $10) = 0) and InList(F.Name, Files) then
          DeleteFile(Child);
      end;
    until not FindNext(F);
  finally
    FindClose(F);
  end;
  RemoveDir(Path);
end;

procedure CleanRuntime(const Root: String);
begin
  if not PlainDir(Root) then Exit;
  RemoveSelected(Root + '\load',
    'arkofficial|arkbilibili|arkglobal|endofficial|endbilibili|endglobal|endplay|endsteam|.state|.staging',
    '.steam-version', False);
  RemoveSelected(Root + '\img',
    'arknights|arknightsen|arknightsjp|arknightskr|endfield|globalendfield', '', False);
  RemoveSelected(Root + '\logs', '', 'app.log|app.log.bak', False);
end;

procedure CleanInstallation(const Root: String);
var
  P: String;
  F: TFindRec;
begin
  if not PlainDir(Root) or (ExtractFileDir(Root) = Root) then Exit;
  P := Root + '\packages';
  if PlainDir(P) then
  begin
    if FindFirst(P + '\{#MyAppName}-*.nupkg*', F) then
    try
      repeat
        if ((F.Attributes and $410) = 0) and
          InList(ExtractFileExt(F.Name), '.nupkg|.partial') then
          DeleteFile(P + '\' + F.Name);
      until not FindNext(F);
    finally
      FindClose(F);
    end;
    RemoveSelected(P, '', '.betaid|.velopack_lock', False);
  end;
  P := Root + '\Data';
  if PlainDir(P) and (HasPortableLayout or FileExists(P + '\.migration-v1') or FileExists(P + '\.cleanup-v1') or FileExists(P + '\.cleanup-v2')) then
  begin
    CleanRuntime(P);
    RemoveSelected(P, '', '.migration-v1|.cleanup-v1|.cleanup-v2', False);
  end;
  // Only touch the old flat layout in a dedicated launcher directory.
  if CompareText(ExtractFileName(Root), '{#MyAppName}') = 0 then
  begin
    CleanRuntime(Root);
    RemoveSelected(Root + '\Lib', 'linux-x64', '7z.dll', False);
    RemoveSelected(Root + '\Resources', 'icon', '', False);
  end;
  if HasPortableLayout and PlainDir(Root + '\current') then
  begin
    RemoveSelected(Root + '\current\Resources', 'payloaddefaults|icon', '', False);
    RemoveSelected(Root + '\current\Lib', 'linux-x64', '7z.dll', False);
    RemoveSelected(Root + '\current', 'endsteam', 'sq.version|XelLauncher.exe', False);
  end;
  RemoveDir(Root);
end;

procedure CleanProfile(const Profile: String; Confirmed: Boolean);
begin
  if not Confirmed then Exit;
  RemoveSelected(Profile,
    'accountbackups|endaccountbackups|globalendaccountbackups|custombackgrounds|customtoolicons|gamecovers|webview2cache|config|installations',
    'config.json|config.json.bak|.config-write.lock|playtime.json|skylandsign.log|skportsign.log', True);
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Profile: String;
begin
  if CurUninstallStep = usUninstall then
    HasPortableLayout := FileExists(ExpandConstant('{app}\.portable')) and
      FileExists(ExpandConstant('{app}\current\sq.version'));
  if CurUninstallStep <> usPostUninstall then Exit;
  CleanInstallation(ExpandConstant('{app}'));
  Profile := ExpandConstant('{localappdata}\{#MyAppName}');
  if UninstallSilent or not PlainDir(Profile) then Exit;
  if MsgBox(FmtMessage(CustomMessage('RemoveProfile'), [Profile]),
    mbConfirmation, MB_YESNO or MB_DEFBUTTON2) <> IDYES then Exit;
  CleanProfile(Profile, True);
  if DirExists(Profile) then
    MsgBox(FmtMessage(CustomMessage('ProfileLeft'), [Profile]), mbInformation, MB_OK);
end;
