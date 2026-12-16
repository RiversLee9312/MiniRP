param(
    [Parameter(Mandatory)][string]$Qemu,
    [Parameter(Mandatory)][string]$Destination,
    [string]$DependencyDirectory
)
$ErrorActionPreference = 'Stop'
$source = (Resolve-Path -LiteralPath $Qemu).Path
$search = @($source)
if ($DependencyDirectory) { $search += (Resolve-Path -LiteralPath $DependencyDirectory).Path }
$destinationPath = [IO.Path]::GetFullPath($Destination)
$vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
$dumpbin = & $vswhere -latest -products '*' -find 'VC\Tools\MSVC\**\bin\Hostx64\x64\dumpbin.exe' | Select-Object -First 1
if (!$dumpbin) { throw 'Install the Visual Studio C++ desktop build tools.' }
$queue = [Collections.Generic.Queue[string]]::new()
$seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
$queue.Enqueue((Join-Path $source 'qemu-system-x86_64.exe'))
New-Item -ItemType Directory -Force $destinationPath | Out-Null
while ($queue.Count) {
    $path = $queue.Dequeue()
    $name = Split-Path -Leaf $path
    if (!$seen.Add($name)) { continue }
    if (!(Test-Path -LiteralPath $path -PathType Leaf)) { throw "Missing QEMU binary $name." }
    Copy-Item -LiteralPath $path -Destination $destinationPath
    $result = & $dumpbin /dependents $path
    if ($LASTEXITCODE -ne 0) { throw "Could not inspect $name." }
    foreach ($line in $result) {
        if ($line -notmatch '^\s+([\w.+-]+\.dll)\s*$') { continue }
        $library = $Matches[1]
        $resolved = $false
        foreach ($directory in $search) {
            $dependency = Join-Path $directory $library
            if (Test-Path -LiteralPath $dependency -PathType Leaf) {
                $resolved = $true
                $queue.Enqueue($dependency)
                break
            }
        }
        if (!$resolved -and $library -notmatch '^(api|ext)-ms-' -and
            !(Test-Path -LiteralPath (Join-Path ([Environment]::SystemDirectory) $library) -PathType Leaf)) {
            throw "Missing QEMU dependency $library required by $name. Check -DependencyDirectory."
        }
    }
}
$firmware = Join-Path $destinationPath 'firmware'
New-Item -ItemType Directory -Force $firmware | Out-Null
foreach ($name in @('bios-256k.bin', 'linuxboot_dma.bin', 'kvmvapic.bin')) {
    $file = Get-ChildItem -LiteralPath (Join-Path $source 'share') -Recurse -Filter $name -File | Select-Object -First 1
    if (!$file) { throw "Missing QEMU firmware $name." }
    Copy-Item -LiteralPath $file.FullName -Destination $firmware
}
foreach ($name in @('COPYING', 'COPYING.LIB')) {
    Copy-Item -LiteralPath (Join-Path $source $name) -Destination $destinationPath
}
