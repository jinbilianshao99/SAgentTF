<#
    深度验证：人设随机抽取 + 随机发送间隔
    用法： powershell -NoProfile -ExecutionPolicy Bypass -File .\tests\deep\run.ps1
    做法： 用 Roslyn csc 把 Harness.cs 编译成独立 exe，反射加载 dist\EAgentX-tf.exe，
           直接调用真实的 LoadPersonas / PickPersonaForSession / NextIntervalMs，
           统计分布并做卡方、自相关检验，结果写到 tests\deep\report.txt。
#>
$ErrorActionPreference = "Stop"
$deep = $PSScriptRoot
$root = Split-Path -Parent (Split-Path -Parent $deep)
$app = Join-Path $root "dist\EAgentX-tf.exe"

if (-not (Test-Path $app)) { throw "找不到 $app，先跑 .\build.ps1" }

$csc = Join-Path $root "tools\.compiler\csc.exe"
if (-not (Test-Path $csc)) {
    $pf86 = [Environment]::GetEnvironmentVariable("ProgramFiles(x86)")
    $vswhere = Join-Path $pf86 "Microsoft Visual Studio\Installer\vswhere.exe"
    if (Test-Path $vswhere) {
        $msbuild = & $vswhere -latest -products * -requires Microsoft.Component.MSBuild -property installationPath
        if ($msbuild) {
            $candidate = Join-Path $msbuild "MSBuild\Current\Bin\Roslyn\csc.exe"
            if (Test-Path $candidate) { $csc = $candidate }
        }
    }
}
if (-not (Test-Path $csc)) {
    $csc = Join-Path $env:WINDIR "Microsoft.NET\Framework64\v4.0.30319\csc.exe"
}
if (-not (Test-Path $csc)) { throw "找不到 C# 编译器" }

Write-Host "==> 编译器: $csc"
& $csc -nologo -codepage:65001 -optimize+ -out:"$deep\Harness.exe" "$deep\Harness.cs"
if ($LASTEXITCODE -ne 0) { throw "Harness 编译失败" }

Write-Host "==> 运行深度验证"
& "$deep\Harness.exe" $app "$deep\report.txt"
$code = $LASTEXITCODE

Write-Host ""
Get-Content "$deep\report.txt" -Encoding UTF8 | Select-String -Pattern "FAIL|通过 "
Write-Host "完整报告: $deep\report.txt"
exit $code
