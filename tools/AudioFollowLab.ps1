[CmdletBinding()]
param(
    [ValidateSet('Collect','Replay','Test')][string]$Mode = 'Test',
    [ValidateRange(2,120)][int]$Seconds = 5,
    [string]$Trace,
    [string]$Output
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$build = Join-Path $root 'build'
New-Item -ItemType Directory -Path $build -Force | Out-Null
. (Join-Path $root 'CompilerReferences.ps1')
$taskCompiler = Join-Path $taskFramework 'csc.exe'
$labExe = Join-Path $build 'AudioFollowLab.exe'
& $taskCompiler /nologo /optimize+ /platform:x64 /codepage:65001 /nowarn:1701 @taskReferences /target:exe /main:AudioFollowLab.Program "/out:$labExe" "$PSScriptRoot\AudioFollowLab.cs" "$PSScriptRoot\AudioFollowLabCapture.cs"
if ($LASTEXITCODE -ne 0) { throw 'Lab build failed.' }

if ($Mode -eq 'Collect') {
    if ($Output) { throw 'Collect writes only build\AudioFollowLab.live.json.' }
    $options = New-Object System.Diagnostics.ProcessStartInfo
    $options.FileName = $labExe
    $options.Arguments = "collect $Seconds"
    $options.UseShellExecute = $false
    $options.CreateNoWindow = $true
    $options.RedirectStandardOutput = $true
    $options.RedirectStandardError = $true
    $process = [Diagnostics.Process]::Start($options)
    try {
        $summary = $process.StandardOutput.ReadToEndAsync()
        $failure = $process.StandardError.ReadToEndAsync()
        if (-not $process.WaitForExit(($Seconds + 15) * 1000)) {
            $process.Kill()
            throw 'Read-only collector timed out.'
        }
        $summary.Result.Trim() | Write-Output
        if ($process.ExitCode -ne 0) { throw $failure.Result.Trim() }
    } finally {
        $process.Dispose()
    }
} else {
    if (-not $Trace) { $Trace = Join-Path $root 'tests\AudioFollowLab.traces.json' }
    if (-not $Output) { $Output = Join-Path $build 'AudioFollowLab.replay.json' }
    & $labExe $Mode.ToLowerInvariant() $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Trace) $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Output)
    if ($LASTEXITCODE -ne 0) { throw 'Lab run failed.' }
}
