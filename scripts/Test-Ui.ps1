param([string]$Configuration = 'Release', [string]$Executable)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$exe = if ($Executable) { $Executable } else { Join-Path $root "src\LumenText.App\bin\$Configuration\net10.0-windows\LumenText.exe" }
$output = Join-Path $root 'artifacts\ui-tests'
New-Item -ItemType Directory -Force -Path $output | Out-Null
$process = Start-Process -FilePath $exe -ArgumentList @('--smoke-test', ('"' + $output + '"')) -WindowStyle Hidden -PassThru
if (-not $process.WaitForExit(90000)) { $process.Kill(); throw 'WPF smoke test timed out.' }
Get-Content -LiteralPath (Join-Path $output 'ui-tests.txt')
if ($process.ExitCode -ne 0) { throw "WPF smoke tests failed: $($process.ExitCode)" }
