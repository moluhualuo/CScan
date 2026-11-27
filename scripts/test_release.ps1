param([switch]$FullDrive, [string]$ScanPath = '')

$ErrorActionPreference = 'Stop'
$projectRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
if (-not $ScanPath) { $ScanPath = $projectRoot }
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$releaseExecutable = Join-Path $projectRoot 'build\CScanGUI_v3.exe'
$probeDirectory = Join-Path ([IO.Path]::GetTempPath()) ('cscan-release-validation-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $probeDirectory | Out-Null
$probeExecutable = Join-Path $probeDirectory 'ReleaseValidation.exe'
$validationExit = 1
try {
    & $compiler /nologo /target:exe /platform:anycpu /optimize+ /codepage:65001 `
        /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Web.Extensions.dll `
        "/out:$probeExecutable" (Join-Path $PSScriptRoot 'tests\ReleaseValidation.cs')
    if ($LASTEXITCODE -ne 0) { throw "Release probe compilation failed: $LASTEXITCODE" }
    $probeArguments = @($releaseExecutable, [IO.Path]::GetFullPath($ScanPath), (Join-Path $projectRoot 'reports\release-validation'))
    if ($FullDrive) { $probeArguments += '--full' }
    & $probeExecutable @probeArguments
    $validationExit = $LASTEXITCODE
}
finally {
    $resolvedProbe = [IO.Path]::GetFullPath($probeDirectory)
    $tempRoot = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\', '/')
    if (-not [string]::Equals([IO.Path]::GetDirectoryName($resolvedProbe), $tempRoot, [StringComparison]::OrdinalIgnoreCase) -or
        -not [IO.Path]::GetFileName($resolvedProbe).StartsWith('cscan-release-validation-', [StringComparison]::Ordinal)) {
        throw 'Refusing cleanup outside the generated validation directory.'
    }
    if (Test-Path -LiteralPath $resolvedProbe) { Remove-Item -LiteralPath $resolvedProbe -Recurse -Force }
}
exit $validationExit
