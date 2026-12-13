param(
    [string] $ClientRoot = 'C:\Program Files\Neverness To Everness',
    [string] $Proxy = 'http://127.0.0.1:8888'
)

$ErrorActionPreference = 'Stop'
$taskRoot = [IO.Path]::GetFullPath($ClientRoot)
$taskProxy = [Uri] $Proxy
if ($taskProxy.Scheme -ne 'http' -or -not $taskProxy.IsLoopback -or $taskProxy.Port -le 0) {
    throw 'Use the actual local HTTP proxy address, for example http://127.0.0.1:8888.'
}
$taskExpected = @{
    'Client\WindowsNoEditor\HT\Binaries\Win64\HTGame.exe' = '8cc26492f4d76a8cf4761eb8b13f853582b5feb02b86eeaca692a48c1f640657'
    'Client\WindowsNoEditor\HT\Binaries\Win64\HTGameBase.dll' = 'dde49f008f8292a26d5ec33e50b45d2158d315763cea62ba18911d7fccef2fb5'
    'NTELauncher\NTEGame.exe' = 'af1c6d0dff6b466e9ed0e1e1565dc26f72c4a1149151a53e749832226ab4fb1f'
}
foreach ($taskEntry in $taskExpected.GetEnumerator()) {
    $taskPath = Join-Path $taskRoot $taskEntry.Key
    if (-not (Test-Path -LiteralPath $taskPath -PathType Leaf) -or
        (Get-FileHash -LiteralPath $taskPath -Algorithm SHA256).Hash -ne $taskEntry.Value) {
        throw ('Restore the matching original client before starting: ' + $taskPath)
    }
}
$taskLauncher = Join-Path $taskRoot 'NTELauncher.exe'
if (-not (Test-Path -LiteralPath $taskLauncher -PathType Leaf)) {
    throw ('Original launcher was not found: ' + $taskLauncher)
}
foreach ($taskProcess in (Get-Process -Name NTEGame,NTELauncher -ErrorAction SilentlyContinue)) {
    if ($taskProcess.Path -and $taskProcess.Path.StartsWith($taskRoot + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
        throw ('Close the existing launcher normally before inheriting the proxy environment. PID=' + $taskProcess.Id)
    }
}
$taskStart = [Diagnostics.ProcessStartInfo]::new()
$taskStart.FileName = $taskLauncher
$taskStart.WorkingDirectory = $taskRoot
$taskStart.UseShellExecute = $false
$taskStart.Environment['http_proxy'] = $Proxy
$taskStart.Environment['https_proxy'] = $Proxy
$taskStart.Environment['all_proxy'] = $Proxy
$taskStart.Environment['no_proxy'] = '127.0.0.1,localhost'
$taskStart.Environment['NO_PROXY'] = '127.0.0.1,localhost'
# This is an interactive launcher for the user to enter their local account.
$taskProcess = [Diagnostics.Process]::Start($taskStart)
Write-Output ('Started the unchanged launcher with a process-local proxy. PID=' + $taskProcess.Id)
Write-Output 'System proxy, hosts, certificates and client files were not changed by this script.'
