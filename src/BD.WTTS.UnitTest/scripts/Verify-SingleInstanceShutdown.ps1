# Run against a disposable published package in an isolated interactive Windows session.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$PackageDirectory,
    [switch]$DuringStartup
)
$ErrorActionPreference = 'Stop'
$package = (Resolve-Path -LiteralPath $PackageDirectory).Path
$exe = (Get-Item -LiteralPath (Join-Path $package 'Steam++.exe')).FullName
$helperExe = (Get-Item -LiteralPath (Join-Path $package 'modules/Accelerator/Steam++.Accelerator.exe')).FullName
if (Get-Process -Name 'Steam++' -ErrorAction SilentlyContinue) {
    throw 'Run this test in a session without an existing Watt Toolkit process.'
}

function Get-ControlPipes {
    [IO.Directory]::EnumerateFiles('\\.\pipe\') | Where-Object { [IO.Path]::GetFileName($_) -like 'net.steampp.app_v*' }
}

$previousPipes = @(Get-ControlPipes)
$main = $null
$helper = $null
$command = $null
try {
    $start = New-Object Diagnostics.ProcessStartInfo
    $start.FileName = $exe
    $start.WorkingDirectory = $package
    $start.UseShellExecute = $false
    $main = [Diagnostics.Process]::Start($start)
    $timer = [Diagnostics.Stopwatch]::StartNew()
    do {
        if ($main.HasExited) { throw "The application exited during startup with code $($main.ExitCode)." }
        $main.Refresh()
        $windowReady = $main.MainWindowHandle -ne [IntPtr]::Zero -and $main.MainWindowTitle -eq 'Watt Toolkit' -and $main.Responding
        $hasPipe = @(Get-ControlPipes | Where-Object { $_ -notin $previousPipes }).Count -gt 0
        if ($hasPipe -and $DuringStartup) { break }
        if ($hasPipe -and $windowReady) {
            $helper = Get-Process -Name 'Steam++.Accelerator' -ErrorAction SilentlyContinue |
                Where-Object { $_.Path -eq $helperExe } | Select-Object -First 1
            if ($helper) { break }
        }
        Start-Sleep -Milliseconds 10
    } while ($timer.Elapsed.TotalSeconds -lt 25)
    if (!$hasPipe -or (!$DuringStartup -and (!$windowReady -or !$helper))) {
        throw 'The primary instance did not reach the requested startup phase.'
    }
    if ($DuringStartup -and $windowReady) {
        throw 'The early request missed the startup window.'
    }

    $main.Refresh()
    $before = $main.PrivateMemorySize64
    if ($helper) { $helper.Refresh(); $before += $helper.PrivateMemorySize64 }
    $start.Arguments = '-clt shutdown'
    $start.CreateNoWindow = $true
    $timer.Restart()
    $command = [Diagnostics.Process]::Start($start)
    if (!$command.WaitForExit(10000) -or $command.ExitCode -ne 0) { throw 'The shutdown command failed.' }
    if (!$main.WaitForExit(15000)) {
        $main.Refresh()
        throw "The primary instance still owns $($main.PrivateMemorySize64) private bytes after shutdown."
    }
    if ($main.ExitCode -ne 0) { throw "The primary instance exited with code $($main.ExitCode)." }
    if (!$helper) {
        $helper = Get-Process -Name 'Steam++.Accelerator' -ErrorAction SilentlyContinue |
            Where-Object { $_.Path -eq $helperExe } | Select-Object -First 1
    }
    if ($helper -and !$helper.WaitForExit(5000)) { throw 'The accelerator remained alive after its parent exited.' }
    $remaining = @(Get-Process -Name 'Steam++.Accelerator' -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $helperExe })
    if ($remaining.Count) { throw 'The package retained an accelerator process.' }
    [pscustomobject]@{ DuringStartup = [bool]$DuringStartup; WindowReady = $windowReady; PrivateBytesBeforeCommand = $before; ExitMilliseconds = $timer.ElapsedMilliseconds; MainExitCode = $main.ExitCode }
} finally {
    foreach ($process in @($command, $main, $helper)) {
        if ($process) {
            if (!$process.HasExited) { $process.Kill(); $process.WaitForExit() }
            $process.Dispose()
        }
    }
}
