param([switch]$IncludeUi, [switch]$IncludeRecycle, [string]$ScreenshotPath = '')

$ErrorActionPreference = 'Stop'
$projectRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$testArguments = @()
if ($IncludeUi) { $testArguments += '--ui' }
if ($IncludeRecycle) { $testArguments += '--recycle' }
if ($ScreenshotPath) {
    if (-not $IncludeUi) { throw '-ScreenshotPath requires -IncludeUi.' }
    $screenshotTarget = if ([IO.Path]::IsPathRooted($ScreenshotPath)) { $ScreenshotPath } else { Join-Path $projectRoot $ScreenshotPath }
    $screenshotTarget = [IO.Path]::GetFullPath($screenshotTarget)
    if (-not $screenshotTarget.StartsWith($projectRoot + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase) -or [IO.Path]::GetExtension($screenshotTarget) -ne '.png') {
        throw 'The screenshot must be a PNG file inside the project directory.'
    }
    $testArguments += @('--screenshot', $screenshotTarget)
}
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $compiler)) {
    throw "The .NET Framework C# compiler was not found: $compiler"
}

$sources = @(
    (Join-Path $projectRoot 'src\DiskUsageScanner.cs'),
    (Join-Path $projectRoot 'src\TreemapControl.cs'),
    (Join-Path $projectRoot 'src\CScanUI.cs'),
    (Join-Path $projectRoot 'src\RecycleBinAction.cs'),
    (Join-Path $projectRoot 'src\MemoryScanner.cs'),
    (Join-Path $PSScriptRoot 'tests\TreemapTests.cs')
)
foreach ($source in $sources) {
    if (-not (Test-Path -LiteralPath $source)) { throw "Missing source: $source" }
}

$testDirectory = Join-Path ([IO.Path]::GetTempPath()) ('cscan-treemap-run-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $testDirectory | Out-Null
$testExecutable = Join-Path $testDirectory 'TreemapTests.exe'
$testExit = 1
try {
    & $compiler /nologo /target:exe /platform:anycpu /optimize+ /codepage:65001 `
        /r:System.Windows.Forms.dll /r:System.Drawing.dll `
        /main:CScanUI.Tests.TreemapTests "/out:$testExecutable" @sources
    if ($LASTEXITCODE -ne 0) { throw "Test compilation failed with exit code $LASTEXITCODE" }

    & $testExecutable @testArguments
    $testExit = $LASTEXITCODE
}
finally {
    # Only remove the exact generated directory, after validating its absolute parent.
    $resolvedTestDirectory = [IO.Path]::GetFullPath($testDirectory)
    $resolvedTempDirectory = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\', '/')
    $validParent = [string]::Equals([IO.Path]::GetDirectoryName($resolvedTestDirectory), $resolvedTempDirectory, [StringComparison]::OrdinalIgnoreCase)
    $validName = [IO.Path]::GetFileName($resolvedTestDirectory).StartsWith('cscan-treemap-run-', [StringComparison]::Ordinal)
    if (-not ($validParent -and $validName)) { throw 'Refusing cleanup outside the generated test directory.' }
    if (Test-Path -LiteralPath $resolvedTestDirectory) { Remove-Item -LiteralPath $resolvedTestDirectory -Recurse -Force }
}
exit $testExit
