param([string]$OutputName = 'out-probe',[string]$ArtifactRoot,[string]$InputRoot,[switch]$NoRootfs)
$ErrorActionPreference = 'Stop'
$here = $PSScriptRoot
$repository = (Resolve-Path (Join-Path $here '../../../..')).Path
if ($OutputName -notmatch '^[A-Za-z0-9._-]+$' -or $OutputName -in '.', '..') { throw 'Specify an unused single output directory name.' }
if (!$ArtifactRoot) { $ArtifactRoot = Join-Path $repository 'artifacts/proot-android-qa' }
$ArtifactRoot = [IO.Path]::GetFullPath($ArtifactRoot)
if (!$InputRoot) { $InputRoot = Join-Path $ArtifactRoot 'inputs' }
$InputRoot = (Resolve-Path -LiteralPath $InputRoot).Path
$OutputName = Join-Path $ArtifactRoot $OutputName
$sdk = if ($env:ANDROID_HOME) { $env:ANDROID_HOME } else { Join-Path $env:LOCALAPPDATA 'Android/Sdk' }
$build = Join-Path $sdk 'build-tools/36.0.0'
$ndkRoot = if ($env:ANDROID_NDK_ROOT) { $env:ANDROID_NDK_ROOT } else { Join-Path $sdk 'ndk/30.0.16248370' }
$ndk = Join-Path $ndkRoot 'toolchains/llvm/prebuilt/windows-x86_64/bin'
$jdk = if ($env:JAVA_HOME) { $env:JAVA_HOME } else { (Resolve-Path (Join-Path $repository '.tools/jdk25-official/jdk-25.0.5.1+2')).Path }
$androidJar = Join-Path $sdk 'platforms/android-36/android.jar'
$env:JAVA_HOME = $jdk
$env:PATH = "$jdk/bin;$env:PATH"
$version = (& "$jdk/bin/java.exe" -version 2>&1 | Out-String)
if ($version -notmatch 'version "25(?:\.|\")') { throw 'The Android probe requires JDK 25.' }
Push-Location $here
try {
    if (Test-Path -LiteralPath $OutputName) { throw 'Output exists.' }
    New-Item -ItemType Directory -Force "$OutputName/classes","$OutputName/dex","$OutputName/lib/arm64-v8a" | Out-Null
    function Check { if ($LASTEXITCODE) { throw 'Probe build failed.' } }
    & "$ndk/aarch64-linux-android29-clang.cmd" -O2 -Wall -Wextra -Werror -shared -fPIC '-Wl,-z,max-page-size=16384' -o "$OutputName/lib/arm64-v8a/libisolationprobe.so" isolation_probe.c
    Check
    & "$ndk/aarch64-linux-android29-clang.cmd" -O2 -fPIE -pie '-Wl,-z,max-page-size=16384' -o "$OutputName/lib/arm64-v8a/libprobeexec.so" exec_probe.c
    Check
    & "$ndk/aarch64-linux-android29-clang.cmd" -O2 -fPIE -pie '-Wl,-z,max-page-size=16384' -o "$OutputName/lib/arm64-v8a/libproot_group.so" group_exec.c
    Check
    & "$ndk/aarch64-linux-android29-clang.cmd" -O2 -fPIE -pie '-Wl,-z,max-page-size=16384' -o "$OutputName/lib/arm64-v8a/libreset_child.so" reset_child.c
    Check
    & "$jdk/bin/javac.exe" --release 17 -classpath $androidJar -d "$OutputName/classes" Capabilities.java ProbeService.java ProbeActivity.java ProotRun.java CancelActivity.java ResetProbeActivity.java
    Check
    & "$jdk/bin/jar.exe" cf "$OutputName/classes.jar" -C "$OutputName/classes" .
    Check
    & "$build/d8.bat" --lib $androidJar --min-api 29 --output "$OutputName/dex" "$OutputName/classes.jar"
    Check
    & "$build/aapt2.exe" link -o "$OutputName/unsigned.apk" -I $androidJar --manifest AndroidManifest.xml
    Check
    @'
from pathlib import Path
import sys
import zipfile
root=Path(sys.argv[1])
inputs=Path(sys.argv[3])
with zipfile.ZipFile(root/'unsigned.apk','a',compression=zipfile.ZIP_STORED) as z:
    z.write(root/'dex/classes.dex','classes.dex')
    for p in (root/'lib/arm64-v8a').glob('*.so'):
        z.write(p,p.relative_to(root).as_posix())
    for p in (inputs/'lib/arm64-v8a').glob('*.so'):
        z.write(p,p.relative_to(inputs).as_posix())
    if sys.argv[2]=='False':
        z.write(inputs/'assets/rootfs-flat.tar.gz','assets/rootfs.tar.gz')
'@ | python - $OutputName $NoRootfs.IsPresent.ToString() $InputRoot
    Check
    & "$build/zipalign.exe" -f -P 16 4 "$OutputName/unsigned.apk" "$OutputName/aligned.apk"
    Check
    & "$build/apksigner.bat" sign --ks "$env:USERPROFILE/.android/debug.keystore" --ks-key-alias androiddebugkey --ks-pass pass:android --key-pass pass:android --out "$OutputName/probe.apk" "$OutputName/aligned.apk"
    Check
    & "$build/apksigner.bat" verify --verbose "$OutputName/probe.apk"
    Check
    & "$build/aapt2.exe" dump badging "$OutputName/probe.apk" | Select-String '^package:|^sdkVersion|^targetSdkVersion|^uses-permission'
    Check
    Get-FileHash "$OutputName/probe.apk" | Select-Object -ExpandProperty Hash
} finally { Pop-Location }
