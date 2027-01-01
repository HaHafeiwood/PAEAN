param([switch]$ForSigning)
$ErrorActionPreference='Stop'
$tools="$env:LOCALAPPDATA\PAEAN-Tools"
$cl=(Get-ChildItem "$tools\MSVC" -Recurse -Filter cl.exe|Select-Object -First 1).FullName
$bin=Split-Path $cl
$inc="$tools\packages\microsoft.windows.sdk.cpp\10.0.28000.3231\c\Include\10.0.28000.0"
$root=Split-Path $PSScriptRoot
$out="$root\bin\APO"
if($ForSigning){$out="$root\bin\Signing\Native"}
New-Item -Type Directory -Force "$root\obj\apo",$out|Out-Null
Push-Location "$root\obj\apo"
try {
    "LIBRARY ole32.dll","EXPORTS","CoTaskMemAlloc","CoTaskMemFree","CLSIDFromString","PropVariantClear","CoCreateInstance","CoInitializeEx","CoUninitialize"|Set-Content ole32.def -Encoding ascii
    & "$bin\lib.exe" /nologo /machine:x64 /def:ole32.def /out:ole32.lib
    if ($LASTEXITCODE) {throw 'Import library failed'}
    "EXPORTS","DllGetClassObject PRIVATE","DllCanUnloadNow PRIVATE"|Set-Content exports.def -Encoding ascii
    "LIBRARY kernel32.dll","EXPORTS","CreateFileW","CreateFileMappingW","MapViewOfFile","UnmapViewOfFile","CloseHandle","GetTickCount64"|Set-Content kernel32.def -Encoding ascii
    & "$bin\lib.exe" /nologo /machine:x64 /def:kernel32.def /out:kernel32.lib
    "LIBRARY advapi32.dll","EXPORTS","EventRegister","EventWriteString","EventUnregister"|Set-Content advapi32.def -Encoding ascii
    & "$bin\lib.exe" /nologo /machine:x64 /def:advapi32.def /out:advapi32.lib
    if ($LASTEXITCODE) {throw 'Trace import library failed'}
    $ccFlags=@()
    $ldFlags=@()
    if($ForSigning){
        $ccFlags+='/Z7'
        $ldFlags+='/debug:full','/incremental:no','/opt:ref','/opt:icf','/pdbaltpath:PaeanApo.pdb'
    }
    & $cl @ccFlags /nologo /LD /Zl /GS /O2 /W4 /GR- /std:c++17 "/I$bin\..\..\..\include" "/I$inc\shared" "/I$inc\um" "/I$inc\ucrt" "$PSScriptRoot\PaeanApo.cpp" /link @ldFlags /def:exports.def /nodefaultlib /noentry ole32.lib kernel32.lib advapi32.lib "/out:$out\PaeanApo.dll"
    if ($LASTEXITCODE) {throw 'APO compilation failed'}
} finally {Pop-Location}
& "$env:LOCALAPPDATA\PAEAN-SDK\dotnet.exe" build "$root\PAEAN.csproj" -c Release -o $out
if ($LASTEXITCODE) {throw 'Host compilation failed'}



$pkg="$root\bin\APO-Component"
if($ForSigning){$pkg="$root\bin\Signing\APO-Component"}
New-Item -Type Directory -Force $pkg|Out-Null
Copy-Item "$out\PaeanApo.dll" $pkg -Force
Get-Content "$PSScriptRoot\PaeanApo.inf"|Set-Content "$pkg\PaeanApo.inf" -Encoding unicode
$kit="$tools\packages\microsoft.windows.wdk.x64\10.0.28000.3231\c"
& "$kit\tools\10.0.28000.0\x64\infverif.exe" /w "$pkg\PaeanApo.inf"
if ($LASTEXITCODE) {throw 'APO INF validation failed'}
& "$kit\bin\10.0.28000.0\x86\Inf2Cat.exe" "/driver:$pkg" /os:10_NI_X64,10_GE_X64
if ($LASTEXITCODE) {throw 'APO catalog failed'}
foreach ($flag in '--self-test','--smoke-test'){
    & "$env:ProgramFiles\dotnet\dotnet.exe" "$out\PAEAN.dll" $flag
    if ($LASTEXITCODE) {throw "Failed $flag"}
}

foreach ($device in 'G435','Realtek'){
    $ext="$root\bin\$device-Extension"
    if($ForSigning){$ext="$root\bin\Signing\$device-Extension"}
    New-Item -Type Directory -Force $ext|Out-Null
    Get-Content "$PSScriptRoot\$device.inf"|Set-Content "$ext\$device.inf" -Encoding unicode
    & "$kit\tools\10.0.28000.0\x64\infverif.exe" /w "$ext\$device.inf"
    if ($LASTEXITCODE) {throw "$device INF validation failed"}
    & "$kit\bin\10.0.28000.0\x86\Inf2Cat.exe" "/driver:$ext" /os:10_NI_X64,10_GE_X64
    if ($LASTEXITCODE) {throw "$device catalog failed"}
}
if($ForSigning){
    Push-Location "$root\bin\Signing"
    try {
        & "$env:SystemRoot\System32\makecab.exe" /F "$PSScriptRoot\Signing.ddf"
        if($LASTEXITCODE){throw 'Failed to create driver submission CAB'}
        & "$env:SystemRoot\System32\expand.exe" -D PAEAN-x64-Unsigned.cab
        if($LASTEXITCODE){throw 'Cannot read driver CAB'}
    } finally {Pop-Location}
}

