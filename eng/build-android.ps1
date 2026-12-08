param([switch]$Install, [switch]$Optimized, [string]$Device, [string]$ContainerRuntime, [string]$ContainerImage, [string]$CurlRuntime, [string]$FfmpegRuntime)
$ErrorActionPreference = 'Stop'
$workspace = Split-Path -Parent $PSScriptRoot
$stage = $env:MINIRP_MANAGED_BUILD_STAGE
if (!$stage) {
    $scratch = if ($env:MINIRP_BUILD_SCRATCH) { $env:MINIRP_BUILD_SCRATCH } else { Join-Path $workspace 'artifacts/.scratch' }
    $gradle = if ($env:GRADLE_USER_HOME) { $env:GRADLE_USER_HOME } else { Join-Path $env:USERPROFILE '.gradle' }
    $nuget = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { Join-Path $env:USERPROFILE '.nuget/packages' }
    $npmCache = if ($env:npm_config_cache) { $env:npm_config_cache } else { Join-Path $env:LOCALAPPDATA 'npm-cache' }
    $forward = foreach ($entry in $PSBoundParameters.GetEnumerator()) {
        if ($entry.Value -is [switch]) {
            if ($entry.Value) { "-$($entry.Key)" }
        } else {
            "-$($entry.Key)"
            $entry.Value
        }
    }
    python (Join-Path $PSScriptRoot 'build-storage.py') run --scratch $scratch --scratch-mib 8192 `
        --space 'Android checkout and APK' $workspace 1536 --space 'Gradle cache' $gradle 2560 `
        --space 'NuGet packages' $nuget 1536 --space 'npm cache' $npmCache 512 `
        -- (Join-Path $PSHOME 'pwsh.exe') -NoProfile -File $PSCommandPath @forward
    if ($LASTEXITCODE -ne 0) { throw 'Android packaging stopped. See the preceding error.' }
    return
}
& (Join-Path $PSScriptRoot 'build-native.ps1') -Runtime linux-bionic-arm64 `
    -ArtifactsPath (Join-Path $stage 'dotnet') -OutputDirectory (Join-Path $stage 'native')
if (!$env:ANDROID_HOME) {
    $env:ANDROID_HOME = if ($env:ANDROID_SDK_ROOT) { $env:ANDROID_SDK_ROOT } else { Join-Path $env:LOCALAPPDATA 'Android\Sdk' }
}
$container = if ($ContainerRuntime) { (Resolve-Path -LiteralPath $ContainerRuntime).Path }
    elseif (Test-Path (Join-Path $workspace 'artifacts/container-runtime/android/jniLibs/arm64-v8a/libminirp_qemu.so')) {
        Join-Path $workspace 'artifacts/container-runtime/android'
    }
$options = @(if ($container) { "-Pminirp.containerRuntime=$container" })
if ($ContainerImage) { $options = @($options) + "-Pminirp.containerImage=$((Resolve-Path -LiteralPath $ContainerImage).Path)" }
if ($CurlRuntime) { $options = @($options) + "-Pminirp.curlRuntime=$((Resolve-Path -LiteralPath $CurlRuntime).Path)" }
if ($FfmpegRuntime) { $options = @($options) + "-Pminirp.ffmpegRuntime=$((Resolve-Path -LiteralPath $FfmpegRuntime).Path)" }
if ($Optimized) { $options = @($options) + '-Pminirp.optimizeDebug=true' }
& (Join-Path $workspace 'apps/android/gradlew.bat') --no-daemon -p (Join-Path $workspace 'apps/android') :app:assembleDebug --console=plain @options
if ($LASTEXITCODE -ne 0) { throw 'Android build failed.' }
$apk = Join-Path $stage 'android/outputs/apk/debug/app-debug.apk'
$destination = Join-Path $workspace 'artifacts/MiniRP.apk'
Copy-Item -LiteralPath $apk -Destination $destination
if ($Install) {
    $target = if ($Device) { @('-s', $Device) } else { @() }
    & (Join-Path $env:ANDROID_HOME 'platform-tools/adb.exe') @target install -r $destination
    if ($LASTEXITCODE -ne 0) { throw 'Android installation failed. Use adb devices to check the connection and -Device to select a target.' }
}
