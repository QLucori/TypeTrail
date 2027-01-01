[CmdletBinding()]
param([string]$SourceRoot)

$ErrorActionPreference = 'Stop'
if (-not $SourceRoot) { $SourceRoot = Split-Path -Parent $PSScriptRoot }
$SourceRoot = (Resolve-Path -LiteralPath $SourceRoot).Path
. (Join-Path $SourceRoot 'scripts\Get-ApplicationSources.ps1')
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$root = Join-Path $SourceRoot 'src\TypeTrail'
$files = @(Get-TypeTrailApplicationSources -ApplicationRoot $root)
$files += Join-Path $PSScriptRoot 'HistoryRecoveryTests.cs'
$files += Join-Path $PSScriptRoot 'EditorRoundTripTests.cs'
$files += Join-Path $PSScriptRoot 'HistoryExportTests.cs'
$files += Join-Path $PSScriptRoot 'ReleaseAuditTests.cs'
$files += Join-Path $PSScriptRoot 'PanelAuditTests.cs'
$files += Join-Path $PSScriptRoot 'HistoryAuditTests.cs'
$files += Join-Path $PSScriptRoot 'PersistenceAuditTests.cs'
$files += Join-Path $PSScriptRoot 'PausedPanelTests.cs'
$files += Join-Path $PSScriptRoot 'PanelSafetyTests.cs'
$files += Join-Path $PSScriptRoot 'LongPanelTests.cs'
$files += Join-Path $PSScriptRoot 'PanelSoakTests.cs'
# Compile the offline test entry point only. No launcher, installer or native DLLs.
$out = Join-Path ([IO.Path]::GetTempPath()) ('TypeTrail-test-' + [guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($out)
try {
    $exe = Join-Path $out 'HistoryTests.exe'
    $refs = @('System', 'System.Core', 'System.Drawing', 'System.Windows.Forms', 'System.Security',
        'System.Web.Extensions', 'System.Xaml', 'Accessibility', 'WPF\WindowsBase', 'WPF\PresentationCore',
        'WPF\PresentationFramework', 'WPF\UIAutomationClient', 'WPF\UIAutomationTypes', 'WPF\UIAutomationProvider')
    $arguments = @('/nologo', '/target:exe', '/platform:x64', '/optimize+', '/utf8output',
        '/main:TypeTrail.HistoryRecoveryTests', ('/out:' + $exe),
        ('/resource:' + (Join-Path $root 'Presentation\Window.xaml') + ',TypeTrail.Window.xaml'),
        ('/resource:' + (Join-Path $SourceRoot 'assets\TypeTrail.ico') + ',TypeTrail.Icon.ico'),
        ('/resource:' + (Join-Path $SourceRoot 'assets\TypeTrail.png') + ',TypeTrail.Icon.png'))
    foreach ($ref in $refs) { $arguments += '/reference:' + (Join-Path $framework ($ref + '.dll')) }
    & (Join-Path $framework 'csc.exe') @arguments @files
    if ($LASTEXITCODE -ne 0) { throw 'Compilation failed' }
    & $exe
    if ($LASTEXITCODE -ne 0) { throw 'History regression checks failed' }
} finally {
    # Only files in the fresh, test-specific folder are generated here.
    foreach ($file in [IO.Directory]::GetFiles($out)) { [IO.File]::Delete($file) }
    [IO.Directory]::Delete($out)
}
