# Only the hosted test machine gets a clean disposable Brave profile.
$ErrorActionPreference='Stop'
$uri='https://github.com/brave/brave-browser/releases/download/v1.101.68/brave-v1.101.68-win32-x64.zip'
$expected='3b0d195a71f5264e5bd22195adc22cd7d97ec1189b217d6e9c1a7b1dab6db891'
$base=Join-Path $env:RUNNER_TEMP 'replay-brave'
$zip=Join-Path $env:RUNNER_TEMP 'replay-browser.zip'
Invoke-WebRequest -Uri $uri -OutFile $zip -TimeoutSec 100 -MaximumRetryCount 1
if((Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash -ne $expected){throw 'Incorrect browser archive'}
[System.IO.Compression.ZipFile]::ExtractToDirectory($zip,$base)
$braveExe=Get-ChildItem -LiteralPath $base -Filter 'brave.exe' -File -Recurse | Select-Object -First 1
if(!$braveExe){throw 'Brave binary missing'}
$env:REPLAY_QA_BRAVE=$braveExe.FullName
Write-Host "Brave archive digest verified. File version $($braveExe.VersionInfo.FileVersion)"
