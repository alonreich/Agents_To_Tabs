param(
    [ValidateSet('Debug','Release')][string]$Configuration = 'Debug',
    [string]$Filter = '',
    [switch]$IncludeLive,
    [switch]$SkipUi
)
& (Join-Path $PSScriptRoot '..\tests\run.ps1') @PSBoundParameters
exit $LASTEXITCODE
