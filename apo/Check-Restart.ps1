# Explicit invocation only. Never schedule this script or restart the PC.
[CmdletBinding()]
param([switch]$Baseline,[switch]$BothMics)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot
$dir=Join-Path $root 'bin\RestartCheck'
if($BothMics){$dir=Join-Path $dir 'BothMics'}
$before=Join-Path $dir 'before.json'
$after=Join-Path $dir 'after.json'
$boot=(Get-CimInstance Win32_OperatingSystem).LastBootUpTime.ToUniversalTime().ToString('o')
if(!$Baseline){
    if(!(Test-Path -LiteralPath $before)){throw 'Missing baseline. Run with -Baseline first.'}
    $previous=Get-Content -LiteralPath $before -Raw|ConvertFrom-Json
    if(!$previous.Passed){throw 'Baseline did not pass.'}
    if([DateTimeOffset]$boot -le [DateTimeOffset]$previous.Boot){throw 'Same Windows boot. Cannot verify restart yet.'}
}
$null=New-Item -ItemType Directory -Force $dir
$report=[ordered]@{Boot=$boot;Checked=[DateTime]::UtcNow.ToString('o');Passed=$false}
try {
    $report.Service=(Get-Service AudioSrv).Status.ToString()
    $report.Mixer=@(Get-PnpDevice -PresentOnly -Class AudioProcessingObject | Where-Object FriendlyName -eq 'PAEAN Capture Mixer' | ForEach-Object Status)
    $report.G435=@(Get-PnpDevice -PresentOnly -Class MEDIA | Where-Object InstanceId -Like 'USB\VID_046D&PID_0ACB&MI_00\*' | ForEach-Object Status)
    $report.Hashes=@(Get-ChildItem "$env:SystemRoot\System32\DriverStore\FileRepository\paeanapo.inf_amd64_*\PaeanApo.dll" | Get-FileHash | ForEach-Object Hash | Sort-Object)
    if($report.Service -ne 'Running' -or 'OK' -notin $report.G435 -or 'OK' -notin $report.Mixer -or !$report.Hashes.Count){throw 'G435 or PAEAN is unavailable.'}
    if(!$Baseline -and ($previous.Hashes -join ',') -ne ($report.Hashes -join ',')){throw 'Installed APO changed since baseline.'}
    $test=if($BothMics){'--test-routing'}else{'--endpoint-test'}
    $result=& "$env:ProgramFiles\dotnet\dotnet.exe" "$root\bin\APO\PAEAN.dll" $test
    $report.ExitCode=$LASTEXITCODE
    $report.Signal=@($result | Where-Object {$_ -like 'blocks=*'})
    if($BothMics){$report.Routes=@($result | Where-Object {$_ -like '* -> *'})}
    $expected=if($BothMics){6}else{1}
    if($report.ExitCode -ne 0 -or $report.Signal.Count -ne $expected){throw 'Windows did not capture the test sequence.'}
    $report.Passed=$true
} finally {
    $path=if($Baseline){$before}else{$after}
    $report|ConvertTo-Json|Set-Content -LiteralPath $path -Encoding utf8
    Get-Content -LiteralPath $path
}
