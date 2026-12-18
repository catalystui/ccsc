# Run after a Release build with LLVM 23 and a host C compiler on PATH.
param(
    [string] $Compiler = "$PSScriptRoot/../../artifacts/bin/Catalyst.CCSC/release/ccsc",
    [string] $OutputDirectory = "$PSScriptRoot/../../artifacts/heap-check"
)
$ErrorActionPreference = "Stop"
$PSNativeCommandUseErrorActionPreference = $true
New-Item -ItemType Directory -Force -Path $OutputDirectory | Out-Null
$prefix = Join-Path $OutputDirectory "Heap"
& $Compiler "$PSScriptRoot/Programs/Heap.cs" "$PSScriptRoot/Programs/Independent.cs" "$PSScriptRoot/Programs/Integration.cs" "$PSScriptRoot/Programs/Geometry.cs" "$PSScriptRoot/Programs/MemberHistory.cs" --ir-only -o "$prefix.ll"
$source = Get-Content -Raw "$prefix.ll"
# Redirect the portable symbols in a private copy. Replace the trap declaration
# as well, so optimizer assumptions about intrinsic memory effects cannot leak.
$source = $source.Replace("@ccsc.heap.acquire", "@test_acquire").Replace("@ccsc.heap.release", "@test_release")
$source = $source -replace '(?m)^declare void @llvm.trap\(\).*$', 'declare void @test_failure()'
$source = $source.Replace("@llvm.trap()", "@test_failure()")
# Count actual transitions only in the instrumented copy. Hooks are inserted
# after labels with no phi nodes. llvm-as verifies that invariant below.
$events = "trace.begin", "trace.visit", "trace.keep", "trace.drop", "trace.done", "node.overflow.ok", "node.underflow.ok"
$source += "`ndeclare void @test_event(i32)`n"
for ($i = 0; $i -lt $events.Length; $i++) {
    $label = [regex]::Escape($events[$i])
    $source = $source -replace "(?m)^($label[0-9]*:.*)$", ("`$1`n  call void @test_event(i32 $i)")
}
Set-Content -Encoding utf8NoBOM "$prefix-check.ll" $source
llvm-as "$prefix-check.ll" -o "$prefix-check.bc"
foreach ($level in "O0", "O2") {
    opt "-passes=default<$level>,verify" "$prefix-check.bc" -o "$prefix-$level.bc"
    llc "-$level" -relocation-model=pic -filetype=obj "$prefix-$level.bc" -o "$prefix-$level.o"
    if ($IsWindows) {
        & cl /nologo "$PSScriptRoot/Programs/HeapProvider.c" "$prefix-$level.o" "/Fo$prefix-provider.obj" "/Fe$prefix-$level.exe"
        & "$prefix-$level.exe"
    } else {
        & cc -O2 "$PSScriptRoot/Programs/HeapProvider.c" "$prefix-$level.o" -lm -o "$prefix-$level"
        & "$prefix-$level"
    }
}
