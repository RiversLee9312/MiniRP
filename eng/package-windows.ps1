param(
    [string]$OutputDirectory = 'artifacts/installers',
    [string]$NodeRuntime,
    [string]$Wix = 'wix',
    [string]$ContainerImage,
    [string]$QemuRuntime,
    [string]$CurlRuntime,
    [string]$FfmpegRuntime,
    [string]$LayerfsRuntime
)
$ErrorActionPreference = 'Stop'
if (!$IsWindows) { throw 'Build the MSI on Windows.' }
$workspace = Split-Path -Parent $PSScriptRoot
if (!$FfmpegRuntime) { $FfmpegRuntime = Join-Path $workspace 'artifacts/ffmpeg-complete-runtime/windows' }
$sourceArchive = Join-Path $FfmpegRuntime 'ffmpeg-source.zip'
if (!(Test-Path -LiteralPath $sourceArchive -PathType Leaf) -or (Get-Item -LiteralPath $sourceArchive).Length -eq 0) {
    throw 'MSI packaging requires ffmpeg-source.zip. Run eng/ffmpeg/package-source.py after building all three runtimes.'
}
$output = [IO.Path]::GetFullPath($OutputDirectory, $workspace)
$stage = $env:MINIRP_MANAGED_BUILD_STAGE
if (!$stage) {
    $scratch = if ($env:MINIRP_BUILD_SCRATCH) { $env:MINIRP_BUILD_SCRATCH } else { Join-Path $workspace 'artifacts/.scratch' }
    $cef = if ($env:MINIRP_CEF_SDK_CACHE) { $env:MINIRP_CEF_SDK_CACHE } else { Join-Path $workspace 'artifacts/browser-sdk' }
    $nuget = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { Join-Path $env:USERPROFILE '.nuget/packages' }
    $npmCache = if ($env:npm_config_cache) { $env:npm_config_cache } else { Join-Path $env:LOCALAPPDATA 'npm-cache' }
    $forward = foreach ($entry in $PSBoundParameters.GetEnumerator()) { "-$($entry.Key)"; $entry.Value }
    python (Join-Path $PSScriptRoot 'build-storage.py') run --scratch $scratch --scratch-mib 8192 `
        --space 'checkout and web dependencies' $workspace 1024 --space 'CEF and WebView2 SDK' $cef 3072 `
        --space 'NuGet packages' $nuget 1536 --space 'npm cache' $npmCache 512 --space 'MSI output' $output 1024 `
        -- (Join-Path $PSHOME 'pwsh.exe') -NoProfile -File $PSCommandPath @forward
    if ($LASTEXITCODE -ne 0) { throw 'Windows packaging stopped. See the preceding error.' }
    return
}
New-Item -ItemType Directory -Force $output | Out-Null
if (!$NodeRuntime) { $NodeRuntime = Split-Path -Parent (node -p 'process.execPath') }
$node = Join-Path $NodeRuntime 'node.exe'
$nodeLicense = Join-Path $NodeRuntime 'LICENSE'
if (!(Test-Path -LiteralPath $node) -or !(Test-Path -LiteralPath $nodeLicense)) {
    throw 'Use -NodeRuntime to select a Windows x64 Node.js distribution containing node.exe and LICENSE.'
}
& $node -e "if (process.arch !== 'x64' || !process.release.lts || Number(process.versions.node.split('.')[0]) !== 26) process.exit(1)"
if ($LASTEXITCODE -ne 0) { throw 'The packaged Node.js runtime must be Windows x64 and version 26 LTS.' }

$payload = Join-Path $stage 'payload'
& (Join-Path $PSScriptRoot 'build-desktop.ps1') -Runtime win-x64 -OutputDirectory $payload -NoSymbols `
    -ContainerImage $ContainerImage -QemuRuntime $QemuRuntime -CurlRuntime $CurlRuntime -FfmpegRuntime $FfmpegRuntime -LayerfsRuntime $LayerfsRuntime
$browser = Join-Path $payload 'browser'
Copy-Item -LiteralPath $node -Destination $browser
Copy-Item -LiteralPath $nodeLicense -Destination (Join-Path $browser 'node-LICENSE.txt')

$project = Join-Path $workspace 'src/MiniRP.Desktop/MiniRP.Desktop.csproj'
$version = dotnet msbuild $project -getProperty:Version
if ($LASTEXITCODE -ne 0) { throw 'Could not read the desktop version.' }
$name = "MiniRP-$version-win-x64.msi"
$msi = Join-Path $stage $name
& $Wix build (Join-Path $PSScriptRoot 'packaging/MiniRP.wxs') -arch x64 -d "Payload=$payload" -d "Version=$version" `
    -intermediatefolder (Join-Path $stage 'temp') -pdbtype none -out $msi
if ($LASTEXITCODE -ne 0) { throw 'MSI packaging failed.' }
Copy-Item -LiteralPath $msi -Destination $output
Get-Item -LiteralPath (Join-Path $output $name)
