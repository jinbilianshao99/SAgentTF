# tf regression suite
# Run: powershell -ExecutionPolicy Bypass -File .\tests\run_tests.ps1
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$tf = if ([string]::IsNullOrWhiteSpace($env:TF_EXE)) { Join-Path $root 'tf.exe' } else { $env:TF_EXE }
$work = Join-Path $root '_t'

if (-not (Test-Path $tf)) { throw "tf.exe not found at $tf; run build.bat first" }
if (Test-Path $work) { Remove-Item -Recurse -Force $work }
New-Item -ItemType Directory -Path $work | Out-Null
Set-Location $work

# Node-agnostic Chinese helper: build from code points so this script
# does not depend on how the .ps1 itself was decoded.
$CN = [string]::new([char[]]@(0x4E2D, 0x6587))            # zhong-wen
$CNWM = [string]::new([char[]]@(0x4E2D, 0x6587, 0x20, 0x76EE, 0x5F55))  # zhong-wen + " dir"
$CNFILE = [string]::new([char[]]@(0x6587, 0x4EF6, 0x20, 0x540D, 0x2E, 0x74, 0x78, 0x74))

$script:pass = 0
$script:fail = 0
$script:failures = @()

function Check($id, $name, $cond, $detail) {
    if ($cond) {
        $script:pass++
        Write-Host ("  PASS {0}  {1}" -f $id, $name)
    } else {
        $script:fail++
        $script:failures += "$id $name :: $detail"
        Write-Host ("  FAIL {0}  {1}  <<< {2}" -f $id, $name, $detail) -ForegroundColor Red
    }
}

function B([string]$p) { $b = [System.IO.File]::ReadAllBytes((Join-Path $work $p)); return ,$b }
function T([string]$p) { [System.IO.File]::ReadAllText((Join-Path $work $p), [System.Text.Encoding]::UTF8) }
function W([string]$p, [byte[]]$bytes) { [System.IO.File]::WriteAllBytes((Join-Path $work $p), $bytes) }
function WText([string]$p, [string]$s) {
    [System.IO.File]::WriteAllText((Join-Path $work $p), $s, (New-Object System.Text.UTF8Encoding($false)))
}
function B0 { New-Object System.Text.UTF8Encoding($false) }
function Run([string[]]$a) {
    $prev = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        $out = & $tf @a 2>&1
        $code = $LASTEXITCODE
    } finally {
        $ErrorActionPreference = $prev
    }
    return @{ Code = $code; Out = (@($out | ForEach-Object { "$_" }) -join "`n") }
}
function Quote([string]$s) {
    if ($s -eq '') { return '""' }
    if ($s -match '[\s"]') { return '"' + ($s -replace '"', '\"') + '"' }
    return $s
}
function MakePsi([string[]]$a) {
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = $tf
    $psi.Arguments = (($a | ForEach-Object { Quote $_ }) -join ' ')
    $psi.RedirectStandardInput = $true
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $psi.UseShellExecute = $false
    $psi.WorkingDirectory = $work
    return $psi
}
# .NET Framework 的 StandardInput 用 ANSI 编码，因此非 ASCII 内容一律走 --from 文件，
# 这里只处理 ASCII 载荷。
function WriteStdin($pr, [string]$payload) {
    $pr.StandardInput.Write($payload)
    $pr.StandardInput.Close()
}
function RunStdin([string]$payload, [string[]]$a) {
    $pr = [System.Diagnostics.Process]::Start((MakePsi $a))
    WriteStdin $pr $payload
    $o = $pr.StandardOutput.ReadToEnd()
    $e = $pr.StandardError.ReadToEnd()
    $pr.WaitForExit()
    return @{ Code = $pr.ExitCode; Out = ($o + $e) }
}
function BytesEq([byte[]]$x, [byte[]]$y) {
    if (($null -eq $x) -or ($null -eq $y)) { return (($null -eq $x) -and ($null -eq $y)) }
    if ($x.Length -ne $y.Length) { return $false }
    for ($i = 0; $i -lt $x.Length; $i++) { if ($x[$i] -ne $y[$i]) { return $false } }
    return $true
}
function Hex([byte[]]$x) {
    if ($null -eq $x) { return "<null>" }
    if ($x.Length -eq 0) { return "<empty>" }
    ($x | ForEach-Object { $_.ToString("x2") }) -join " "
}

Write-Host ""
Write-Host "=== tf regression suite ==="
Write-Host ""
# T-01 mkdir -p idempotent
$a = Run @('mkdir', 'a\b\c', '--parents')
$b = Run @('mkdir', 'a\b\c', '--parents')
Check 'T-01' 'mkdir -p multi-level idempotent' (($a.Code -eq 0) -and ($b.Code -eq 0) -and (Test-Path 'a\b\c')) "codes=$($a.Code)/$($b.Code)"

# T-02 create on an existing file is a no-op
WText "t02.txt" ("keep me`r`n")
$r = Run @('create', '-f', 't02.txt')
Check "T-02" "create existing file is a no-op" (($r.Code -eq 0) -and ((T "t02.txt") -eq ("keep me" + [char]13 + [char]10))) "code=$($r.Code)"

# T-03 append to an empty file
W 't03.txt' ([byte[]]@())
$r = RunStdin ('hello' + [char]13 + [char]10) @('append', '-f', 't03.txt')
$exp = (B0).GetBytes("hello" + [char]13 + [char]10)
Check 'T-03' 'append to empty file uses CRLF' (($r.Code -eq 0) -and (BytesEq (B 't03.txt') $exp)) "code=$($r.Code) bytes=$(Hex (B 't03.txt'))"

# T-04 append to a CRLF file keeps CRLF and old bytes
W 't04.txt' ((B0).GetBytes(('a' + [char]13 + [char]10 + 'b' + [char]13 + [char]10)))
$r = RunStdin ('c' + [char]10) @('append', '-f', 't04.txt')
$exp = (B0).GetBytes(("a" + [char]13 + [char]10 + "b" + [char]13 + [char]10 + "c" + [char]13 + [char]10))
Check 'T-04' 'append to CRLF file keeps CRLF' (($r.Code -eq 0) -and (BytesEq (B 't04.txt') $exp)) "code=$($r.Code) bytes=$(Hex (B 't04.txt'))"

# T-05 append to an LF file uses LF
W 't05.txt' ((B0).GetBytes(('a' + [char]10 + 'b' + [char]10)))
$r = RunStdin ('c' + [char]10) @('append', '-f', 't05.txt')
$exp = (B0).GetBytes(("a" + [char]10 + "b" + [char]10 + "c" + [char]10))
Check 'T-05' 'append to LF file uses LF' (($r.Code -eq 0) -and (BytesEq (B 't05.txt') $exp)) "code=$($r.Code) bytes=$(Hex (B 't05.txt'))"

# T-06 replace line 3, equal length
W 't06.txt' ((B0).GetBytes(('l1' + [char]13 + [char]10 + 'l2' + [char]13 + [char]10 + 'l3' + [char]13 + [char]10 + 'l4' + [char]13 + [char]10)))
$r = Run @('replace', '-f', 't06.txt', '-n', '3', '-t', 'XX')
$exp = (B0).GetBytes(("l1" + [char]13 + [char]10 + "l2" + [char]13 + [char]10 + "XX" + [char]13 + [char]10 + "l4" + [char]13 + [char]10))
Check 'T-06' 'replace line 3 equal-length' (($r.Code -eq 0) -and (BytesEq (B 't06.txt') $exp)) "code=$($r.Code) bytes=$(Hex (B 't06.txt'))"

# T-07 replace line 3, longer
W 't07.txt' ((B0).GetBytes(('l1' + [char]13 + [char]10 + 'l2' + [char]13 + [char]10 + 'l3' + [char]13 + [char]10 + 'l4' + [char]13 + [char]10)))
$r = Run @('replace', '-f', 't07.txt', '-n', '3', '-t', 'a-much-longer-replacement-line')
$exp = (B0).GetBytes(("l1" + [char]13 + [char]10 + "l2" + [char]13 + [char]10 + "a-much-longer-replacement-line" + [char]13 + [char]10 + "l4" + [char]13 + [char]10))
Check 'T-07' 'replace line 3 longer, neighbours intact' (($r.Code -eq 0) -and (BytesEq (B 't07.txt') $exp)) "code=$($r.Code) bytes=$(Hex (B 't07.txt'))"

# T-08 replace 1 line with 3
W 't08.txt' ((B0).GetBytes(('l1' + [char]13 + [char]10 + 'l2' + [char]13 + [char]10 + 'l3' + [char]13 + [char]10)))
$in = 'x' + [char]10 + 'y' + [char]10 + 'z' + [char]10
$r = RunStdin $in @('replace', '-f', 't08.txt', '-n', '2')
$exp = (B0).GetBytes(("l1" + [char]13 + [char]10 + "x" + [char]13 + [char]10 + "y" + [char]13 + [char]10 + "z" + [char]13 + [char]10 + "l3" + [char]13 + [char]10))
Check 'T-08' 'replace 1 line with 3 lines' (($r.Code -eq 0) -and (BytesEq (B 't08.txt') $exp)) "code=$($r.Code) bytes=$(Hex (B 't08.txt'))"

# T-09 replace with 0 lines == delete
W 't09.txt' ((B0).GetBytes(('l1' + [char]13 + [char]10 + 'l2' + [char]13 + [char]10 + 'l3' + [char]13 + [char]10)))
$r = RunStdin '' @('replace', '-f', 't09.txt', '-n', '2')
$exp = (B0).GetBytes(("l1" + [char]13 + [char]10 + "l3" + [char]13 + [char]10))
Check 'T-09' 'replace with 0 lines deletes the line' (($r.Code -eq 0) -and (BytesEq (B 't09.txt') $exp)) "code=$($r.Code) bytes=$(Hex (B 't09.txt'))"

# T-10 delete first two lines
W 't10.txt' ((B0).GetBytes(('1' + [char]10 + '2' + [char]10 + '3' + [char]10 + '4' + [char]10)))
$r = Run @('delete', '-f', 't10.txt', '-n', '1', '-m', '2')
$exp = (B0).GetBytes(("3" + [char]10 + "4" + [char]10))
Check 'T-10' 'delete -n 1 -m 2' (($r.Code -eq 0) -and (BytesEq (B 't10.txt') $exp)) "code=$($r.Code) bytes=$(Hex (B 't10.txt'))"

# T-11 delete the last line
W 't11.txt' ((B0).GetBytes(('1' + [char]10 + '2' + [char]10 + '3' + [char]10)))
$r = Run @('delete', '-f', 't11.txt', '-n', '-1')
$exp = (B0).GetBytes(("1" + [char]10 + "2" + [char]10))
Check 'T-11' 'delete -n -1 removes the last line' (($r.Code -eq 0) -and (BytesEq (B 't11.txt') $exp)) "code=$($r.Code) bytes=$(Hex (B 't11.txt'))"

# T-12 insert before line 1
W 't12.txt' ((B0).GetBytes(('1' + [char]13 + [char]10 + '2' + [char]13 + [char]10)))
$r = Run @('insert', '-f', 't12.txt', '-n', '1', '-t', 'HEAD')
$exp = (B0).GetBytes(("HEAD" + [char]13 + [char]10 + "1" + [char]13 + [char]10 + "2" + [char]13 + [char]10))
Check 'T-12' 'insert -n 1 becomes new first line' (($r.Code -eq 0) -and (BytesEq (B 't12.txt') $exp)) "code=$($r.Code) bytes=$(Hex (B 't12.txt'))"

# T-13 insert at count+1 == append
W 't13.txt' ((B0).GetBytes(('1' + [char]13 + [char]10 + '2' + [char]13 + [char]10)))
$r = Run @('insert', '-f', 't13.txt', '-n', '3', '-t', 'THREE')
$exp = (B0).GetBytes(("1" + [char]13 + [char]10 + "2" + [char]13 + [char]10 + "THREE" + [char]13 + [char]10))
Check 'T-13' 'insert -n count+1 equals append' (($r.Code -eq 0) -and (BytesEq (B 't13.txt') $exp)) "code=$($r.Code) bytes=$(Hex (B 't13.txt'))"

# T-14 append when the last line has no EOL
W 't14.txt' ((B0).GetBytes(('a' + [char]13 + [char]10 + 'b')))
$r = RunStdin ('c' + [char]10) @('append', '-f', 't14.txt')
$exp = (B0).GetBytes(("a" + [char]13 + [char]10 + "b" + [char]13 + [char]10 + "c" + [char]13 + [char]10))
Check 'T-14' 'append does not glue onto a non-terminated last line' (($r.Code -eq 0) -and (BytesEq (B 't14.txt') $exp)) "code=$($r.Code) bytes=$(Hex (B 't14.txt'))"

# T-15 replace a non-terminated last line preserves the missing EOL
W 't15.txt' ((B0).GetBytes(('x' + [char]13 + [char]10 + 'y')))
$r = Run @('replace', '-f', 't15.txt', '-n', '2', '-t', 'Y')
$exp = (B0).GetBytes(("x" + [char]13 + [char]10 + "Y"))
Check 'T-15' 'replace non-terminated last line keeps it unterminated' (($r.Code -eq 0) -and (BytesEq (B 't15.txt') $exp)) "code=$($r.Code) bytes=$(Hex (B 't15.txt'))"

# T-16 UTF-8 BOM preserved exactly once
$bomB = [byte[]]@(0xEF, 0xBB, 0xBF)
W 't16.txt' ($bomB + (B0).GetBytes(('one' + [char]13 + [char]10 + 'two' + [char]13 + [char]10)))
$r = Run @('replace', '-f', 't16.txt', '-n', '2', '-t', 'TWO')
$exp = $bomB + (B0).GetBytes(("one" + [char]13 + [char]10 + "TWO" + [char]13 + [char]10))
Check 'T-16' 'BOM preserved exactly once' (($r.Code -eq 0) -and (BytesEq (B 't16.txt') $exp)) "code=$($r.Code) bytes=$(Hex (B 't16.txt'))"

# T-17 GBK round-trip (Chinese via code points, not literals)
$gbk = [System.Text.Encoding]::GetEncoding(936)
$cnLine = $CN + " line"
W 't17.txt' ($gbk.GetBytes($cnLine + [char]13 + [char]10 + 'second' + [char]13 + [char]10))
$r = Run @('replace', '-f', 't17.txt', '-n', '2', '-t', 'SECOND', '--encoding', 'gbk')
$exp = $gbk.GetBytes($cnLine + [char]13 + [char]10 + "SECOND" + [char]13 + [char]10)
Check 'T-17' 'GBK file edit preserves Chinese bytes, no BOM added' (($r.Code -eq 0) -and (BytesEq (B 't17.txt') $exp)) "code=$($r.Code) bytes=$(Hex (B 't17.txt'))"

# T-18 invalid UTF-8 -> exit 5 and the file is untouched
W "t18.txt" ([byte[]]@(0x6F, 0x6B, 0x0A, 0xFF, 0xFE, 0x20, 0x62, 0x61, 0x64, 0x0A))
$before = B 't18.txt'
$r = Run @('replace', '-f', 't18.txt', '-n', '1', '-t', 'X')
Check 'T-18' 'invalid UTF-8 exits 5, file untouched' (($r.Code -eq 5) -and (BytesEq (B 't18.txt') $before)) "code=$($r.Code) out=$($r.Out)"

# T-19 5 MB single line
$big = "x" * (5 * 1024 * 1024)
$null = Run @('create', '-f', 't19.txt')
$r = RunStdin ($big + [char]10) @('append', '-f', 't19.txt')
$sz = (Get-Item 't19.txt').Length
Check 'T-19' '5 MB single line appended' (($r.Code -eq 0) -and ($sz -eq (5 * 1024 * 1024 + 2))) "code=$($r.Code) size=$sz"

# T-20 concurrent rewrite: one wins, the file is never corrupted
WText 't20.txt' ('a' + [char]13 + [char]10 + 'b' + [char]13 + [char]10)
$t20Args = @('replace','-f','t20.txt','-n','1','-t','ZZZ','--lock-timeout','0')
$p1 = [System.Diagnostics.Process]::Start((MakePsi $t20Args))
$p2 = [System.Diagnostics.Process]::Start((MakePsi $t20Args))
WriteStdin $p1 ('p1' + [char]10)
WriteStdin $p2 ('p2' + [char]10)
$null = $p1.StandardOutput.ReadToEnd(); $null = $p2.StandardOutput.ReadToEnd()
$p1.WaitForExit(); $p2.WaitForExit()
$codes = @($p1.ExitCode, $p2.ExitCode)
$text20 = T 't20.txt'
$intact = ($text20 -eq ('ZZZ' + [char]13 + [char]10 + 'b' + [char]13 + [char]10))
Check 'T-20' 'concurrent rewrite: file remains intact, at most one failure' (-not ($codes -contains 1) -and ($codes -contains 0) -and $intact) "codes=$($codes -join ',') text=[$text20]"

# T-21 out of range
WText 't21.txt' ('a' + [char]13 + [char]10 + 'b' + [char]13 + [char]10)
$before = B 't21.txt'
$r = Run @('replace', '-f', 't21.txt', '-n', '9', '-t', 'X')
Check 'T-21' 'out-of-range exits 6, file untouched' (($r.Code -eq 6) -and (BytesEq (B 't21.txt') $before)) "code=$($r.Code)"

# T-22 append to a 100 MB file stays O(1)
$bigPath = Join-Path $work "t22.bin"
$fsBig = [System.IO.File]::Create($bigPath)
$lineBytes = (B0).GetBytes(("y" * 1023) + [char]13 + [char]10)
$chunk = New-Object byte[] ($lineBytes.Length * 1024)
for ($i = 0; $i -lt 1024; $i++) { [Array]::Copy($lineBytes, 0, $chunk, $i * $lineBytes.Length, $lineBytes.Length) }
for ($i = 0; $i -lt 100; $i++) { $fsBig.Write($chunk, 0, $chunk.Length) }
$fsBig.Close()
[System.IO.File]::WriteAllBytes((Join-Path $work 't22.payload'), (B0).GetBytes('tail' + [char]13 + [char]10))
# 比较程序自报的 elapsed_ms：宿主 wall time 被进程启动与杀毒扫描污染，
# 同一次测量口径下 append 与 delete 的比值才是 O(1) 与 O(n) 的真实差别。
# 冷缓存/杀毒首触可达 700+ ms，稳态 16 ms：先热身一次再测量。
$null = Run @('append', '-f', 't22.bin', '--from', 't22.payload')
$sizeBefore = (Get-Item 't22.bin').Length
$rA = Run @('append', '-f', 't22.bin', '--from', 't22.payload', '-v')
$sizeAfter = (Get-Item 't22.bin').Length
$rD = Run @('delete', '-f', 't22.bin', '-n', '50000', '-m', '1', '-v')

$appendMs = if ($rA.Out -match 'elapsed_ms=(\d+)') { [int64]$Matches[1] } else { -1 }
$deleteMs = if ($rD.Out -match 'elapsed_ms=(\d+)') { [int64]$Matches[1] } else { -1 }
$grew = ($sizeAfter - $sizeBefore)
$okT22 = ($rA.Code -eq 0) -and ($rD.Code -eq 0) -and ($grew -gt 0) -and ($appendMs -ge 0) -and ($deleteMs -gt 0) -and ($appendMs * 3 -lt $deleteMs)
Check 'T-22' 'append is O(1): far cheaper than a full rewrite' $okT22 ("append=" + $appendMs + "ms delete=" + $deleteMs + "ms grew=" + $grew)

# T-23 rewrite a 100 MB file with bounded memory (peak sampled while running)
$linesBefore23 = [int64](& $tf count -f 't22.bin')
$psi23 = New-Object System.Diagnostics.ProcessStartInfo
$psi23.FileName = $tf
$psi23.Arguments = 'delete -f t22.bin -n 1000 -m 1'
$psi23.UseShellExecute = $false
$psi23.RedirectStandardOutput = $true
$psi23.RedirectStandardError = $true
$psi23.WorkingDirectory = $work
$p23o = [System.Diagnostics.Process]::Start($psi23)
$peak = 0
while (-not $p23o.HasExited) {
    try {
        $p23o.Refresh()
        if ($p23o.PeakWorkingSet64 -gt $peak) { $peak = $p23o.PeakWorkingSet64 }
    } catch { }
    Start-Sleep -Milliseconds 5
}
$p23o.WaitForExit()
$code23 = $p23o.ExitCode
$lines23 = [int64](& $tf count -f 't22.bin')
$okT23 = ($code23 -eq 0) -and ($lines23 -eq ($linesBefore23 - 1)) -and ($peak -gt 0) -and ($peak -lt 100MB)
Check 'T-23' 'rewrite 100 MB with bounded memory' $okT23 ("code=" + $code23 + " lines=" + $linesBefore23 + "->" + $lines23 + " peakMB=" + [math]::Round($peak/1MB,1))

# T-24 dry-run writes nothing
WText 't24.txt' ('1' + [char]13 + [char]10 + '2' + [char]13 + [char]10)
$before = B 't24.txt'
$mtBefore = (Get-Item 't24.txt').LastWriteTimeUtc
$r = Run @('replace', '-f', 't24.txt', '-n', '1', '-t', 'ZZZ', '--dry-run')
$tmpFiles = @(Get-ChildItem -Force -Filter '*.tf.tmp.*' -ErrorAction SilentlyContinue)
$mtAfter = (Get-Item 't24.txt').LastWriteTimeUtc
Check 'T-24' 'dry-run leaves file, mtime and no tmp behind' (($r.Code -eq 0) -and (BytesEq (B 't24.txt') $before) -and ($mtBefore -eq $mtAfter) -and ($tmpFiles.Count -eq 0)) "code=$($r.Code) tmp=$($tmpFiles.Count)"

# T-25 unicode names, spaces and >260 char paths
$deep = ((1..12) | ForEach-Object { "dir-with-a-long-name-$_" }) -join "\"
$r1 = Run @('mkdir', $deep, '--parents')
$uniPath = Join-Path $deep (Join-Path $CNWM $CNFILE)
$r2 = Run @('create', '-f', $uniPath, '--parents')
W 'u.src' ((B0).GetBytes($CN + [char]10))
$r3 = Run @('append', '-f', $uniPath, '--from', 'u.src')
$fullPath = Join-Path $work $uniPath
$r4 = Run @('count', '-f', $uniPath)
$expT25 = $CN + [char]13 + [char]10
Check 'T-25' 'unicode names, spaces, >260 char path' (($r1.Code -eq 0) -and ($r2.Code -eq 0) -and ($r3.Code -eq 0) -and ($r4.Code -eq 0) -and ((T $uniPath) -eq $expT25) -and ($fullPath.Length -gt 260)) "codes=$($r1.Code)/$($r2.Code)/$($r3.Code)/$($r4.Code) len=$($fullPath.Length)"

# T-26 --backup keeps a pre-edit copy
WText 't26.txt' ('orig' + [char]13 + [char]10)
$r = Run @('replace', '-f', 't26.txt', '-n', '1', '-t', 'new', '--backup')
$bakOk = (Test-Path 't26.txt.bak') -and ((T 't26.txt.bak') -eq ('orig' + [char]13 + [char]10)) -and ((T 't26.txt') -eq ('new' + [char]13 + [char]10))
Check 'T-26' '--backup keeps the pre-edit copy' (($r.Code -eq 0) -and $bakOk) "code=$($r.Code) bak=$(Test-Path 't26.txt.bak')"

# T-27 read-only target -> non-zero exit
WText 't27.txt' ('x' + [char]13 + [char]10)
Set-ItemProperty -Path 't27.txt' -Name IsReadOnly -Value $true
$r = RunStdin ('y' + [char]10) @('append', '-f', 't27.txt')
Set-ItemProperty -Path 't27.txt' -Name IsReadOnly -Value $false
Check 'T-27' 'read-only target exits non-zero' (($r.Code -eq 1) -and ($r.Out -match 'error')) "code=$($r.Code) out=$($r.Out)"

# T-28 lock conflict
WText 't28.txt' ('a' + [char]13 + [char]10)
$lockPath = Join-Path $work ".t28.txt.tf.lock"
$hold = [System.IO.File]::Open($lockPath, [System.IO.FileMode]::OpenOrCreate, [System.IO.FileAccess]::ReadWrite, [System.IO.FileShare]::None)
$r = Run @('replace', '-f', 't28.txt', '-n', '1', '-t', 'Z')
$hold.Close()
Remove-Item -Force $lockPath -ErrorAction SilentlyContinue
Check 'T-28' 'held sidecar lock yields exit 4' ($r.Code -eq 4) "code=$($r.Code) out=$($r.Out)"

# T-29 replace with 0 lines on a non-terminated last line
W 't29.txt' ((B0).GetBytes(('1' + [char]13 + [char]10 + '2')))
$r = RunStdin '' @('replace', '-f', 't29.txt', '-n', '2')
$exp = (B0).GetBytes(("1" + [char]13 + [char]10))
Check 'T-29' 'delete the non-terminated last line via replace 0 lines' (($r.Code -eq 0) -and (BytesEq (B 't29.txt') $exp)) "code=$($r.Code) bytes=$(Hex (B 't29.txt'))"

# T-30 insert at count+1 when the last line has no EOL
W 't30.txt' ((B0).GetBytes(('1' + [char]13 + [char]10 + '2')))
$r = Run @('insert', '-f', 't30.txt', '-n', '3', '-t', 'THREE')
$exp = (B0).GetBytes(("1" + [char]13 + [char]10 + "2" + [char]13 + [char]10 + "THREE" + [char]13 + [char]10))
Check 'T-30' 'insert at EOF after a non-terminated line' (($r.Code -eq 0) -and (BytesEq (B 't30.txt') $exp)) "code=$($r.Code) bytes=$(Hex (B 't30.txt'))"

# T-31 usage errors
WText 't31.txt' ('a' + [char]13 + [char]10)
$u1 = Run @('frobnicate')
$u2 = Run @('replace', '-f', 't31.txt', '-n', '1', '-t', 'a', '--from', 'x')
$u3 = Run @('delete', '-f', 't31.txt', '-n', '0')
Check 'T-31' 'usage errors exit 2' (($u1.Code -eq 2) -and ($u2.Code -eq 2) -and ($u3.Code -eq 6)) "codes=$($u1.Code)/$($u2.Code)/$($u3.Code)"

# T-32 read a range
WText 't32.txt' ('l1' + [char]13 + [char]10 + 'l2' + [char]13 + [char]10 + 'l3' + [char]13 + [char]10)
$p32 = Start-Process -FilePath $tf -ArgumentList @('read','-f','t32.txt','-n','2','-m','2') -PassThru -NoNewWindow -Wait -WorkingDirectory $work -RedirectStandardOutput (Join-Path $work 't32.out')
$exp32 = (B0).GetBytes('l2' + [char]13 + [char]10 + 'l3' + [char]13 + [char]10)
$got32 = [System.IO.File]::ReadAllBytes((Join-Path $work 't32.out'))
Check 'T-32' 'read -n 2 -m 2 prints exactly two lines with original EOL' (($p32.ExitCode -eq 0) -and (BytesEq $got32 $exp32)) "code=$($p32.ExitCode) bytes=$(Hex $got32)"

# T-33 --eol crlf normalises, --bom add
W 't33.txt' ((B0).GetBytes(('a' + [char]10 + 'b' + [char]10)))
$r = Run @('replace', '-f', 't33.txt', '-n', '1', '-t', 'A', '--eol', 'crlf', '--bom', 'add')
$exp = $bomB + (B0).GetBytes(("A" + [char]13 + [char]10 + "b" + [char]13 + [char]10))
Check 'T-33' '--eol crlf + --bom add' (($r.Code -eq 0) -and (BytesEq (B 't33.txt') $exp)) "code=$($r.Code) bytes=$(Hex (B 't33.txt'))"

# T-34 --from file as content source
W 't34.src' ((B0).GetBytes(('p' + [char]10 + 'q' + [char]10)))
W 't34.txt' ((B0).GetBytes(('1' + [char]13 + [char]10)))
$r = Run @('replace', '-f', 't34.txt', '-n', '1', '--from', 't34.src')
$exp = (B0).GetBytes(("p" + [char]13 + [char]10 + "q" + [char]13 + [char]10))
Check 'T-34' '--from file as content source' (($r.Code -eq 0) -and (BytesEq (B 't34.txt') $exp)) "code=$($r.Code) bytes=$(Hex (B 't34.txt'))"

# T-35 --strict turns out-of-range delete into an error
WText 't35.txt' ('1' + [char]13 + [char]10 + '2' + [char]13 + [char]10)
$a = Run @('delete', '-f', 't35.txt', '-n', '2', '-m', '5')
$b = Run @('delete', '-f', 't35.txt', '-n', '9', '-m', '1', '--strict')
$exp = (B0).GetBytes("1" + [char]13 + [char]10)
Check 'T-35' 'delete clamps by default, --strict errors' (($a.Code -eq 0) -and ($b.Code -eq 6) -and (BytesEq (B 't35.txt') $exp)) "codes=$($a.Code)/$($b.Code) bytes=$(Hex (B 't35.txt'))"

# ---------------- 缺陷回归（深度测试中发现） ----------------

# D-01 append 无法改文件头：非空文件 + --bom add 必须拒绝，不得把 BOM 写到中段
WText 'd01.txt' ('a' + [char]13 + [char]10)
$before01 = B 'd01.txt'
W 'd01.src' ((B0).GetBytes('b' + [char]10))
$r = Run @('append', '-f', 'd01.txt', '--bom', 'add', '--from', 'd01.src')
Check 'D-01' 'append + --bom add on non-empty file is rejected, file untouched' (($r.Code -eq 2) -and (BytesEq (B 'd01.txt') $before01)) "code=$($r.Code) bytes=$(Hex (B 'd01.txt'))"

# D-02 同一约束的 strip 方向
$bomB2 = [byte[]]@(0xEF,0xBB,0xBF)
W 'd02.txt' ($bomB2 + (B0).GetBytes('a' + [char]13 + [char]10))
$before02 = B 'd02.txt'
$r = Run @('append', '-f', 'd02.txt', '--bom', 'strip', '--from', 'd01.src')
Check 'D-02' 'append + --bom strip on a BOM file is rejected, file untouched' (($r.Code -eq 2) -and (BytesEq (B 'd02.txt') $before02)) "code=$($r.Code)"

# D-03 空文件上 --bom add 仍应生效
W 'd03.txt' ([byte[]]@())
$r = Run @('append', '-f', 'd03.txt', '--bom', 'add', '--from', 'd01.src')
$exp03 = $bomB2 + (B0).GetBytes('b' + [char]13 + [char]10)
Check 'D-03' 'append + --bom add on an empty file writes the BOM' (($r.Code -eq 0) -and (BytesEq (B 'd03.txt') $exp03)) "code=$($r.Code) bytes=$(Hex (B 'd03.txt'))"

# D-04 中途编码失败必须完全回滚（不留半截追加数据）
WText 'd04.txt' ('orig' + [char]13 + [char]10)
$before04 = B 'd04.txt'
W 'd04.src' ([byte[]]@(0x67,0x6F,0x6F,0x64,0x0A,0xFF,0xFE,0x0A))
$r = Run @('append', '-f', 'd04.txt', '--from', 'd04.src')
Check 'D-04' 'append rolls back fully when the content source fails mid-stream' (($r.Code -eq 5) -and (BytesEq (B 'd04.txt') $before04)) "code=$($r.Code) bytes=$(Hex (B 'd04.txt'))"

# D-05 重写中途失败不得留下 .tf.tmp
WText 'd05.txt' ('a' + [char]13 + [char]10)
$r = Run @('replace', '-f', 'd05.txt', '-n', '1', '-t', ("x" + [char]10 + "y"))
$tmp05 = @(Get-ChildItem -Force -Filter '*.tf.tmp.*' -ErrorAction SilentlyContinue)
Check 'D-05' 'a failed rewrite leaves no temporary file behind' (($r.Code -eq 2) -and ($tmp05.Count -eq 0)) "code=$($r.Code) tmp=$($tmp05.Count)"

# D-06 成功路径不得残留锁文件
WText 'd06.txt' ('a' + [char]13 + [char]10)
$null = Run @('replace', '-f', 'd06.txt', '-n', '1', '-t', 'b')
$ownLock06 = Test-Path (Join-Path $work '.d06.txt.tf.lock')
Check 'D-06' 'the sidecar lock file is removed after a successful run' (-not $ownLock06) "own lock exists=$ownLock06"

Write-Host ""
Write-Host ("=== passed {0}, failed {1} ===" -f $script:pass, $script:fail)
if ($script:fail -gt 0) {
    Write-Host ""
    Write-Host "Failures:"
    $script:failures | ForEach-Object { Write-Host "  $_" }
    exit 1
}
exit 0
