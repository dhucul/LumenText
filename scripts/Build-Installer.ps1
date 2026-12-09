param([ValidateSet('Release')][string]$Configuration = 'Release', [string]$InnoCompiler)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
if (-not $InnoCompiler) {
    $candidates = @('C:\Program Files\Inno Setup 7\ISCC.exe','C:\Program Files (x86)\Inno Setup 7\ISCC.exe')
    $InnoCompiler = $candidates | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
}
if (-not $InnoCompiler) { throw 'Inno Setup 7 was not found. Pass -InnoCompiler with the ISCC.exe path.' }
$version = ([xml](Get-Content -LiteralPath (Join-Path $root 'Directory.Build.props') -Raw)).Project.PropertyGroup.Version
$publish = Join-Path $root 'artifacts\publish\Release\win-x64'
dotnet test (Join-Path $root 'LumenText.sln') -c $Configuration
if ($LASTEXITCODE -ne 0) { throw 'Tests failed.' }
dotnet publish (Join-Path $root 'src\LumenText.App\LumenText.App.csproj') -c Release -r win-x64 --self-contained true -p:RuntimeFrameworkVersion=11.0.1 -p:Optimize=true -p:DebugType=None -p:DebugSymbols=false -p:PublishSingleFile=false -p:PublishReadyToRun=false -o $publish
if ($LASTEXITCODE -ne 0) { throw 'Publish failed.' }
# Inspect the assemblies that will actually ship, rather than inferring the configuration from their directory.
$infoPath = Join-Path $publish 'release-build.json'
$infoProcess = Start-Process -FilePath (Join-Path $publish 'LumenText.exe') -ArgumentList @('--build-info', ('"' + $infoPath + '"')) -WindowStyle Hidden -PassThru
if (-not $infoProcess.WaitForExit(30000)) { $infoProcess.Kill(); throw 'Build configuration verification timed out.' }
if ($infoProcess.ExitCode -ne 0) { throw 'Build configuration verification failed.' }
$info = Get-Content -LiteralPath $infoPath -Raw | ConvertFrom-Json
if ($info.Configuration -ne 'Release' -or $info.CoreConfiguration -ne 'Release' -or -not $info.Optimized -or $info.Architecture -ne 'X64') { throw 'Refusing to package a non-optimized, non-Release or non-x64 application.' }
if ($info.Version -ne ($version + '.0')) { throw 'Published application version does not match the source version.' }
$info | Add-Member -NotePropertyName AppSha256 -NotePropertyValue (Get-FileHash -LiteralPath (Join-Path $publish 'LumenText.dll') -Algorithm SHA256).Hash
$info | Add-Member -NotePropertyName CoreSha256 -NotePropertyValue (Get-FileHash -LiteralPath (Join-Path $publish 'LumenText.Core.dll') -Algorithm SHA256).Hash
$info | ConvertTo-Json | Set-Content -LiteralPath $infoPath -Encoding UTF8
Write-Output 'Verified optimized Release/x64 application and core assemblies.'
# Ship licenses alongside the self-contained runtime and the portable build.
$licenses = Join-Path $publish 'licenses'
New-Item -ItemType Directory -Force -Path $licenses | Out-Null
Copy-Item -Path (Join-Path $root 'licenses\*') -Destination $licenses -Recurse -Force
Copy-Item -LiteralPath (Join-Path $root 'README.md'),(Join-Path $root 'THIRD-PARTY-NOTICES.md') -Destination $publish -Force
Copy-Item -LiteralPath (Join-Path $root 'LICENSE.txt') -Destination (Join-Path $publish 'LumenText-LICENSE.txt') -Force
& (Join-Path $root 'scripts\Test-Ui.ps1') -Executable (Join-Path $publish 'LumenText.exe')
& $InnoCompiler /Qp ("/DPublishDir=" + $publish) (Join-Path $root 'installer\LumenText.iss')
if ($LASTEXITCODE -ne 0) { throw 'Inno Setup compilation failed.' }
Write-Output (Join-Path $root "installer\LumenText-Setup-$version-win-x64.exe")
