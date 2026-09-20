param([string]$Installer)
$ErrorActionPreference = 'Stop'
$root = [System.IO.Path]::GetFullPath((Split-Path $PSScriptRoot -Parent))
$version = ([xml](Get-Content -LiteralPath (Join-Path $root 'Directory.Build.props') -Raw)).Project.PropertyGroup.Version
if (-not $Installer) { $Installer = Join-Path $root "artifacts\installer\LumenText-Setup-$version-win-x64.exe" }
$uninstallKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\{82B37B76-061D-4A5B-93B5-9C8B8197980F}_is1'
$appPathKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\App Paths\LumenText.exe'
if ((Test-Path -LiteralPath $uninstallKey) -or (Test-Path -LiteralPath $appPathKey)) { throw 'Lumen Text is already installed. Uninstall it before running the isolated installer test.' }
$target = [System.IO.Path]::GetFullPath((Join-Path $root 'artifacts\installation-test'))
$expectedParent = [System.IO.Path]::GetFullPath((Join-Path $root 'artifacts')) + '\'
if (-not $target.StartsWith($expectedParent, [StringComparison]::OrdinalIgnoreCase)) { throw 'Installer test target escaped the artifacts directory.' }
if (Test-Path -LiteralPath $target) { throw 'The isolated installer test folder already exists. Inspect it before testing again.' }
$testOutput = Join-Path $root 'artifacts\installer-test-results'
New-Item -ItemType Directory -Force -Path $testOutput | Out-Null
$definition = Get-Content -LiteralPath (Join-Path $root 'installer\LumenText.iss') -Raw
if ($definition -notmatch '(?m)^DefaultDirName=\{autopf\}\\Lumen Text\r?$' -or $definition -notmatch '(?m)^PrivilegesRequired=admin\r?$' -or $definition -notmatch '(?m)^UsePreviousAppDir=no\r?$') { throw 'The installer must default to Program Files with administrator privileges.' }
# Exercise the packaged files without modifying Program Files or machine-wide registration.
$installArgs = @('/CURRENTUSER','/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART','/SP-','/NOICONS','/TASKS=""',('/DIR="' + $target + '"'),('/LOG="' + (Join-Path $testOutput 'install.log') + '"'))
$process = Start-Process -FilePath $Installer -ArgumentList $installArgs -WindowStyle Hidden -Wait -PassThru
if ($process.ExitCode -ne 0) { throw "Installer failed: $($process.ExitCode)" }
$messages = @('PASS Installer source defaults to Program Files with administrator privileges', 'PASS Inno Setup isolated silent installation using the explicit CURRENTUSER test override')
try {
    $installedExe = Join-Path $target 'LumenText.exe'
    if (-not (Test-Path -LiteralPath $installedExe)) { throw 'Installed executable was not found.' }
    $buildInfoPath = Join-Path $testOutput 'installed-build-info.json'
    $inspect = Start-Process -FilePath $installedExe -ArgumentList @('--build-info', ('"' + $buildInfoPath + '"')) -WindowStyle Hidden -Wait -PassThru
    if ($inspect.ExitCode -ne 0) { throw 'Could not inspect the installed application.' }
    $info = Get-Content -LiteralPath $buildInfoPath -Raw | ConvertFrom-Json
    if ($info.Configuration -ne 'Release' -or $info.CoreConfiguration -ne 'Release' -or -not $info.Optimized -or $info.Architecture -ne 'X64') { throw 'The installer did not contain the optimized Release/x64 build.' }
    $manifest = Get-Content -LiteralPath (Join-Path $root 'artifacts\publish\Release\win-x64\release-build.json') -Raw | ConvertFrom-Json
    if ((Get-FileHash -LiteralPath (Join-Path $target 'LumenText.dll')).Hash -ne $manifest.AppSha256 -or (Get-FileHash -LiteralPath (Join-Path $target 'LumenText.Core.dll')).Hash -ne $manifest.CoreSha256) { throw 'Installed assemblies do not match the verified Release publish.' }
    if (Get-ChildItem -LiteralPath $target -Recurse -File -Filter '*.pdb') { throw 'Debug symbols were packaged in the installer.' }
    $messages += 'PASS Installer contains the exact verified optimized Release/x64 assemblies, with no PDB files'
    $smoke = Start-Process -FilePath $installedExe -ArgumentList @('--smoke-test',('"' + $testOutput + '"')) -WindowStyle Hidden -PassThru
    if (-not $smoke.WaitForExit(90000)) { $smoke.Kill(); throw 'Installed WPF application tests timed out.' }
    if ($smoke.ExitCode -ne 0) { throw 'Installed WPF application failed diagnostic tests.' }
    $messages += 'PASS Installed self-contained WPF application diagnostics'
} finally {
    $uninstaller = Join-Path $target 'unins000.exe'
    if (Test-Path -LiteralPath $uninstaller) {
        $uninstall = Start-Process -FilePath $uninstaller -ArgumentList @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART',('/LOG="' + (Join-Path $testOutput 'uninstall.log') + '"')) -WindowStyle Hidden -Wait -PassThru
        if ($uninstall.ExitCode -ne 0) { throw "Uninstaller failed: $($uninstall.ExitCode)" }
    }
}
if ((Test-Path -LiteralPath $uninstallKey) -or (Test-Path -LiteralPath $appPathKey) -or (Test-Path -LiteralPath (Join-Path $target 'LumenText.exe'))) { throw 'Uninstaller left installed registration or application files behind.' }
$messages += 'PASS Uninstall removes application files and registration'
$messages | Set-Content -LiteralPath (Join-Path $testOutput 'installer-tests.txt')
$messages
