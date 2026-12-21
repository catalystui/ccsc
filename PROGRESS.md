# CCSC status

**Phase 12B reviewed at [8b10190](https://github.com/catalystui/ccsc/commit/8b10190d51f9c5ff9809112756e1ce4bcba1507400187a4caf70d3f5175bcdcb).** Language development is paused for documentation and code style. Next, clarify specialization and ownership invariants, then review source consistency before Phase 13.

Maintain this page as a snapshot. Replace the baseline, delete resolved gaps and update the roadmap in place. Keep historical comparisons in Git and detailed behavior in the [language](docs/lang/en-US/language-reference/index.md) and [compiler](docs/lang/en-US/compiler-reference/index.md) references.

## Implemented subset

| Phases | Current capabilities |
| --- | --- |
| 1–6.5 | Multi-file C#, primitive arithmetic, control flow, methods, pointers and refs. Portable LLVM IR, native objects, six optimization levels and direct Windows x64 executables. |
| 6.75–8 | Joined native workers, atomics and monitors. Structs, construction, properties, indexers, operators and conversions. |
| 9–11 | Classes with compiler-managed storage, automatic reclamation and bounded reuse. Single inheritance, interfaces, direct and dynamic dispatch. |
| 12–12B | Closed generic types and methods, nested types in classes, constrained calls, closed virtual families and selected generic math including min/max. |

## Open work

- **Binding.** The Parent/Child constructor regression now selects Parent at every optimization level. Rebinding checks cover selected members and conversions. Complex conversion chains, implicit operations, compound updates and recursive expansion still need coverage.
- **Optimization.** Discovery can include unused members. General specialization sharing, repeated dispatch and mixed ownership scalar replacement remain open.
- **Limits.** No open runtime generics, nested declarations in structs, boxing, composite native signatures, shared retirement or general exceptions. Original Catalyst Mathematics runs as a .NET comparison. Records, enums, rounding, clamping and broader numeric contracts still block full source compatibility.

## Verification

Phase 12B Release on macOS ARM64, Apple M4 Max, .NET SDK 11.0.101 and LLVM 23. **313 passed, 0 failed, 3 Windows-only skips.** NativeAOT published with trimming and debug warnings. Guarded heap and dispatch sanitizer runs passed for exercised cases. Portable checks verified 40 modules on both pointer layouts and emitted 120 objects for i386 Linux, x64 Linux and x64 Windows. Linux and Windows native behavior, including Windows benchmark exports, remains unverified in this run.

At O2 and Oz, Move2, Dot3 and Blend4 matched their concrete ARM64 instruction words. At O2 the backend fixture used 36 instruction bytes with no dispatch data. These are object-level observations for this toolchain.

Run from the repository root with PowerShell, LLVM 23 on PATH and the host toolchain. The dispatch and instruction comparisons below require macOS ARM64.

```powershell
$t = 'Catalyst.CCSC/Catalyst.CCSC.Tests'
$c = './artifacts/publish/Catalyst.CCSC/release/ccsc'
$env:CCSC_DISPATCH_IR = (New-Item -Force -ItemType Directory artifacts/dispatch).FullName
dotnet build Catalyst.CCSC/Catalyst.CCSC.slnx -c Release
dotnet run --project $t -c Release --no-build
dotnet publish Catalyst.CCSC/Catalyst.CCSC -c Release
& "$t/VerifyPortable.ps1" -Compiler $c
& "$t/VerifyHeap.ps1" -Compiler $c
& "$t/VerifyDispatch.ps1" -OutputDirectory $env:CCSC_DISPATCH_IR
foreach ($level in 'O2','Oz') {
    & "$t/MeasureMath.ps1" -Compiler $c -Optimization $level -VerifyCode
}
```

### Ownership measurements

Use the variables above on macOS. The native driver checks six implementations against primitive results.

```powershell
& $c "$t/Programs/OwnershipBench.cs" -O2 -o artifacts/ownership.o
cc -O2 "$t/Programs/OwnershipBench.c" artifacts/ownership.o -o artifacts/ownership
& ./artifacts/ownership
```

### Phase 6.75

Measure joined workers with the macOS driver and its C control.

```powershell
& $c "$t/Programs/Threads.cs" -O2 -o artifacts/threads.o
cc -O2 -pthread '-Wl,-dead_strip' "$t/Programs/ThreadBench.c" artifacts/threads.o -o artifacts/workers
cc -O2 -pthread '-Wl,-dead_strip' -DREFERENCE_C "$t/Programs/ThreadBench.c" -o artifacts/control
& ./artifacts/workers
& ./artifacts/control
```

## Planned roadmap

| Phase | Scope |
| --- | --- |
| 13 | Native-sized integers, enums, additional primitives and conversions |
| 14 | Arrays, spans, slicing and contiguous memory |
| 15 | Strings, encodings and string optimization |
| 16 | Delegates, function objects, lambdas and closure elimination |
| 17 | Async/await, compiler-directed continuations and asynchronous execution |
| 18 | Resource management, using statements and declarations, disposal and cleanup |
| 19 | Additional modern C# features |
| 20 | Cross-platform optimization, interoperability and stabilization |
