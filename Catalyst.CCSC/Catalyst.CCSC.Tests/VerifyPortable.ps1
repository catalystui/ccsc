# Run after a Release build. LLVM tools must be on PATH.
param(
    [string] $Compiler = "$PSScriptRoot/../../artifacts/bin/Catalyst.CCSC/release/ccsc",
    [string] $OutputDirectory = "$PSScriptRoot/../../artifacts/portable"
)
$ErrorActionPreference = "Stop"
$PSNativeCommandUseErrorActionPreference = $true
New-Item -ItemType Directory -Force -Path $OutputDirectory | Out-Null
$programs = Get-ChildItem -Path "$PSScriptRoot/Programs" -Filter "*.cs"
foreach ($program in $programs) {
    # Support sources are compiled with their consumers. MathBench is a .NET-only driver.
    if ($program.Name -in "Numbers.cs", "MathVectors.cs", "MathBench.cs") {
        continue
    }
    $inputs = @($program.FullName)
    if ($program.Name -eq "Procedures.cs") {
        $inputs += "$PSScriptRoot/Programs/Numbers.cs"
    }
    if ($program.Name -eq "MathKernels.cs") {
        $inputs += "$PSScriptRoot/Programs/MathVectors.cs"
    }
    $prefix = Join-Path $OutputDirectory $program.BaseName
    & $Compiler @inputs --ir-only -o "$prefix.ll"
    $source = Get-Content -Raw "$prefix.ll"
    if ($source -match '(?m)^target (datalayout|triple)') {
        throw "Unexpected target information in $prefix.ll"
    }
    llvm-as "$prefix.ll" -o "$prefix.bc"
    opt -passes=verify -disable-output "$prefix.bc"
    foreach ($bits in 32,64) {
        $layout = "e-p:${bits}:${bits}-i64:${bits}"
        $inputFile = "$prefix-$bits.ll"
        Set-Content -Encoding utf8NoBOM $inputFile ("target datalayout = `"$layout`"`n" + ($source -replace '(?m)^source_filename = .*$', ''))
        llvm-as $inputFile -o "$prefix-$bits.bc"
        opt '-passes=default<O2>,verify' -disable-output "$prefix-$bits.bc"
    }
    foreach ($triple in "i386-pc-linux-gnu","x86_64-pc-linux-gnu","x86_64-pc-windows-msvc") {
        llc "-mtriple=$triple" -filetype=obj "$prefix.bc" -o "$prefix-$triple.o"
    }
    Write-Output "$($program.BaseName) verified and cross-compiled"
}
