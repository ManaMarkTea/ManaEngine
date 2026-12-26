<#
.SYNOPSIS
    Builds an Android app of the engine (ManaEditor.Android, or a games repo's ManaGames.Android) and installs and
    launches it on the phone plugged in over USB (or paired for wireless debugging). Builds on this machine: needs the
    .NET android workload and the Android SDK (Android Studio's, with its JDK).
.EXAMPLE
    ./Tools/Mobile/deploy-android.ps1 -Console 30
    ./Tools/Mobile/deploy-android.ps1 -Project ../ManaGames/ManaGames.Android/ManaGames.Android.csproj -Commands script.json
#>
param(
    [string] $Project = (Join-Path $PSScriptRoot "../../ManaEditor.Android/ManaEditor.Android.csproj"),
    [ValidateSet("Debug", "Release")] [string] $Configuration = "Release",
    # A command script (as --command-file) for the next launch: @@DOCUMENTS@@ in it is the app's shared files folder.
    [string] $Commands,
    # Seconds of the app's log to print after launch.
    [int] $Console = 0,
    [string] $Device = $env:ANDROID_SERIAL,
    # One game as an app of its own (ManaGames.Android's -p:ManaGame): its folder name under Games/.
    [string] $Game = ""
)
$ErrorActionPreference = "Stop"
$sdk = $env:ANDROID_HOME
if (-not $sdk) { $sdk = Join-Path $env:LOCALAPPDATA "Android/Sdk" }
$jdk = $env:JAVA_HOME
if (-not $jdk) { $jdk = "C:\Program Files\Android\Android Studio\jbr" }
$adb = Join-Path $sdk "platform-tools/adb.exe"
if ($Device) { $env:ANDROID_SERIAL = $Device }
if (-not (& $adb devices | Select-String "`tdevice$")) {
    throw "No Android device: plug it in, turn on USB debugging and accept the prompt on the phone."
}

$Project = (Resolve-Path $Project).Path
$gameArgs = @()
if ($Game) { $gameArgs = @("-p:ManaGame=$Game") }
dotnet build $Project -c $Configuration -t:SignAndroidPackage -v:q -nologo "-p:AndroidSdkDirectory=$sdk" "-p:JavaSdkDirectory=$jdk" @gameArgs
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
# The package name is the project's ApplicationId; the apk is named after it.
$package = ([xml](Get-Content $Project -Raw)).Project.PropertyGroup.ApplicationId | Where-Object { $_ } | Select-Object -First 1
if ($Game) { $package = "com.mana.$($Game.ToLowerInvariant())" }
$name = [IO.Path]::GetFileNameWithoutExtension($Project)
$repo = Split-Path (Split-Path $Project)
$apk = Get-ChildItem (Join-Path $repo "Artifacts/Bin/$name/$Configuration") -Recurse -Filter "$package-Signed.apk" | Sort-Object LastWriteTime | Select-Object -Last 1
if (-not $apk) { throw "No signed apk for $package under Artifacts/Bin/$name/$Configuration." }
Write-Host "Installing $($apk.Name) ($([int]($apk.Length / 1MB)) MB)"
# install -r keeps the app's unpacked files and settings; the app unpacks again only for a new apk.
& $adb install -r $apk.FullName
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$shared = "/sdcard/Android/data/$package/files"
if ($Commands) {
    & $adb shell mkdir -p $shared | Out-Null
    & $adb push $Commands "$shared/commands.json" | Out-Null
}
& $adb shell am force-stop $package
& $adb logcat -c
& $adb shell monkey -p $package -c android.intent.category.LAUNCHER 1 | Out-Null
Write-Host "Launched $package; its log: adb logcat -s Mana DOTNET; files: $shared"
if ($Console -gt 0) {
    Start-Sleep $Console
    & $adb logcat -d -s Mana:* DOTNET:E AndroidRuntime:E
}
