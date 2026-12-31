<#
.SYNOPSIS
  Builds the UProx release: a portable ZIP and an MSI that installs either for all users (Program Files\UProx,
  needs administrator rights) or just for the current user (%LOCALAPPDATA%\Programs\UProx, no administrator rights).
  The MSI is bilingual: English, plus an embedded Russian transform that Windows Installer applies by itself
  when the Windows UI language is Russian.

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File tools\build-release.ps1
  powershell -ExecutionPolicy Bypass -File tools\build-release.ps1 -Platform ARM64

  Output goes to dist\:
    UProx-<version>-<rid>-portable.zip
    UProx-<version>-<rid>.msi
#>
param(
    [ValidateSet('x64', 'ARM64')] [string] $Platform = 'x64',
    [switch] $SkipPortable,
    [switch] $SkipMsi,
    # Keep dist\publish-<rid>\UProx (the unpacked app) after packaging.
    [switch] $KeepPublish
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'src\UProx\UProx.csproj'
$dist = Join-Path $root 'dist'
$rid = if ($Platform -eq 'x64') { 'win-x64' } else { 'win-arm64' }
$arch = $Platform.ToLowerInvariant()

[xml]$csproj = Get-Content $project
$version = ($csproj.Project.PropertyGroup | Where-Object { $_.Version } | Select-Object -First 1).Version
if (-not $version) { throw 'Version not found in UProx.csproj' }
Write-Host "UProx $version, $rid" -ForegroundColor Cyan

function Invoke-Checked([string] $what, [scriptblock] $cmd) {
    Write-Host "== $what" -ForegroundColor Cyan
    & $cmd
    if ($LASTEXITCODE -ne 0) { throw "$what failed (exit code $LASTEXITCODE)" }
}

# 1. Self-contained publish
# The folder is named UProx so that the ZIP gets a UProx\ folder inside.
$publish = Join-Path $dist "publish-$rid\UProx"
if (Test-Path (Split-Path $publish)) { Remove-Item (Split-Path $publish) -Recurse -Force }
Invoke-Checked 'dotnet publish' {
    dotnet publish $project -c Release -r $rid --self-contained -p:Platform=$Platform -o $publish -nologo
}
Get-ChildItem $publish -Filter *.pdb -Recurse | Remove-Item -Force

# 2. Portable ZIP: the marker file makes the app keep its data in the Data folder next to UProx.exe
if (-not $SkipPortable) {
    Write-Host '== Portable ZIP' -ForegroundColor Cyan
    $marker = @(
        'UProx portable mode.',
        'Settings, log and WebView2 cache are stored in the Data folder next to UProx.exe.',
        'Remembered passwords are kept in Windows Credential Manager of the current PC.',
        'Delete this file to store data in %LOCALAPPDATA%\UProx instead.',
        '',
        'Переносной режим UProx.',
        'Настройки, журнал и кэш WebView2 хранятся в папке Data рядом с UProx.exe.',
        'Запомненные пароли хранятся в диспетчере учётных данных Windows этого компьютера.',
        'Удалите этот файл, чтобы данные хранились в %LOCALAPPDATA%\UProx.'
    )
    $zip = Join-Path $dist "UProx-$version-$rid-portable.zip"
    if (Test-Path $zip) { Remove-Item $zip -Force }
    Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
    # Pack the publish folder as is (no staging copy) plus the marker file. Entries are added one by one:
    # ZipFile.CreateFromDirectory in Windows PowerShell 5 writes "\" into entry names, which breaks other archivers.
    $archive = [IO.Compression.ZipFile]::Open($zip, [IO.Compression.ZipArchiveMode]::Create)
    try {
        $base = (Resolve-Path $publish).Path.TrimEnd('\') + '\'
        foreach ($file in Get-ChildItem $publish -File -Recurse) {
            $name = 'UProx/' + $file.FullName.Substring($base.Length).Replace('\', '/')
            [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $file.FullName, $name, [IO.Compression.CompressionLevel]::Optimal)
        }
        $writer = New-Object IO.StreamWriter($archive.CreateEntry('UProx/UProx.portable').Open(), (New-Object Text.UTF8Encoding $true))
        $marker | ForEach-Object { $writer.WriteLine($_) }
        $writer.Dispose()
    }
    finally {
        $archive.Dispose()
    }
    Write-Host "   $zip"
}

# 3. MSI (WiX 5 as a local dotnet tool, see .config\dotnet-tools.json)
if (-not $SkipMsi) {
    Push-Location $root
    try {
        Invoke-Checked 'dotnet tool restore' { dotnet tool restore }
        foreach ($ext in 'WixToolset.UI.wixext/5.0.2', 'WixToolset.Util.wixext/5.0.2') {
            Invoke-Checked "wix extension $ext" { dotnet wix extension add -g $ext }
        }
        $msi = Join-Path $dist "UProx-$version-$rid.msi"
        $wxs = Join-Path $root 'installer\UProx.wxs'
        $work = Join-Path $dist "msi-$rid"
        if (Test-Path $work) { Remove-Item $work -Recurse -Force }
        # One MSI per language from the same sources; English is the base (also used for any other UI language).
        foreach ($culture in 'en-US', 'ru-RU') {
            $wxl = Join-Path $root "installer\$culture.wxl"
            Invoke-Checked "wix build ($culture)" {
                dotnet wix build $wxs -arch $arch -culture $culture -loc $wxl `
                    -ext WixToolset.UI.wixext -ext WixToolset.Util.wixext `
                    -d "PublishDir=$publish" -d "Version=$version" `
                    -o (Join-Path $work "$culture.msi")
            }
        }
        # Microsoft's consistency checks (ICE), without those that do not fit this package:
        #   ICE03 - language ids inside Windows App SDK DLLs;
        #   ICE34 - UPROXLANGUAGE has no default on purpose: a silent install must keep the user's language;
        #   ICE57 - one package for "just me" and "all users": HKMU and the Start menu folder follow the scope together;
        #   ICE61 - reinstalling the same version is allowed on purpose.
        Invoke-Checked 'wix msi validate' {
            dotnet wix msi validate (Join-Path $work 'en-US.msi') -sice ICE03 -sice ICE34 -sice ICE57 -sice ICE61
        }
        Copy-Item (Join-Path $work 'en-US.msi') $msi -Force
        Write-Host '== MSI languages' -ForegroundColor Cyan
        & (Join-Path $PSScriptRoot 'msi-languages.ps1') -Base $msi -Languages @{ 1049 = (Join-Path $work 'ru-RU.msi') }
        Remove-Item $work -Recurse -Force
        Write-Host "   $msi"
    }
    finally {
        Pop-Location
    }
}

if (-not $KeepPublish) { Remove-Item (Split-Path $publish) -Recurse -Force }

Write-Host 'Done.' -ForegroundColor Green
Get-ChildItem $dist -File | Select-Object Name, @{ n = 'MB'; e = { [math]::Round($_.Length / 1MB, 1) } } | Format-Table -AutoSize
