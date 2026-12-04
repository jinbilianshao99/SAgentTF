[CmdletBinding()]
param(
    [string]$CxxCompiler,
    [switch]$Clean
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$tfRoot = Join-Path $root 'vendor\tf'
$asset = Join-Path $root 'assets\tf.exe'
$versionFile = Join-Path $root 'assets\tf.version'
$version = '1.5.1'

function Step([string]$Message) { Write-Host ('=> ' + $Message) -ForegroundColor Cyan }
function Fail([string]$Message) { throw ('tf build: ' + $Message) }

if (-not (Test-Path (Join-Path $tfRoot 'CMakeLists.txt'))) { Fail '缺少 vendor\tf 源码。' }
$cmake = Get-Command cmake -ErrorAction SilentlyContinue
$ninja = Get-Command ninja -ErrorAction SilentlyContinue
if (-not $cmake) { Fail '需要 CMake >= 3.21，并加入 PATH。' }
if (-not $ninja) { Fail '需要 Ninja，并加入 PATH。推荐使用 CMake + Ninja；不要求安装 Visual Studio IDE。' }
$cmakeVersionLine = (& $cmake.Source --version 2>&1 | Select-Object -First 1)
if ($cmakeVersionLine -notmatch 'cmake version ([0-9]+\.[0-9]+(?:\.[0-9]+)?)') { Fail ('无法解析 CMake 版本：' + $cmakeVersionLine) }
if ([version]$Matches[1] -lt [version]'3.21.0') { Fail ('需要 CMake 3.21+，当前为 ' + $Matches[1]) }

function Get-TfSourceFingerprint {
    $files = Get-ChildItem -LiteralPath $tfRoot -Recurse -File | Where-Object {
        $relative = $_.FullName.Substring($tfRoot.Length).TrimStart('\').Replace('/', '\')
        (($relative -ieq 'CMakeLists.txt') -or ($relative -match '^(src|cmake)\\')) -and
        $relative -notmatch '(^|\\)(out|build|bin|obj|\.git)(\\|$)' -and
        $_.Extension -notin @('.exe', '.obj', '.pdb', '.dll', '.lib', '.a')
    } | Sort-Object { $_.FullName.Substring($tfRoot.Length).ToLowerInvariant() }
    $manifest = New-Object System.Collections.Generic.List[string]
    foreach ($file in $files) {
        $relative = $file.FullName.Substring($tfRoot.Length).Replace('\', '/')
        $fileHash = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
        $manifest.Add($relative + ' ' + $fileHash)
    }
    $sha = [Security.Cryptography.SHA256]::Create()
    try { return ([BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes(($manifest -join "`n")))).Replace('-', '').ToLowerInvariant()) }
    finally { $sha.Dispose() }
}

$sourceFingerprint = Get-TfSourceFingerprint
$existingVersion = ''
$existingHash = ''
$manifestHash = ''
$existingSource = ''
if (Test-Path $asset) {
    try {
        $existingVersion = (& $asset --version 2>&1 | Out-String).Trim()
        if ($LASTEXITCODE -ne 0) { $existingVersion = '' }
        $existingHash = (Get-FileHash -LiteralPath $asset -Algorithm SHA256).Hash.ToLowerInvariant()
        if (Test-Path $versionFile) {
            foreach ($line in Get-Content -LiteralPath $versionFile) {
                if ($line -match '^binary_sha256=([0-9a-fA-F]{64})$') { $manifestHash = $Matches[1].ToLowerInvariant() }
                if ($line -match '^source_sha256=([0-9a-fA-F]{64})$') { $existingSource = $Matches[1].ToLowerInvariant() }
            }
        }
    } catch { $existingVersion = '' }
}
if (-not $Clean -and $existingVersion -eq ('tf ' + $version) -and $existingHash -eq $manifestHash -and $existingSource -eq $sourceFingerprint) {
    Write-Host ('tf.exe 已是 ' + $existingVersion + '，二进制哈希与源码指纹一致；跳过构建。') -ForegroundColor Green
    return
}

$compiler = $CxxCompiler
if ([string]::IsNullOrWhiteSpace($compiler)) {
    if (Get-Command cl.exe -ErrorAction SilentlyContinue) { $compiler = 'cl' }
    elseif (Get-Command g++.exe -ErrorAction SilentlyContinue) { $compiler = 'g++' }
    else { Fail '未找到 C++17 编译器。可在 Developer PowerShell 中使用 cl.exe，或安装 MinGW-w64 的 g++.exe。' }
}
$compilerName = [IO.Path]::GetFileName($compiler).ToLowerInvariant()
$kind = if ($compilerName -match '^cl(\.exe)?$') { 'msvc' } elseif ($compilerName -match '^g\+\+(\.exe)?$') { 'mingw' } else { 'custom' }
$buildDir = Join-Path $root ('out\tf-' + $kind + '-release')
if ($Clean -and (Test-Path $buildDir)) { Remove-Item $buildDir -Recurse -Force }

Step ('构建 tf ' + $version + '（' + $kind + ' / CMake + Ninja）')
$configArgs = @('-S', $tfRoot, '-B', $buildDir, '-G', 'Ninja', '-DCMAKE_BUILD_TYPE=Release', '-DBUILD_TESTING=OFF', '-DTF_ENABLE_TESTING=OFF')
if ($kind -ne 'msvc') { $configArgs += ('-DCMAKE_CXX_COMPILER=' + $compiler) }
& $cmake.Source @configArgs
if ($LASTEXITCODE -ne 0) { Fail ('CMake 配置失败，退出码 ' + $LASTEXITCODE) }
& $cmake.Source --build $buildDir --target tf --parallel
if ($LASTEXITCODE -ne 0) { Fail ('tf 编译失败，退出码 ' + $LASTEXITCODE) }

$builtExe = Join-Path $buildDir 'tf.exe'
if (-not (Test-Path $builtExe)) { Fail ('构建成功但未找到产物：' + $builtExe) }
$builtVersion = (& $builtExe --version 2>&1 | Out-String).Trim()
if ($LASTEXITCODE -ne 0 -or $builtVersion -ne ('tf ' + $version)) { Fail ('新产物版本校验失败，期望 tf ' + $version + '，实际：' + $builtVersion) }

$assetDir = Split-Path -Parent $asset
if (-not (Test-Path $assetDir)) { New-Item -ItemType Directory -Path $assetDir -Force | Out-Null }
$temp = $asset + '.' + [Guid]::NewGuid().ToString('N') + '.new'
try {
    Copy-Item -LiteralPath $builtExe -Destination $temp
    $tempVersion = (& $temp --version 2>&1 | Out-String).Trim()
    if ($LASTEXITCODE -ne 0 -or $tempVersion -ne ('tf ' + $version)) { Fail '待嵌入 tf.exe 的版本复验失败。' }
    if (Test-Path $asset) { [IO.File]::Replace($temp, $asset, $null) } else { [IO.File]::Move($temp, $asset) }
    $binaryHash = (Get-FileHash -LiteralPath $asset -Algorithm SHA256).Hash.ToLowerInvariant()
    [IO.File]::WriteAllText($versionFile, ("version=$version`r`nbinary_sha256=$binaryHash`r`nsource_sha256=$sourceFingerprint`r`n"), [Text.Encoding]::ASCII)
    Write-Host ('已生成并校验 assets\tf.exe：' + $builtVersion + ' / SHA256 ' + $binaryHash) -ForegroundColor Green
}
finally { if (Test-Path $temp) { Remove-Item -LiteralPath $temp -Force -ErrorAction SilentlyContinue } }
