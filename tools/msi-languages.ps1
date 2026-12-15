<#
.SYNOPSIS
  Turns a single-language MSI into a multilingual one.

.DESCRIPTION
  For every extra language MSI (built from the same sources with another culture) a language
  transform is generated and embedded into the base MSI as a sub-storage named by its LCID, and
  the package's language list (Template summary property) gets every LCID. Windows Installer then
  applies the transform matching the user's Windows UI language by itself; any other language
  gets the base package. This is the same technique as WiLangId.vbs/WiSubStg.vbs from the Windows SDK.

  All MSIs must use the same codepage (see installer\*.wxl).

.EXAMPLE
  tools\msi-languages.ps1 -Base UProx-en.msi -Languages @{ 1049 = 'UProx-ru.msi' }
#>
param(
    [Parameter(Mandatory)] [string] $Base,
    [Parameter(Mandatory)] [hashtable] $Languages
)

$ErrorActionPreference = 'Stop'

# The Windows Installer automation objects have no type library: every call goes through IDispatch.
function Invoke-Com($obj, [string] $name, [Reflection.BindingFlags] $kind, [object[]] $args_) {
    # PowerShell wraps values passed through $args in PSObject; IDispatch needs the raw objects.
    [object[]] $raw = @(foreach ($a in $args_) { if ($a -is [psobject]) { $a.psobject.BaseObject } else { $a } })
    [System.__ComObject].InvokeMember($name, $kind, $null, $obj, $raw)
}
function Invoke-ComMethod($obj, [string] $name) { Invoke-Com $obj $name ([Reflection.BindingFlags]::InvokeMethod) $args }
function Get-ComProperty($obj, [string] $name) { Invoke-Com $obj $name ([Reflection.BindingFlags]::GetProperty) $args }
function Set-ComProperty($obj, [string] $name) { Invoke-Com $obj $name ([Reflection.BindingFlags]::SetProperty) $args }

$msiOpenReadOnly = 0
$msiOpenTransact = 1
$msiViewModifyAssign = 3
$pidTemplate = 7
# Language transforms may change the codepage/language; don't let those block applying them.
$msiTransformErrorNone = 0
$msiTransformValidationNone = 0

$installer = New-Object -ComObject WindowsInstaller.Installer
$Base = (Resolve-Path $Base).Path
$temp = Join-Path ([IO.Path]::GetTempPath()) ("uprox-mst-" + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $temp | Out-Null

try {
    $baseInfo = Get-ComProperty $installer 'SummaryInformation' $Base 0
    $template = [string](Get-ComProperty $baseInfo 'Property' $pidTemplate)
    $platform, $baseLangs = $template.Split(';', 2)
    $lcids = [Collections.Generic.List[string]]::new()
    $lcids.AddRange([string[]]($baseLangs -split ','))

    $transforms = @{}
    foreach ($lcid in $Languages.Keys) {
        $langMsi = (Resolve-Path $Languages[$lcid]).Path
        $mst = Join-Path $temp "$lcid.mst"
        $baseDb = Invoke-ComMethod $installer 'OpenDatabase' $Base $msiOpenReadOnly
        $langDb = Invoke-ComMethod $installer 'OpenDatabase' $langMsi $msiOpenReadOnly
        $changed = Invoke-ComMethod $langDb 'GenerateTransform' $baseDb $mst
        if (-not $changed) { throw "No differences between $Base and $langMsi" }
        Invoke-ComMethod $langDb 'CreateTransformSummaryInfo' $baseDb $mst $msiTransformErrorNone $msiTransformValidationNone | Out-Null
        [Runtime.InteropServices.Marshal]::ReleaseComObject($langDb) | Out-Null
        [Runtime.InteropServices.Marshal]::ReleaseComObject($baseDb) | Out-Null
        $transforms["$lcid"] = $mst
        if (-not $lcids.Contains("$lcid")) { $lcids.Add("$lcid") }
    }

    # Embed each transform as a sub-storage named by its LCID.
    $db = Invoke-ComMethod $installer 'OpenDatabase' $Base $msiOpenTransact
    $view = Invoke-ComMethod $db 'OpenView' 'SELECT `Name`, `Data` FROM `_Storages`'
    Invoke-ComMethod $view 'Execute' | Out-Null
    foreach ($lcid in $transforms.Keys) {
        $rec = Invoke-ComMethod $installer 'CreateRecord' 2
        Set-ComProperty $rec 'StringData' 1 $lcid
        Invoke-ComMethod $rec 'SetStream' 2 $transforms[$lcid] | Out-Null
        Invoke-ComMethod $view 'Modify' $msiViewModifyAssign $rec | Out-Null
    }
    Invoke-ComMethod $view 'Close' | Out-Null
    Invoke-ComMethod $db 'Commit' | Out-Null
    [Runtime.InteropServices.Marshal]::ReleaseComObject($view) | Out-Null
    [Runtime.InteropServices.Marshal]::ReleaseComObject($db) | Out-Null

    # Announce every language in the package's Template ("x64;1033,1049").
    $info = Get-ComProperty $installer 'SummaryInformation' $Base 1
    Set-ComProperty $info 'Property' $pidTemplate "$platform;$($lcids -join ',')"
    Invoke-ComMethod $info 'Persist' | Out-Null
    [Runtime.InteropServices.Marshal]::ReleaseComObject($info) | Out-Null
    Write-Host "   languages: $($lcids -join ', ')"
}
finally {
    [Runtime.InteropServices.Marshal]::ReleaseComObject($installer) | Out-Null
    [GC]::Collect(); [GC]::WaitForPendingFinalizers()
    Remove-Item $temp -Recurse -Force -ErrorAction SilentlyContinue
}
