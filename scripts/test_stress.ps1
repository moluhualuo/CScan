$ErrorActionPreference = 'Stop'
$projectRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$publishedExecutable = Join-Path $projectRoot 'build\CScanGUI_v3.exe'
$stressSource = Join-Path $PSScriptRoot 'tests\StressValidation.cs'
$runRoot = Join-Path ([IO.Path]::GetTempPath()) ('cscan-stress-run-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $runRoot | Out-Null
$probeExecutable = Join-Path $runRoot 'StressValidation.exe'
$probeExit = 1
try {
    & $compiler /nologo /target:exe /platform:anycpu /optimize+ /r:System.Drawing.dll "/out:$probeExecutable" $stressSource
    if ($LASTEXITCODE -ne 0) { throw "Stress probe compilation failed with exit code $LASTEXITCODE" }
    & $probeExecutable $publishedExecutable
    $probeExit = $LASTEXITCODE
}
finally {
    $resolvedRoot = [IO.Path]::GetFullPath($runRoot)
    $resolvedTemp = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\', '/')
    if (-not ([string]::Equals([IO.Path]::GetDirectoryName($resolvedRoot), $resolvedTemp, [StringComparison]::OrdinalIgnoreCase) -and [IO.Path]::GetFileName($resolvedRoot).StartsWith('cscan-stress-run-', [StringComparison]::Ordinal))) {
        throw 'Refusing cleanup outside generated stress directory.'
    }
    if (Test-Path -LiteralPath $resolvedRoot) { Remove-Item -LiteralPath $resolvedRoot -Recurse -Force }
}
exit $probeExit
