$ErrorActionPreference='Stop'
$source=Join-Path $package 'Source'
New-Item -ItemType Directory -Path $source -Force | Out-Null
$tracked=git ls-files
if($LASTEXITCODE -ne 0) { throw 'Cannot inventory source' }
foreach ($path in $tracked){
    if($path -notmatch '^(?:Player/|ci/|\.github/workflows/|README\.md$|global\.json$|replay\.example\.json$|\.gitignore$)'){continue}
    $dest=Join-Path $source $path
    New-Item -ItemType Directory -Path (Split-Path -Parent $dest) -Force | Out-Null
    Copy-Item -LiteralPath $path -Destination $dest
}
Copy-Item -LiteralPath .\Player\replay.ico -Destination (Join-Path $source 'Player')
Copy-Item -LiteralPath .\README.md -Destination $package
if(Test-Path -LiteralPath .\replay.example.json){Copy-Item -LiteralPath .\replay.example.json -Destination $package}
$notices=Join-Path $package 'Notices'
New-Item -ItemType Directory -Path $notices -Force | Out-Null
foreach ($file in @('LICENSE.txt','ThirdPartyNotices.txt')){
    $item=Join-Path $env:DOTNET_ROOT $file
    if(Test-Path -LiteralPath $item){Copy-Item -LiteralPath $item -Destination $notices}
}
$sdk=Get-ChildItem -LiteralPath "$env:USERPROFILE\.nuget\packages\microsoft.web.webview2" -Directory | Sort-Object LastWriteTime -Descending | Select-Object -First 1
Get-ChildItem -LiteralPath $sdk.FullName -File | Where-Object {$_.Name -match 'LICENSE|NOTICE'} | ForEach-Object {
    Copy-Item -LiteralPath $_.FullName -Destination (Join-Path $notices ('WebView2-'+$_.Name))
}
$sha=(Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash
Write-Host "Verified binary SHA256 $sha"
"$sha  Hogwarts Legacy.exe" | Set-Content -LiteralPath (Join-Path $package 'SHA256.txt') -Encoding ascii
function Get-Outcome([bool]$Ok) { if($Ok){'PASS'}else{'UNVERIFIED - see test logs'} }
function Get-LiveNote([string]$File){
    $logPath=Join-Path $report $File
    if(!(Test-Path -LiteralPath $logPath)){return 'No live session data collected.'}
    $rows=Get-Content -LiteralPath $logPath | ForEach-Object {$_|ConvertFrom-Json}
    $note=[System.Collections.Generic.List[string]]::new()
    foreach($row in $rows) {
        switch($row.type){
            'official_watch' { $note.Add("Official watch page requested via $($row.data.engine) after $($row.data.cause).") }
            'qa_watch_check' { if($row.data.issues){$note.Add("YouTube verification or availability notice detected, "+($row.data.issues -join ', ')+'.')} }
            'live_probe' { $note.Add('Playback clock advanced.') }
            'closed' { $note.Add("Session result $($row.data.reason).") }
        }
    }
    return ($note -join ' ')
}
$audioTest=@(Get-Content -LiteralPath (Join-Path $report 'video.jsonl') | ForEach-Object { $_|ConvertFrom-Json } | Where-Object {$_.type -eq 'state' -and $_.data.Status -eq 'ended' -and $_.data.Audio}).Count -gt 0
$log=@"
Hogwarts Legacy | Video replay test report
Build $env:GITHUB_SHA
Run https://github.com/$env:GITHUB_REPOSITORY/actions/runs/$env:GITHUB_RUN_ID
Windows Server 2025 x64, GitHub-hosted VM
.NET SDK $(dotnet --version)
SHA-256 $sha

PE x64 and standalone startup                         PASS
Test-only W/A/S/D, timing, cancellation and opt-in    $(Get-Outcome $unit)
OBS v5 local mock, stop ownership and source guard   $(Get-Outcome $unit)
Native full-screen window, local moving video, end    $(Get-Outcome $video)
Digital test signal and enabled audio stream        $(Get-Outcome $audioTest)
Simulated interruption, recover from last position  $(Get-Outcome $recover)
Standard window-close request and application exit    $(Get-Outcome $shutdown)
Fresh launch, starts from 3600                       $(Get-Outcome $again)
Clean Brave profile, loopback video, full screen     $(Get-Outcome $brave)
Real YouTube playback probe, Brave preference        $(Get-Outcome $braveLive)
Real YouTube playback probe, WebView2                $(Get-Outcome $live)

Brave: $(Get-LiveNote 'brave-live.jsonl')
WebView2: $(Get-LiveNote 'live.jsonl')

Video fixtures render a moving test pattern with the browser MediaStream API.
They test session events, not remote streaming or speaker output. Reported playback
positions in fixture runs use a clock starting at 3600. The recovery interruption
is injected inside the controller. The 12-hour check uses a simulated clock.
A live probe only passes if the player reports advancing beyond the requested start.
Original session logs are in Tests. No personal browsing profile was used.

Not verified here: Windows 10 or Windows 11 desktop hardware, physical Alt+Tab
and Alt+F4, authenticated sessions, speaker output, AV sync, a 1080p60 stream,
GPU decoding, ad or caption availability, an overnight stream, a real outage,
and an external recorder. The desktop renderer may fall back to software on a VM.
"@
$log | Set-Content -LiteralPath (Join-Path $package 'Test report.txt') -Encoding utf8
Copy-Item -LiteralPath $report -Destination (Join-Path $package 'Tests') -Recurse
Write-Host $log

$zipPath=Join-Path $root 'Hogwarts-Legacy-Windows-x64.zip'
[IO.Compression.ZipFile]::CreateFromDirectory($package,$zipPath,[IO.Compression.CompressionLevel]::Fastest,$false)
$archive=[IO.Compression.ZipFile]::OpenRead($zipPath)
try{
    $required=@('Hogwarts Legacy.exe','Source/Player/Replay.csproj','Source/Player/player.html','Source/ci/Release.ps1',
        'Source/.github/workflows/windows.yml','Source/Player/replay.ico','Source/Player/Playback.cs','Tests/video.jsonl',
        'replay.example.json','Test report.txt','SHA256.txt','README.md')
    foreach($name in $required) {
        $entry=$archive.GetEntry($name)
        if(!$entry -or $entry.Length -le 0){throw "Invalid ZIP entry $name"}
    }
    $payload=$archive.GetEntry('Hogwarts Legacy.exe').Open()
    try { if((Get-FileHash -InputStream $payload -Algorithm SHA256).Hash -ne $sha){throw 'Packaged EXE mismatch'} }
    finally { $payload.Dispose() }
    Write-Host "Verified ZIP content and executable hash. $($archive.Entries.Count) entries."
} finally { $archive.Dispose() }
Write-Host "ZIP SHA256 $((Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash)"
