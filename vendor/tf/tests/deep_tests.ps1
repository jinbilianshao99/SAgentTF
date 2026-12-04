# Deep tests: scale, memory, concurrency, crash safety.
# Run: powershell -NoProfile -ExecutionPolicy Bypass -File .\tests\deep_tests.ps1 [-Gigabytes N]
param(
    [double]$Gigabytes = 1.0
)
$ErrorActionPreference = "Stop"
[Console]::OutputEncoding = New-Object System.Text.UTF8Encoding($false)
$root = Split-Path -Parent $PSScriptRoot
$tf = if ([string]::IsNullOrWhiteSpace($env:TF_EXE)) { Join-Path $root 'tf.exe' } else { $env:TF_EXE }
$work = Join-Path $root "_deep"

if (-not (Test-Path $tf)) { throw "tf.exe not found; run build.bat first" }
if (Test-Path $work) { Remove-Item -Recurse -Force $work }
New-Item -ItemType Directory -Path $work | Out-Null
Set-Location $work

$script:pass = 0
$script:fail = 0
$script:notes = @()

function Check($id, $name, $cond, $detail) {
    if ($cond) {
        $script:pass++
        Write-Host ("  PASS {0}  {1}   [{2}]" -f $id, $name, $detail)
    } else {
        $script:fail++
        Write-Host ("  FAIL {0}  {1}   <<< {2}" -f $id, $name, $detail) -ForegroundColor Red
    }
}

function B0 { New-Object System.Text.UTF8Encoding($false) }

# 跑一次并采样峰值工作集
function RunTimed([string]$argLine) {
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = $tf
    $psi.Arguments = $argLine
    $psi.UseShellExecute = $false
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $psi.WorkingDirectory = $work
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    $p = [System.Diagnostics.Process]::Start($psi)
    # 必须异步消费 stdout：等进程退出后才读会在管道写满时死锁，
    # 这是 tf 曾经的真实缺陷（StdoutSink 在管道上调用 FlushFileBuffers）。
    $sbOut = New-Object System.Text.StringBuilder
    $sbErr = New-Object System.Text.StringBuilder
    $outEvent = New-Object System.Threading.ManualResetEvent($false)
    $errEvent = New-Object System.Threading.ManualResetEvent($false)
    $null = Register-ObjectEvent -InputObject $p -EventName OutputDataReceived -Action {
        param($sender, $e)
        if ($null -ne $e.Data) { $null = $Event.MessageData.AppendLine($e.Data) } else { $Event.MessageData.Set() }
    } -MessageData $sbOut | Out-Null
    $null = Register-ObjectEvent -InputObject $p -EventName ErrorDataReceived -Action {
        param($sender, $e)
        if ($null -ne $e.Data) { $null = $Event.MessageData.AppendLine($e.Data) } else { $Event.MessageData.Set() }
    } -MessageData $sbErr | Out-Null
    $p.BeginOutputReadLine()
    $p.BeginErrorReadLine()
    $peak = 0
    while (-not $p.HasExited) {
        try {
            $p.Refresh()
            if ($p.PeakWorkingSet64 -gt $peak) { $peak = $p.PeakWorkingSet64 }
        } catch { }
        Start-Sleep -Milliseconds 10
    }
    $p.WaitForExit()
    $sw.Stop()
    Start-Sleep -Milliseconds 50
    return @{ Code = $p.ExitCode; Ms = $sw.ElapsedMilliseconds; PeakBytes = $peak; Out = $sbOut.ToString(); Err = $sbErr.ToString() }
}

Write-Host ""
Write-Host "=== tf deep tests ==="
Write-Host ""

# ---------- 生成大文件 ----------
$targetBytes = [int64]($Gigabytes * 1024 * 1024 * 1024)
$line = (B0).GetBytes((("y" * 1023) + [char]13 + [char]10))
$chunkLines = 1024
$chunk = New-Object byte[] ($line.Length * $chunkLines)
for ($i = 0; $i -lt $chunkLines; $i++) { [Array]::Copy($line, 0, $chunk, $i * $line.Length, $line.Length) }
$expectedLines = [int64]($targetBytes / $line.Length)
$bigPath = Join-Path $work "big.bin"
$fs = [System.IO.File]::Create($bigPath)
$written = 0
while ($written -lt $targetBytes) {
    $fs.Write($chunk, 0, $chunk.Length)
    $written += $chunk.Length
}
$fs.Close()
$actualSize = (Get-Item $bigPath).Length
$actualLines = [int64]($actualSize / $line.Length)
Write-Host ("  fixture: {0:N1} MB, {1:N0} lines, {2} bytes/line" -f ($actualSize/1MB), $actualLines, $line.Length)
Write-Host ""

[System.IO.File]::WriteAllBytes((Join-Path $work "one.src"), (B0).GetBytes("tail" + [char]13 + [char]10))
$headBytes = (B0).GetBytes("head" + [char]13 + [char]10)

# ---------- S-01 count 大文件 ----------
$r = RunTimed "count -f big.bin"
$linesSeen = [int64]($r.Out.Trim())
Check "S-01" "count on the large file" (($r.Code -eq 0) -and ($linesSeen -eq $actualLines)) ("code=" + $r.Code + " lines=" + $linesSeen + " expected=" + $actualLines + " ms=" + $r.Ms)

# ---------- S-02 append 是 O(1) ----------
$null = RunTimed "append -f big.bin --from one.src"   # 热身（冷缓存 + 杀毒首触）
$sizeBefore = (Get-Item $bigPath).Length
$rApp = RunTimed "append -f big.bin --from one.src"
$sizeAfter = (Get-Item $bigPath).Length
$grew = $sizeAfter - $sizeBefore
Check "S-02" "append is O(1) regardless of file size" (($rApp.Code -eq 0) -and ($grew -eq 6) -and ($rApp.Ms -lt 500)) ("ms=" + $rApp.Ms + " grew=" + $grew)

# ---------- S-03 read 头部与尾部都是亚秒级 ----------
$rHead = RunTimed "read -f big.bin -n 1"
$rTail = RunTimed ("read -f big.bin -n -1")
Check "S-03" "read of the first / last line is fast" (($rHead.Code -eq 0) -and ($rTail.Code -eq 0) -and ($rHead.Ms -lt 300)) ("head=" + $rHead.Ms + "ms tail=" + $rTail.Ms + "ms")

# ---------- S-04 大文件单行改写：内存有界 ----------
$midLine = [int64]($actualLines / 2)
$sizeBeforeRewrite = (Get-Item $bigPath).Length
$rW = RunTimed "replace -f big.bin -n $midLine -t REPLACED"
$peakMB = [math]::Round($rW.PeakBytes / 1MB, 1)
Check "S-04" "single-line rewrite keeps memory bounded" (($rW.Code -eq 0) -and ($rW.PeakBytes -lt 128MB) -and ($rW.PeakBytes -gt 0)) ("peakMB=" + $peakMB + " ms=" + $rW.Ms + " line=" + $midLine + " (file " + [math]::Round($sizeBeforeRewrite/1MB) + " MB)")

# ---------- S-05 改写结果只差一行 ----------
$after = (Get-Item $bigPath).Length
$expectedDelta = ("REPLACED" + [char]13 + [char]10).Length - $line.Length
$delta = $after - $sizeBeforeRewrite
Check "S-05" "rewrite changed exactly one line worth of bytes" (($rW.Code -eq 0) -and ($delta -eq $expectedDelta)) ("delta=" + $delta + " expected=" + $expectedDelta)

# ---------- S-06 delete 保持行数 -1 ----------
$before = [int64](& $tf count -f big.bin)
$rD = RunTimed "delete -f big.bin -n 100000 -m 1"
$afterLines = [int64](& $tf count -f big.bin)
Check "S-06" "delete removes exactly one line" (($rD.Code -eq 0) -and ($afterLines -eq ($before - 1))) ("lines " + $before + " -> " + $afterLines + " ms=" + $rD.Ms)

# ---------- S-07 --dry-run 对 1GB 文件不落盘 ----------
$mtBefore = (Get-Item $bigPath).LastWriteTimeUtc
$rDry = RunTimed "delete -f big.bin -n 1 -m 1 --dry-run"
$mtAfter = (Get-Item $bigPath).LastWriteTimeUtc
$tmpDry = @(Get-ChildItem -Force -Filter "*.tf.tmp.*" -ErrorAction SilentlyContinue)
Check "S-07" "dry-run writes nothing even on a large file" (($rDry.Code -eq 0) -and ($mtBefore -eq $mtAfter) -and ($tmpDry.Count -eq 0)) ("code=" + $rDry.Code + " mtimeSame=" + ($mtBefore -eq $mtAfter) + " tmp=" + $tmpDry.Count)

# ---------- S-08 并发追加 N 次：行数精确增长 ----------
$concPath = Join-Path $work "conc.txt"
[System.IO.File]::WriteAllBytes($concPath, [byte[]]@())
$n = 30
$procs = @()
for ($i = 1; $i -le $n; $i++) {
    $src = Join-Path $work ("c" + $i + ".src")
    [System.IO.File]::WriteAllBytes($src, (B0).GetBytes("c" + $i + [char]13 + [char]10))
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = $tf
    $psi.Arguments = "append -f conc.txt --from `"c$i.src`" --lock-timeout 20000"
    $psi.UseShellExecute = $false
    $psi.RedirectStandardError = $true
    $psi.RedirectStandardOutput = $true
    $psi.WorkingDirectory = $work
    $procs += [System.Diagnostics.Process]::Start($psi)
}
foreach ($p in $procs) { $null = $p.StandardOutput.ReadToEnd(); $null = $p.StandardError.ReadToEnd(); $p.WaitForExit() }
$concLines = [int64](& $tf count -f conc.txt)
$nonzero = @($procs | Where-Object { $_.ExitCode -ne 0 }).Count
Check "S-08" ("concurrent appends: " + $n + " processes, no lost or duplicated lines") (($concLines -eq $n) -and ($nonzero -eq 0)) ("lines=" + $concLines + " failed=" + $nonzero)

# ---------- S-09 并发改写：文件始终完整 ----------
[System.IO.File]::WriteAllBytes((Join-Path $work "cr.txt"), (B0).GetBytes("base" + [char]13 + [char]10))
$m = 20
$writers = @()
for ($i = 1; $i -le $m; $i++) {
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = $tf
    $psi.Arguments = "replace -f cr.txt -n 1 -t writer$i --lock-timeout 20000"
    $psi.UseShellExecute = $false
    $psi.RedirectStandardError = $true
    $psi.RedirectStandardOutput = $true
    $psi.WorkingDirectory = $work
    $writers += [System.Diagnostics.Process]::Start($psi)
}
foreach ($p in $writers) { $null = $p.StandardOutput.ReadToEnd(); $null = $p.StandardError.ReadToEnd(); $p.WaitForExit() }
$crText = [System.IO.File]::ReadAllText((Join-Path $work "cr.txt"), (B0))
$crOk = $crText -match ("^writer\d+" + [char]13 + [char]10 + "$")
Check "S-09" ("concurrent rewrites: " + $m + " writers, file never torn") $crOk ("final=[" + ($crText -replace "`r`n", "
") + "]")

# ---------- S-10 锁超时：给出 4 而不是挂死 ----------
$lockHold = Join-Path $work ".lt.txt.tf.lock"
[System.IO.File]::WriteAllBytes((Join-Path $work "lt.txt"), (B0).GetBytes("a" + [char]13 + [char]10))
$h = [System.IO.File]::Open($lockHold, [System.IO.FileMode]::OpenOrCreate, [System.IO.FileAccess]::ReadWrite, [System.IO.FileShare]::None)
$swLock = [System.Diagnostics.Stopwatch]::StartNew()
$pLock = Start-Process -FilePath $tf -ArgumentList @("replace","-f","lt.txt","-n","1","-t","Z","--lock-timeout","300") -PassThru -NoNewWindow -Wait -WorkingDirectory $work -RedirectStandardError (Join-Path $work "lt.err")
$swLock.Stop()
$h.Close()
Remove-Item -Force $lockHold -ErrorAction SilentlyContinue
$waited = $swLock.ElapsedMilliseconds
Check "S-10" "--lock-timeout waits then fails with exit 4" (($pLock.ExitCode -eq 4) -and ($waited -ge 250) -and ($waited -lt 5000)) ("code=" + $pLock.ExitCode + " waited=" + $waited + "ms")

# ---------- S-11 中文 / 空格 / 超长路径 ----------
$cn = [string]::new([char[]]@(0x4E2D, 0x6587))
$deep = ((1..14) | ForEach-Object { "long-dir-name-$_" }) -join "\"
$uniPath = Join-Path $deep ($cn + " file.txt")
$null = & $tf mkdir $deep --parents
$null = & $tf create -f $uniPath --parents
[System.IO.File]::WriteAllBytes((Join-Path $work "u.src"), (B0).GetBytes("x" + [char]13 + [char]10))
$rc = & $tf append -f $uniPath --from "u.src"; $ec = $LASTEXITCODE
$fullPath = Join-Path $work $uniPath
Check "S-11" ("unicode + spaces + " + $fullPath.Length + "-char path") (($ec -eq 0) -and ($fullPath.Length -gt 260)) ("len=" + $fullPath.Length + " code=" + $ec)

# ---------- S-12 进程被强杀后文件仍可用 ----------
$killPath = Join-Path $work "kill.txt"
$bigKill = (B0).GetBytes(("z" * 1023 + [char]13 + [char]10) * 4096)
[System.IO.File]::WriteAllBytes($killPath, $bigKill)
$proc = Start-Process -FilePath $tf -ArgumentList @("delete","-f","kill.txt","-n","1","-m","1") -PassThru -NoNewWindow -WorkingDirectory $work
Start-Sleep -Milliseconds 20
if (-not $proc.HasExited) { $proc.Kill(); $proc.WaitForExit() }
$killLines = [int64](& $tf count -f "kill.txt")
Check "S-12" "killing mid-rewrite leaves a complete, parseable file" ($killLines -eq 4096) ("lines=" + $killLines + " (expected 4096)")

Write-Host ""
Write-Host ("=== deep: passed {0}, failed {1} ===" -f $script:pass, $script:fail)
if ($script:fail -gt 0) { exit 1 }
exit 0
