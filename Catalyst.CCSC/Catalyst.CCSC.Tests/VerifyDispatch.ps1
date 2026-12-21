# Run after MemoryTests with CCSC_DISPATCH_IR pointing at OutputDirectory.
param(
    [string] $OutputDirectory = "$PSScriptRoot/../../artifacts/concurrency/final",
    [switch] $CompareWaits
)
$ErrorActionPreference = "Stop"
$PSNativeCommandUseErrorActionPreference = $true
if (!$IsMacOS -or [System.Runtime.InteropServices.RuntimeInformation]::ProcessArchitecture -ne 'Arm64') {
    throw "These provider probes require macOS ARM64."
}
$d = (Resolve-Path $OutputDirectory).Path
$ir = (Get-Content -Raw "$d/arm64-apple-darwin.ll").Replace("`r`n", "`n")
$programs = "$PSScriptRoot/Programs"

if ($CompareWaits) {
    # Only the pre-stabilization module has unconditional release stores.
    $model = $ir -replace '(?m)^  store atomic i32 1, ptr %\d+ release, align 4$', ''
    if ($model -eq $ir) { throw "CompareWaits requires the 57f384a target-bound module." }
    $model.Replace('os_sync_wake_by_address_any','select_waiter').Replace('os_sync_wait_on_address_with_timeout','observe') |
        Set-Content "$d/model.ll"
    foreach ($mode in '-1','0','32','128','512','2048','8192','RELAX','BACKOFF','ADAPT') {
        $flags = @("-DLIMIT=$mode")
        if ($mode -match '^[A-Z]') { $flags = @('-DLIMIT=512', "-D$mode") }
        foreach ($kind in 'plain','COUNT') {
            $exe = "$d/m$mode$kind"
            /usr/bin/clang "-mmacosx-version-min=14.4" -O2 @flags "-D$kind" "$d/model.ll" "$programs/DispatchWait.c" -o $exe
            $runs = if ($kind -eq 'COUNT') { 1 } else { 3 }
            1..$runs | ForEach-Object { & $exe } | Set-Content "$exe.log"
            llvm-size -m $exe
            Get-Item $exe | Select-Object Name, Length
        }
    }
    return
}

# Count logical operations separately from kernel calls. Insert probes only
# into the private monitor definitions of this independent verification copy.
$guard = $ir.Replace('pthread_create','checked_create').Replace('pthread_join','checked_join').Replace('os_unfair_lock_','checked_').Replace('os_sync_wake_by_address_any','checked_signal').Replace('os_sync_wait_on_address_with_timeout','checked_wait')
$guard = $guard -replace '(?ms)^define internal [^\n]*@ccsc\.monitor\.(Wait|PulseAll|Pulse)\(ptr %0\)[^\n]*\{\n.*?^\}', {
    $body = $_.Value
    if ($_.Groups[1].Value -eq 'Wait') {
        $body.Replace('  br label %sleep', "  call void @checked_enroll()`n  br label %sleep").Replace('  ret i1 true', "  call void @checked_retire()`n  ret i1 true")
    } else {
        $body -replace '(?m)^(  %\d+ = atomicrmw xchg ptr .*i32 1 release, align 4)', ("  call void @checked_select()`n" + '$1')
    }
}
$guard += "`ndeclare void @checked_enroll()`ndeclare void @checked_select()`ndeclare void @checked_retire()`n"
foreach ($kind in 'normal','address','thread') {
    foreach ($name in 'Guard','Bench','Virtual') {
        $source = switch ($name) {
            'Guard' { $guard }
            'Virtual' { (Get-Content -Raw "$d/virtual-arm64-apple-darwin.ll").Replace("`r`n", "`n") }
            default { $ir }
        }
        $caller = if ($name -eq 'Virtual') { "$d/Virtual.c" } else { "$programs/Dispatch$name.c" }
        $flags = @('-O2')
        if ($kind -ne 'normal') {
            $source = $source -replace '(?m)^(define .*)\{$', ('$1 sanitize_' + $kind + ' {')
            $flags = @('-O1', "-fsanitize=$kind")
        }
        $exe = "$d/$kind$name"
        Set-Content "$exe.ll" $source
        /usr/bin/clang "-mmacosx-version-min=14.4" @flags "$exe.ll" $caller -o $exe
        & $exe
        if ($kind -eq 'normal' -and $name -eq 'Guard') {
            foreach ($fault in '1','2') {
                $process = Start-Process -FilePath $exe -ArgumentList $fault -Wait -PassThru -NoNewWindow
                if ($process.ExitCode -ne 133) { throw "Expected SIGTRAP for fault $fault, got $($process.ExitCode)." }
            }
        }
    }
}
