<#
  Builds Agents To Tabs end to end:
    1. Web UI (esbuild, release bundle)          -> src/AgentsToTabs.App/wwwroot
    2. Tests (xUnit)                             -> must pass
    3. Self-contained win-x64 publish (app+hook) -> artifacts/publish
    4. MSI (WiX v5)                              -> artifacts/Agents_To_Tabs.msi
  Nothing is installed, signed or published. Usage: pwsh ./build.ps1 [-SkipTests]
#>
param([switch]$SkipTests)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$pub = Join-Path $root 'artifacts/publish'

Write-Host '== Web UI' -ForegroundColor Cyan
Push-Location (Join-Path $root 'web')
if (-not (Test-Path node_modules)) { npm ci --no-fund --no-audit }
npx tsc --noEmit; if ($LASTEXITCODE) { throw 'TypeScript check failed' }
node build.mjs --release; if ($LASTEXITCODE) { throw 'UI bundle failed' }
Pop-Location
Get-ChildItem (Join-Path $root 'src/AgentsToTabs.App/wwwroot') -Filter *.map | Remove-Item

if (-not $SkipTests) {
  Write-Host '== Tests' -ForegroundColor Cyan
  dotnet test (Join-Path $root 'tests/AgentsToTabs.Tests') -c Release; if ($LASTEXITCODE) { throw 'Tests failed' }
}

Write-Host '== Publish' -ForegroundColor Cyan
if (Test-Path $pub) { Remove-Item $pub -Recurse -Force }
$common = @('-c', 'Release', '-r', 'win-x64', '--self-contained', 'true', '-o', $pub, '-p:DebugType=none')
dotnet publish (Join-Path $root 'src/AgentsToTabs.App') @common; if ($LASTEXITCODE) { throw 'App publish failed' }
dotnet publish (Join-Path $root 'src/AgentsToTabs.Hook') @common; if ($LASTEXITCODE) { throw 'Hook publish failed' }
foreach ($f in 'agentstotabs.exe', 'agentstotabs-hook.exe', 'wwwroot/index.html', 'wwwroot/app.js', 'assets/agentstotabs.ico') {
  if (-not (Test-Path (Join-Path $pub $f))) { throw "Publish output missing $f" }
}

Write-Host '== MSI' -ForegroundColor Cyan
dotnet build (Join-Path $root 'installer/AgentsToTabs.Installer.wixproj') -c Release -p:PublishDir="$pub\" -o (Join-Path $root 'artifacts'); if ($LASTEXITCODE) { throw 'MSI build failed' }
$msi = Join-Path $root 'artifacts/Agents_To_Tabs.msi'
if (-not (Test-Path $msi)) { throw 'Agents_To_Tabs.msi not produced' }
Write-Host ("Built {0} ({1:N1} MB)" -f $msi, ((Get-Item $msi).Length / 1MB)) -ForegroundColor Green
