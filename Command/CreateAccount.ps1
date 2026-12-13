param(
    [Parameter(Mandatory = $true)][string]$Username,
    [long]$UserId,
    [string]$ConfigPath = 'Config/MintServer.json',
    [string]$DatabasePath
)

$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
if (-not $DatabasePath) {
    $configFile = if ([IO.Path]::IsPathRooted($ConfigPath)) { $ConfigPath } else { Join-Path $projectRoot $ConfigPath }
    if (-not (Test-Path -LiteralPath $configFile) -and $ConfigPath -eq 'Config/MintServer.json') {
        $configFile = Join-Path $projectRoot 'Config/EbonCore.json'
    }
    if (Test-Path -LiteralPath $configFile) {
        $config = Get-Content -LiteralPath $configFile -Raw | ConvertFrom-Json
        if ($config.DatabaseEnabled -eq $false) { throw 'This command requires DatabaseEnabled=true.' }
        $DatabasePath = $config.DatabasePath
    }
    if (-not $DatabasePath) { $DatabasePath = 'PlayerData/MintServer.sqlite3' }
    $newDefault = Join-Path $projectRoot 'PlayerData/MintServer.sqlite3'
    $oldDefault = Join-Path $projectRoot 'PlayerData/EbonCore.sqlite3'
    if ($DatabasePath -eq 'PlayerData/MintServer.sqlite3' -and -not (Test-Path -LiteralPath $newDefault) -and (Test-Path -LiteralPath $oldDefault)) {
        $DatabasePath = $oldDefault
    }
}
if (-not [IO.Path]::IsPathRooted($DatabasePath)) { $DatabasePath = Join-Path $projectRoot $DatabasePath }
$toolArguments = @((Join-Path $projectRoot 'tools/manage_native_accounts.py'), '--database', $DatabasePath, '--username', $Username)
if ($PSBoundParameters.ContainsKey('UserId')) { $toolArguments += @('--user-id', $UserId.ToString([Globalization.CultureInfo]::InvariantCulture)) }
& python @toolArguments
if ($LASTEXITCODE -ne 0) { throw 'Account creation failed; see the validation message above.' }
