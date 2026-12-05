param(
    [Parameter(Mandatory)][string]$Compiler,
    [Parameter(Mandatory)][string]$ChineseMessages,
    [Parameter(Mandatory)][string]$SevenZipLicense,
    [string]$Version = '1.0.0',
    [string]$RuntimeVersion = '10.0.15',
    [switch]$Slim
)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$compilerPath = (Resolve-Path -LiteralPath $Compiler).Path
$translation = (Resolve-Path -LiteralPath $ChineseMessages).Path
$license = (Resolve-Path -LiteralPath $SevenZipLicense).Path
$work = Join-Path ([IO.Path]::GetTempPath()) ('DeepArc-build-' + [guid]::NewGuid().ToString('N'))
$stage = Join-Path $work 'payload'
$licenses = Join-Path $stage 'licenses'
$out = Join-Path $root 'releases'
New-Item -ItemType Directory -Path $work,$stage,$licenses,$out -Force | Out-Null

foreach ($document in 'LICENSE', 'NOTICE', 'BRANDING.md') {
    Copy-Item -LiteralPath (Join-Path $root $document) -Destination $stage
}

$deployment = if ($Slim) {
    @('--self-contained', 'false')
} else {
    @('--self-contained', 'true', "-p:RuntimeFrameworkVersion=$RuntimeVersion")
}
foreach ($project in 'DeepArc.App', 'DeepArc.Cli') {
    $projectFile = Join-Path $root "src/$project/$project.csproj"
    & dotnet publish $projectFile -c Release -r win-x64 @deployment -o $stage --nologo
    if ($LASTEXITCODE -ne 0) { throw "Publish failed for $project." }
}

$nuget = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { Join-Path $env:USERPROFILE '.nuget/packages' }
Copy-Item -LiteralPath (Join-Path $nuget 'sharpsevenzip/2.0.128/LICENSE') -Destination (Join-Path $licenses 'SharpSevenZip-LGPL.txt')
Copy-Item -LiteralPath $license -Destination (Join-Path $licenses '7-Zip.txt')
$mit = Join-Path $licenses 'SharpCompress-MIT.txt'
& curl.exe -fsSL --retry 2 -o $mit 'https://raw.githubusercontent.com/adamhathcock/sharpcompress/b6cc95af73950c914e0c6ce7ea3511528ede1121/LICENSE.txt'
if ($LASTEXITCODE -ne 0) { throw 'Could not retrieve the SharpCompress license.' }
if (-not $Slim) {
    Copy-Item -LiteralPath (Join-Path $nuget "microsoft.netcore.app.runtime.win-x64/$RuntimeVersion/LICENSE.TXT") -Destination (Join-Path $licenses 'dotnet-LICENSE.txt')
    Copy-Item -LiteralPath (Join-Path $nuget "microsoft.netcore.app.runtime.win-x64/$RuntimeVersion/THIRD-PARTY-NOTICES.TXT") -Destination (Join-Path $licenses 'dotnet-THIRD-PARTY-NOTICES.txt')
}
@'
SharpCompress source: https://github.com/adamhathcock/sharpcompress/tree/b6cc95af73950c914e0c6ce7ea3511528ede1121
SharpSevenZip source: https://github.com/JeremyAnsel/SharpSevenZip/tree/f4c16a6a95ace333fa33f38c1d69e44d77812eee
7-Zip 26.03 source: https://github.com/ip7z/7zip/tree/26.03
SharpSevenZip.dll and x64\7z.dll are separate replaceable libraries.
'@ | Set-Content -LiteralPath (Join-Path $licenses 'Sources.txt') -Encoding utf8

Push-Location $root
try {
    $brand = Join-Path $work 'app-icon.bmp'
    & python -c "from PIL import Image; import sys; src=Image.open(sys.argv[1]).convert('RGBA'); src.thumbnail((55,55), Image.Resampling.LANCZOS); base=Image.new('RGB',(64,64),'white'); base.paste(src,((64-src.width)//2,(64-src.height)//2),src); base.save(sys.argv[2])" (Join-Path $root 'src/DeepArc.App/Assets/app.png') $brand
    if ($LASTEXITCODE -ne 0) { throw 'Could not render the setup branding image.' }
} finally {
    Pop-Location
}

$entries = foreach ($ext in (Get-Content -LiteralPath (Join-Path $PSScriptRoot 'archive-extensions.txt'))) {
    if ($ext -notmatch '^\.[a-z0-9]+$') { throw "Invalid declared archive extension: $ext" }
    'Root: HKCU; Subkey: "Software\DeepArc\Capabilities\FileAssociations"; ValueType: string; ValueName: "{0}"; ValueData: "DeepArc.Archive"' -f $ext
    'Root: HKCU; Subkey: "Software\Classes\{0}\OpenWithProgids"; ValueType: string; ValueName: "DeepArc.Archive"; ValueData: ""; Flags: uninsdeletevalue uninsdeletekeyifempty' -f $ext
    $open = "Software\Classes\SystemFileAssociations\$ext\shell\DeepArc.Open"
    "Root: HKCU; Subkey: `"$open`"; ValueType: string; ValueData: `"{cm:MenuOpen}`"; Flags: uninsdeletekey; Tasks: explorermenu"
    'Root: HKCU; Subkey: "{0}\command"; ValueType: string; ValueData: """{{app}}\DeepArc.exe"" ""%1"""; Tasks: explorermenu' -f $open
}

$verbs = @(
    @('01Zip', '{cm:MenuZip}', '--compress-zip'),
    @('02SevenZip', '{cm:Menu7z}', '--compress-7z'),
    @('03Encrypted', '{cm:MenuEncrypt}', '--compress-encrypted'),
    @('04SaveAs', '{cm:MenuDestination}', '--compress')
)
$entries += foreach ($class in '*', 'Directory', 'Directory\Background') {
    $key = "$class\shell\DeepArc.Compress"
    $argument = if ($class -eq 'Directory\Background') { '%V' } else { '%1' }
    $caption = if ($argument -eq '%V') { '{cm:MenuCurrentFolder}' } else { '{cm:ProductName}' }
    $parent = "Software\Classes\$key"
    "Root: HKCU; Subkey: `"$parent`"; ValueType: none; Flags: uninsdeletekey; Tasks: explorermenu"
    "Root: HKCU; Subkey: `"$parent`"; ValueType: string; ValueName: `"MUIVerb`"; ValueData: `"$caption`"; Tasks: explorermenu"
    "Root: HKCU; Subkey: `"$parent`"; ValueType: string; ValueName: `"Icon`"; ValueData: `"{app}\DeepArc.exe,0`"; Tasks: explorermenu"
    "Root: HKCU; Subkey: `"$parent`"; ValueType: string; ValueName: `"ExtendedSubCommandsKey`"; ValueData: `"$key\ExtendedSubCommandsKey`"; Tasks: explorermenu"
    if ($argument -eq '%1') {
        "Root: HKCU; Subkey: `"$parent`"; ValueType: string; ValueName: `"MultiSelectModel`"; ValueData: `"Single`"; Tasks: explorermenu"
    }
    foreach ($verb in $verbs) {
        $child = "$parent\ExtendedSubCommandsKey\shell\$($verb[0])"
        "Root: HKCU; Subkey: `"$child`"; ValueType: string; ValueName: `"MUIVerb`"; ValueData: `"$($verb[1])`"; Tasks: explorermenu"
        'Root: HKCU; Subkey: "{0}\command"; ValueType: string; ValueData: """{{app}}\DeepArc.exe"" {1} ""{2}"""; Tasks: explorermenu' -f $child, $verb[2], $argument
    }
}
$include = Join-Path $work 'registry.iss'
[IO.File]::WriteAllLines($include, [string[]]$entries, [Text.UTF8Encoding]::new($true))

$script = Join-Path $PSScriptRoot 'DeepArc.iss'
# Inno Setup 6 expects a BOM for scripts containing translated messages.
$buildScript = Join-Path $work 'DeepArc.iss'
[IO.File]::WriteAllText($buildScript, [IO.File]::ReadAllText($script), [Text.UTF8Encoding]::new($true))
$defines = @()
if ($Slim) { $defines += '/DSlim=1' }
& $compilerPath @defines "/DVersion=$Version" "/DPayloadPath=$stage" "/DOutputPath=$out" "/DRegistryInclude=$include" "/DChineseMessages=$translation" "/DBrandImage=$brand" "/DAppIcon=$(Join-Path $root 'src/DeepArc.App/app.ico')" $buildScript
if ($LASTEXITCODE -ne 0) { throw 'Inno Setup compilation failed.' }
$suffix = if ($Slim) { '-Slim' } else { '' }
Get-Item -LiteralPath (Join-Path $out "DeepArc-Setup-$Version-win-x64$suffix.exe")
