[CmdletBinding()]
param(
    [string]$SourceRoot,
    [ValidateRange(4,360)][int]$Cycles=40,
    [ValidateSet('all','panels','controllers','notifications','edges')][string]$Scenario='all',
    [switch]$Observe
)
$ErrorActionPreference='Stop'
if ($Cycles -gt 80 -and $Scenario -ne 'panels') { throw 'Long runs are restricted to a single controller.' }
if (-not $SourceRoot) { $SourceRoot = Split-Path -Parent $PSScriptRoot }
$SourceRoot=(Resolve-Path -LiteralPath $SourceRoot).Path
. (Join-Path $SourceRoot 'scripts\Get-ApplicationSources.ps1')
$framework=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$root=Join-Path $SourceRoot 'src\TypeTrail'
$files=@(Get-TypeTrailApplicationSources -ApplicationRoot $root)
$files+=Join-Path $PSScriptRoot 'WindowResources.cs'
$directory=[IO.Directory]::CreateDirectory((Join-Path ([IO.Path]::GetTempPath()) ('TypeTrail-windowcheck-'+[Guid]::NewGuid().ToString('N'))))
try {
    $exe=Join-Path $directory.FullName 'WindowResources.exe'
    $refs=@('System','System.Core','System.Drawing','System.Windows.Forms','System.Security','System.Web.Extensions',
        'System.Xaml','Accessibility','WPF\WindowsBase','WPF\PresentationCore','WPF\PresentationFramework',
        'WPF\UIAutomationClient','WPF\UIAutomationTypes','WPF\UIAutomationProvider')
    $options=@('/nologo','/target:exe','/platform:x64','/optimize+','/utf8output','/main:TypeTrail.WindowResources',('/out:'+$exe),
        ('/resource:'+(Join-Path $root 'Presentation\Window.xaml')+',TypeTrail.Window.xaml'),
        ('/resource:'+(Join-Path $SourceRoot 'assets\TypeTrail.ico')+',TypeTrail.Icon.ico'),
        ('/resource:'+(Join-Path $SourceRoot 'assets\TypeTrail.png')+',TypeTrail.Icon.png'))
    foreach ($ref in $refs) { $options+='/reference:'+(Join-Path $framework ($ref+'.dll')) }
    & (Join-Path $framework 'csc.exe') @options @files
    if ($LASTEXITCODE -ne 0) { throw 'Could not build the offline window audit.' }
    & $exe $Scenario $Cycles
    if ($LASTEXITCODE -ne 0 -and ($LASTEXITCODE -ne 1 -or -not $Observe)) { throw 'Window resource checks failed.' }
} finally {
    # Only generated synthetic profiles and the private test executable.
    foreach ($profile in $directory.GetDirectories('case-*')) {
        foreach ($file in $profile.GetFiles()) { $file.Delete() }
        $profile.Delete()
    }
    foreach ($file in $directory.GetFiles()) { $file.Delete() }
    $directory.Delete()
}
