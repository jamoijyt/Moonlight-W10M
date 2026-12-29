# Builds the app with the mock PC inside, registers it on this computer and starts it.
#   -Native   use the same .NET Native compiler as the phone (slower to build)
#   -KeepData keep the PCs that were added before
param([switch]$Native, [switch]$KeepData)
$root = Split-Path $PSScriptRoot -Parent
$vs = & "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe" -latest -property installationPath
$config = if ($Native) { 'Release' } else { 'Debug' }
Get-Process Moonlight -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$root*" } | Stop-Process -Force
$log = "$root\build\test-$config.log"
$extra = if ($Native) { '/p:GenerateAppxPackageOnBuild=true', '/p:UapAppxPackageBuildMode=SideloadOnly', "/p:AppxPackageDir=$root\build\test-package/" } else { @() }
& "$vs\MSBuild\Current\Bin\MSBuild.exe" "$root\Moonlight.sln" /restore /m "/p:Configuration=$config" /p:Platform=x64 /p:WithMock=true @extra /v:minimal /nologo "/flp:logfile=$log;verbosity=minimal" | Out-Null
$code = $LASTEXITCODE
Select-String -Path $log -Pattern 'error [A-Z]|warning CS' | ForEach-Object { $_.Line.Replace($root, '') } | Sort-Object -Unique
if ($code) { throw 'Build failed' }

if ($Native) {
    # The compiled app only exists inside the package, so unpack it and register that.
    $package = Get-ChildItem "$root\build\test-package" -Recurse -Include *.appx, *.msix | Where-Object { $_.FullName -notmatch '\\Dependencies\\' } | Sort-Object LastWriteTime | Select-Object -Last 1
    $out = "$root\build\test-unpacked"
    Get-AppxPackage MoonlightW10M | Where-Object { $_.InstallLocation -like "$root*" } | Remove-AppxPackage
    if (Test-Path $out) { Remove-Item $out -Recurse -Force }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [IO.Compression.ZipFile]::ExtractToDirectory($package.FullName, $out)
    Get-ChildItem (Join-Path $package.DirectoryName 'Dependencies\x64') -Filter *.appx | ForEach-Object { try { Add-AppxPackage $_.FullName -ErrorAction Stop } catch { } }     # fails harmlessly when a newer one is installed
}
else {
    # Visual Studio copies these when it deploys. A plain build doesn't.
    $out = "$root\build\app\x64\Debug"
    New-Item -ItemType Directory -Force "$out\Assets", "$out\Mock" | Out-Null
    Copy-Item "$root\app\Assets\*" "$out\Assets" -Force
    Copy-Item "$root\test\assets\*" "$out\Mock" -Force
    if (!(Get-AppxPackage Microsoft.VCLibs.140.00.Debug | Where-Object Architecture -eq X64)) {
        Add-AppxPackage "${env:ProgramFiles(x86)}\Microsoft SDKs\Windows Kits\10\ExtensionSDKs\Microsoft.VCLibs\14.0\Appx\Debug\x64\Microsoft.VCLibs.x64.Debug.14.00.appx"
    }
}
$old = Get-AppxPackage MoonlightW10M
if ($old) {
    $state = "$env:LOCALAPPDATA\Packages\$($old.PackageFamilyName)\LocalState"
    Remove-Item "$state\mock.log", "$state\crash.log", "$state\selftest.log" -ErrorAction SilentlyContinue
    # The mock PC makes a new identity every run, so an old pairing with it is useless.
    if (!$KeepData) { Remove-Item "$state\pcs.json" -ErrorAction SilentlyContinue }
}
Add-AppxPackage -Register "$out\AppxManifest.xml"
$family = (Get-AppxPackage MoonlightW10M).PackageFamilyName
$state = "$env:LOCALAPPDATA\Packages\$family\LocalState"
if ($env:TESTOPTIONS) { New-Item -ItemType Directory -Force $state | Out-Null; Set-Content "$state\test.txt" $env:TESTOPTIONS -Encoding ASCII }
if ($env:SELFTEST) { New-Item -ItemType Directory -Force $state | Out-Null; New-Item -ItemType File -Force "$state\selftest" | Out-Null }
Start-Process "shell:AppsFolder\$family!App"
# Making the mock PC's key can take a few seconds.
for ($i = 0; $i -lt 100 -and !((Test-Path "$state\mock.log") -and (Select-String -Quiet -Path "$state\mock.log" -Pattern 'mock host ready')); $i++) { Start-Sleep -Milliseconds 200 }
"running: " + @(Get-Process Moonlight -ErrorAction SilentlyContinue).Count
if (Test-Path "$state\crash.log") { Get-Content "$state\crash.log" }
exit 0
