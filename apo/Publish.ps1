# Build a portable app. Only embed release packages that pass Windows verification.
param([string]$SignedPackages,[switch]$SingleFile,[switch]$SideBySide)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot
$sdk="$env:LOCALAPPDATA\PAEAN-SDK"
$tools="$env:LOCALAPPDATA\PAEAN-Tools"
$version='10.0.16'
$options=@()
$variant='Portable'
if ($SignedPackages) {
    $signtool="$tools\packages\microsoft.windows.sdk.cpp\10.0.28000.3231\c\bin\10.0.28000.0\x64\signtool.exe"
    $bundle=(Resolve-Path $SignedPackages).Path
    $expected='PaeanApo.inf','paeanapo.cat','PaeanApo.dll','G435.inf','g435.cat'
    $pairs=@(@('paeanapo.cat','PaeanApo.inf'),@('paeanapo.cat','PaeanApo.dll'),@('g435.cat','G435.inf'))
    if(Test-Path -LiteralPath "$bundle\Realtek.inf"){
        $expected+='Realtek.inf','realtek.cat'
        $pairs+=,@('realtek.cat','Realtek.inf')
    }
    if (Compare-Object $expected (Get-ChildItem -LiteralPath $bundle -Force).Name) {throw 'Unexpected driver bundle contents'}
    foreach($file in $expected){
        if((Get-Item -LiteralPath "$bundle\$file").Name -cne $file){throw "Check resource filename case: $file"}
    }
    foreach($pair in $pairs){
        & $signtool verify /kp /c "$bundle\$($pair[0])" "$bundle\$($pair[1])"
        if ($LASTEXITCODE) {throw 'Driver signature verification failed'}
    }
    $options+="-p:VerifiedBundle=$bundle"
    $variant='Installer'
}
$out="$root\bin\PAEAN-$variant"
if($SingleFile){
    $out="$root\bin\Single-$variant"
    if($SideBySide){$out="$out-Compat"}
    if(Test-Path "$tools\runtime-feed"){$options+='--source',"$tools\runtime-feed"}
    & "$sdk\dotnet.exe" publish "$root\PAEAN.csproj" -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:IncludeAllContentForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=None -o $out @options
    if($LASTEXITCODE){throw 'Single file publish failed'}
    foreach($flag in '--self-test','--smoke-test','--apo-ipc-test','--check-bindings'){
        $p=Start-Process "$out\PAEAN.exe" -ArgumentList $flag -WindowStyle Hidden -Wait -PassThru
        if ($p.ExitCode) {throw "$flag failed: $($p.ExitCode)"}
    }
    if (!$SideBySide -and !$SignedPackages) {
        $entry = Join-Path $root 'PAEAN.exe'
        if (Get-Process -Name PAEAN -ErrorAction SilentlyContinue | Where-Object Path -eq $entry) {
            throw "請關閉根目錄的 PAEAN.exe 後重新發佈。新版已建置於 $out\PAEAN.exe"
        }
        Copy-Item -LiteralPath "$out\PAEAN.exe" -Destination $entry -Force
        Get-Item -LiteralPath $entry | Format-List FullName,Length
    } else {
        Get-Item "$out\PAEAN.exe"|Format-List FullName,Length
    }
    return
}
& "$sdk\dotnet.exe" publish "$root\PAEAN.csproj" -c Release --no-self-contained -p:AppHostRelativeDotNet=runtime -p:AppHostDotNetSearch=AppRelative -o $out @options
if($LASTEXITCODE){throw 'Publish failed'}
foreach($part in @('host\fxr','shared\Microsoft.NETCore.App','shared\Microsoft.WindowsDesktop.App')){
    $dst=New-Item -ItemType Directory -Force "$out\runtime\$part\$version"
    Copy-Item "$sdk\$part\$version\*" $dst.FullName -Recurse -Force
}
Copy-Item "$sdk\LICENSE.txt","$sdk\ThirdPartyNotices.txt" "$out\runtime" -Force
Copy-Item "$root\bin\APO\PaeanApo.dll","$root\apo\LICENSE-Microsoft.txt","$PSScriptRoot\README.md" $out -Force
foreach($flag in '--self-test','--smoke-test','--apo-ipc-test'){
    $p=Start-Process "$out\PAEAN.exe" -ArgumentList $flag -WindowStyle Hidden -Wait -PassThru
    if ($p.ExitCode) {throw "$flag failed: $($p.ExitCode)"}
}
Compress-Archive -Path "$out\*" -DestinationPath "$out.zip" -Force -CompressionLevel Fastest
Get-Item "$out.zip" |Format-List FullName,Length
