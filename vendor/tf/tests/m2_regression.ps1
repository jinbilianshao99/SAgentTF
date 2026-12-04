# M2 regressions: numeric bounds, short-read BOM detection, bounded line growth,
# metadata errors, quiet semantics and command-scoped option validation.
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = New-Object System.Text.UTF8Encoding($false)
$root = Split-Path -Parent $PSScriptRoot
$tf = if ([string]::IsNullOrWhiteSpace($env:TF_EXE)) { Join-Path $root 'tf.exe' } else { $env:TF_EXE }
$work = Join-Path $root '_m2'
if (-not (Test-Path $tf)) { throw "tf.exe not found; run build.bat first" }
if (Test-Path $work) { Remove-Item -Recurse -Force $work }
New-Item -ItemType Directory -Path $work | Out-Null
Push-Location $work

$script:pass = 0
$script:fail = 0
function Check([string]$id, [string]$name, [bool]$condition, [string]$detail) {
    if ($condition) {
        $script:pass++
        Write-Host "  PASS $id $name [$detail]"
    } else {
        $script:fail++
        Write-Host "  FAIL $id $name [$detail]" -ForegroundColor Red
    }
}
function Invoke-Tf([string[]]$TfArgs) {
    $previous = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        $output = & $tf @TfArgs 2>&1
        $code = $LASTEXITCODE
    } finally {
        $ErrorActionPreference = $previous
    }
    return @{ Code = $code; Output = (@($output | ForEach-Object { "$_" }) -join "`n") }
}
function BytesEqual([byte[]]$a, [byte[]]$b) {
    if ($a.Length -ne $b.Length) { return $false }
    for ($i = 0; $i -lt $a.Length; $i++) { if ($a[$i] -ne $b[$i]) { return $false } }
    return $true
}

[System.IO.File]::WriteAllText('small.txt', "alpha`r`nbeta`r`n", [System.Text.UTF8Encoding]::new($false))

# M2-01..04: overflow / narrowing must be rejected as usage errors.
$r = Invoke-Tf @('read', '-f', 'small.txt', '-n', '9223372036854775808')
Check 'M2-01' 'signed integer overflow rejected' ($r.Code -eq 2) ("exit=" + $r.Code)
$r = Invoke-Tf @('append', '-f', 'small.txt', '-t', 'x', '--flush-every', '18446744073709551616')
Check 'M2-02' 'unsigned integer overflow rejected' ($r.Code -eq 2) ("exit=" + $r.Code)
$r = Invoke-Tf @('replace', '-f', 'small.txt', '-n', '1', '-t', 'x', '--lock-timeout', '4294967296')
Check 'M2-03' 'lock timeout cannot narrow past DWORD_MAX' ($r.Code -eq 2) ("exit=" + $r.Code)
$r = Invoke-Tf @('count', '-f', 'small.txt', '--max-line', '536870913')
Check 'M2-04' 'max-line enforces 512 MiB hard limit' ($r.Code -eq 2) ("exit=" + $r.Code)

# M2-05: saturating read range arithmetic avoids signed overflow at INT64_MAX.
$r = Invoke-Tf @('read', '-f', 'small.txt', '-n', '9223372036854775807', '-m', '9223372036854775807')
Check 'M2-05' 'read range near INT64_MAX is handled without overflow' (($r.Code -eq 0) -and ($r.Output.Length -eq 0)) ("exit=" + $r.Code + ' chars=' + $r.Output.Length)

# M2-06..09: command scope validation rejects options that would be ignored.
$r1 = Invoke-Tf @('count', '-f', 'small.txt', '--dry-run')
$r2 = Invoke-Tf @('create', '-f', 'scope.tmp', '--backup')
$r3 = Invoke-Tf @('mkdir', 'scope-dir', '--encoding', 'utf8')
$r4 = Invoke-Tf @('count', '-f', 'small.txt', '--eol', 'lf')
$scopeOk = ($r1.Code -eq 2) -and ($r2.Code -eq 2) -and ($r3.Code -eq 2) -and ($r4.Code -eq 2) -and
           (-not (Test-Path 'scope.tmp')) -and (-not (Test-Path 'scope-dir'))
Check 'M2-06..09' 'unsupported command options are rejected without side effects' $scopeOk ("codes=$($r1.Code),$($r2.Code),$($r3.Code),$($r4.Code)")

# M2-10..12: quiet consistently suppresses result/status stdout while errors remain visible.
$q1 = Invoke-Tf @('count', '-f', 'small.txt', '--quiet')
$q2 = Invoke-Tf @('read', '-f', 'small.txt', '--quiet')
$q3 = Invoke-Tf @('stat', '-f', 'small.txt', '--quiet')
Check 'M2-10' 'quiet suppresses count output' (($q1.Code -eq 0) -and ($q1.Output.Length -eq 0)) ("exit=" + $q1.Code + ' chars=' + $q1.Output.Length)
Check 'M2-11' 'quiet suppresses read payload output' (($q2.Code -eq 0) -and ($q2.Output.Length -eq 0)) ("exit=" + $q2.Code + ' chars=' + $q2.Output.Length)
Check 'M2-12' 'quiet suppresses stat result output' (($q3.Code -eq 0) -and ($q3.Output.Length -eq 0)) ("exit=" + $q3.Code + ' chars=' + $q3.Output.Length)

# M2-13: directories are not reported as regular files with bytes=0.
$r = Invoke-Tf @('stat', '-f', '.')
Check 'M2-13' 'stat rejects directory paths explicitly' ($r.Code -ne 0) ("exit=" + $r.Code + ' output=' + $r.Output)
$r = Invoke-Tf @('count', '-f', 'missing-file.txt', '--quiet')
Check 'M2-14' 'quiet does not suppress errors' (($r.Code -eq 3) -and ($r.Output -match 'error')) ("exit=" + $r.Code + ' output=' + $r.Output)

# M2-15: the configured line limit is checked before a huge line is accepted.
[System.IO.File]::WriteAllText('long-line.txt', ('0123456789' + "`n"), [System.Text.UTF8Encoding]::new($false))
$r = Invoke-Tf @('count', '-f', 'long-line.txt', '--max-line', '8')
Check 'M2-15' 'line over max-line fails with encoding exit code' ($r.Code -eq 5) ("exit=" + $r.Code)

# M2-16: CRLF terminator bytes are not counted as line content; a lone trailing CR is.
[System.IO.File]::WriteAllBytes('crlf-boundary.txt', [System.Text.Encoding]::UTF8.GetBytes("12345678`r`n"))
$r = Invoke-Tf @('count', '-f', 'crlf-boundary.txt', '--max-line', '8')
Check 'M2-16a' 'CRLF terminator does not consume max-line content budget' ($r.Code -eq 0) ("exit=" + $r.Code)
[System.IO.File]::WriteAllBytes('lone-cr-boundary.txt', [System.Text.Encoding]::UTF8.GetBytes("12345678`r"))
$r = Invoke-Tf @('count', '-f', 'lone-cr-boundary.txt', '--max-line', '8')
Check 'M2-16b' 'trailing CR without LF remains line content' ($r.Code -eq 5) ("exit=" + $r.Code)

# M2-17: empty source/backup suffix and signed values for unsigned options are rejected.
$r1 = Invoke-Tf @('append', '-f', 'small.txt', '-t', 'x', '--from=')
$r2 = Invoke-Tf @('replace', '-f', 'small.txt', '-n', '1', '-t', 'x', '--backup=')
$r3 = Invoke-Tf @('append', '-f', 'small.txt', '-t', 'x', '--flush-every', ' -1')
$invalidSyntaxOk = ($r1.Code -eq 2) -and ($r2.Code -eq 2) -and ($r3.Code -eq 2)
Check 'M2-17' 'empty source/suffix and signed unsigned values are rejected' $invalidSyntaxOk ("codes=$($r1.Code),$($r2.Code),$($r3.Code)")

# M2-18: Boolean switches must not silently accept and ignore --flag=value.
$r1 = Invoke-Tf @('count', '-f', 'small.txt', '--quiet=false')
$r2 = Invoke-Tf @('mkdir', 'parents-flag', '--parents=true')
$flagSyntaxOk = ($r1.Code -eq 2) -and ($r2.Code -eq 2) -and (-not (Test-Path 'parents-flag'))
Check 'M2-18' 'boolean switches reject inline values without side effects' $flagSyntaxOk ("codes=$($r1.Code),$($r2.Code)")

# M2-19: pipe BOM prefix is sent in three separate writes to exercise short ReadFile results.
$pipeTarget = [System.IO.Path]::GetFullPath('split-bom-target.txt')
[System.IO.File]::WriteAllBytes($pipeTarget, [byte[]]@())
$psi = New-Object System.Diagnostics.ProcessStartInfo
$psi.FileName = $tf
$psi.Arguments = 'append -f "' + $pipeTarget + '" --from -'
$psi.RedirectStandardInput = $true
$psi.RedirectStandardOutput = $true
$psi.RedirectStandardError = $true
$psi.UseShellExecute = $false
$psi.WorkingDirectory = $work
$proc = [System.Diagnostics.Process]::Start($psi)
try {
    $inputStream = $proc.StandardInput.BaseStream
    foreach ($b in [byte[]]@(0xEF, 0xBB, 0xBF)) {
        $inputStream.WriteByte($b)
        $inputStream.Flush()
        Start-Sleep -Milliseconds 80
    }
    $payload = [System.Text.Encoding]::UTF8.GetBytes("split-bom")
    $inputStream.Write($payload, 0, $payload.Length)
    $inputStream.WriteByte(10)
    $inputStream.Flush()
    $proc.StandardInput.Close()
    $stdout = $proc.StandardOutput.ReadToEnd()
    $stderr = $proc.StandardError.ReadToEnd()
    $proc.WaitForExit()
    $actual = [System.IO.File]::ReadAllBytes($pipeTarget)
    $expected = [System.Text.Encoding]::UTF8.GetBytes("split-bom`r`n")
    $ok = ($proc.ExitCode -eq 0) -and (BytesEqual $actual $expected)
    Check 'M2-19' 'BOM split across pipe reads is recognized and stripped' $ok ("exit=" + $proc.ExitCode + ' bytes=' + $actual.Length + ' stdout=' + $stdout.Trim() + ' stderr=' + $stderr.Trim())
} finally {
    if (-not $proc.HasExited) { $proc.Kill(); $proc.WaitForExit() }
    $proc.Dispose()
}

Pop-Location
Write-Host ''
Write-Host ("=== M2 regressions: passed {0}, failed {1} ===" -f $script:pass, $script:fail)
if ($script:fail -gt 0) { exit 1 }
exit 0
