; 瞬阅 MarkIn Windows 安装向导脚本（Inno Setup 6）
; 免管理员用户态安装到 %LOCALAPPDATA%\Programs\MarkIn，支持覆盖升级、.md 关联与开机静默自启

#ifndef AppVersion
  #define AppVersion "0.2.0"
#endif
#ifndef SourceDir
  #define SourceDir "..\.temp\release\0.2.0\MarkIn-0.2.0-win-x64"
#endif
#ifndef OutputDir
  #define OutputDir "..\.temp\release\0.2.0"
#endif

[Setup]
AppId={{8E9B7F2D-5A41-4C8B-A19E-7D6C3F204E1A}
AppName=瞬阅 MarkIn
AppVersion={#AppVersion}
AppVerName=瞬阅 MarkIn {#AppVersion}
AppPublisher=renwuai
AppPublisherURL=https://github.com/renwuai/MarkIn
AppSupportURL=https://github.com/renwuai/MarkIn/issues
AppUpdatesURL=https://github.com/renwuai/MarkIn/releases
DefaultDirName={localappdata}\Programs\MarkIn
DefaultGroupName=瞬阅 MarkIn
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir={#OutputDir}
OutputBaseFilename=MarkIn-Setup-{#AppVersion}
SetupIconFile=..\MarkIn.ico
UninstallDisplayIcon={app}\MarkIn.exe
UninstallDisplayName=瞬阅 MarkIn
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
RestartApplications=no
ChangesAssociations=yes
LicenseFile=..\LICENSE

[Languages]
Name: "chinesesimplified"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "创建桌面快捷方式"; GroupDescription: "快捷方式："
Name: "assocmd"; Description: "将 MarkIn 注册为 .md / .markdown 文件打开方式"; GroupDescription: "系统集成："
Name: "autostart"; Description: "开机静默自启（驻留系统托盘，毫秒唤起）"; GroupDescription: "系统集成："; Flags: unchecked

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\瞬阅 MarkIn"; Filename: "{app}\MarkIn.exe"
Name: "{autodesktop}\瞬阅 MarkIn"; Filename: "{app}\MarkIn.exe"; Tasks: desktopicon

[Registry]
; 用户态注册 .md / .markdown 打开方式（保留系统默认应用）
Root: HKCU; Subkey: "Software\Classes\MarkIn.MarkdownFile"; ValueType: string; ValueName: ""; ValueData: "Markdown 文档 (MarkIn)"; Flags: uninsdeletekey; Tasks: assocmd
Root: HKCU; Subkey: "Software\Classes\MarkIn.MarkdownFile\DefaultIcon"; ValueType: string; ValueName: ""; ValueData: """{app}\MarkIn.exe"",0"; Tasks: assocmd
Root: HKCU; Subkey: "Software\Classes\MarkIn.MarkdownFile\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\MarkIn.exe"" ""%1"""; Tasks: assocmd
Root: HKCU; Subkey: "Software\Classes\.md\OpenWithProgids"; ValueType: none; ValueName: "MarkIn.MarkdownFile"; Flags: uninsdeletevalue; Tasks: assocmd
Root: HKCU; Subkey: "Software\Classes\.markdown\OpenWithProgids"; ValueType: none; ValueName: "MarkIn.MarkdownFile"; Flags: uninsdeletevalue; Tasks: assocmd

; 可选开机静默自启
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "MarkIn"; ValueData: """{app}\MarkIn.exe"" --background"; Flags: uninsdeletevalue; Tasks: autostart

[Run]
Filename: "{app}\MarkIn.exe"; Description: "立即启动 瞬阅 MarkIn"; Flags: nowait postinstall skipifsilent

[Code]
// 检测本机是否安装 .NET 8 Desktop Runtime (x64)，若缺失则中文提示并引导前往微软官网下载
function HasDotNet8DesktopRuntime(): Boolean;
var
  FindRec: TFindRec;
  SearchDir: String;
begin
  Result := False;
  SearchDir := ExpandConstant('{pf}\dotnet\shared\Microsoft.WindowsDesktop.App\8.*');
  if FindFirst(SearchDir, FindRec) then
  begin
    Result := True;
    FindClose(FindRec);
    Exit;
  end;
  SearchDir := ExpandConstant('{userpf}\..\.dotnet\shared\Microsoft.WindowsDesktop.App\8.*');
  if FindFirst(SearchDir, FindRec) then
  begin
    Result := True;
    FindClose(FindRec);
  end;
end;

function InitializeSetup(): Boolean;
var
  ErrCode: Integer;
begin
  Result := True;
  if not HasDotNet8DesktopRuntime() then
  begin
    if MsgBox('检测到当前系统尚未安装 .NET 8 Desktop Runtime (x64)（瞬阅 MarkIn 运行环境，仅需安装一次）。' + #13#10 + #13#10 +
              '点击「是」继续安装 MarkIn 并打开微软官方下载页，点击「否」直接继续安装。',
              mbInformation, MB_YESNO) = IDYES then
    begin
      ShellExec('open', 'https://dotnet.microsoft.com/download/dotnet/8.0', '', '', SW_SHOWNORMAL, ewNoWait, ErrCode);
    end;
  end;
end;
