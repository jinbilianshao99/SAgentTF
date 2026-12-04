# M1 safety regressions: mkdir semantics, dry-run side effects, append self-alias, GBK losslessness.
$ErrorActionPreference = "Stop"
[Console]::OutputEncoding = New-Object System.Text.UTF8Encoding($false)
$root = Split-Path -Parent $PSScriptRoot
$tf = if ([string]::IsNullOrWhiteSpace($env:TF_EXE)) { Join-Path $root 'tf.exe' } else { $env:TF_EXE }
$work = Join-Path $root "_m1"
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
    $ErrorActionPreference = "Continue"
    try {
        $output = & $tf @TfArgs 2>&1
        $code = $LASTEXITCODE
    } finally {
        $ErrorActionPreference = $previous
    }
    return @{ Code = $code; Output = ($output | Out-String) }
}

# M1-01: ordinary mkdir creates the final component when its parent exists.
$r = Invoke-Tf @("mkdir", "ordinary")
Check "M1-01" "mkdir without --parents creates final directory" (($r.Code -eq 0) -and (Test-Path "ordinary" -PathType Container)) ("exit=" + $r.Code)

# M1-02: mkdir --dry-run must not create any directory components.
$r = Invoke-Tf @("mkdir", "dry-parent\child", "--parents", "--dry-run")
Check "M1-02" "mkdir dry-run has no filesystem side effects" (($r.Code -eq 0) -and (-not (Test-Path "dry-parent"))) ("exit=" + $r.Code)

# M1-03: create --dry-run must not create target or lock sidecar.
$r = Invoke-Tf @("create", "-f", "dry-create.txt", "--dry-run")
Check "M1-03" "create dry-run creates neither target nor lock" (($r.Code -eq 0) -and (-not (Test-Path "dry-create.txt")) -and (-not (Test-Path ".dry-create.txt.tf.lock"))) ("exit=" + $r.Code)

# M1-04: append --dry-run must not create target, parent, or lock sidecar.
[System.IO.File]::WriteAllText("source.txt", "payload`r`n", [System.Text.UTF8Encoding]::new($false))
$r = Invoke-Tf @("append", "-f", "dry-append\new.txt", "--from", "source.txt", "--parents", "--dry-run")
Check "M1-04" "append dry-run creates no target hierarchy or lock" (($r.Code -eq 0) -and (-not (Test-Path "dry-append"))) ("exit=" + $r.Code)
New-Item -ItemType Directory -Path "existing-parent" | Out-Null
$r = Invoke-Tf @("append", "-f", "existing-parent\dry.txt", "--from", "source.txt", "--dry-run")
Check "M1-04b" "append dry-run in existing parent does not create target or lock" (($r.Code -eq 0) -and (-not (Test-Path "existing-parent\dry.txt")) -and (-not (Test-Path "existing-parent\.dry.txt.tf.lock"))) ("exit=" + $r.Code)

# M1-05: append source cannot be the same file as target.
[System.IO.File]::WriteAllText("self.txt", "keep`r`n", [System.Text.UTF8Encoding]::new($false))
$before = [System.IO.File]::ReadAllBytes((Join-Path $work "self.txt"))
$r = Invoke-Tf @("append", "-f", "self.txt", "--from", "self.txt")
$after = [System.IO.File]::ReadAllBytes((Join-Path $work "self.txt"))
$sameBytes = [Convert]::ToBase64String($before) -eq [Convert]::ToBase64String($after)
Check "M1-05" "append rejects source equal to target without changing bytes" (($r.Code -ne 0) -and $sameBytes) ("exit=" + $r.Code + " bytes=" + $after.Length)

# M1-06: hard-link aliases are also detected by file identity.
try {
    New-Item -ItemType HardLink -Path "self-hardlink.txt" -Target "self.txt" | Out-Null
    $r = Invoke-Tf @("append", "-f", "self.txt", "--from", "self-hardlink.txt")
    $hardlinkOk = ($r.Code -ne 0)
    Check "M1-06" "append rejects a hard-link alias" $hardlinkOk ("exit=" + $r.Code)
} catch {
    Write-Host "  SKIP M1-06 hard-link test unavailable on this filesystem"
}

# M1-07: force a physical write (>64 KiB), then fail on an unmappable character.
# This verifies rollback after bytes have reached the target, not only a pre-write validation error.
$emoji = [char]::ConvertFromUtf32(0x1F600)
$badGbkPayload = ("A" * 70000) + "`r`n" + $emoji + "`r`n"
[System.IO.File]::WriteAllText("unmappable.src", $badGbkPayload, [System.Text.UTF8Encoding]::new($false))
[System.IO.File]::WriteAllBytes("gbk.txt", [byte[]](0x73, 0x65, 0x65, 0x64))
$gbkBefore = [System.IO.File]::ReadAllBytes((Join-Path $work "gbk.txt"))
$r = Invoke-Tf @("append", "-f", "gbk.txt", "--encoding", "gbk", "--from", "unmappable.src")
$gbkBytes = [System.IO.File]::ReadAllBytes((Join-Path $work "gbk.txt"))
$sameGbk = [Convert]::ToBase64String($gbkBefore) -eq [Convert]::ToBase64String($gbkBytes)
Check "M1-07" "GBK rejects unmappable Unicode and restores original bytes after partial output" (($r.Code -eq 5) -and $sameGbk) ("exit=" + $r.Code + " bytes=" + $gbkBytes.Length)

# M1-08: failed append to a newly-created target must remove that new file after partial output.
$r = Invoke-Tf @("append", "-f", "gbk-new.txt", "--encoding", "gbk", "--from", "unmappable.src")
Check "M1-08" "failed append removes a target created by this operation" (($r.Code -eq 5) -and (-not (Test-Path "gbk-new.txt"))) ("exit=" + $r.Code + " exists=" + (Test-Path "gbk-new.txt"))

# M1-09: rewrite dry-run must not leave a sidecar lock or temporary file.
[System.IO.File]::WriteAllText("dry-rewrite.txt", "a`r`nb`r`n", [System.Text.UTF8Encoding]::new($false))
$r = Invoke-Tf @("replace", "-f", "dry-rewrite.txt", "-n", "1", "-t", "x", "--dry-run")
$lockExists = Test-Path ".dry-rewrite.txt.tf.lock"
$tmpFiles = @(Get-ChildItem -Force -Filter ".tf.tmp.*" -ErrorAction SilentlyContinue)
Check "M1-09" "rewrite dry-run creates no lock or temp files" (($r.Code -eq 0) -and (-not $lockExists) -and ($tmpFiles.Count -eq 0)) ("exit=" + $r.Code + " lock=" + $lockExists + " temp=" + $tmpFiles.Count)

Pop-Location
Write-Host ""
Write-Host ("=== M1 regressions: passed {0}, failed {1} ===" -f $script:pass, $script:fail)
if ($script:fail -gt 0) { exit 1 }
exit 0
