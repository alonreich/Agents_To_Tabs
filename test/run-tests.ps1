param(
    [ValidateSet('Debug', 'Release')][string]$Configuration = 'Debug',
    [string]$Filter = '',
    [switch]$SkipUi
)
$ErrorActionPreference = 'Continue'
$root = Split-Path -Parent $PSScriptRoot
$logs = Join-Path $root 'logs'
New-Item -ItemType Directory -Force -Path $logs | Out-Null
$failed = 0

function Start-SuiteLog([string]$name) {
    Get-ChildItem -Path $logs -Filter "${name}_*" -File -ErrorAction SilentlyContinue | Remove-Item -Force
    $stamp = Get-Date -Format 'yyyy-MM-dd_HH-mm-ss'
    $log = Join-Path $logs "${name}_$stamp.log"
    Set-Content -Path $log -Encoding utf8 -Value "[$(Get-Date -Format o)] START $name ($Configuration)"
    return @{ Stamp = $stamp; Log = $log }
}

function Write-SuiteLine([string]$log, $line) {
    $text = "$line"
    Write-Host $text
    Add-Content -Path $log -Encoding utf8 -Value $text
}

$name = 'AgentsToTabs.Tests'
$s = Start-SuiteLog $name
$dotnetArgs = @('test', (Join-Path $root 'test\AgentsToTabs.Tests\AgentsToTabs.Tests.csproj'), '-c', $Configuration, '--nologo',
    "-p:AttTestStamp=$($s.Stamp)", '-p:AttKeepTranscript=true')
if ($Filter) { $dotnetArgs += @('--filter', $Filter) }
& dotnet @dotnetArgs 2>&1 | ForEach-Object { Write-SuiteLine $s.Log $_ }
$code = $LASTEXITCODE
Add-Content -Path $s.Log -Encoding utf8 -Value "[$(Get-Date -Format o)] END $name exit=$code"
if ($code -ne 0) { $failed++; Write-Host "FAILED: $name (see $($s.Log))" -ForegroundColor Red } else { Write-Host "PASSED: $name" -ForegroundColor Green }

if (-not $SkipUi) {
    $name = 'RendererChecks'
    $s = Start-SuiteLog $name
    $out = Join-Path $logs "${name}_$($s.Stamp)"
    Get-ChildItem -Path $logs -Directory -Filter "${name}_*" -ErrorAction SilentlyContinue | Remove-Item -Recurse -Force
    & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $root 'build\BuildUi.ps1') -RepoRoot $root 2>&1 | ForEach-Object { Write-SuiteLine $s.Log $_ }
    if ($LASTEXITCODE -ne 0) { $code = 1 } else {
        Push-Location $root
        & python -I (Join-Path $PSScriptRoot 'ui\renderer_checks.py') $out 2>&1 | ForEach-Object { Write-SuiteLine $s.Log $_ }
        $code = $LASTEXITCODE
        Pop-Location
    }
    Add-Content -Path $s.Log -Encoding utf8 -Value "[$(Get-Date -Format o)] END $name exit=$code"
    if ($code -ne 0) { $failed++; Write-Host "FAILED: $name (see $($s.Log))" -ForegroundColor Red } else { Write-Host "PASSED: $name" -ForegroundColor Green }

    $name = 'EditorChecks'
    $s = Start-SuiteLog $name
    & node --test --test-reporter=spec (Join-Path $PSScriptRoot 'ui\editor_checks.mjs') 2>&1 | ForEach-Object { Write-SuiteLine $s.Log $_ }
    $code = $LASTEXITCODE
    Add-Content -Path $s.Log -Encoding utf8 -Value "[$(Get-Date -Format o)] END $name exit=$code"
    if ($code -ne 0) { $failed++; Write-Host "FAILED: $name (see $($s.Log))" -ForegroundColor Red } else { Write-Host "PASSED: $name" -ForegroundColor Green }
}

exit $failed
