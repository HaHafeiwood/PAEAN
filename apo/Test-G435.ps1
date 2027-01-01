# Normal user, installed APO. Capture only in memory. No driver changes.
param([string]$Recording,[switch]$Build,[switch]$BothMics)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot
if($Build){ & "$PSScriptRoot\Build.ps1" }
$dll=Join-Path $root 'bin\APO\PAEAN.dll'
if(!(Test-Path -LiteralPath $dll)){throw 'Build with ./apo/Test-G435.ps1 -Build first.'}
function Invoke-PaeanCheck([string]$TestName,[string[]]$Parameters=@()){
    Write-Host $TestName
    & "$env:ProgramFiles\dotnet\dotnet.exe" $dll $TestName @Parameters
    if($LASTEXITCODE -ne 0){throw "$TestName failed ($LASTEXITCODE)"}
}
if(!$Build){
    Invoke-PaeanCheck '--self-test'
    Invoke-PaeanCheck '--smoke-test'
}
Invoke-PaeanCheck '--check-bindings'
Invoke-PaeanCheck '--apo-ipc-test'
Invoke-PaeanCheck '--switch-test'
Invoke-PaeanCheck '--endpoint-test'
if($BothMics){Invoke-PaeanCheck '--test-routing'}
if($Recording){
    $path=(Resolve-Path -LiteralPath $Recording).Path
    Invoke-PaeanCheck '--check-recording' @($path)
}
Write-Host 'Passed. Voice intelligibility and driver persistence are separate checks.'
