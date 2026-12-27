# Windows PowerShell 5.1 UI Automation. Only runs in a GitHub-hosted test VM.
$ErrorActionPreference='Stop'
if($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted'){throw 'This check is CI only'}
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
$exe=[IO.Path]::GetFullPath($env:REPLAY_QA_BRAVE)
$temp=[IO.Path]::GetFullPath($env:RUNNER_TEMP)
if(!$exe.StartsWith(($temp+'\replay-brave\'),[StringComparison]::OrdinalIgnoreCase)) {throw 'Expected clean browser binary'}
$qaProfile=Join-Path $env:LOCALAPPDATA 'ReplayLab\HogwartsLegacy\QA-Brave'
if(Test-Path -LiteralPath $qaProfile){throw 'Existing profile not permitted for this step'}
$html=Join-Path $temp 'qa-window.html'
'<html><head><title>Replay QA</title></head><body style="background:#0a1930"></body></html>' | Set-Content -LiteralPath $html
$uri=([Uri]$html).AbsoluteUri
$arguments=@(('--user-data-dir="'+$qaProfile+'"'),'--no-first-run','--no-default-browser-check','--force-renderer-accessibility','--start-fullscreen',('--app='+$uri))
$p=Start-Process -FilePath $exe -ArgumentList $arguments -PassThru -WindowStyle Hidden
try {
    Start-Sleep -Seconds 7
    $p.Refresh()
    if(!$p.MainWindowHandle){throw 'No clean app window'}
    $root=[System.Windows.Automation.AutomationElement]::FromHandle($p.MainWindowHandle)
    $scope=[System.Windows.Automation.TreeScope]::Descendants
    $any=[System.Windows.Automation.Condition]::TrueCondition
    $bars=$root.FindAll($scope,(New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::NameProperty,'Infobar')))
    foreach($bar in $bars){
        $items=$bar.FindAll($scope,$any)
        $notice=$items | Where-Object {$_.Current.Name -like 'Brave uses privacy-preserving product analytics*'}
        if(!$notice){continue}
        $optout=$items | Where-Object {$_.Current.Name -eq 'Disable' -and $_.Current.ControlType -eq [System.Windows.Automation.ControlType]::Button} | Select-Object -First 1
        if($optout){
            $optout.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
            Write-Host 'Disabled analytics on the disposable QA profile.'
            Start-Sleep -Seconds 2
        }
    }
} finally {
    if(!$p.HasExited){
        $p.CloseMainWindow() | Out-Null
        $p.WaitForExit(10000) | Out-Null
    }
}
