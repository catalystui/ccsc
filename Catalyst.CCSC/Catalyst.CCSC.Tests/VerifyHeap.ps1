# Run after a Release build with LLVM 23 and a host C compiler on PATH.
param(
    [string] $Compiler = "$PSScriptRoot/../../artifacts/bin/Catalyst.CCSC/release/ccsc",
    [string] $OutputDirectory = "$PSScriptRoot/../../artifacts/heap-check"
)
$ErrorActionPreference = "Stop"
$PSNativeCommandUseErrorActionPreference = $true
New-Item -ItemType Directory -Force -Path $OutputDirectory | Out-Null
$prefix = Join-Path $OutputDirectory "Heap"
& $Compiler "$PSScriptRoot/Programs/Heap.cs" "$PSScriptRoot/Programs/Independent.cs" --ir-only -o "$prefix.ll"
$source = Get-Content -Raw "$prefix.ll"
# Redirect the portable symbols in a private copy. Replace the trap declaration
# as well, so optimizer assumptions about intrinsic memory effects cannot leak.
$source = $source.Replace("@ccsc.heap.acquire", "@test_acquire").Replace("@ccsc.heap.release", "@test_release")
$source = $source -replace '(?m)^declare void @llvm.trap\(\).*$', 'declare void @test_failure()'
$source = $source.Replace("@llvm.trap()", "@test_failure()")
Set-Content -Encoding utf8NoBOM "$prefix-check.ll" $source
llvm-as "$prefix-check.ll" -o "$prefix-check.bc"
foreach ($level in "O0", "O2") {
    opt "-passes=default<$level>,verify" "$prefix-check.bc" -o "$prefix-$level.bc"
    llc "-$level" -relocation-model=pic -filetype=obj "$prefix-$level.bc" -o "$prefix-$level.o"
    if ($IsWindows) {
        & cl /nologo "$PSScriptRoot/Programs/HeapProvider.c" "$prefix-$level.o" "/Fo$prefix-provider.obj" "/Fe$prefix-$level.exe"
        & "$prefix-$level.exe"
    } else {
        & cc -O2 "$PSScriptRoot/Programs/HeapProvider.c" "$prefix-$level.o" -o "$prefix-$level"
        & "$prefix-$level"
    }
}
