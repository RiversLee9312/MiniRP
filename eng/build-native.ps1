param(
    [ValidateSet('win-x64', 'win-arm64', 'linux-x64', 'linux-arm64', 'osx-arm64', 'osx-x64', 'linux-bionic-arm64')]
    [string]$Runtime = 'win-x64',
    [switch]$NoSymbols,
    [string]$ArtifactsPath,
    [string]$OutputDirectory
)
$ErrorActionPreference = 'Stop'
$workspace = Split-Path -Parent $PSScriptRoot
$output = if ($OutputDirectory) { [IO.Path]::GetFullPath($OutputDirectory, $workspace) }
    else { Join-Path $workspace "artifacts/native/$Runtime" }
if (!$env:MINIRP_MANAGED_BUILD_STAGE) {
    $buildPath = if ($ArtifactsPath) { [IO.Path]::GetFullPath($ArtifactsPath, $workspace) } else { $workspace }
    $nuget = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else {
        Join-Path ([Environment]::GetFolderPath('UserProfile')) '.nuget/packages'
    }
    $python = if ($IsWindows) { 'python' } else { 'python3' }
    & $python (Join-Path $PSScriptRoot 'build-storage.py') check --space 'NativeAOT intermediates' $buildPath 3072 `
        --space 'NativeAOT output' $output 512 --space 'compiler temporary files' ([IO.Path]::GetTempPath()) 1024 `
        --space 'NuGet packages' $nuget 1536
    if ($LASTEXITCODE -ne 0) { throw 'NativeAOT storage check failed.' }
}
$dotnet = if ($env:DOTNET_ROOT) {
    Join-Path $env:DOTNET_ROOT $(if ($IsWindows) { 'dotnet.exe' } else { 'dotnet' })
} else {
    (Get-Command dotnet -CommandType Application -ErrorAction Stop).Source
}
$originalPath = $env:PATH
Push-Location $workspace
try {
    if ($Runtime.StartsWith('win-')) {
        # A minimal PATH also prevents vcvars from exceeding cmd.exe's line limit.
        $env:PATH = "$env:SystemRoot\System32;$env:SystemRoot;$(Split-Path -Parent $dotnet)"
        $vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
        $installation = & $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
        if (!$installation) { throw 'Install the Visual Studio C++ desktop build tools.' }
        $architecture = if ($Runtime -eq 'win-arm64') { 'amd64_arm64' } else { 'amd64' }
        $vcvars = Join-Path $installation 'VC\Auxiliary\Build\vcvarsall.bat'
        foreach ($line in (cmd /c "`"$vcvars`" $architecture >nul && set")) {
            if ($line -match '^([^=]+)=(.*)$') {
                [Environment]::SetEnvironmentVariable($matches[1], $matches[2], 'Process')
            }
        }
    }
    if ($Runtime -eq 'linux-bionic-arm64') {
        if (!$env:ANDROID_NDK_ROOT) { $env:ANDROID_NDK_ROOT = Join-Path $env:LOCALAPPDATA 'Android\Sdk\ndk\30.0.16248370' }
        $env:PATH = (Join-Path $env:ANDROID_NDK_ROOT 'toolchains\llvm\prebuilt\windows-x86_64\bin') + ';' + $env:PATH
    }
    $publishOptions = @(
        if ($NoSymbols) { '-p:DebugType=none'; "-p:PathMap=$workspace=/_/MiniRP" }
        if ($ArtifactsPath) { '--artifacts-path'; $ArtifactsPath }
    )
    & $dotnet publish src/MiniRP.Core -r $Runtime -c Release -o $output -v minimal @publishOptions
    if ($LASTEXITCODE -ne 0) { throw 'NativeAOT build failed.' }
    if ($Runtime -eq 'linux-bionic-arm64') {
        $destination = Join-Path $workspace 'apps/android/app/src/main/jniLibs/arm64-v8a'
        New-Item -ItemType Directory -Force $destination | Out-Null
        Copy-Item -LiteralPath (Join-Path $output 'libminirpcore.so') -Destination $destination
        $nuget = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { Join-Path $env:USERPROFILE '.nuget/packages' }
        $sqlite = Join-Path $nuget 'sqlitepclraw.lib.e_sqlite3/3.53.3/runtimes/android-arm64/native/libe_sqlite3.so'
        Copy-Item -LiteralPath $sqlite -Destination $destination
    }
} finally {
    $env:PATH = $originalPath
    Pop-Location
}
