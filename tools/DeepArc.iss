[Setup]
AppId={{BBC7639B-E3D7-4D1B-94EE-EAF387DE8BA4}
AppName=蓝匣压缩 (Lanxia Archive)
AppVersion={#Version}
AppPublisher=siyucong
DefaultDirName={localappdata}\Programs\DeepArc
DefaultGroupName=蓝匣压缩
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19045
ChangesAssociations=yes
UninstallDisplayIcon={app}\DeepArc.exe
SetupIconFile={#AppIcon}
WizardSmallImageFile={#BrandImage}
WizardStyle=modern
OutputDir={#OutputPath}
#ifdef Slim
OutputBaseFilename=DeepArc-Setup-{#Version}-win-x64-Slim
#else
OutputBaseFilename=DeepArc-Setup-{#Version}-win-x64
#endif
Compression=lzma2
SolidCompression=yes

[Languages]
Name: "chinesesimplified"; MessagesFile: "{#ChineseMessages}"
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "japanese"; MessagesFile: "compiler:Languages\Japanese.isl"

[CustomMessages]
chinesesimplified.ProductName=蓝匣压缩
chinesesimplified.LanguageTag=zh-CN
chinesesimplified.ArchiveType=蓝匣压缩文件
chinesesimplified.ExplorerMenu=将蓝匣压缩添加到资源管理器的经典右键菜单
chinesesimplified.Associations=文件关联
chinesesimplified.OpenAssociations=打开 Windows 默认应用，选择由蓝匣压缩打开的压缩格式
chinesesimplified.LaunchDeepArc=启动蓝匣压缩
chinesesimplified.MenuOpen=用蓝匣压缩打开
chinesesimplified.MenuCurrentFolder=蓝匣压缩当前文件夹
chinesesimplified.MenuZip=一键打包为 ZIP
chinesesimplified.Menu7z=一键打包为 7z
chinesesimplified.MenuEncrypt=加密打包…
chinesesimplified.MenuDestination=压缩添加到…
english.ProductName=Lanxia Archive
english.LanguageTag=en-US
english.ArchiveType=Lanxia archive
english.ExplorerMenu=Add Lanxia Archive to the classic File Explorer context menu
english.Associations=File associations
english.OpenAssociations=Open Windows Default apps to choose the archive formats Lanxia Archive opens
english.LaunchDeepArc=Start Lanxia Archive
english.MenuOpen=Open with Lanxia Archive
english.MenuCurrentFolder=Compress this folder with Lanxia Archive
english.MenuZip=Compress to ZIP
english.Menu7z=Compress to 7z
english.MenuEncrypt=Create encrypted archive…
english.MenuDestination=Add to archive…
japanese.ProductName=藍匣圧縮
japanese.LanguageTag=ja-JP
japanese.ArchiveType=藍匣圧縮の書庫
japanese.ExplorerMenu=エクスプローラーの従来のコンテキストメニューに藍匣圧縮を追加する
japanese.Associations=ファイルの関連付け
japanese.OpenAssociations=Windows の既定のアプリで、藍匣圧縮で開く書庫形式を選ぶ
japanese.LaunchDeepArc=藍匣圧縮を起動する
japanese.MenuOpen=藍匣圧縮で開く
japanese.MenuCurrentFolder=このフォルダーを藍匣圧縮で圧縮する
japanese.MenuZip=ZIP に圧縮
japanese.Menu7z=7z に圧縮
japanese.MenuEncrypt=暗号化して圧縮…
japanese.MenuDestination=書庫に追加…
#ifdef Slim
chinesesimplified.RuntimeRequired=轻量安装包需要 .NET 10 桌面运行时（x64）。请从 Microsoft 安装后重试，或使用蓝匣压缩的离线安装包。%nhttps://dotnet.microsoft.com/download/dotnet/10.0
english.RuntimeRequired=The slim installer requires the .NET 10 Desktop Runtime (x64). Install it from Microsoft and retry, or use the offline installer.%nhttps://dotnet.microsoft.com/download/dotnet/10.0
japanese.RuntimeRequired=軽量版には .NET 10 デスクトップランタイム（x64）が必要です。Microsoft からインストールするか、オフライン版を使ってください。%nhttps://dotnet.microsoft.com/download/dotnet/10.0
#endif

[Tasks]
Name: "explorermenu"; Description: "{cm:ExplorerMenu}"
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; Flags: unchecked

[Files]
Source: "{#PayloadPath}\*"; DestDir: "{app}"; Excludes: "*.pdb,x86\*"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\{cm:ProductName}"; Filename: "{app}\DeepArc.exe"
Name: "{group}\{cm:ProductName} - {cm:Associations}"; Filename: "{app}\DeepArc.exe"; Parameters: "--associations"
Name: "{autodesktop}\{cm:ProductName}"; Filename: "{app}\DeepArc.exe"; Tasks: desktopicon

[Registry]
Root: HKCU; Subkey: "Software\DeepArc"; ValueType: string; ValueName: "Language"; ValueData: "{cm:LanguageTag}"; Flags: createvalueifdoesntexist
Root: HKCU; Subkey: "Software\RegisteredApplications"; ValueType: string; ValueName: "DeepArc"; ValueData: "Software\DeepArc\Capabilities"; Flags: uninsdeletevalue
Root: HKCU; Subkey: "Software\DeepArc\Capabilities"; ValueType: string; ValueName: "ApplicationName"; ValueData: "{cm:ProductName}"; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\DeepArc\Capabilities"; ValueType: string; ValueName: "ApplicationDescription"; ValueData: "{cm:ProductName}"
Root: HKCU; Subkey: "Software\DeepArc\Capabilities"; ValueType: string; ValueName: "ApplicationIcon"; ValueData: "{app}\DeepArc.exe,0"
Root: HKCU; Subkey: "Software\Classes\DeepArc.Archive"; ValueType: string; ValueData: "{cm:ArchiveType}"; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\DeepArc.Archive\DefaultIcon"; ValueType: string; ValueData: "{app}\archive.ico,0"
Root: HKCU; Subkey: "Software\Classes\DeepArc.Archive\shell\open\command"; ValueType: string; ValueData: """{app}\DeepArc.exe"" ""%1"""
#include RegistryInclude

[Run]
Filename: "{app}\DeepArc.exe"; Description: "{cm:OpenAssociations}"; Parameters: "--associations"; Flags: postinstall skipifsilent nowait unchecked
Filename: "{app}\DeepArc.exe"; Description: "{cm:LaunchDeepArc}"; Flags: postinstall skipifsilent nowait unchecked

#ifdef Slim
[Code]
function HasFramework(const DotNetRoot, Framework, RequiredFile: String): Boolean;
var
  Search: TFindRec;
  Directory: String;
begin
  Result := False;
  if DotNetRoot = '' then
    Exit;
  Directory := AddBackslash(DotNetRoot) + 'shared\' + Framework + '\';
  if not FindFirst(Directory + '10.0.*', Search) then
    Exit;
  try
    repeat
      if (Pos('-', Search.Name) = 0) and FileExists(Directory + Search.Name + '\' + RequiredFile) then
      begin
        Result := True;
        Break;
      end;
    until not FindNext(Search);
  finally
    FindClose(Search);
  end;
end;

function HasDesktopRuntime(): Boolean;
var
  Root: String;
begin
  Root := GetEnv('DOTNET_ROOT_X64');
  if Root = '' then Root := GetEnv('DOTNET_ROOT');
  if Root = '' then
    RegQueryStringValue(HKLM64, 'SOFTWARE\dotnet\Setup\InstalledVersions\x64', 'InstallLocation', Root);
  if Root = '' then Root := ExpandConstant('{commonpf64}\dotnet');
  Result := HasFramework(Root, 'Microsoft.WindowsDesktop.App', 'PresentationFramework.dll') and
    HasFramework(Root, 'Microsoft.NETCore.App', 'System.Private.CoreLib.dll');
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  if not HasDesktopRuntime() then
    Result := ExpandConstant('{cm:RuntimeRequired}');
end;
#endif
