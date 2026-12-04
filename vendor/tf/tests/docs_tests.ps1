# Verifies the factual claims made in 使用手册.md.
# Every assertion below corresponds to a documented behaviour.
$ErrorActionPreference = "Stop"
[Console]::OutputEncoding = New-Object System.Text.UTF8Encoding($false)
$root = Split-Path -Parent $PSScriptRoot
$tf = if ([string]::IsNullOrWhiteSpace($env:TF_EXE)) { Join-Path $root 'tf.exe' } else { $env:TF_EXE }
$work = Join-Path $root "_docs"

if (Test-Path $work) { Remove-Item -Recurse -Force $work }
New-Item -ItemType Directory -Path $work | Out-Null
Set-Location $work

$script:pass = 0
$script:fail = 0
function Doc($id, $claim, $cond, $detail) {
    if ($cond) { $script:pass++; Write-Host ("  OK   {0}  {1}" -f $id, $claim) }
    else { $script:fail++; Write-Host ("  BAD  {0}  {1}   <<< {2}" -f $id, $claim, $detail) -ForegroundColor Red }
}
function B0 { New-Object System.Text.UTF8Encoding($false) }
function Same([byte[]]$x, [byte[]]$y) {
    if (($null -eq $x) -or ($null -eq $y)) { return (($null -eq $x) -and ($null -eq $y)) }
    if ($x.Length -ne $y.Length) { return $false }
    for ($i = 0; $i -lt $x.Length; $i++) { if ($x[$i] -ne $y[$i]) { return $false } }
    return $true
}
function Put([string]$p, [string]$s) { [System.IO.File]::WriteAllText((Join-Path $work $p), $s, (B0)) }
function Raw([string]$p) { [System.IO.File]::ReadAllBytes((Join-Path $work $p)) }
# 原生命令写 stderr 时，PS 5.1 在 ErrorActionPreference=Stop 下会抛终止性错误，
# 即使已经重定向到 $null。这里临时降到 Continue。
function Code([string[]]$a) {
    $prev = $ErrorActionPreference
    $ErrorActionPreference = "Continue"
    try { $null = & $tf @a 2>$null; $rc = $LASTEXITCODE } finally { $ErrorActionPreference = $prev }
    return $rc
}

$CRLF = [string][char]13 + [char]10
$LF = [string][char]10

Write-Host ""
Write-Host "=== 手册行为校验 ==="
Write-Host ""

# §4.3 count 的口径
Put "c1.txt" "";                     Doc "4.3a" "count empty = 0" ((Code @("count","-f","c1.txt")) -eq 0 -and ((& $tf count -f c1.txt) -eq "0")) ""
Put "c2.txt" "a";                    Doc "4.3b" "count a (no EOL) = 1" ((& $tf count -f "c2.txt") -eq "1") ""
Put "c3.txt" ("a" + $LF);            Doc "4.3c" "count a+LF = 1" ((& $tf count -f "c3.txt") -eq "1") ""
Put "c4.txt" ("a" + $LF + $LF);      Doc "4.3d" "count a+LF+LF = 2" ((& $tf count -f "c4.txt") -eq "2") ""
Put "c5.txt" $LF;                    Doc "4.3e" "count LF = 1" ((& $tf count -f "c5.txt") -eq "1") ""

# §4.5 append 补行尾
Put "a1.txt" ("a" + $CRLF + "b")
Put "p1.src" ("c" + $LF)
$null = & $tf append -f "a1.txt" --from "p1.src"
$exp = (B0).GetBytes("a" + $CRLF + "b" + $CRLF + "c" + $CRLF)
Doc "4.5a" "append adds the missing final EOL first" (Same (Raw "a1.txt") $exp) ""

# §4.5 BOM 限制
Put "b1.txt" ("a" + $CRLF)
$before = Raw "b1.txt"
$c = Code @("append","-f","b1.txt","--bom","add","--from","p1.src")
Doc "4.5b" "append --bom add on non-empty = exit 2, file untouched" (($c -eq 2) -and (Same (Raw "b1.txt") $before)) "code=$c"

# §4.7 末行无换行保真
Put "r1.txt" ("x" + $CRLF + "y")
$null = & $tf replace -f "r1.txt" -n 2 -t "Y"
Doc "4.7a" "replace keeps a missing final EOL" (Same (Raw "r1.txt") ((B0).GetBytes("x" + $CRLF + "Y"))) ""

# §4.8 容忍 vs strict
Put "d1.txt" ("1" + $CRLF + "2" + $CRLF)
$c1 = Code @("delete","-f","d1.txt","-n","5","-m","1")
$c2 = Code @("delete","-f","d1.txt","-n","5","-m","1","--strict")
Doc "4.8a" "delete out of range: tolerant=0, strict=6" (($c1 -eq 0) -and ($c2 -eq 6)) "codes=$c1/$c2"

# §5.3 -t empty vs empty file
Put "e1.txt" ("a" + $CRLF + "b" + $CRLF)
$null = & $tf replace -f "e1.txt" -n 2 --text=
$n1 = [int](& $tf count -f "e1.txt")
Put "e2.txt" ("a" + $CRLF + "b" + $CRLF)
[System.IO.File]::WriteAllBytes((Join-Path $work "empty.src"), [byte[]]@())
$null = & $tf replace -f "e2.txt" -n 2 --from "empty.src"
$n2 = [int](& $tf count -f "e2.txt")
Doc "5.3" "-t empty = 1 blank line (2 lines); empty --from = delete (1 line)" (($n1 -eq 2) -and ($n2 -eq 1)) "n1=$n1 n2=$n2"

# §5.3 附注：PowerShell 不会把空的 -t "" 传给原生程序，必须用 --text=
Put "e3.txt" ("a" + $CRLF + "b" + $CRLF)
$cEmpty = Code @("replace","-f","e3.txt","-n","2","-t","")
$cEq = Code @("replace","-f","e3.txt","-n","2","--text=")
Doc "5.3b" "PowerShell drops -t empty (exit 2) but --text= works (exit 0)" (($cEmpty -eq 2) -and ($cEq -eq 0)) "codes=$cEmpty/$cEq"

# §6.3 -v 输出字段
Put "v1.txt" ("a" + $CRLF + "b" + $CRLF)
$psi = New-Object System.Diagnostics.ProcessStartInfo
$psi.FileName = $tf
$psi.Arguments = "replace -f v1.txt -n 1 -t X -v"
$psi.UseShellExecute = $false
$psi.RedirectStandardError = $true
$psi.RedirectStandardOutput = $true
$psi.WorkingDirectory = $work
$p = [System.Diagnostics.Process]::Start($psi)
$err = $p.StandardError.ReadToEnd()
$null = $p.StandardOutput.ReadToEnd()
$p.WaitForExit()
Doc "6.3" "-v prints lines_in/lines_out/bytes_out/elapsed_ms to stderr" ($err -match "lines_in=\d+ lines_out=\d+ bytes_out=\d+ elapsed_ms=\d+") ("stderr=" + $err.Trim())

# §8.1 混合行尾保真
[System.IO.File]::WriteAllBytes((Join-Path $work "m1.txt"), [byte[]](0x61,0x0D,0x0A,0x62,0x0A,0x63,0x0D,0x0A))
$null = & $tf replace -f "m1.txt" -n 2 -t "B"
$expM = [byte[]](0x61,0x0D,0x0A,0x42,0x0D,0x0A,0x63,0x0D,0x0A)
$gotM = ((Raw "m1.txt") | ForEach-Object { $_.ToString("x2") }) -join " "
Doc "8.1" "mixed EOL file keeps each line style" (Same (Raw "m1.txt") $expM) ("got=" + $gotM)

# §9.2 严格校验
[System.IO.File]::WriteAllBytes((Join-Path $work "g1.txt"), [byte[]](0x6F,0x6B,0x0A,0xFF,0xFE,0x0A))
$bg = Raw "g1.txt"
$cg = Code @("replace","-f","g1.txt","-n","1","-t","X")
Doc "9.2" "invalid bytes = exit 5, file untouched" (($cg -eq 5) -and (Same (Raw "g1.txt") $bg)) "code=$cg"

# §11.1 退出码 2 用于参数冲突
Doc "11.1" "conflicting -t and --from = exit 2" ((Code @("replace","-f","v1.txt","-n","1","-t","a","--from","b")) -eq 2) ""
Doc "11.1b" "unknown command = exit 2" ((Code @("nope")) -eq 2) ""
Doc "11.1c" "-t with newline = exit 2" ((Code @("replace","-f","v1.txt","-n","1","-t",("a" + [char]10 + "b"))) -eq 2) ""

# §16.5 内存有界（用中等文件验证）
$bigLines = 200000
$sb = New-Object System.Text.StringBuilder
for ($i = 0; $i -lt $bigLines; $i++) { $null = $sb.Append("line ").Append($i).Append($CRLF) }
[System.IO.File]::WriteAllText((Join-Path $work "big.txt"), $sb.ToString(), (B0))
$psi2 = New-Object System.Diagnostics.ProcessStartInfo
$psi2.FileName = $tf
$psi2.Arguments = "replace -f big.txt -n 1 -t HEAD"
$psi2.UseShellExecute = $false
$psi2.RedirectStandardError = $true
$psi2.RedirectStandardOutput = $true
$psi2.WorkingDirectory = $work
$pk = [System.Diagnostics.Process]::Start($psi2)
$peak = 0
while (-not $pk.HasExited) { try { $pk.Refresh(); if ($pk.PeakWorkingSet64 -gt $peak) { $peak = $pk.PeakWorkingSet64 } } catch { }; Start-Sleep -Milliseconds 5 }
$null = $pk.StandardOutput.ReadToEnd()
$null = $pk.StandardError.ReadToEnd()
$pk.WaitForExit()
$peakMB = [math]::Round($peak / 1MB, 1)
$fileMB = [math]::Round((Get-Item "big.txt").Length / 1MB, 1)
Doc "16.5" "rewrite memory stays small" (($pk.ExitCode -eq 0) -and ($peakMB -lt 64)) ("peakMB=" + $peakMB + " fileMB=" + $fileMB)

Write-Host ""
Write-Host ("=== docs: passed {0}, failed {1} ===" -f $script:pass, $script:fail)
if ($script:fail -gt 0) { exit 1 }
exit 0
