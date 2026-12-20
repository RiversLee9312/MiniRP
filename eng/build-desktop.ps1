param([string]$Runtime = 'win-x64', [string]$OutputDirectory, [string]$ContainerImage, [string]$QemuRuntime, [string]$CurlRuntime, [string]$FfmpegRuntime, [string]$LayerfsRuntime, [switch]$NoSymbols)
$ErrorActionPreference = 'Stop'
$workspace = Split-Path -Parent $PSScriptRoot
$output = if ($OutputDirectory) { [System.IO.Path]::GetFullPath($OutputDirectory, $workspace) }
    else { Join-Path $workspace "artifacts/desktop/$Runtime" }
$stage = $env:MINIRP_MANAGED_BUILD_STAGE
$buildIntermediates = if ($stage) { Join-Path $stage 'dotnet' }
    elseif ($NoSymbols) { Join-Path $workspace "artifacts/dotnet-$Runtime-package" }
$nativeOutput = if ($stage) { Join-Path $stage 'native' } else { Join-Path $workspace "artifacts/native/$Runtime" }
$nugetRoot = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { Join-Path ([Environment]::GetFolderPath('UserProfile')) '.nuget/packages' }
if (!$stage) {
    $cef = if ($env:MINIRP_CEF_SDK_CACHE) { $env:MINIRP_CEF_SDK_CACHE } else { Join-Path $workspace 'artifacts/browser-sdk' }
    $npmCache = if ($env:npm_config_cache) { $env:npm_config_cache }
        elseif ($IsWindows) { Join-Path $env:LOCALAPPDATA 'npm-cache' } else { Join-Path $HOME '.npm' }
    $python = if ($IsWindows) { 'python' } else { 'python3' }
    & $python (Join-Path $PSScriptRoot 'build-storage.py') check --space 'checkout and build intermediates' $workspace 4096 `
        --space 'desktop output' $output 2048 --space 'compiler temporary files' ([IO.Path]::GetTempPath()) 1024 `
        --space 'CEF SDK' $cef 3072 --space 'NuGet packages' $nugetRoot 1536 --space 'npm cache' $npmCache 512
    if ($LASTEXITCODE -ne 0) { throw 'Desktop storage check failed.' }
}
& (Join-Path $PSScriptRoot 'build-native.ps1') -Runtime $Runtime -NoSymbols:$NoSymbols -ArtifactsPath $buildIntermediates -OutputDirectory $nativeOutput
$publishOptions = @(
    if ($NoSymbols) { '-p:DebugType=none'; "-p:PathMap=$workspace=/_/MiniRP" }
    if ($buildIntermediates) { '--artifacts-path'; $buildIntermediates }
)
dotnet publish (Join-Path $workspace 'src/MiniRP.Desktop') -r $Runtime -c Release --self-contained true -o $output -v minimal @publishOptions
if ($LASTEXITCODE -ne 0) { throw 'Desktop build failed.' }
$staticRoot = Join-Path $output 'wwwroot'
if ($env:MINIRP_WEB_PREBUILT) {
    $prebuilt = [System.IO.Path]::GetFullPath($env:MINIRP_WEB_PREBUILT, $workspace)
    if (!(Test-Path -LiteralPath (Join-Path $prebuilt 'index.html') -PathType Leaf) -or
        !(Test-Path -LiteralPath (Join-Path $prebuilt 'openui/index.html') -PathType Leaf)) {
        throw 'The prebuilt assets must contain the WebUI and desktop OpenUI entry points.'
    }
    if ($prebuilt -ne $staticRoot) {
        New-Item -ItemType Directory -Force $staticRoot | Out-Null
        Get-ChildItem -LiteralPath $prebuilt | Copy-Item -Destination $staticRoot -Recurse -Force
    }
} else {
    $web = Join-Path $workspace 'apps/desktop-web'
    $openui = Join-Path $workspace 'apps/android/genui'
    foreach ($source in @($web, $openui)) {
        npm ci --prefix $source --ignore-scripts --no-audit --no-fund
        if ($LASTEXITCODE -ne 0) { throw 'Web dependency installation failed.' }
    }
    node (Join-Path $web 'node_modules/vite/bin/vite.js') build $web --outDir $staticRoot
    if ($LASTEXITCODE -ne 0) { throw 'Web UI build failed.' }
    node (Join-Path $openui 'build.mjs') $staticRoot --desktop
    if ($LASTEXITCODE -ne 0) { throw 'OpenUI build failed.' }
}
$coreName = if ($Runtime.StartsWith('win-')) { 'libminirpcore.dll' } elseif ($Runtime.StartsWith('osx-')) { 'libminirpcore.dylib' } else { 'libminirpcore.so' }
$sqliteName = if ($Runtime.StartsWith('win-')) { 'e_sqlite3.dll' } elseif ($Runtime.StartsWith('osx-')) { 'libe_sqlite3.dylib' } else { 'libe_sqlite3.so' }
Copy-Item -LiteralPath (Join-Path $nativeOutput $coreName) -Destination $output
$sqlite = Join-Path $nugetRoot "sqlitepclraw.lib.e_sqlite3/3.53.3/runtimes/$Runtime/native/$sqliteName"
Copy-Item -LiteralPath $sqlite -Destination $output
foreach ($name in @('package.json', 'package-lock.json', '.env.example', 'README.md', 'LICENSE', 'THIRD_PARTY_NOTICES.md')) {
    Copy-Item -LiteralPath (Join-Path $workspace $name) -Destination $output
}
npm ci --prefix $output --omit=dev --ignore-scripts --no-audit --no-fund
if ($LASTEXITCODE -ne 0) { throw 'Browser tools dependency installation failed.' }
if ($Runtime.StartsWith('win-')) {
    $browserOutput = Join-Path $output 'browser'
    & (Join-Path $PSScriptRoot 'browser/webview2/build.ps1') -Runtime $Runtime -OutputDirectory $browserOutput
    $cefPlatform = if ($Runtime -eq 'win-arm64') { 'windowsarm64' } else { 'windows64' }
    python (Join-Path $PSScriptRoot 'browser/cef/build.py') $browserOutput --platform $cefPlatform
    if ($LASTEXITCODE -ne 0) { throw 'CEF host build failed.' }
}
if ($Runtime -eq 'win-x64') {
    if (!$CurlRuntime) { $CurlRuntime = Join-Path $workspace 'artifacts/curl-runtime/windows' }
    if (!(Test-Path -LiteralPath (Join-Path $CurlRuntime 'minirp-curl.exe'))) { throw 'The Windows x64 build requires the native curl runtime.' }
    $curlOutput = Join-Path $output 'curl'
    New-Item -ItemType Directory -Force $curlOutput | Out-Null
    Get-ChildItem -LiteralPath $CurlRuntime | Copy-Item -Destination $curlOutput -Force
    if (!$FfmpegRuntime) { $FfmpegRuntime = Join-Path $workspace 'artifacts/ffmpeg-complete-runtime/windows' }
    $archive = if (Test-Path -LiteralPath (Join-Path $FfmpegRuntime 'ffmpeg-source.zip') -PathType Leaf) {
        'ffmpeg-source.zip'
    } else { 'ffmpeg-source.tar.xz' }
    foreach ($name in @('ffmpeg.exe', 'ffprobe.exe', $archive, 'ffmpeg-license.txt', 'mingw-runtime-license.txt', 'LIBX264')) {
        if (!(Test-Path -LiteralPath (Join-Path $FfmpegRuntime $name) -PathType Leaf)) {
            throw 'Build the shared FFmpeg runtime first. See docs/project/agent-container.md.'
        }
    }
    $ffmpegOutput = Join-Path $output 'ffmpeg'
    New-Item -ItemType Directory -Force $ffmpegOutput | Out-Null
    if ((Resolve-Path -LiteralPath $FfmpegRuntime).Path -eq (Resolve-Path -LiteralPath $ffmpegOutput).Path) {
        throw 'Use a separate FFmpeg runtime directory.'
    }
    $attachment = if ($archive -eq 'ffmpeg-source.zip') { $archive } else { 'ffmpeg-source-windows.tar.xz' }
    $hash = (Get-FileHash -LiteralPath (Join-Path $FfmpegRuntime $archive) -Algorithm SHA256).Hash.ToLowerInvariant()
    $archives = @('ffmpeg-source.zip', 'ffmpeg-source.tar.xz')
    Get-ChildItem -LiteralPath $FfmpegRuntime -File | Where-Object { $_.Name -notin $archives } | Copy-Item -Destination $ffmpegOutput -Force
    foreach ($name in $archives) {
        $oldArchive = Join-Path $ffmpegOutput $name
        if (Test-Path -LiteralPath $oldArchive -PathType Leaf) { Remove-Item -LiteralPath $oldArchive }
    }
    [IO.File]::WriteAllText((Join-Path $ffmpegOutput 'ffmpeg-source.sha256'), "$hash  $attachment`n")
    if (!$ContainerImage) { $ContainerImage = Join-Path $workspace 'artifacts/container-image' }
    if (!$QemuRuntime) { $QemuRuntime = Join-Path $workspace 'artifacts/container-runtime/windows' }
    if (!(Test-Path -LiteralPath (Join-Path $ContainerImage 'SHA256SUMS')) -or
        !(Test-Path -LiteralPath (Join-Path $ContainerImage 'ROOM_VM')) -or
        !(Test-Path -LiteralPath (Join-Path $ContainerImage 'ARM64_VIRT')) -or
        !(Test-Path -LiteralPath (Join-Path $ContainerImage 'HOST_FFMPEG')) -or
        !(Test-Path -LiteralPath (Join-Path $ContainerImage 'LAYERFS_WORKSPACE')) -or
        !(Test-Path -LiteralPath (Join-Path $QemuRuntime 'qemu-system-aarch64.exe'))) {
        throw 'Build the bundled ARM64 Alpine image and headless QEMU runtime first. See docs/project/agent-container.md.'
    }
    $guestHash = Join-Path $ContainerImage 'guest.sha256'
    $inputs = @((Join-Path $workspace 'eng/container/init'), (Join-Path $workspace 'eng/container/guest.py'),
        (Join-Path $ContainerImage 'initrd.img'), (Join-Path $ContainerImage 'root.squashfs'))
    if (!(Test-Path -LiteralPath $guestHash -PathType Leaf) -or
        ((Get-Content -LiteralPath $guestHash) -join ',') -ne ((Get-FileHash -LiteralPath $inputs).Hash -join ',')) {
        throw 'Rebuild the Alpine image with the current guest scripts.'
    }
    $imageOutput = Join-Path $output 'container-image'
    $qemuOutput = Join-Path $output 'qemu'
    if ((Test-Path -LiteralPath (Join-Path $qemuOutput 'qemu-system-x86_64.exe')) -or
        (Test-Path -LiteralPath (Join-Path $qemuOutput 'firmware'))) {
        throw 'Use a fresh desktop output directory for the ARM64 guest.'
    }
    New-Item -ItemType Directory -Force $imageOutput,$qemuOutput | Out-Null
    foreach ($name in @('kernel', 'initrd.img', 'root.squashfs', 'SHA256SUMS', 'ROOM_VM', 'ARM64_VIRT', 'HOST_FFMPEG', 'LAYERFS_WORKSPACE')) {
        Copy-Item -LiteralPath (Join-Path $ContainerImage $name) -Destination $imageOutput
    }
    Get-ChildItem -LiteralPath $QemuRuntime | Copy-Item -Destination $qemuOutput -Recurse -Force
    if (!$LayerfsRuntime) {
        $LayerfsRuntime = if ($env:MINIRP_LAYERFS_RUNTIME) { $env:MINIRP_LAYERFS_RUNTIME } else { Join-Path $workspace 'artifacts/layerfs-runtime/windows' }
    }
    python (Join-Path $PSScriptRoot 'container/layerfs/stage-runtime.py') $LayerfsRuntime (Join-Path $output 'layerfs') windows
    if ($LASTEXITCODE -ne 0) { throw 'LayerFS runtime staging failed.' }
    dotnet run --file (Join-Path $PSScriptRoot 'packaging/VerifyWindowsTools.cs') -- $output
    if ($LASTEXITCODE -ne 0) { throw 'Published Windows tools failed the isolated runtime check.' }
}
