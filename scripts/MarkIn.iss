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

[InstallDelete]
; 覆盖安装前清理程序目录中可能残留的旧版自包含运行时 DLL（用户配置存于 %AppData%\MarkIn，不受影响）
Type: files; Name: "{app}\*.dll"
Type: files; Name: "{app}\*.exe"
Type: filesandordirs; Name: "{app}\zh-Hans"
Type: filesandordirs; Name: "{app}\zh-Hant"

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
// 在指定 dotnet 根目录下检查是否存在 8.x 版本的 Microsoft.WindowsDesktop.App 运行时目录
function HasDotNet8InDir(const RootDir: String): Boolean;
var
  FindRec: TFindRec;
  SearchDir: String;
begin
  Result := False;
  if RootDir = '' then Exit;
  SearchDir := AddBackslash(RootDir) + 'shared\Microsoft.WindowsDesktop.App\8.*';
  if FindFirst(SearchDir, FindRec) then
  begin
    try
      repeat
        if (FindRec.Attributes and FILE_ATTRIBUTE_DIRECTORY) <> 0 then
        begin
          Result := True;
          Exit;
        end;
      until not FindNext(FindRec);
    finally
      FindClose(FindRec);
    end;
  end;
end;

// 按微软官方标准查询指定注册表视图（64位 / 32位）中的 .NET 8 x64 Desktop Runtime 登记项
function HasDotNet8InRegView(const RootKey: Integer): Boolean;
var
  Names: TArrayOfString;
  InstallLoc: String;
  I: Integer;
begin
  Result := False;
  if RegGetValueNames(RootKey, 'SOFTWARE\dotnet\Setup\InstalledVersions\x64\sharedfx\Microsoft.WindowsDesktop.App', Names) then
  begin
    for I := 0 to GetArrayLength(Names) - 1 do
    begin
      if Pos('8.', Names[I]) = 1 then
      begin
        Result := True;
        Exit;
      end;
    end;
  end;
  if RegQueryStringValue(RootKey, 'SOFTWARE\dotnet\Setup\InstalledVersions\x64', 'InstallLocation', InstallLoc) then
  begin
    if HasDotNet8InDir(InstallLoc) then
    begin
      Result := True;
      Exit;
    end;
  end;
end;

// 3 层标准探测：1) Windows 注册表（64位与32位视图） 2) DOTNET_ROOT 环境变量 3) 64位默认目录兜底
function HasDotNet8DesktopRuntime(): Boolean;
begin
  Result := HasDotNet8InRegView(HKLM64) or
            HasDotNet8InRegView(HKLM32) or
            HasDotNet8InDir(GetEnv('DOTNET_ROOT')) or
            HasDotNet8InDir(ExpandConstant('{commonpf64}\dotnet'));
end;

function InitializeSetup(): Boolean;
var
  ErrCode: Integer;
begin
  Result := True;
  if not HasDotNet8DesktopRuntime() then
  begin
    if MsgBox('检测到当前系统尚未安装 .NET 8 Desktop Runtime (x64)（瞬阅 MarkIn 运行环境，仅需安装一次）。' + #13#10 + #13#10 +
              '点击「是」继续安装 MarkIn 并自动下载微软官方 .NET 8 安装包，点击「否」直接继续安装。',
              mbInformation, MB_YESNO) = IDYES then
    begin
      ShellExec('open', 'https://aka.ms/dotnet/8.0/windowsdesktop-runtime-win-x64.exe', '', '', SW_SHOWNORMAL, ewNoWait, ErrCode);
    end;
  end;
end;
