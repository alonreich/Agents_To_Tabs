param(
    [ValidateSet('Debug','Release')][string]$Configuration = 'Debug',
    [string]$Filter = '',
    [string]$TestFile = '*',
    [switch]$SkipUi,
    [switch]$IncludeLive,
    [switch]$Baseline,
    [switch]$Reproduce
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$logs = Join-Path $root 'logs'
$project = Join-Path $root 'test\AgentsToTabs.Tests\AgentsToTabs.Tests.csproj'
$props = Join-Path $PSScriptRoot 'Offline.props'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_CLI_UI_LANGUAGE = 'en-US'
$env:VSLANG = '1033'
$env:DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE = 'true'
$env:DOTNET_NOLOGO = '1'
$env:AGENTSTOTABS_LIVE = '0'
$failed = 0
$matched = 0
$namesInUse = @{}

function Remove-TestOutput([string]$path) {
    if (!(Test-Path -LiteralPath $path)) { return }
    $item = Get-Item -LiteralPath $path -Force
    $parent = Split-Path -Parent $item.FullName
    if ($parent -ne $logs -and $parent -ne (Join-Path $logs 'DotNetBuild')) { throw "Unexpected path $path" }
    if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Unexpected link $path" }
    if ($item.PSIsContainer) {
        if (Get-ChildItem -LiteralPath $item.FullName -Recurse -Force -Attributes ReparsePoint) { throw "Link inside $path" }
        Remove-Item -LiteralPath $item.FullName -Force -Recurse
    } else {
        Remove-Item -LiteralPath $item.FullName -Force
    }
}

function Initialize-TestOutput([string]$name) {
    if ($name -notmatch '^[A-Za-z0-9_][A-Za-z0-9_.-]*$') { throw "Unexpected test name $name" }
    $folder = Join-Path $logs $name
    Remove-TestOutput $folder
    Remove-TestOutput (Join-Path $logs "$name.log")
    New-Item -ItemType Directory -Path $folder | Out-Null
    return $folder
}

function Invoke-LocalCheck([string]$name, [string]$program, [string[]]$arguments, [string]$summary = '') {
    if ($namesInUse.ContainsKey($name)) { throw "Duplicate test output name: $name" }
    $namesInUse[$name] = $true
    $filtered = $Filter -and $program -eq 'dotnet' -and $arguments[0] -eq 'test'
    $folder = if ($filtered) { Join-Path $logs 'DotNetBuild' } else { Initialize-TestOutput $name }
    if ($filtered) { $folder = (New-Item -Path (Join-Path $folder $name) -ItemType Directory).FullName }
    $log = Join-Path $folder 'result.log'
    $ErrorActionPreference = 'Continue'
    $code = 1
    try {
        & $program @arguments 2>&1 | Out-File -LiteralPath $log -Encoding utf8 -Width 4096
        $code = $LASTEXITCODE
    } catch { $_ | Out-File -LiteralPath $log -Encoding utf8 }
    $ErrorActionPreference = 'Stop'
    if ($filtered) {
        if ($code -eq 0 -and (Select-String -LiteralPath $log -Pattern 'No test matches|No test is available' -Quiet)) {
            Remove-TestOutput $folder
            return
        }
        $destination = Initialize-TestOutput $name
        Get-ChildItem -LiteralPath $folder -Force | Move-Item -Destination $destination
        Remove-TestOutput $folder
        $log = Join-Path $destination 'result.log'
    }
    if ($program -eq 'dotnet' -and $arguments[0] -eq 'test') { $script:matched++ }
    $skipped = $summary -and (Select-String -LiteralPath $log -Pattern '^\s*Skipped: [1-9]|^\S+ (skipped|todo|cancelled) [1-9]' -Quiet)
    if ($code -ne 0 -or $skipped -or ($summary -and !(Select-String -LiteralPath $log -Pattern $summary -Quiet))) {
        $script:failed++
        Write-Host "FAIL $name ($log)"
    } else {
        Write-Host "PASS $name"
        if (!$summary) { "PASS $name" | Out-File -LiteralPath $log -Append -Encoding utf8 }
    }
}

function Invoke-CoreChecks {
    $build = Join-Path $logs 'DotNetBuild'
    $common = @($project,'--no-restore','--nologo','-c',$Configuration,"-p:DirectoryBuildPropsPath=$props")
    Invoke-LocalCheck 'DotNetBuild' 'dotnet' (@('build') + $common)
    try {
        if ($failed) { return }
        $sources = Get-ChildItem -LiteralPath (Split-Path $project),$PSScriptRoot -Filter '*.cs' -File
        foreach ($source in $sources) {
            $live = $source.Name -eq 'LiveTests.cs'
            if (($live -and !$IncludeLive) -or $source.BaseName -notlike $TestFile) { continue }
            $content = Get-Content -LiteralPath $source.FullName -Raw
            if ($content -notmatch '\[(?:Xunit\.)?(Fact|Theory|LiveFact)\b') {
                if ($source.BaseName -like '*Tests') { throw "No xUnit tests recognized in $source" }
                continue
            }
            $classes = [regex]::Matches($content,'(?m)^public (?:(?:sealed|partial) )*class (\w+)')
            if (!$classes.Count) { throw "Cannot identify test classes in $source" }
            $names = @($classes | ForEach-Object { "FullyQualifiedName~AgentsToTabs.Tests.$($_.Groups[1].Value)." })
            $selector = '(' + ($names -join '|') + ')'
            if ($Filter) { $selector += "&($Filter)" }
            $name = $source.BaseName
            $folder = if ($Filter) { Join-Path $build $name } else { Join-Path $logs $name }
            $arguments = @('test') + $common + @('--no-build','--filter',$selector,'--results-directory',$folder,'--logger','console;verbosity=normal')
            if ($live) { $env:AGENTSTOTABS_LIVE = '1' }
            try { Invoke-LocalCheck $name 'dotnet' $arguments 'Total tests: [1-9]' }
            finally { $env:AGENTSTOTABS_LIVE = '0' }
        }
        if (!$matched) { throw 'No .NET tests matched the selection.' }
    } finally {
        foreach ($part in 'bin','obj') { Remove-TestOutput (Join-Path $build $part) }
    }
}

function Invoke-UiChecks {
    Push-Location (Join-Path $root 'web')
    try {
        Invoke-LocalCheck 'TypeScript' 'node' @('node_modules/typescript/bin/tsc','--noEmit')
        $before = $failed
        Invoke-LocalCheck 'WebBuild' 'node' @('build.mjs')
        $built = $failed -eq $before
    } finally { Pop-Location }
    foreach ($file in (Get-ChildItem -LiteralPath $PSScriptRoot,(Join-Path $root 'test\ui') -Filter '*.mjs' -File)) {
        Invoke-LocalCheck $file.BaseName 'node' @('--test','--test-reporter=spec',$file.FullName) 'tests [1-9]'
    }
    if ($built) {
        Invoke-LocalCheck 'renderer_checks' 'python' @('-I','test\ui\renderer_checks.py',(Join-Path $logs 'renderer_checks')) '^PASS '
    }
}

$mutex = [Threading.Mutex]::new($false,'Local\AgentsToTabsOfflineTests')
$owned = $false
try {
    try { $owned = $mutex.WaitOne() } catch [Threading.AbandonedMutexException] { $owned = $true }
    Push-Location $root
    try {
        New-Item -ItemType Directory -Path $logs -Force | Out-Null
        if ((Get-Item -LiteralPath $logs -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Unexpected logs link' }
        Invoke-CoreChecks
        if (!$SkipUi) { Invoke-UiChecks }
        if (!$failed -and !$Filter -and !$SkipUi -and $TestFile -eq '*') {
            foreach ($old in Get-ChildItem -LiteralPath $logs) {
                if ($old.Name -match '^(AgentsToTabs\.Tests|RendererChecks|EditorChecks)_\d{4}-\d\d-\d\d_\d\d-\d\d-\d\d(\.html|\.log)?$') {
                    Remove-TestOutput $old.FullName
                }
            }
        }
    } finally { Pop-Location }
} finally {
    if ($owned) { $mutex.ReleaseMutex() }
    $mutex.Dispose()
}
exit $failed
