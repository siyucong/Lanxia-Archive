[Setup]
AppId={{BBC7639B-E3D7-4D1B-94EE-EAF387DE8BA4}
AppName=DeepArc
AppVersion={#Version}
AppPublisher=siyucong
DefaultDirName={localappdata}\Programs\DeepArc
DefaultGroupName=DeepArc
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
OutputBaseFilename=DeepArc-Setup-{#Version}-win-x64
Compression=lzma2
SolidCompression=yes

[Languages]
Name: "chinesesimplified"; MessagesFile: "{#ChineseMessages}"
Name: "english"; MessagesFile: "compiler:Default.isl"

[CustomMessages]
chinesesimplified.ExplorerMenu=添加 DeepArc 到资源管理器的经典右键菜单
chinesesimplified.Associations=文件关联
chinesesimplified.OpenAssociations=打开 Windows 默认应用，选择由 DeepArc 打开的压缩格式
chinesesimplified.LaunchDeepArc=启动 DeepArc
english.ExplorerMenu=Add DeepArc to the classic File Explorer context menu
english.Associations=File associations
english.OpenAssociations=Open Windows Default apps to choose the archive formats DeepArc opens
english.LaunchDeepArc=Start DeepArc

[Tasks]
Name: "explorermenu"; Description: "{cm:ExplorerMenu}"
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; Flags: unchecked

[Files]
Source: "{#PayloadPath}\*"; DestDir: "{app}"; Excludes: "*.pdb,x86\*"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\DeepArc"; Filename: "{app}\DeepArc.exe"
Name: "{group}\DeepArc - {cm:Associations}"; Filename: "{app}\DeepArc.exe"; Parameters: "--associations"
Name: "{autodesktop}\DeepArc"; Filename: "{app}\DeepArc.exe"; Tasks: desktopicon

[Registry]
Root: HKCU; Subkey: "Software\RegisteredApplications"; ValueType: string; ValueName: "DeepArc"; ValueData: "Software\DeepArc\Capabilities"; Flags: uninsdeletevalue
Root: HKCU; Subkey: "Software\DeepArc\Capabilities"; ValueType: string; ValueName: "ApplicationName"; ValueData: "DeepArc"; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\DeepArc\Capabilities"; ValueType: string; ValueName: "ApplicationDescription"; ValueData: "DeepArc archive manager"
Root: HKCU; Subkey: "Software\DeepArc\Capabilities"; ValueType: string; ValueName: "ApplicationIcon"; ValueData: "{app}\DeepArc.exe,0"
Root: HKCU; Subkey: "Software\Classes\DeepArc.Archive"; ValueType: string; ValueData: "DeepArc Archive"; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\DeepArc.Archive\DefaultIcon"; ValueType: string; ValueData: "{app}\archive.ico,0"
Root: HKCU; Subkey: "Software\Classes\DeepArc.Archive\shell\open\command"; ValueType: string; ValueData: """{app}\DeepArc.exe"" ""%1"""
#include RegistryInclude

[Run]
Filename: "{app}\DeepArc.exe"; Description: "{cm:OpenAssociations}"; Parameters: "--associations"; Flags: postinstall skipifsilent nowait unchecked
Filename: "{app}\DeepArc.exe"; Description: "{cm:LaunchDeepArc}"; Flags: postinstall skipifsilent nowait unchecked
