$ErrorActionPreference='Stop'
$ProgressPreference='SilentlyContinue'
$PSNativeCommandUseErrorActionPreference=$false
$root=(Resolve-Path (Join-Path $PSScriptRoot '..')).ProviderPath
Set-Location -LiteralPath $root
foreach($name in 'reports','package','published') { New-Item -ItemType Directory -Path $name -Force | Out-Null }
$report=Join-Path $root 'reports'
$package=Join-Path $root 'package'
$setup=Join-Path $root 'Player\WebView2Setup.exe'
if(Test-Path -LiteralPath 'ci\Icon.ps1'){ & .\ci\Icon.ps1 }
Invoke-WebRequest -Uri 'https://go.microsoft.com/fwlink/p/?LinkId=2124703' -OutFile $setup -TimeoutSec 60 -MaximumRetryCount 2
$sig=Get-AuthenticodeSignature -LiteralPath $setup
if($sig.Status -ne 'Valid' -or $sig.SignerCertificate.Subject -notmatch 'CN=Microsoft Corporation') {throw 'Invalid WebView2 bootstrapper'}
dotnet publish .\Player\Replay.csproj -c Release -r win-x64 --self-contained true -o .\published -p:ContinuousIntegrationBuild=true
if($LASTEXITCODE -ne 0){throw 'Publish failed'}
$exe=Join-Path $root 'published\Hogwarts Legacy.exe'
Get-ChildItem -LiteralPath .\published | Select-Object Name,Length
if(!(Test-Path -LiteralPath $exe)){throw 'No executable'}
$handle=[IO.BinaryReader]::new([IO.File]::OpenRead($exe))
try {
    if($handle.ReadUInt16() -ne 0x5A4D){throw 'Invalid DOS header'}
    $handle.BaseStream.Position=60
    $handle.BaseStream.Position=$handle.ReadInt32()
    if($handle.ReadUInt32() -ne 0x4550 -or $handle.ReadUInt16() -ne 0x8664){throw 'Invalid Windows x64 binary'}
} finally { $handle.Dispose() }
$single=Join-Path $package 'Hogwarts Legacy.exe'
Copy-Item -LiteralPath $exe -Destination $single
$exe=$single
$env:DOTNET_EnableDiagnostics='0'
if(!(Test-Path -LiteralPath ([Environment]::GetFolderPath('ProgramFilesX86')+'\Microsoft\EdgeWebView\Application'))){
    Write-Host 'Setting up WebView2 on the disposable CI machine'
    $installer=Start-Process -FilePath $setup -ArgumentList '/silent','/install' -Wait -PassThru -WindowStyle Hidden
    Write-Host "WebView2 setup $($installer.ExitCode)"
}
$sessionDir=Join-Path $env:LOCALAPPDATA 'ReplayLab\HogwartsLegacy\Sessions'
function Invoke-ReplayTest([string]$Mode, [bool]$Required=$true) {
    $before=@(Get-ChildItem -LiteralPath $sessionDir -Filter '*.jsonl' -ErrorAction SilentlyContinue | ForEach-Object Name)
    Write-Host "Starting test $Mode"
    $process=Start-Process -FilePath $exe -ArgumentList "--qa-$Mode" -PassThru -WindowStyle Hidden
    if ($Mode -eq 'stop') {
        $closed=$false
        for($i=0; $i -lt 120 -and !$process.HasExited; $i++){
            Start-Sleep -Milliseconds 200
            $line=Get-ChildItem -LiteralPath $sessionDir -Filter '*.jsonl' -ErrorAction SilentlyContinue | Where-Object {$_.Name -notin $before} | Select-Object -First 1
            if($line -and (Select-String -LiteralPath $line.FullName -SimpleMatch -Pattern '"type":"first_playback"' -Quiet)) {
                $process.Refresh()
                $closed=$process.CloseMainWindow()
                if($closed){break}
            }
        }
    }
    $ok=$process.WaitForExit(72000)
    if(!$ok){
        if(!$process.HasExited){$process.Kill($true);$process.WaitForExit()}
    }
    $process.Refresh()
    $session=Get-ChildItem -LiteralPath $sessionDir -Filter '*.jsonl' -ErrorAction SilentlyContinue | Where-Object {$_.Name -notin $before} | Select-Object -First 1
    $entries=@()
    if($session) {
        $path=Join-Path $report "$Mode.jsonl"
        Copy-Item -LiteralPath $session.FullName -Destination $path
        Get-Content -LiteralPath $path | Write-Host
        $entries=@(Get-Content -LiteralPath $path | ForEach-Object {$_ | ConvertFrom-Json})
    }
    $success=$ok -and $process.ExitCode -eq 0 -and $entries.Count -gt 0
    if($Mode -eq 'unit'){$success=$success -and $entries[-1].type -eq 'tests_passed'}
    if($Mode -in 'video','recover','brave','relaunch'){
        $end=$entries | Where-Object type -eq 'closed' | Select-Object -Last 1
        $first=$entries | Where-Object type -eq 'first_playback' | Select-Object -First 1
        $success=$success -and $end.data.reason -eq 'ended' -and $end.data.fullObserved -and $end.data.played -and [Math]::Abs([double]$first.data.Position-3600) -le 1.0
        if($Mode -eq 'recover'){$success=$success -and $end.data.retrySucceeded}
    }
    if($Mode -eq 'stop'){$success=$success -and $closed -and $entries[-1].type -eq 'closed' -and $entries[-1].data.played}
    if($Mode -in 'live','brave-live'){$success=$success -and @($entries | Where-Object type -eq 'live_probe').Count -gt 0}
    Write-Host "$Mode result $success process status $($process.ExitCode)"
    if($Required -and !$success){throw "Required QA failed - $Mode"}
    return $success
}
$unit=Invoke-ReplayTest unit
$video=Invoke-ReplayTest video
$recover=Invoke-ReplayTest recover
$shutdown=Invoke-ReplayTest stop
$again=Invoke-ReplayTest relaunch
$brave=$false
$braveLive=$false
try {
    & .\ci\Brave.ps1
    $brave=Invoke-ReplayTest brave $false
    if(!$brave) {
        Copy-Item -LiteralPath "$report\brave.jsonl" -Destination "$report\brave-original.jsonl"
        foreach($variant in @('kiosk')){
            Write-Host "QA variant $variant"
            $env:REPLAY_QA_MODE=$variant
            $alt=Invoke-ReplayTest brave $false
            Copy-Item -LiteralPath "$report\brave.jsonl" -Destination "$report\brave-$variant.jsonl"
        }
        $env:REPLAY_QA_MODE='normal'
        Copy-Item -LiteralPath "$report\brave-original.jsonl" -Destination "$report\brave.jsonl" -Force
    }
    $braveLive=Invoke-ReplayTest brave-live $false
} catch { Write-Warning $_.Exception.Message }
$live=Invoke-ReplayTest live $false

& .\ci\Finalize.ps1
