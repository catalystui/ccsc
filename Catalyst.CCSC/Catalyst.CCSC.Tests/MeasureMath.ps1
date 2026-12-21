<#
.SYNOPSIS
Compare CCSC with .NET 11 on the same float vector loops after a Release build.
.DESCRIPTION
Pass -Mathematics with a Catalyst.Mathematics source directory to also measure
the original generic vectors, color, range and angle types on .NET. The default
run needs no external sources. Use -Tiered to enable .NET tiered compilation.
Use a developer shell with cl on Windows or a host cc on macOS/Linux.

Times are median wall ns per iteration. Bytes measure managed allocations on
the calling thread per batch, including the interop boundary for CCSC. GC
counts are process-wide totals across seven batches. Inspect math.o separately
for native allocation imports and SIMD. The boxing control deliberately makes
each vector escape into an object. Only the shared loops and Color128 use
independent scalar checksums. Other probes check repeatability.
.EXAMPLE
./MeasureMath.ps1 -Optimization O2 -Mathematics /path/to/CatalystUI.Mathematics -Tiered
#>
param(
    [string] $Compiler = "$PSScriptRoot/../../artifacts/bin/Catalyst.CCSC/release/ccsc.dll",
    [string] $Mathematics,
    [switch] $Tiered,
    [ValidateRange(1, 100000000)] [int] $Count = 1048576,
    [int] $Seed = 1847,
    [ValidateSet('O0','O1','O2','O3','Os','Oz')] [string] $Optimization = 'O2'
)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$programs = "$PSScriptRoot/Programs"
$out = (New-Item -ItemType Directory -Force "$PSScriptRoot/../../artifacts/math/$Optimization").FullName
$sources = @("$programs/MathVectors.cs", "$programs/MathKernels.cs", "$programs/InterfaceMath.cs", "$programs/GenericMath.cs")
$obj = "$out/math.o"
$arguments = $sources + @("-$Optimization", "--emit-ir", "$out/math.ll", "-o", $obj)
if ($Compiler.EndsWith('.dll')) {
    & dotnet $Compiler @arguments
} else {
    & $Compiler @arguments
}
if ($IsWindows) {
    $library = "$out/math.dll"
    & cl /nologo /LD $obj /link "/OUT:$library" "/IMPLIB:$out/math.lib" /EXPORT:Move2 /EXPORT:Dot3 /EXPORT:Blend4 /EXPORT:Transform /EXPORT:ColorBlend
} else {
    $library = "$out/math.so"
    $kind = if ($IsMacOS) { '-dynamiclib' } else { '-shared' }
    & cc $kind $obj -o $library
}

# Build the managed harness separately so it never becomes a CCSC dependency.
$version = dotnet --version
$sdk = dotnet --list-sdks | Where-Object { $_.StartsWith("$version [") } | Select-Object -First 1
if ($version -notlike '11.*' -or $sdk -notmatch '\[(.+)\]') { throw 'Select a .NET 11 SDK.' }
$root = $Matches[1]
$refs = Get-ChildItem "$root/../packs/Microsoft.NETCore.App.Ref/11.*/ref/net11.0/*.dll" |
    Group-Object DirectoryName | Select-Object -Last 1
$flags = @($refs.Group | ForEach-Object { "-r:$($_.FullName)" })
$sources += "$programs/MathBench.cs"
if ($Mathematics) {
    $flags += '-define:CATALYST'
    foreach ($file in 'Vector2.cs','Vector3.cs','Vector4.cs','Range.cs','Geometry/Angle.cs','Geometry/Quadrant.cs','Color/IColor.cs','Color/Color128.cs','Color/Color32.cs') {
        $sources += (Resolve-Path (Join-Path $Mathematics $file)).Path
    }
    # Reuse exactly the same loops with the generic Catalyst types.
    @"
namespace Original {
    using Float2 = Catalyst.Mathematics.Vector2<float>;
    using Float3 = Catalyst.Mathematics.Vector3<float>;
    using Float4 = Catalyst.Mathematics.Vector4<float>;
$(Get-Content -Raw "$programs/MathKernels.cs")
}
"@ | Set-Content "$out/Original.cs"
    $sources += "$out/Original.cs"
}
& dotnet "$root/$version/Roslyn/bincore/csc.dll" -nologo -optimize+ -nullable:enable "-out:$out/bench.dll" @flags @sources
@{ runtimeOptions = @{
    tfm = 'net11.0'
    framework = @{ name = 'Microsoft.NETCore.App'; version = '11.0.0' }
    configProperties = @{ 'System.Runtime.TieredCompilation' = $Tiered.IsPresent }
} } | ConvertTo-Json -Depth 4 |
    Set-Content "$out/bench.runtimeconfig.json"
Write-Host "CCSC -$Optimization, .NET optimized JIT (tiering=$($Tiered.IsPresent)), 3 warmups and 7 measured batches"
& dotnet "$out/bench.dll" $library $Count $Seed
