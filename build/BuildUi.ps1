param([Parameter(Mandatory = $true)][string]$RepoRoot)
$ErrorActionPreference = 'Stop'
$web = Join-Path $RepoRoot 'web'
$www = Join-Path $RepoRoot 'src\AgentsToTabs.App\wwwroot'
Set-Location -LiteralPath $web
if (-not (Get-Command node -ErrorAction SilentlyContinue)) { Write-Host '[UI] Node.js is missing. Fix: winget install OpenJS.NodeJS.LTS'; exit 1 }
if (-not (Test-Path -LiteralPath (Join-Path $web 'node_modules'))) {
    & npm.cmd ci --no-fund --no-audit
    if ($LASTEXITCODE -ne 0) { Write-Host '[UI] npm ci failed.'; exit 1 }
}
& npx.cmd tsc --noEmit
if ($LASTEXITCODE -ne 0) { Write-Host '[UI] TypeScript check failed.'; exit 1 }
& node build.mjs --release
if ($LASTEXITCODE -ne 0) { Write-Host '[UI] UI bundle failed.'; exit 1 }
Get-ChildItem -LiteralPath $www -Filter *.map -File | Remove-Item -Force
foreach ($f in 'index.html', 'app.js') {
    if (-not (Test-Path -LiteralPath (Join-Path $www $f))) { Write-Host "[UI] wwwroot\$f was not produced."; exit 1 }
}
Write-Host '[UI] Release bundle ready in src\AgentsToTabs.App\wwwroot.'
exit 0
