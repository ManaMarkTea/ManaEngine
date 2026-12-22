# Windows integration check. Deliberately destroy the first Vulkan device at the native acquire
# boundary, then verify a single retry presents a frame without loading the game twice.
$ErrorActionPreference = "Stop"
$root = Resolve-Path (Join-Path $PSScriptRoot "../..")
$bin = Join-Path $root "Artifacts/DeviceLossBin"
$release = "wgpu-native-29.0.1.1-mana.2"
$dll = Join-Path $env:LOCALAPPDATA "ManaRenderer/wgpu-native/$release/wgpu_native.dll"
if (!(Test-Path $dll)) {
    throw "Run Tools/Native/build-wgpu.ps1 first. The older library aborts inside acquisition."
}
dotnet build (Join-Path $root "ManaEditor") -o $bin -p:ManaTestDeviceLoss=true "-p:ManaWgpuRelease=$release"
if ($LASTEXITCODE -ne 0) { throw "Device loss test build failed." }
if ((Get-FileHash $dll).Hash -ne (Get-FileHash (Join-Path $bin "wgpu_native_mana.dll")).Hash) {
    throw "The test output has the wrong wgpu-native DLL."
}

$backend = $env:MANA_WGPU_BACKEND
$vr = $env:MANA_VR
try {
    $env:MANA_WGPU_BACKEND = $null
    $env:MANA_VR = $null
    & "$PSScriptRoot/run-commands.ps1" -Name device-loss -Exe (Join-Path $bin "ManaEditor.exe") -TimeoutSeconds 60 `
        -Commands '[{"type":"wait","frames":15},{"type":"gpu_report"},{"type":"quit"}]'
} finally {
    $env:MANA_WGPU_BACKEND = $backend
    $env:MANA_VR = $vr
}
$log = Get-Content (Join-Path $root "Artifacts/Automation/device-loss.log") -Raw
foreach ($line in @("Game mode load dispatched", "Retrying startup once with dx12", "First frame presented to the window", "Command file: gpu live")) {
    if ([regex]::Matches($log, [regex]::Escape($line)).Count -ne 1) {
        throw "Expected exactly one '$line' in device-loss.log."
    }
}
if ($log -notmatch 'Command file: gpu live .*\bdevices=1,.*\bqueues=1,') {
    throw "Expected one live device and queue after recovery."
}
Write-Output "Device loss recovered on Direct3D 12."
