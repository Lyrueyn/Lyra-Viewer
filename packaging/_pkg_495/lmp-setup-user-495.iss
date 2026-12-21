; 本地升级沿用 4.9.4 的安装标识、目标目录和权限。安装前请先退出正在运行的播放器。
#define MyAppName "璃鸢镜"
#define MyAppVersion "4.9.5"
#define MyAppPublisher "Lyrueyn"
#define MyAppExeName "WinUIGui.exe"
#define SrcDir "F:\DSH\LocalMediaPlayer-Workspace\builds\LyraViewer-4.9.5"

[Setup]
AppId={{8F3A2C41-7B9E-4D6A-9C2B-5E1D8A3F0C72}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
; ★ 当前用户安装：装到 %LOCALAPPDATA%\LocalMediaPlayer
DefaultDirName={localappdata}\LocalMediaPlayer
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
OutputDir=F:\DSH\LocalMediaPlayer-Workspace\packaging\_pkg_495\inno-out-495
OutputBaseFilename=LyraViewer-Setup-4.9.5
Compression=lzma2/normal
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=admin
UninstallDisplayIcon={app}\{#MyAppExeName}
SetupLogging=yes
AllowNoIcons=yes
DisableDirPage=no
DisableReadyPage=no

[Languages]
Name: "chinesesimp"; MessagesFile: "compiler:Languages\ChineseSimplified.isl"

[Tasks]
Name: "desktopicon"; Description: "创建桌面快捷方式"; GroupDescription: "附加图标:"; Flags: checkedonce

[Registry]
Root: HKCU; Subkey: "Software\Classes\.lyrnb"; ValueType: string; ValueName: ""; ValueData: "LyraNotebook"; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\LyraNotebook"; ValueType: string; ValueName: ""; ValueData: "Lyra 笔记本"; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\LyraNotebook\DefaultIcon"; ValueType: string; ValueName: ""; ValueData: "{app}\WinUIGui.exe,0"; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\LyraNotebook\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\WinUIGui.exe"" ""%1"""; Flags: uninsdeletekey
[Files]
Source: "..\_pkg_494\runtime\windowsdesktop-runtime-win-x64.exe"; DestDir: "{tmp}"; Flags: deleteafterinstall
Source: "{#SrcDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs; Excludes: "post-install.ps1,uninstall.ps1,setup-log.txt,crash.log,*.log,*.log.old*,dm_debug.log,dm_recv.log,dsh_engine.log,audio_dump.f32,local_media.db,local_media.db-wal,local_media.db-shm,config.json,player_settings.json,playwright_cookies.json,data\*,_*.png"

[Dirs]
Name: "{app}\data"; Flags: uninsneveruninstall

[Icons]
Name: "{userprograms}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{userprograms}\卸载 {#MyAppName}"; Filename: "{uninstallexe}"
Name: "{userdesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
Filename: "{tmp}\windowsdesktop-runtime-win-x64.exe"; Parameters: "/install /quiet /norestart"; StatusMsg: "正在安装 .NET 10 运行时（首次需要，约 1 分钟）..."; Flags: waituntilterminated runhidden
Filename: "{app}\{#MyAppExeName}"; Description: "立即启动 {#MyAppName}"; Flags: nowait postinstall skipifsilent
