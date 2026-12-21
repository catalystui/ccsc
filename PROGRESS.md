# Catalyst C# Compiler progress

`ccsc` targets an unmanaged subset of C#. Generated code uses the host C calling convention and requires no .NET runtime
or garbage collector. See the [documentation](docs/lang/en-US/index.md) for build and usage instructions.

## Planned roadmap

The [Phase 12B refinement](#phase-12b) is under review. Documentation and code style are next, before Phase 13. Phase 10B follow-up work continues alongside the phases it affects. Each phase builds on the supported subset. The roadmap records planned work, with implementation status and verification recorded separately below.

| Phase | Planned work |
| --- | --- |
| 11 | [Source interface subset](#phase-11) under review |
| 12 | [Compile-time specialization subset](#phase-12) under review |
| 13 | Native-sized integers, enums, additional primitive types and conversions |
| 14 | Arrays, spans, slicing and contiguous memory |
| 15 | Strings, character encodings and string optimization |
| 16 | Delegates, function objects, lambdas and closure elimination |
| 17 | Async/await, compiler-directed continuations and asynchronous execution |
| 18 | Resource management, using statements and declarations, disposal and cleanup semantics |
| 19 | Additional modern C# language features |
| 20 | Cross-platform native optimization, interoperability and stabilization |

## Supported today

### Compiler and output

- [x] Parse and type-check multiple C# source files in one Roslyn compilation.
- [x] ~~Generate and verify target-independent LLVM IR. Emit it alone with `--ir-only` or beside an object with
  `--emit-ir`.~~
- [x] ~~Emit a host-native object file (`.o` or `.obj`) and select its path with `-o`.~~
- [x] Declare functions before emitting bodies. Mangle internal symbols and support named C imports and exports.
- [x] ~~Report C# errors, unsupported syntax or types, and code generation failures through the CLI.~~

### C# language

- [x] ~~Declare non-generic static methods in classes, including classes inside namespaces. Pass primitive parameters by
  value.~~
- [x] ~~Use `bool`, `char`, signed and unsigned integers from 8 to 64 bits, `float`, and `double`. Return `void` from a
  method.~~
- [x] ~~Write expression-bodied methods and multi-statement method bodies with nested blocks and returns.~~
- [x] ~~Declare primitive locals, assign to locals and by-value parameters with `=`, and enforce block scope and
  definite assignment through Roslyn.~~
- [x] ~~Use primitive literals, parameter references, parentheses, and unary `+` and `-`.~~
- [x] ~~Add, subtract, multiply, divide, and take integer and floating-point remainders. Unchecked integer addition,
  subtraction, and multiplication wrap on overflow.~~
- [x] ~~Apply C# numeric promotions, widen or narrow integers, convert integers to floating point, and convert between
  `float` and `double`.~~
- [x] ~~Compare primitive operands, including signed and unsigned integers and IEEE floating-point values.~~
- [x] ~~Evaluate Boolean and bitwise operators, masked shifts, and short-circuit `&&` and `||`.~~
- [x] ~~Apply compound assignments and prefix or postfix increments and decrements to locals and by-value parameters.~~
- [x] ~~Branch with `if` and `else`, iterate with `while` and `for`, and target the enclosing loop with `break` and
  `continue`.~~
- [x] ~~Accept the `unsafe` modifier without a compiler flag.~~

The smallest example is [Main0.cs](Catalyst.CCSC/Catalyst.CCSC.Tests/Programs/Main0.cs). Its parameterless `Main`
returns zero. The [corresponding test](Catalyst.CCSC/Catalyst.CCSC.Tests/Main0Tests.cs) checks the emitted object and
LLVM IR. This example uses an integer-returning entry point and can be linked externally. Direct Windows executable generation uses a parameterless void entry point as described below.

[LocalAssignments.cs](Catalyst.CCSC/Catalyst.CCSC.Tests/Programs/LocalAssignments.cs) exercises sibling scopes, chained
assignment, and numeric conversions. Its [tests](Catalyst.CCSC/Catalyst.CCSC.Tests/LocalAssignmentsTests.cs) check
IR-only output, rejected method bodies, and results from a linked native C caller.

[PrimitiveControlFlow.cs](Catalyst.CCSC/Catalyst.CCSC.Tests/Programs/PrimitiveControlFlow.cs) demonstrates the operators
and loops. Its [tests](Catalyst.CCSC/Catalyst.CCSC.Tests/PrimitiveControlFlowTests.cs) check native results,
diagnostics, loop allocation placement, and identical IR from both output modes.

## Milestone 5 — Procedures and functions

Static calls support forward references, direct and mutual recursion, overloads,
and namespace-qualified lookup. Roslyn enforces accessibility across files and
provides argument conversions. Calls preserve source evaluation order and the
existing primitive C ABI.

[Procedures.cs](Catalyst.CCSC/Catalyst.CCSC.Tests/Programs/Procedures.cs) and
[Numbers.cs](Catalyst.CCSC/Catalyst.CCSC.Tests/Programs/Numbers.cs) form one
compilation. The [procedure tests](Catalyst.CCSC/Catalyst.CCSC.Tests/ProcedureTests.cs)
link it with a C caller, parse and verify the emitted IR in a fresh LLVM context,
and check diagnostics for inaccessible, ambiguous, unsupported, and invalid calls or declarations.

## Phase 6 — Memory and pointers

- [x] Implicit unsafe contexts, typed and void pointers, multiple indirection,
  address-of, dereferencing, indexing, comparisons, conversions and pointer arithmetic.
- [x] Shared address generation for locals, reference arguments and returns,
  ref rebinding, and indirect reads, writes and updates.
- [x] Layout-dependent `sizeof`, element strides, and explicit stack allocation
  with dynamic counts or ordered initializers.
- [x] Native pointer and reference signatures, structural overload names, and
  a standalone [HelloWorld.cs](Catalyst.CCSC/Catalyst.CCSC.Tests/Programs/HelloWorld.cs)
  linked to the C runtime.

[Memory.cs](Catalyst.CCSC/Catalyst.CCSC.Tests/Programs/Memory.cs) and the
[memory tests](Catalyst.CCSC/Catalyst.CCSC.Tests/MemoryTests.cs) exercise aliasing,
unaligned storage, ref returns, overloads, evaluation order, stack lifetime,
C interoperability and rejected programs. They reparse portable IR and
evaluate pointer-size expressions under 32-bit and 64-bit layouts.

## Phase 6.5 — Native executable output and optimization

- [x] Select native optimization levels O0, O1, O2, O3, Os, and Oz.
- [x] Emit Windows x64 console executables with an explicit exported entry point and selected native import libraries.
- [x] Discover the installed Visual Studio C++ toolchain and preserve Win64 unwind information.
- [x] Include [HelloWorldWindows.cs](Catalyst.CCSC/Catalyst.CCSC.Tests/Programs/HelloWorldWindows.cs), which calls Windows APIs directly.

Local experiments produced 2 KiB Hello World and 3.5 KiB Mandelbrot executables. These are example measurements, not comprehensive verification. Compiler-generated platform support such as `__chkstk` may require explicit library linkage.

## Compiler-directed object storage

CCSC compiles source classes with primitive and reference fields, instance constructors, object initializers, and ordinary and virtual instance methods. See the Phase 10 section for single inheritance and dispatch limits. Bound reference uses determine when storage can be eliminated, split into scalars, held in an invocation or its bounded region, supplied by a caller, or represented by an immutable static object. Internal calls support borrowing and fresh factory results. The native ABI is unchanged.

[Objects.cs](Catalyst.CCSC/Catalyst.CCSC.Tests/Programs/Objects.cs) and the [memory tests](Catalyst.CCSC/Catalyst.CCSC.Tests/MemoryTests.cs) cover initializer effects, shared mutations, borrowed results, distinct identities, forwarding caller storage, loop reuse, recursion, and rejected escapes. They inspect portable IR under 32- and 64-bit pointer layouts, run native callers at O0, O2, and Oz, and inspect the import directory of a freestanding Windows x64 object example. The layout checks do not execute a 32-bit program. On the Windows x64 verification host, both an import-free object example and an empty returning entry remained alive. The object example exited successfully with explicit `ExitProcess`.

[Lifetimes.cs](Catalyst.CCSC/Catalyst.CCSC.Tests/Programs/Lifetimes.cs) exercises mixed fresh and borrowed returns, mutually recursive factories, reference reassignment, bounded chains, and closed cyclic graphs. The memory tests run the native ownership examples at O0, O1, O2, O3, Os, and Oz. They also check portable IR for selective non-atomic counts and Windows PE imports for allocator independence.

Before the bounded graph extension, the Windows x64 Release suite passed all 83 tests with .NET SDK 11.0.101. Native ownership examples ran at all six optimization levels. The 32-bit checks verified IR layout only.

### Verified scope

[Graphs.cs](Catalyst.CCSC/Catalyst.CCSC.Tests/Programs/Graphs.cs) exercises caller-owned children and alternative roots, embedded borrows, independent receivers, interior returns, static graph identity, recursive forwarding, constructor effects, nested exits and deterministic reassignment. The [language reference](docs/lang/en-US/language-reference/index.md#compiler-directed-object-storage) describes the storage proofs. The [architecture notes](docs/lang/en-US/assumptions/index.md#execution-and-memory) distinguish ownership from backing storage.

- On macOS ARM64, the Release suite went from 79 passes, two stale rejection failures and two Windows-only skips at `e254c1b` to 96 passes, zero failures and the same two skips. The fresh-child and alternative-result cases now execute natively. A constructor that wraps an input is also covered positively.
- The graph, ownership and cycle callers ran at O0, O1, O2, O3, Os and Oz. Tests exercise a million graph generations, two-slot reuse for a temporary cross-generation cycle, and 255 and 256 simultaneous owners at the byte-counter boundary. The counter boundary cases ran at O0. Negative cases cover a skipped reset, wrapping final induction updates and excessive capacity products.
- Separate local checks compared 14 exported operations against conventional .NET for 4,096 seeded inputs per optimization level. All 344,064 results matched. Eight concurrent callers exercised separate invocation storage and immutable globals at each level. This does not test mutable cross-thread sharing.
- LLVM 23.1.6 independently assembled and verified 11 portable fixture modules, verified O2 output under 32- and 64-bit layouts, and emitted i386 Linux, x86-64 Linux and Windows x64 objects from portable IR. Graphs.cs produced identical portable IR at all levels. Only macOS ARM64 executed natively.
- In separate fault-injection copies of the IR, forcing invalid count or search state reached the overflow, underflow and exhaustion branches at LLVM code-generation levels 0 and 2. The guard under observation returned a sentinel instead of executing its trap. The committed boundary tests use valid inputs.
- The empty Windows entry lowered to a single `retq` with LLVM's Windows x64 object backend. The cause of the earlier process lifetime issue remains unknown. The Hello World Windows source produced byte-identical portable IR and host Oz objects before and after this pass. The Windows PE size, imports, unwind records and termination were not retested here.

### Ownership measurements

The [benchmark](Catalyst.CCSC/Catalyst.CCSC.Tests/Programs/OwnershipBench.cs) and [native driver](Catalyst.CCSC/Catalyst.CCSC.Tests/Programs/OwnershipBench.c) compute the same two selected values and checksum in six ways. The driver checks results against the primitive version for lengths 0 through 999. Times are median CPU nanoseconds per source iteration over seven batches of 10,004,950 iterations per case, with no per-iteration instrumentation. These are local measurements on an Apple M4 Max, macOS 27.2.1, .NET SDK 11.0.101 Release apphost, LLVMSharp 23.1.5 and Apple Clang 21.0.0 linking the driver at O2. Both compilers consumed the same benchmark source. The baseline compiler was built at `e254c1b`.

| Level | Primitive | Scalar | Borrow | Factory | Shared before → after | Cycle before → after | Object bytes before → after |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| O0 | 2.235 | 2.143 | 2.907 | 2.724 | 5.969 → 2.117 | 7.010 → 7.057 | 5520 → 4408 |
| O1 | 0.587 | 0.500 | 0.467 | 0.471 | 1.072 → 0.641 | 1.102 → 1.053 | 1784 → 1512 |
| O2 | 0.599 | 0.498 | 0.477 | 0.482 | 1.072 → 0.278 | 1.105 → 0.984 | 1760 → 2536 |
| O3 | 0.585 | 0.495 | 0.491 | 0.499 | 1.006 → 0.235 | 1.099 → 1.042 | 1792 → 2544 |
| Os | 0.626 | 0.517 | 0.509 | 0.512 | 1.363 → 0.311 | 1.543 → 1.337 | 1704 → 2448 |
| Oz | 0.630 | 0.531 | 0.508 | 0.506 | 1.455 → 0.612 | 1.468 → 1.514 | 1632 → 1392 |

Primitive, Scalar, Borrow and Factory show current timings. These functions each used 24 ARM64 instructions at O2, with equivalent arithmetic and branch structure and different register assignments. None needed a stack frame. Small timing differences are sensitive to code placement and system load.

The shared case went from three 16-byte object slots and 12 counter bytes to two observed fields and two presence bits in scalar IR. LLVM removed the scalar slots. Vectorization increased O2 native stack use from 64 to 192 bytes on the long path and increased object size at O2, O3 and Os. Oz used no stack frame for this function. The cycle case retained three two-node groups, at most two surviving generations plus one under construction. Counter storage fell from 12 to 3 bytes. Its O2 and Oz native frames stayed at 112 bytes. The shared case went from two retain and four release sites to zero. The cycle case went from three retain and five release sites to three of each. These counts describe static IR sites. Execution frequency depends on input. Neither module used atomics or imported an allocator.

The linked driver remained 33,880 bytes at optimized levels and 34,008 bytes at O0. The object had no undefined symbols. The driver linked libSystem for its C harness. O2 peak driver RSS was 1,818,624 bytes for both builds. Median O2 compiler wall time over five fresh processes including IR output went from 0.41 to 0.42 seconds and median peak RSS from 145,915,904 to 147,357,696 bytes. Process RSS includes toolchain and loader costs.

Run the current benchmark on macOS from the repository root with PowerShell and the host C toolchain. To compare a baseline, repeat the loop with `$ccsc` pointing to the Release apphost built at `e254c1b`, keeping the driver and input source unchanged.

```powershell
dotnet build Catalyst.CCSC/Catalyst.CCSC.slnx -c Release
dotnet run --project Catalyst.CCSC/Catalyst.CCSC.Tests -c Release --no-build
$ccsc = "./artifacts/bin/Catalyst.CCSC/release/ccsc"
$programs = "Catalyst.CCSC/Catalyst.CCSC.Tests/Programs"
foreach ($level in "O0", "O1", "O2", "O3", "Os", "Oz") {
    $out = "./artifacts/ownership-$level"
    & /usr/bin/time -l $ccsc "$programs/OwnershipBench.cs" "-$level" --emit-ir "$out.ll" -o "$out.o"
    & /usr/bin/cc -O2 "$programs/OwnershipBench.c" "$out.o" -o $out
    & /usr/bin/time -l $out
    & /usr/bin/wc -c "$out.o" $out
    & /usr/bin/nm -u "$out.o"
    & /usr/bin/otool -L $out
}
```

### Follow-up analysis

The following changes originally had build evidence only. See the stabilization results below for subsequent verification.

- Nested field reads retain the original argument or receiver. Returned graphs can preserve those paths as embedded borrows. Recursive paths widen at repeated bound reads.
- Scalar replacement covers eligible instance methods and field-only conditional aliases. Read-only loop owners propagate required fields backwards through copies and preserve nullness without counts.
- Mutually exclusive graph members with matching layouts can reuse caller storage. Direct recursive graph forwarding can carry external borrows, including the receiver.
- Recursive forwarding and loop liveness share an iterative strongly connected component analysis. Loop liveness excludes backedges outside the construction’s control-flow component.
- A stable field on a materialized frame object can select between two generations without counters, including after a proven helper write.
- Temporary cross-generation cycles can be cut on different branches and before a `continue`. The proof tracks individual receivers and checks every repeating path.
- Integer ranges can bound variable loop starts and limits. Sequential storage for an inner graph can be reused when the outermost body clears all surviving local roots before object access. At this milestone the capacity was static.
- Interprocedural field writes use incoming identities through aliases, conditional choices and reassignment between borrows. The analysis conservatively includes all possible pairings.
- When helpers can update several stable frame fields, selection checks those fields and owning locals directly. This avoids caller counter updates from the helper. For up to 64 slots a temporary occupancy mask gives linear worst-case work. Larger regions use direct comparisons, which can take quadratic work.
- Frame storage uses transitive last uses for field stores and helper captures, including cyclic groups. Disjoint sites with matching field sequences can share storage across class types.
- A single-site loop with one surviving local root can retain a changing pair of nodes when every repeating path severs older links. A three-slot circular region protects that pair during construction without reference counts.
- Caller graphs can be built on nonrepeating loop exits. Recursive forwarding accepts field paths rooted in incoming borrows when their origins are known.
- Comparisons between proven fresh locals and aliases can fold without materializing objects. Conditional aliases can use eligible scalar instance methods.
- Immutable static graphs can share earlier roots within one class declaration, including aliases and constructor arguments.
- The portable size check combines materialized frame slots with distinct region arrays and their ownership metadata. Counter widths are shared between planning and emission.
- Reaching definitions narrow the origins of reassigned object locals and parameters before escape and capture analysis. Unmapped assignments retain the conservative binding summary.
- Last-use transfers can move ownership into a binding that covers additional regions. Only those additional regions need ordinary assignment accounting.
- Private frame, caller graph and loop group slots use a stable width ranking to reduce potential padding. This is a portable heuristic. Actual target frame sizes have not been measured for this change.
- Scalar field slots now extend through eligible multi-statement receiver methods and read-only static projections with a single object input.
- Recursive factories may borrow local frame graphs disjoint from the forwarded result. The caller frame stays live throughout the call.
- Branch comparisons refine bounds on unchanged integer inputs. A join widens to cover all incoming ranges before the compiler sizes the region.
- A local reachability walk removes unobserved reference stores, including closed cycles between stable locals. Observed components keep their links.

### Stabilization from `18eb54d`

The unchanged Release suite on macOS ARM64 passed 96 tests with two Windows-only skips. Review of the 28 commits after `a8af04b` exposed a precision defect in nested borrows. Two distinct calls to the same field reader widened as though the path were recursive. The summary now distinguishes bound reads by their call sites.

After the fix, 109 tests passed with three Windows-only skips. The differential test compiles the same Graphs and Stability sources with Roslyn for .NET and with CCSC for native execution. At O0, O1, O2, O3, Os and Oz each run matched 22 results for 4,096 seeded inputs plus three results on each of four concurrent workers (540,744 comparisons). Each level processes 2,000,006 generations per stress workload. New checks cover mask capacities 64 and 65, guarded bounds, aggregate overflow, static aliases, nested borrows, recursion, snapshots, conditional receivers, closed links and circular regions.

Run from the root with PowerShell 7.3 or later and LLVM 23 tools on PATH.

```powershell
dotnet run --project Catalyst.CCSC/Catalyst.CCSC.Tests -c Release
pwsh -NoProfile -File Catalyst.CCSC/Catalyst.CCSC.Tests/VerifyPortable.ps1
```

The independent script assembled 12 modules, verified portable IR and optimized 32-/64-bit layouts, and generated 36 objects for i386 Linux, x64 Linux and x64 Windows. Only the ARM64 macOS host executed native code. The Windows-only termination probe compares an explicit ExitProcess status with a bare void entry return under a timeout. It has not run here.

### Bounded storage and reclamation after stabilization

The Release build on macOS ARM64 had zero warnings and errors. The final suite passed 110 tests with zero failures and three Windows-only skips. Each of the six optimization levels matched .NET for 27 results on 4,096 deterministic inputs plus four results on each of four concurrent workers, or 663,648 comparisons in total. This count includes the earlier cases. The oracle uses actual .NET references and evaluates identity, mutations and digests. Physical slot selection is checked separately in IR. A digest can miss a transient error or collide. Tests also cover overlapping ownership sets, a reset inside an outer loop, packing under both layouts and rejection of an accumulating two-site chain. The 12-module LLVM check passed again.

The lifetime plan now records release criteria separately from the region's storage and maximum extent. An unchanged guarded trip count can size an invocation-local sequential region at entry. In `RuntimeLength`, O2 uses a 16-byte frame record plus 16 bytes per selected slot, from 1 to 256 slots. The assembly checks the input range before adjusting the stack. Tests include both signed extremes, the accepted maximum and early exits. A bound on representation or on the loop count cannot guarantee native stack availability.

`Changing` previously received `CCSC1002`. At each backedge, two holder locals can preserve two distinct holders and their children. A saved child can survive both holders. Selection protects those three possible child paths, even when the holders alias. One fresh slot per site gives four child slots and three holder slots, 88 bytes of ARM64 object storage. Self-links add no external paths. The same capacity suffices for any number of iterations. This proof requires an exhaustive set of local roots and one-hop fields. No recursive traversal, global registry or allocation service runs.

The empty Windows entry again compiled to a single `retq` with llc. The Windows linker path uses an explicit entry and no default libraries. Executable preparation requests unwind tables. The Windows Stability object references `__chkstk`. Cross-compilation omits the actual PE link and loader. The previously observed hang also affected an empty program, so object lifetime code alone cannot explain it. The Windows-only probe is needed to distinguish process and thread behavior from a linkage or startup defect. The cause remains open.

### Repeated measurements

Apple M4 Max, macOS 27.2.1 ARM64, .NET SDK 11.0.101, LLVM 23.1.6 and Apple clang 21.0.0. The ownership driver and sources stayed fixed across Release compiler builds. Each time is the median of seven samples of 10,004,950 iterations in ns per iteration. All checksums were 2005. The last two columns give Mach-O object and linked C driver sizes in bytes. The driver links libSystem. The ownership objects had no undefined symbols.

| Revision | Level | Primitive | Scalar | Borrow | Factory | Shared | Cycle | Object | Driver |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| e254c1b | O0 | 1.948 | 1.930 | 2.961 | 2.711 | 5.940 | 7.032 | 5520 | 34008 |
| a8af04b | O0 | 1.909 | 2.284 | 2.773 | 2.657 | 2.099 | 7.035 | 4408 | 34008 |
| 18eb54d | O0 | 2.064 | 2.116 | 1.924 | 2.710 | 1.954 | 7.019 | 4312 | 34008 |
| final | O0 | 2.263 | 2.263 | 2.221 | 2.768 | 2.105 | 7.038 | 4312 | 34008 |
| e254c1b | O1 | 0.593 | 0.494 | 0.489 | 0.489 | 1.062 | 1.042 | 1784 | 33880 |
| a8af04b | O1 | 0.596 | 0.496 | 0.478 | 0.469 | 0.639 | 1.062 | 1512 | 33880 |
| 18eb54d | O1 | 0.598 | 0.490 | 0.470 | 0.483 | 0.632 | 1.035 | 1512 | 33880 |
| final | O1 | 0.607 | 0.494 | 0.495 | 0.494 | 0.650 | 0.999 | 1512 | 33880 |
| e254c1b | O2 | 0.605 | 0.494 | 0.477 | 0.480 | 1.065 | 1.095 | 1760 | 33880 |
| a8af04b | O2 | 0.481 | 0.494 | 0.462 | 0.477 | 0.274 | 1.000 | 2536 | 33880 |
| 18eb54d | O2 | 0.528 | 0.479 | 0.488 | 0.490 | 0.283 | 0.983 | 2536 | 33880 |
| final | O2 | 0.579 | 0.504 | 0.490 | 0.496 | 0.276 | 1.005 | 2536 | 33880 |
| e254c1b | O3 | 0.587 | 0.498 | 0.487 | 0.491 | 1.050 | 1.181 | 1792 | 33880 |
| a8af04b | O3 | 0.570 | 0.497 | 0.488 | 0.483 | 0.232 | 1.026 | 2544 | 33880 |
| 18eb54d | O3 | 0.558 | 0.487 | 0.472 | 0.483 | 0.230 | 1.003 | 2544 | 33880 |
| final | O3 | 0.594 | 0.503 | 0.486 | 0.488 | 0.232 | 1.001 | 2544 | 33880 |
| e254c1b | Os | 0.592 | 0.511 | 0.515 | 0.514 | 1.330 | 1.722 | 1704 | 33880 |
| a8af04b | Os | 0.596 | 0.507 | 0.502 | 0.497 | 0.315 | 1.389 | 2448 | 33880 |
| 18eb54d | Os | 0.583 | 0.517 | 0.516 | 0.502 | 0.327 | 1.361 | 2448 | 33880 |
| final | Os | 0.616 | 0.514 | 0.506 | 0.514 | 0.315 | 1.402 | 2448 | 33880 |
| e254c1b | Oz | 0.583 | 0.515 | 0.523 | 0.522 | 1.470 | 1.444 | 1632 | 33880 |
| a8af04b | Oz | 0.626 | 0.526 | 0.522 | 0.523 | 0.648 | 1.525 | 1392 | 33880 |
| 18eb54d | Oz | 0.675 | 0.523 | 0.514 | 0.515 | 0.644 | 1.567 | 1448 | 33928 |
| final | Oz | 0.628 | 0.534 | 0.529 | 0.524 | 0.625 | 1.678 | 1448 | 33928 |

The final ownership objects match `18eb54d` byte for byte at every level. Timing variation between those revisions does not demonstrate a code generation change. At O2 the first four functions still use 24 instructions each. The shared case uses scalar snapshots in portable IR and LLVM vectorizes the long path. Relative to `e254c1b`, shared time fell from 1.065 to 0.276 ns while its long-path stack grew from 64 to 192 bytes. The cycle case retains three paired slots and three byte counts with three retain and three release blocks in IR. The number executed depends on control flow. Neither benchmark module contains atomic operations. At Oz the object grew by 56 bytes from `a8af04b` while text shrank from 868 to 864 bytes. Disassembly shows a new two-instruction outlined helper. A shorter instruction stream can still increase file size.

O2 process measurements include startup and IR output. Compiler columns are medians of five fresh processes using `/usr/bin/time -l`. Resident set sizes include the loader and harness or compiler dependencies.

| Revision | Compiler seconds | Compiler peak bytes | Driver peak bytes |
| --- | ---: | ---: | ---: |
| e254c1b | 0.41 | 145965056 | 1802240 |
| a8af04b | 0.45 | 147357696 | 1802240 |
| 18eb54d | 0.47 | 147996672 | 1818624 |
| final | 0.45 | 148111360 | 1835008 |

For the [additional driver](Catalyst.CCSC/Catalyst.CCSC.Tests/Programs/StabilityBench.c), each sample uses 1,000,045 iterations per graph case and 1,056,768 constructed nodes for even lengths 2 through 256. Values include the application work and traversal. The last two columns include the entire Stability module. Checksums matched across levels.

| Level | Window ns | Stable fields ns | Changing ns | Runtime length ns | Object bytes | Driver bytes |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| O0 | 3.847 | 7.577 | 13.824 | 4.159 | 11424 | 34936 |
| O1 | 1.536 | 2.021 | 5.922 | 1.177 | 4208 | 34280 |
| O2 | 1.117 | 1.887 | 5.350 | 1.134 | 4152 | 34280 |
| O3 | 1.536 | 2.252 | 5.857 | 1.066 | 4328 | 34280 |
| Os | 1.424 | 2.724 | 5.760 | 1.105 | 3536 | 34280 |
| Oz | 1.159 | 1.809 | 5.430 | 1.092 | 3456 | 34264 |

An intermediate version counted the holders in `Changing`. Reading the holder roots for slot selection eliminated three counter bytes. At O2 the function frame dropped from 144 to 128 bytes, module size from 4,424 to 4,152 bytes and time from 7.963 to 5.350 ns per iteration. This comparison applies to the bounded graph fixture. The Windows Hello World fixture retained byte-identical IR, 1,072-byte host Oz objects and 796-byte Windows x64 objects from llc at all four revisions. PE size, imports and execution remain unverified here.

Reuse the PowerShell benchmark loop above for each compiler, keeping the current input and driver paths. To reproduce the historical builds and additional measurements on this host, run from the repository root after the Release build.

```powershell
foreach ($revision in "e254c1b", "a8af04b", "18eb54d") {
    $root = "./artifacts/stable/$revision"
    New-Item -ItemType Directory -Force -Path $root | Out-Null
    git archive -o "$root/source.tar" $revision Catalyst.CCSC
    tar -xf "$root/source.tar" -C $root
    dotnet build "$root/Catalyst.CCSC/Catalyst.CCSC" -c Release
    # Use "$root/artifacts/bin/Catalyst.CCSC/release/ccsc" for the ownership loop.
}
$ccsc = "./artifacts/bin/Catalyst.CCSC/release/ccsc"
$programs = "Catalyst.CCSC/Catalyst.CCSC.Tests/Programs"
foreach ($level in "O0", "O1", "O2", "O3", "Os", "Oz") {
    $out = "./artifacts/stability-$level"
    & $ccsc "$programs/Stability.cs" "-$level" -o "$out.o"
    & /usr/bin/cc -O2 "$programs/StabilityBench.c" "$out.o" -o $out
    & $out
    & /usr/bin/wc -c "$out.o" $out
    llvm-objdump -d "$out.o"
}
```

### Pre-heap acceptance from `cc532af`

The unchanged revision passed 110 tests. The acceptance build and a separate clean source archive each passed 112 with zero failures and three Windows-only skips. Both built without warnings or errors. Verification used Release builds on Apple M4 Max, macOS 27.2.1 ARM64 with .NET SDK 11.0.101, LLVM 23.1.6 and Apple clang 21.0.0. The earlier stabilization numbers above are historical.

- Native code at O0, O1, O2, O3, Os and Oz matched .NET for 32 results on each of 4,096 inputs and five results on each of four concurrent workers per level. That gives 786,552 comparisons. Each level also checked 16 seeds at every prefix from 1 through 255 against an independent integer model of aliasing, redirection and retained generations, or 24,480 additional checks. The model encodes three generation IDs without collisions in this range. Longer workloads use identity assertions and accumulated results.
- [Reachability.cs](Catalyst.CCSC/Catalyst.CCSC.Tests/Programs/Reachability.cs) adds helper mutation, independently retained interior references, mutual cycles, borrowed inputs, temporary references during root replacement, a narrow signed bound and a computed extent with a side effect. The graph stress case executes 2,000,006 iterations per optimization level across four independent invocations. The full suite retains the earlier recursion, reentry, count boundaries, capacity overflow, alias transfer and negative cases. An accumulating two-site chain through a helper is still rejected.
- Independent LLVM tools assembled and verified 13 portable modules, optimized and verified both pointer layouts, and emitted 39 objects targeting Linux i386, Linux x64 and Windows x64. The [verification script](Catalyst.CCSC/Catalyst.CCSC.Tests/VerifyPortable.ps1) and Release commands above reproduce these checks. Only macOS ARM64 was available for native linking and execution.
- The Windows loader question remains open. The empty entry still lowers to a single return. The x64 Reachability object includes unwind records and references `__chkstk`. The Windows Hello World input still produces identical portable IR, a 1,072-byte host Oz object and a 796-byte x64 Windows object from llc. Its Windows object references GetStdHandle, WriteFile and ExitProcess. No PE size, linked imports, loader behavior or process status was verified here. Run the complete Release suite on native Windows x64 with MSVC and the Windows SDK. `WindowsEntryTermination` checks explicit status 37 and then a bare return under a timeout. No CRT startup or implicit exit call was added.

#### Reclamation and storage audit

`Topology` previously failed with `CCSC1002`. The old one-hop proof could not account for paths through a bucket to a mutually linked pair. The planner now rejects the path proof when any potentially cross-generation edge can lead back to its holder. It enumerates the remaining simple paths from live local roots, including saved interior objects. Each shared prefix is evaluated once before the body can overwrite a binding. Null and foreign holders are excluded before dereference. The emitter maps observed references to slot indices separately. A single survivor path can use the same direct comparison as a single owning local.

Each of two anchors can retain one bucket and one pair, and a saved peer can keep a third pair alive. The conservative upper bound is ten prior objects plus four under construction. The prefix model reached eight retained objects after an iteration in the sampled inputs. The implementation reserves three anchor and three bucket slots and four slots per side of the pair. This is 176 bytes of object storage on ARM64. At most seven guarded path loads and fourteen candidate probes are needed per iteration. No recursive traversal, counts, atomic operations or persistent mark bits are emitted. Aliases share occupancy bits. Selection occurs before temporary borrows can lose their roots. Pressure-only deferral would require tracking free slots or retaining additional temporary roots.

The planner now validates capacity, path selection, extent and window consistency before lowering. The audit found conservative rejection of valid graphs and missed opportunities for dynamic sizing. No wrong native result was reproduced. A computed, invariant int local can size a bounded region at the loop preheader. The side-effecting computation runs once. A promoted narrow parameter and a reversed strict comparison are also supported. `Computed` uses one to 255 slots of 16 bytes plus a 16-byte frame record at O2. The maximum is checked before lowering. This does not guarantee space on a particular stack.

The existing source divisions keep the fixed-point summaries, loop proofs and layout checks together in ObjectPlan. The new graph analysis is a separate method there. The backend handles root loads, membership, acquisition and slot reuse. A file split would have exposed shared internal flow state without changing that contract. The [architecture notes](docs/lang/en-US/assumptions/index.md#additional-backing-storage) describe where an additional provider could participate.

#### Acceptance measurements

The same source and C drivers were compiled against both revisions on the host above. Times are median CPU ns per iteration over seven batches. Each ownership batch has 10,004,950 iterations. Each graph batch has 1,000,045 iterations. The computed case sums work over 8,192 calls cycling through counts 1 to 255. The C drivers link libSystem. The CCSC host objects have no undefined symbols. Object and executable sizes are bytes. Output filenames can affect linked file sizes.

The ownership columns list primitive, scalar, borrow, factory, shared and cycle. The stability columns list window, stable fields, changing and runtime length. Object files matched byte for byte at all six levels on both workloads. Consequently timing differences in this table do not establish a compiler regression or speedup. At O2 the first four ownership functions still have 24 instructions each.

| Workload | Level | cc532af ns | Acceptance ns | Object | Driver |
| --- | --- | --- | --- | ---: | ---: |
| OwnershipBench | O0 | 1.862, 2.032, 2.055, 2.683, 2.049, 6.958 | 2.344, 2.180, 1.958, 2.626, 1.998, 6.994 | 4312 | 34024 |
| OwnershipBench | O1 | 0.513, 0.473, 0.468, 0.468, 0.618, 1.278 | 0.521, 0.471, 0.472, 0.479, 0.642, 1.071 | 1512 | 33896 |
| OwnershipBench | O2 | 0.511, 0.466, 0.468, 0.466, 0.271, 0.964 | 0.482, 0.467, 0.473, 0.478, 0.274, 1.066 | 2536 | 33896 |
| OwnershipBench | O3 | 0.489, 0.462, 0.469, 0.467, 0.223, 0.990 | 0.493, 0.456, 0.453, 0.471, 0.225, 0.998 | 2544 | 33896 |
| OwnershipBench | Os | 0.529, 0.487, 0.484, 0.494, 0.313, 1.393 | 0.527, 0.494, 0.499, 0.499, 0.312, 1.376 | 2448 | 33896 |
| OwnershipBench | Oz | 0.611, 0.519, 0.498, 0.501, 0.619, 1.682 | 0.555, 0.498, 0.506, 0.506, 0.625, 1.637 | 1448 | 33944 |
| Stability | O0 | 3.856, 7.788, 13.711, 4.060 | 3.862, 7.274, 13.612, 4.224 | 11424 | 34944 |
| Stability | O1 | 1.157, 1.721, 5.589, 1.083 | 1.114, 1.752, 5.307, 1.066 | 4208 | 34288 |
| Stability | O2 | 1.143, 1.824, 5.597, 1.091 | 1.216, 2.065, 5.449, 1.091 | 4152 | 34288 |
| Stability | O3 | 1.202, 2.048, 5.398, 0.978 | 1.162, 1.980, 5.454, 0.963 | 4328 | 34288 |
| Stability | Os | 1.142, 2.288, 5.216, 1.104 | 1.318, 2.457, 5.851, 1.090 | 3536 | 34288 |
| Stability | Oz | 1.159, 1.955, 5.594, 1.129 | 0.977, 1.903, 4.992, 1.052 | 3456 | 34272 |

The [new driver](Catalyst.CCSC/Catalyst.CCSC.Tests/Programs/ReachabilityBench.c) measures complete workloads including the actual mutations and reads. Topology had no executable baseline. The values do not isolate collector latency.

| Level | Topology | Mixed roots | Single root | Computed | Object | Driver |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| O0 | 24.487 | 12.551 | 6.247 | 3.976 | 6992 | 34192 |
| O1 | 7.992 | 2.632 | 2.494 | 1.077 | 2784 | 33904 |
| O2 | 7.694 | 2.686 | 2.202 | 1.031 | 2728 | 33904 |
| O3 | 7.766 | 2.614 | 2.180 | 1.001 | 2856 | 33904 |
| Os | 8.432 | 3.014 | 2.121 | 0.965 | 2720 | 33904 |
| Oz | 8.114 | 2.687 | 2.157 | 1.554 | 2656 | 33936 |

O2 disassembly gives 272 instructions and a 240-byte frame for Topology, 119 and 144 bytes for MixedRoots, 87 and 96 bytes for SingleRoot, and 32 instructions for Computed. SingleRoot uses two slots per site without a search loop. MixedRoots switches between a caller borrow and region storage. The narrow bound fixture is also in the object. The compiler columns below use medians over five fresh O2 processes including IR output. Driver RSS includes the harness.

| Input | Revision | Compiler seconds | Compiler peak bytes | Driver peak bytes |
| --- | --- | ---: | ---: | ---: |
| OwnershipBench | cc532af | 0.41 | 147161088 | 1818624 |
| OwnershipBench | Acceptance | 0.41 | 147177472 | 1818624 |
| Stability | cc532af | 0.49 | 157958144 | 1802240 |
| Stability | Acceptance | 0.49 | 158089216 | 1818624 |
| Reachability | Acceptance | 0.47 | 151945216 | 1818624 |

Reproduce from the repository root after the Release build. Use the same PowerShell environment as the LLVM verification. Each driver calculates its own seven-sample median. Repeat the timed O2 compiler invocation five times for the process comparison.

```powershell
$ErrorActionPreference = "Stop"
$PSNativeCommandUseErrorActionPreference = $true
$d = "artifacts/accept"
$programs = "Catalyst.CCSC/Catalyst.CCSC.Tests/Programs"
$compiler = "artifacts/bin/Catalyst.CCSC/release/ccsc"
New-Item -ItemType Directory -Force "$d/base" | Out-Null
git archive -o "$d/base.tar" cc532af Catalyst.CCSC
tar -xf "$d/base.tar" -C "$d/base"
dotnet build "$d/base/Catalyst.CCSC/Catalyst.CCSC.slnx" -c Release
foreach ($level in "O2", "Oz", "O0", "O1", "O3", "Os") {
    foreach ($case in "OwnershipBench", "Stability", "Reachability") {
        $driver = if ($case -eq "OwnershipBench") { "$case.c" } else { "${case}Bench.c" }
        foreach ($version in "base", "new") {
            if ($version -eq "base" -and $case -eq "Reachability") { continue }
            $ccsc = if ($version -eq "base") { "$d/base/$compiler" } else { $compiler }
            $out = "$d/$version-$case-$level"
            & /usr/bin/time -l $ccsc "$programs/$case.cs" "-$level" --emit-ir "$out.ll" -o "$out.o"
            & /usr/bin/cc -O2 "$programs/$driver" "$out.o" -o $out
            & /usr/bin/time -l $out
            & /usr/bin/wc -c "$out.o" $out
            llvm-objdump -d "$out.o" > "$out.asm"
        }
        if ($case -ne "Reachability") {
            & /usr/bin/cmp "$d/base-$case-$level.o" "$d/new-$case-$level.o"
        }
    }
}
```

### Pre-heap scope and limits

| Boundary | Consequence |
| --- | --- |
| Analysis precision | A repeated borrow path widens. Conditional writes lose correlations between inputs. Reference fields can retain historical writes even when a later store replaces them. Recursive forwarding excludes graphs that may reach the overwritten destination and unresolved field origins. A diagnostic can therefore reject a safe program. |
| Capacity | A retained chain of unknown length has no general finite bound. The [non-replayable stream example](docs/lang/en-US/language-reference/index.md#limits-of-bounded-storage) demonstrates a genuine need for growable or external storage. A specific chain may admit a stronger proof. |
| Reclamation | Closed groups, proven generation windows and observed multi-level graphs support cycles. Dense graphs can generate many simple paths and excessive compile-time and native code costs. Arbitrary changing graphs have no dynamic reachability collector. A collector could free dead nodes within a bounded region only when the compiler can establish all external roots and sufficient live capacity. |
| Platform | A portable size bound cannot establish available thread stack space. Recursion still needs call frames. Runtime extents without a static maximum need an approved backing source, safe extent and failure policy. |
| Language and runtime | Mutable cross-thread publication, finalizers and exception cleanup have no supported contract. The private region policies assume thread confinement. |
| Verification | Windows process termination remains unresolved. Cross-target objects and layout checks do not establish native behavior. |

A temporary tree whose nodes die with a call can use frame storage. A bounded tree returned by a factory can use a caller destination. A recursive rebuild that may still borrow that destination has an unresolved lifetime hazard. A traversal that follows an unproven nullable link lacks a safe dereference proof. A bounded collection with opaque updates may have enough slots but lack a complete root map. None of those failures establishes a need for more bytes. Conversely, an independently retained mutable result that must survive every available activation needs another owner with sufficiently long-lived backing. Publishing it through a native interface would separately require an ABI and release contract.

Heap work was deferred at this milestone. The next section records the subsequent implementation. The analysis and storage decisions are described in the [architecture notes](docs/lang/en-US/assumptions/index.md#execution-and-memory).

## On-demand heap storage from `cc4af57`

CCSC now selects native backing for a subset of graphs that retain construction history. The [language reference](docs/lang/en-US/language-reference/index.md#dynamic-object-storage) describes eligibility and [compiler reference](docs/lang/en-US/compiler-reference/index.md#dynamic-storage-linkage) specifies the portable provider contract. The [architecture notes](docs/lang/en-US/assumptions/index.md#additional-backing-storage) describe lifetime and storage responsibilities.

### Selection and limitations

A cross-iteration edge that can return to its holder can keep many generations live. Existing elimination, scalar, caller, frame and bounded reuse proofs run first. For supported outermost loops the remaining choice is one lazy allocation for a proven exact indexing range or a series of nonmoving blocks for incremental construction. The exact case uses the original induction variable. A positive lower-bound guard that leaves the whole positive int range can still select dynamic storage. A later direct update of the limit outside the loop no longer forces incremental growth. Escaped limits still prevent that optimization.

A local graph needs an observable reference after the loop and a common release scope. An eligible factory can return an independently allocated chain to a nonrepeating call site. The receiving invocation owns the backing even after it loses the original root. Each normal exit evaluates its result before releasing its owned blocks. Null owner cells make skipped calls safe. No per-object ownership metadata, independent counts or cycle collector is required for these lifetimes. Shared aliases, cyclic components and references into longer-lived storage remain valid through that scope.

This milestone does not provide arbitrary individual release, an unbounded reference-count representation or general dynamic cycle collection. Repeated receiving sites, forwarding a transferred result, unresolved escapes and several nested or multi-site factory cases remain conservative errors. Some programs can retain unreachable nodes until the owning call exits. An invocation that never exits cannot rely on scope release to recycle them. Additional providers cannot replace missing lifetime proofs. Mutable cross-thread ownership, composite native object signatures, finalizers and exceptions remain unsupported.

Allocation failure, an unrepresentable extent and a reported Windows release failure take an isolated terminal trap path. The process does not recover or unwind. A permanent failure policy remains an owner decision. A recoverable alternative would need explicit semantics for signaling failure and disposing partially constructed regions without repeating effects. No public allocation API was added.

### CATMMLIB investigation

Reviewed the [Catalyst Core sources at a96b6bc](https://github.com/catalystui/lib-core-c/tree/a96b6bc), including the public and internal headers, common allocator, Win32, Darwin and Linux backends, API reference, correctness tests and performance driver. The Apache-2.0 implementation separates backing from policy. Its power-of-two classes, partially filled lists, lazy slots, reusable free slots and surplus-empty-slab release serve clients that can release and resize individual allocations. Its platform paths include the process heap, Mach VM and anonymous mappings.

CCSC already knows the target stride and release scope. It uses lazy slot initialization and direct acquisition without copying Core source, importing CATMMLIB or maintaining global size classes. A process allocator handles cross-thread allocator safety. For a common lifetime, growing per-site blocks avoid allocator lookup per node, in-place resize requirements and synchronization between unrelated invocations. Individual VM mappings would impose page granularity even for small graphs. The experiments below compare direct allocation with a local CATMMLIB build. They do not establish a universally fastest provider.

### Verification

- The unchanged baseline passed 112 tests. Final Release builds from the checkout and a clean source archive produced zero warnings and errors. Each suite passed 131 tests with zero failures and three Windows-only skips. The new tests include target binding, unused private allocation, a positive range guard, rejected transfers and [native input reversal](Catalyst.CCSC/Catalyst.CCSC.Tests/Programs/HeapInput.cs).
- Native execution on Apple M4 Max, macOS 27.2.1 ARM64, covered O0, O1, O2, O3, Os and Oz. The [heap fixture](Catalyst.CCSC/Catalyst.CCSC.Tests/Programs/Heap.cs) added 172,032 deterministic .NET comparisons across seven results and 4,096 inputs at each level. Including the previous 786,552 gives 958,584 .NET comparisons plus 24,480 independent graph-model checks. Four concurrent workers each exercised both allocation paths. A separate native callback driver verified each of one million non-replayable values in reverse order per level.
- [VerifyHeap.ps1](Catalyst.CCSC/Catalyst.CCSC.Tests/VerifyHeap.ps1) redirects only a private copy of portable IR to a [guarded provider](Catalyst.CCSC/Catalyst.CCSC.Tests/Programs/HeapProvider.c). LLVM O0 and O2 each checked 4,096 lengths and 12 injected allocation failures including partial growth. Checks include alignment, guard bytes, exact requested sizes, expected acquisition counts, release-family membership and zero outstanding allocations after normal exits. On injected failure the harness intercepts the trap and disposes the abandoned test blocks. Production never returns from that path. A separate LLVM 23 AddressSanitizer run on instrumented IR and provider also passed.
- Independent LLVM assembly and verification covered 16 modules, two pointer layouts and 48 cross-target objects for i386 Linux, x64 Linux and x64 Windows. These objects come from portable IR and can still reference the portable provider names. Separate tests verify the bound Windows x64 and 32-/64-bit Unix IR. Native Windows and Linux linking and execution were unavailable. Windows entry termination remains unresolved. The committed test was skipped. Windows executable linkage still uses an explicit entry, no default CRT, stack probing and unwind information.
- All 24 pairs of portable IR and host objects for OwnershipBench, Stability, Reachability and HelloWorldWindows matched `cc4af57` byte for byte at all six levels. The Windows example's host Oz object remained 1,072 bytes. No current PE size or Windows loader result is claimed. Heap-free regression checks also cover primitive code, local objects, bounded regions, factory graphs and an unreachable private builder.

### Heap measurements

.NET SDK 11.0.101, LLVM 23.1.6, Apple clang 21.0.0. Native drivers used `cc -O2` and libSystem. The [small module](Catalyst.CCSC/Catalyst.CCSC.Tests/Programs/HeapExtent.cs) has one exported exact-chain method. The full module contains the seven heap workloads and internal helpers. Sizes below are bytes. Instruction counts are static ARM64 instructions across each object. Linked sizes include the [C driver](Catalyst.CCSC/Catalyst.CCSC.Tests/Programs/HeapBench.c). Timing columns show the full driver in ns per constructed node at 32,768 nodes per call.

| Level | Small object | Instructions | Small driver | Full object | Instructions | Full driver | Exact ns | Growing ns |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| O0 | 1104 | 90 | 33736 | 6312 | 1050 | 34152 | 3.740 | 4.801 |
| O1 | 632 | 50 | 33736 | 3232 | 614 | 34008 | 1.636 | 1.801 |
| O2 | 616 | 45 | 33736 | 2936 | 545 | 34008 | 1.647 | 1.774 |
| O3 | 632 | 50 | 33736 | 2976 | 555 | 34008 | 1.633 | 1.801 |
| Os | 616 | 45 | 33736 | 2904 | 537 | 34008 | 1.894 | 2.039 |
| Oz | 592 | 39 | 33736 | 3088 | 476 | 34280 | 1.948 | 2.042 |

The small O2 object contained 180 bytes of text, two branch relocations and no data sections. Its only undefined symbols were malloc and free. Full O2 object inspection and the linker map showed the same backing symbols and no embedded pool or collector. O2 compiler wall time and peak RSS over five fresh invocations including IR output had medians of 0.60 s and 140,738,560 bytes for the small input and 0.71 s and 150,536,192 bytes for the full input.

The following local samples use seven batches of 1,048,576 nodes at each length. Values are medians in ns per node. The C control uses the same layouts and strategies, with either malloc/free or the existing local Apple ARM64 release archive of CATMMLIB. The NativeAOT comparison compiles the same Heap.cs with a stub for the export attribute and a Stopwatch driver. It uses conventional individual managed objects and GC. C-based drivers measure process CPU time and NativeAOT measures elapsed time. The executables contain different drivers, and the measurements include construction, traversal and any reclamation during the timed work. Small differences are inconclusive.

| O2 or Release | Exact 1 | Growing 1 | Exact 32,768 | Growing 32,768 | Executable bytes | Peak RSS bytes |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| CCSC | 20.152 | 20.496 | 1.647 | 1.774 | 34,008 | 2,883,584 |
| C | 20.076 | 20.950 | 1.718 | 1.792 | 33,808 | 4,161,536 |
| C with CATMMLIB | 12.221 | 15.050 | 3.434 | 3.027 | 34,392 | 2,818,048 |
| .NET NativeAOT | 5.987 | 5.925 | 8.130 | 7.915 | 1,450,776 | 20,217,856 |

The pool and managed alternatives were faster for the single-node samples. For the larger lists, compiler-selected regions approached the C control and reduced acquisition frequency. An exact 32,768-node list uses 786,432 bytes in one request. Growth uses 16 requests with 65,535 slots and 128 bytes of links, or 1,572,968 requested bytes. Capacity is nearly twice the live payload immediately after this growth step. This tradeoff preserves identity without copying. No heap workload in this group emits reference-count updates or atomic ownership operations.

A separate macOS provider probe recorded 786,432 and 1,662,960 aggregate usable bytes respectively via malloc_size. The median interval from entering the first release through the last free over 1,001 calls was 166 and 875 ns respectively, including timing overhead. Single-node requests were 24 and 32 bytes, both rounded to 32 by the allocator, with a 41 ns median release interval. These samples measure request slack and allocator rounding. They do not measure external fragmentation, allocator-private bookkeeping or tail latency.

### Reproduction

Run on macOS ARM64 from the repository root with PowerShell 7.3 or later, the host C toolchain and LLVM 23 on PATH. The guarded provider fixture expects the tested 64-bit layout. The optional C control can also be built with `-DCATMM`, the Core include and generated configuration directories, and a compatible libcatmm archive. Core is unnecessary for CCSC builds and generated applications.

```powershell
$ErrorActionPreference = "Stop"
$PSNativeCommandUseErrorActionPreference = $true
$tests = "Catalyst.CCSC/Catalyst.CCSC.Tests"
$programs = "$tests/Programs"
$d = "artifacts/heap"
$compiler = "artifacts/bin/Catalyst.CCSC/release/ccsc"
New-Item -ItemType Directory -Force $d | Out-Null
dotnet build Catalyst.CCSC/Catalyst.CCSC.slnx -c Release
dotnet run --project $tests -c Release --no-build
pwsh -NoProfile -File "$tests/VerifyPortable.ps1"
pwsh -NoProfile -File "$tests/VerifyHeap.ps1"
foreach ($level in "O0", "O1", "O2", "O3", "Os", "Oz") {
    foreach ($inputName in "Heap", "HeapExtent") {
        $small = $inputName -eq "HeapExtent"
        $tag = if ($small) { "tiny" } else { "heap" }
        $extra = @()
        if ($small) { $extra += "-DEXACT_ONLY" }
        $out = "$d/$tag-$level"
        & /usr/bin/time -l $compiler "$programs/$inputName.cs" "-$level" --emit-ir "$out.ll" -o "$out.o"
        & /usr/bin/cc -O2 @extra "$programs/HeapBench.c" "$out.o" "-Wl,-map,$out.map" -o $out
        & /usr/bin/time -l $out
        & /usr/bin/wc -c "$out.o" $out
        llvm-objdump -d -h -r "$out.o" > "$out.inspection"
        & /usr/bin/nm -u "$out.o"
        & /usr/bin/otool -L $out
    }
}
& /usr/bin/cc -O2 -DREFERENCE_C "$programs/HeapBench.c" -o "$d/C"
& /usr/bin/time -l "$d/C"
```

## Independent heap lifetimes from `e2d6c12`

CCSC can retire nodes within a running invocation. The [language reference](docs/lang/en-US/language-reference/index.md#independent-node-lifetimes) describes the supported subset, the [architecture notes](docs/lang/en-US/assumptions/index.md#independent-reclamation) explain the proof and the [compiler reference](docs/lang/en-US/compiler-reference/index.md#dynamic-storage-linkage) describes metadata and provider linkage.

### Storage and ownership

- Existing bounded reuse proofs run first. For a closed, single-site local graph with replacement, CCSC can choose unique ownership, counted immutable links or local tracing of mutable links. The compiler uses Roslyn operations, local roots and capture summaries. Direct pushes can move ownership into the successor field. Pop and last-owner release walk chains iteratively. Only counted nodes have a trailing counter. Counts are thread-confined and checked.
- Tracing uses two links in each allocation, one for enumeration and one for marking and worklist traversal. It runs at construction loop entry under allocation pressure. Each sweep grants one allocation plus one per survivor. The traversal uses no recursive native calls or separately allocated worklist. Root discovery excludes unproven incoming references. Marking can be delayed after a sudden drop in the live set.
- Repeated clears can enable a private same-site free list. CATMMLIB's lazy slots and reusable storage informed the choice. CCSC knows the layout and invocation, so this path needs no shared slab, size-class lookup or locks. The 512-byte limit on idle requests is a tuning choice using conservative layout bounds. The compiler acquires storage lazily, returns surplus blocks and drains the cache on normal exit. No Core source or dependency was added.
- Direct factory forwarding propagates compatible ownership through recursive and mutually recursive calls. A repeated receiving site can own a fresh region per iteration when no reference can cross iterations. Break, continue, return and fallthrough retire the correct cells. Two previous rejection cases now have positive coverage. Carried aliases and indirect re-export without a proven destination remain negative cases.

### Verification recorded during development

The baseline passed 131 tests. The expanded Release suite passed 135 with zero failures and three Windows-only skips on macOS ARM64. [Independent.cs](Catalyst.CCSC/Catalyst.CCSC.Tests/Programs/Independent.cs) adds five results for 4,096 inputs at each of O0, O1, O2, O3, Os and Oz. The resulting 122,880 additional comparisons bring the .NET total to 1,081,464 alongside 24,480 existing independent graph-model checks. The new graph cases use .NET as their oracle. Four simultaneous native workers exercised private allocation and reclamation. Counter selection was checked across the byte-to-word boundary in IR.

The guarded provider at O0 and O2 and an LLVM 23 AddressSanitizer run passed 4,096 lengths and 43 injected failures. The following peak outstanding requests were identical at 1,024 and 1,048,576 iterations. They include cache entries, payload and CCSC metadata. Allocator rounding, internal metadata and externally fragmented memory are excluded.

| Workload | Acquisitions at 1,048,576 | Peak requested bytes | Per-node overhead on this target |
| --- | ---: | ---: | --- |
| Unique chain | 26 | 416 | None |
| Shared tail | 16 | 272 | 1 byte |
| Mutable cycles | 7 | 224 | 16 bytes |
| Repeated forwarded region | 2,228,224 | 136 | 8 bytes per block |

A separate instrumented IR copy recorded 950,246 unique slot reuses, 983,040 shared retains and 2,031,616 shared decrements. The cyclic workload ran 262,145 sweeps, visited 786,433 marked nodes and retired 1,048,572 nodes before final cleanup. These counts describe the seeded workloads only. All normal exits balanced provider requests and releases. Provider release does not guarantee immediate physical page return.

Independent LLVM verification covered 17 modules at both pointer widths and 51 objects across i386 Linux, x64 Linux and x64 Windows. Native linking and execution remain unverified on Windows and Linux. The Windows entry probe still lowers to a bare return or an explicit call to ExitProcess with 37 in ECX. The loader and termination question remains open.

### Performance and regressions

The measurement setup matches the preceding heap section on Apple M4 Max, macOS ARM64, .NET SDK 11.0.101, LLVM 23 and Apple clang with the host C driver at O2 and libSystem. All 42 combinations of seven fixtures and six optimization levels matched the baseline byte for byte in portable IR and host objects. Fixtures were OwnershipBench, Stability, Reachability, HelloWorldWindows, Heap, HeapInput and HeapExtent. O2 reruns of primitive, scalar, borrow and factory took 0.694–0.698 ns per iteration against 0.692 previously. Stability changing took 7.959 vs 7.823 and Reachability topology took 9.243 vs 9.301. Exact and growing retained lists at 32,768 nodes took 1.671 and 1.864 ns per node vs 1.633 and 1.801. Timing differences on identical objects are inconclusive.

For the three independent workloads the same input was compiled with both revisions. The driver reports median CPU ns per source iteration across seven batches of 1,048,576 iterations with seed 1847. Direct release was an intermediate implementation before free-list reuse. The C controls implement the unique case. NativeAOT uses a separate .NET 11 Release speed build and elapsed Stopwatch time. Checksums agreed. The controls use different drivers and allocation policies.

| Implementation | Unique | Shared | Cycles |
| --- | ---: | ---: | ---: |
| Baseline collective | 1.213 | 1.545 | 1.463 |
| Intermediate direct release | 16.408 | 20.555 | 22.673 |
| Independent with reuse | 1.949 | 2.837 | 4.824 |
| C malloc/free | 15.705 | — | — |
| C with local CATMMLIB archive | 11.043 | — | — |
| NativeAOT elapsed | 4.469 | 5.996 | 6.677 |

The baseline retained construction history. Independent reuse reduced peak process RSS from 21,282,816 to 1,835,008 bytes at a cost in CPU time. The three-function O2 object grew from 1,416 to 2,264 bytes and from 224 to 415 ARM64 instructions. Both linked drivers occupied 33,832 bytes. The final object referenced only malloc and free. A single compiler run including IR output took 0.67 s and 146,014,208 peak RSS bytes vs 0.64 s and 145,915,904. These samples do not establish a compiler performance trend. Separate tail latency, external fragmentation and allocator internals were not measured.

Use the Release, portable and provider commands above. For the common benchmark subset, run the following from the repository root with the same toolchain. Point `$compiler` at each built revision while keeping the current inputs. The subset omits later methods that require new transfer proofs.

```powershell
$programs = "Catalyst.CCSC/Catalyst.CCSC.Tests/Programs"
$compiler = "artifacts/bin/Catalyst.CCSC/release/ccsc"
$d = "artifacts/lifetimes"
New-Item -ItemType Directory -Force $d | Out-Null
$source = Get-Content -Raw "$programs/Independent.cs"
$source = $source.Substring(0, $source.IndexOf("    private static int Read(")) + "}"
$source = $source.Remove($source.IndexOf("internal sealed class Branch"), $source.IndexOf("public static class Independent") - $source.IndexOf("internal sealed class Branch"))
Set-Content -Encoding utf8NoBOM "$d/local.cs" $source
& /usr/bin/time -l $compiler "$d/local.cs" -O2 --emit-ir "$d/local.ll" -o "$d/local.o"
& /usr/bin/cc -O2 -DINDEPENDENT "$programs/HeapBench.c" "$d/local.o" -o "$d/local"
& /usr/bin/time -l "$d/local"
& /usr/bin/cc -O2 -DINDEPENDENT -DREFERENCE_C "$programs/HeapBench.c" -o "$d/direct"
& "$d/direct"
```

### Remaining boundaries

Independent reclamation requires one proven local domain. Arbitrary mixed-provider graphs, dynamic owners escaping across iterations, mutable publication, unrestricted constructors and independent retirement across several communicating sites remain outside this proof. Eligible collective regions can retain disconnected nodes through scope exit. A perpetual invocation using that policy cannot assume bounded memory. Unsafe transfers remain diagnostics. Allocation and counter failures use the interim trap path. Permanent failure semantics and any mutable cross-thread ownership protocol still require owner decisions.

## Integrated ownership and reclamation from `bcf93b0`

### Scope and audit

The [planner](Catalyst.CCSC/Catalyst.CCSC/Frontend/SourceCompiler.cs) maps allocation sites and owning bindings to independent domains. The [emitter](Catalyst.CCSC/Catalyst.CCSC/Backend/MethodEmitter.Memory.cs) selects private state per domain and specializes release by policy. This keeps the existing portable acquire/release contract and avoids runtime provider dispatch. The [architecture notes](docs/lang/en-US/assumptions/index.md#independent-reclamation) describe the proofs, storage responsibilities and Phase 7 dependencies.

- Disjoint chains can share idle slots. Distinct layouts in a method can use independent unique, counted, traced and collective policies. Branching immutable nodes have checked 64-bit ownership counts. Their dead count words link pending nodes during iterative release. Duplicate edges each contribute one owner.
- Mutable graphs can span several layouts and construction sites. A shared sweep drains typed worklists. Stable incoming frame fields and supported summarized helper writes participate in root discovery. Earlier invocation-owned results can back outgoing borrows.
- A fresh factory result can replace a single loop-carried owner. The old graph stays alive through argument evaluation and construction. An extra owner cell prevents destination overwrite. A second carried alias still prevents this proof.
- The integration audit addressed three hazards. A second allocation before a safe point could wrap the remaining trace budget, so it now saturates at zero. A declaration inside an outer loop could lose its previous chain upon re-entry, so scope exits retire it. Frame packing now excludes observed incoming holders and borrowed frame sites. Simpler domains retain the original emission order.
- The initial multi-layout lowering issued 2,097,152 native requests for 1,048,576 iterations. Sharing maximum-stride blocks among compatible layouts reduced that to 30 requests, increasing peak outstanding requests from 1,080 to 1,200 bytes. Eliminating redundant drops of initially null fields reduced the integration O2 object from 10,072 to 9,696 bytes.

### Acceptance evidence

The baseline Release run passed 135 tests. A clean source archive of the final implementation built without warnings or errors and passed 137 tests with zero failures and three Windows-only skips. The new [integration workloads](Catalyst.CCSC/Catalyst.CCSC.Tests/Programs/Integration.cs) added nine results per input for 4,096 seeded inputs at O0, O1, O2, O3, Os and Oz on macOS ARM64. The cumulative total was 1,302,648 matching .NET comparisons. The existing 24,480 independent graph-model checks remain separate. Four native workers exercised simultaneous invocations. A million-node graph with two edges per predecessor was retired on both replacement and exit at O0. The negative suite rejects a second surviving alias during factory replacement.

The guarded provider ran at O0 and O2. A separate LLVM 23 AddressSanitizer build instrumented the IR and provider. All passed 151 allocation failures and injected counter underflow and overflow. An independent model of the hub/spoke graph checked the number of visited, preserved and discarded nodes at each sweep over 64 seeds of 4,096 iterations. The model tracks the current chain and the prefix retained through an interior reference. Every normal exit balanced native requests and releases. Test instrumentation stays in a private copy of IR.

LLVM verification covered 18 modules under both 32-bit and 64-bit pointer layouts. Cross-generation produced 54 objects for i386 Linux, x86-64 Linux and x86-64 Windows. Only macOS ARM64 was linked and executed natively. The Windows empty start still emits a return. The explicit exit probe has an ExitProcess relocation, status 37 in ECX, a 40-byte stack adjustment and unwind information. Native Windows termination remains unresolved. No PE loader, final imports or Linux native result is inferred from these objects.

### Measurements

Apple M4 Max, macOS 27.2.1 ARM64, .NET SDK 11.0.101 Release apphost, LLVM 23.1.6 and Apple clang 21.0.0. Native drivers used `/usr/bin/cc -O2` and libSystem. O2 medians are CPU nanoseconds per outer input iteration for seven batches of 1,048,576 with seed 1847. Loops and nested cases can construct multiple objects per iteration. The NativeAOT comparison uses the same C# methods in a separate .NET 11 Release speed build with a stub export attribute and elapsed Stopwatch time. Checksums matched. Peak bytes are the maximum sum of outstanding provider requests, including cached slots and compiler metadata. The same peaks held at 4,096 and 1,048,576 iterations. They exclude allocator-private rounding and fragmentation.

| Workload | CCSC ns | NativeAOT ns | Native requests at 1,048,576 | Peak bytes |
| --- | ---: | ---: | ---: | ---: |
| Two construction sites | 2.256 | 3.961 | 16 | 256 |
| Branching shared DAG | 5.279 | 6.178 | 32 | 1,024 |
| Mixed-layout cycles | 7.425 | 10.452 | 30 | 1,200 |
| Three simultaneous policies | 8.946 | 12.892 | 23 | 664 |
| Incoming frame root | 3.244 | 3.933 | 15 | 600 |
| Replace factory result | 36.933 | 15.734 | 2,752,512 | 336 |
| Independent loops | 9.392 | 11.166 | 262,183 | 1,496 |
| Nested pairs of chains | 19.405 | 52.902 | 16 | 256 |
| Borrow earlier region | 1.844 | 5.352 | 17 | 296 |

The two-site C control uses the same workload and private idle list. It measured 1.708 ns with malloc/free and 1.909 ns with the local CATMMLIB archive. Factory replacement has high acquisition frequency and was slower than NativeAOT in this sample. The workloads and timing sources do not support a universal ranking.

The DAG executed 4,653,056 retains and as many decrements. The three-policy case executed 3,276,800 of each. Unique chains executed neither. The two-layout case had 131,074 sweeps, 1,835,016 visits and 2,097,136 retirements before exit. Mean CPU time sampled every 1,024th sweep was about 391 ns in the instrumented O2 run including hooks, timing and provider work. This does not establish tail latency. The native allocator can retain pages after provider release.

Intermediate cache trials used identical original seven workloads and varied the private budget between 0, 256, 512, 1,024 and 2,048 bytes. The branching case took 16.96, 13.48, 10.82, 5.03 and 4.93 ns per iteration respectively. The mixed-layout case took 30.18, 20.58, 11.81, 7.56 and 7.35. The object grew from 6,912 bytes without reuse to 8,616 at every nonzero budget. The compiler therefore retains 512 bytes for ordinary eligible groups and allows 1,024 for branching counted and multi-layout domains. These are conservative per-domain idle budgets. They do not limit live capacity. Wide layout differences disable shared reuse.

| Level | Integration object bytes | Static ARM64 instructions | Linked driver bytes |
| --- | ---: | ---: | ---: |
| O0 | 19,240 | 4,127 | 50,832 |
| O1 | 9,816 | 2,146 | 34,128 |
| O2 | 9,696 | 2,109 | 34,160 |
| O3 | 10,128 | 2,208 | 34,160 |
| Os | 9,088 | 1,945 | 34,224 |
| Oz | 9,440 | 1,829 | 34,752 |

The O2 compiler run including IR output took 0.55 seconds and peaked at 161,710,080 RSS bytes. The native driver peaked at 1,982,464 bytes. The NativeAOT driver occupied 1,450,792 bytes and peaked at 18,956,288 RSS bytes. The O2 Mach-O object had only a text section. Relocations and the link map show malloc, free and LLVM's optimized calloc through libSystem. Portable IR still uses the two provider hooks. No global allocator state, initialization, synchronization or runtime layout tables were added.

Portable IR and native object bytes matched `bcf93b0` for all 48 combinations of six optimization levels with OwnershipBench, Stability, Reachability, HelloWorldWindows, Heap, HeapInput, HeapExtent and Independent. An intermediate change in trace block order affected O0 code and was corrected. Representative O2 CPU ns per iteration before and after were 0.500 and 0.520 for primitive, 0.481 and 0.467 for scalar, 5.206 and 5.152 for changing graphs, 6.492 and 6.368 for topology and 3.319 and 3.336 for independent cycles. The retained 32,768-node exact and growing lists took 1.068 and 1.221 ns per node before, 1.099 and 1.207 after. Timing variation on identical objects does not establish a regression or improvement.

### Reproduction and decision

Use the existing Release, portable verification and guarded-provider commands above. On macOS with LLVM 23 on PATH, add the following for the integration benchmark. The C control also accepts `-DCATMM` with the compatible Core archive and headers described above.

```powershell
$ErrorActionPreference = "Stop"
$PSNativeCommandUseErrorActionPreference = $true
$programs = "Catalyst.CCSC/Catalyst.CCSC.Tests/Programs"
$compiler = "artifacts/bin/Catalyst.CCSC/release/ccsc"
$d = "artifacts/integration"
New-Item -ItemType Directory -Force $d | Out-Null
foreach ($level in "O0", "O1", "O2", "O3", "Os", "Oz") {
    $out = "$d/integration-$level"
    & /usr/bin/time -l $compiler "$programs/Integration.cs" "-$level" --emit-ir "$out.ll" -o "$out.o"
    & /usr/bin/cc -O2 -DINTEGRATION "$programs/HeapBench.c" "$out.o" "-Wl,-map,$out.map" -o $out
    & /usr/bin/time -l $out
    llvm-objdump -d -h -r "$out.o" > "$out.inspection"
    & /usr/bin/nm -u "$out.o"
    & /usr/bin/otool -L $out
}
& /usr/bin/cc -O2 -DINTEGRATION -DREFERENCE_C "$programs/HeapBench.c" -o "$d/reference"
& "$d/reference"
```

The evidence supports starting Phase 7 design within the documented subset. Multiple domains still need a closed proof for each participating node type. Arbitrary communicating providers, unrestricted loop-carried owners, unknown helper effects, general constructor capture and mixed-layout counted DAGs remain conservative boundaries. A collective region may retain history until exit. Factory results still transfer complete regions. Physical memory availability, external fragmentation and arbitrary nonterminating workloads are outside the measured guarantees.

The [Phase 7 review](docs/lang/en-US/assumptions/index.md#implications-for-phase-7-and-later-language-work) covers embedded references, copies, address stability, accessors, arrays, generic layouts, dispatch and captured state. Composite native signatures, permanent exhaustion or recovery semantics, unwinding and mutable cross-thread publication remain owner decisions. No such semantics or Phase 7 features were added.

## Phase 6.75

### Implemented scope

The baseline was `b52d9a6` on main. The compiler now recognizes a [bounded threading subset](docs/lang/en-US/language-reference/index.md#joined-workers). A synchronous fixed delegate becomes a direct call. A native worker borrows a stable frame graph until one unconditional join. Its entry is specialized per source method. The planner checks effects transitively, including recursion, simultaneous workers and nested starts. Fresh private locks need no monitor. Shared integer cells use LLVM atomic operations. Ordinary sequential storage retains its existing representation.

The [execution model](docs/lang/en-US/assumptions/index.md#execution-publication-and-retirement) distinguishes work, thread identity, dispatch and completion. The [provider contract](docs/lang/en-US/compiler-reference/index.md#native-workers) describes target binding and the approved interim trap. No public dispatcher has been defined. Queue ordering, deferred posting, cancellation, affinity, shared monitors, timed waits, detached work and arbitrary concurrent reclamation remain unsupported. Replacing explicit starts with direct execution would change identity and ordering. Pooling would also obscure the thread lifetime. Neither optimization is applied.

### Verification

- Release on macOS ARM64 with .NET 11 and LLVM 23 passed 137 tests at baseline and 157 after implementation, with zero failures and three Windows-only skips in each run. The final build had no warnings. NativeAOT publication reported Roslyn trimming and Apple debug information warnings. The published compiler produced identical O2 threading IR and object bytes.
- The suite runs [Threads.cs](Catalyst.CCSC/Catalyst.CCSC.Tests/Programs/Threads.cs) at O0, O1, O2, O3, Os and Oz. It checks nested calls, direct delegates, private locks, independent workers, borrowed graph traversal, atomic contention and results over seeded inputs. A separate case checks that an unreachable worker drops both providers and that an active worker can own and retire a dynamic chain. Negative cases cover alias races, overlap through calls, shared link replacement, early exits, alignment, captures and lifecycle misuse.
- LLVM independently assembled and verified 19 programs with 32- and 64-bit layouts and emitted i386 Linux, x64 Linux and x64 Windows objects from portable IR. Native providers were separately verified for Windows x64, GNU Linux AArch64 and Darwin ARM64. An O2 inspection of bound IR and cross-generated objects found only the expected thread imports. Only Darwin ARM64 executed. A 32-bit portable layout does not authorize a 32-bit worker ABI.
- Main0, HelloWorld, HelloWorldWindows, Objects, OwnershipBench, Independent and Integration produced byte-identical portable IR and native objects at all six levels, 84 files in total. Heap verification passed 4,096 lengths, two counter faults and 151 injected allocation failures. The O2 integrated replacement control measured 54.83 then 56.20 ns per iteration on identical code. This single pair cannot establish a regression.
- Separate LLVM 23 AddressSanitizer and ThreadSanitizer runs on instrumented Darwin worker IR and the C driver completed without a report. Overriding pthread creation with EAGAIN or join with EINVAL terminated the process with SIGTRAP in both cases. Windows close failure was checked in IR only. Stress runs do not prove race freedom.

### Measurements

Apple Silicon ARM64, Release compiler, O2 host objects, Apple Clang O2 control and dead stripping. [ThreadBench.c](Catalyst.CCSC/Catalyst.CCSC.Tests/Programs/ThreadBench.c) checks each result and warms up with 32 calls. Median microseconds per complete call across three runs follow. The shared case includes two starts and joins, with the caller and each worker performing 10,000 increments. Startup includes OS scheduling. These figures cannot isolate the cost of a join or predict throughput on other hosts.

| Work | Iterations per run | CCSC | C pthreads | .NET 11 | NativeAOT |
| --- | ---: | ---: | ---: | ---: | ---: |
| Double one integer | 2,000 | 15.19 | 14.65 | 34.71 | 17.13 |
| Two workers, zero increments | 1,000 | 22.41 | 22.60 | 65.85 | 28.96 |
| 30,000 increments | 200 | 217.62 | 217.72 | 198.15 | 214.45 |

The managed controls used the same Transfer and Shared methods and iteration counts with Stopwatch. The local Catalyst Core release library took 16.60 µs for the integer handoff using create, start, wait and free with one process handle outside the loop. These were separate local controls. No library is linked into CCSC. The initial generic ARM64 retry loop took 306.46 µs for the contended case. Enabling LSE on macOS ARM64 produced `ldaddal` and brought that case close to the native C control. Other ARM64 targets retain their generic instruction baseline.

The O2 fixture object was 3,056 bytes including symbols and relocation information. The linked benchmark was 33,808 bytes against 33,776 for C. At Oz the corresponding executables were 33,952 and 33,872 bytes. Both O2 executables had a 16 KiB text segment. The CCSC object imported only pthread_create and pthread_join at all six levels. The linked O2 benchmark used libSystem. Disassembly showed 48 bytes of caller frame for Transfer and 64 for Shared. Neither path requests heap storage, a queue or a retained invocation pool. Native thread stacks and OS resource allocations are separate. Peak process RSS was about 1.9 MB for both native drivers, 61 MB for .NET and 20 MB for NativeAOT. One fresh O2 compiler process took 0.62 seconds and 147 MB peak RSS. These observations exclude a separate breakdown of native stack high-water marks and OS allocation counts.

### Reproduction

Run in PowerShell from the repository root with the LLVM 23 tools on PATH. The benchmark commands below use the macOS linker. Compare the seven sequential fixtures by saving each revision's `--emit-ir` and object outputs separately and comparing file hashes at each level.

```powershell
$p = 'Catalyst.CCSC/Catalyst.CCSC.Tests'
$d = 'artifacts/phase675/replay'
$c = 'artifacts/bin/Catalyst.CCSC/release/ccsc'
New-Item -ItemType Directory -Force -Path $d | Out-Null
dotnet build Catalyst.CCSC/Catalyst.CCSC.slnx -c Release
dotnet run --project $p -c Release --no-build
pwsh -NoProfile -File "$p/VerifyPortable.ps1" -OutputDirectory "$d/portable"
pwsh -NoProfile -File "$p/VerifyHeap.ps1" -OutputDirectory "$d/heap"
foreach ($level in 'O0','O1','O2','O3','Os','Oz') {
    foreach ($name in 'Main0','HelloWorld','HelloWorldWindows','Objects','OwnershipBench','Independent','Integration','Threads') {
        & $c "$p/Programs/$name.cs" "-$level" --emit-ir "$d/$name-$level.ll" -o "$d/$name-$level.o"
    }
    nm -u "$d/Threads-$level.o"
    cc -O2 -pthread '-Wl,-dead_strip' "$p/Programs/ThreadBench.c" "$d/Threads-$level.o" -o "$d/$level"
    cc "-$level" -pthread '-Wl,-dead_strip' -DREFERENCE_C "$p/Programs/ThreadBench.c" -o "$d/C$level"
}
1..3 | ForEach-Object {
    /usr/bin/time -l "$d/O2"
    /usr/bin/time -l "$d/CO2"
}
llvm-objdump -dr "$d/Threads-O2.o"
otool -L "$d/O2"
Get-ChildItem -Path "$d/O2","$d/CO2","$d/Oz","$d/COz" | Select-Object Name,Length
```

The bounded worker model is available for Phase 7 design review. Structure copies with embedded references, interior borrows, native composite ABI, general publication, recovery and scheduler contracts still need owner decisions. No structure or async language work is included. Future suspension needs explicit liveness and completion proofs even when continuation storage can be reused.

## Phase 7

### Structures and value semantics

The [structure subset](docs/lang/en-US/language-reference/index.md#structures) includes ordinary instance and static methods, default values, constructors, field and object initializers, nested fields, internal aggregate arguments and returns, writable and readonly receivers, and checked reference escapes. The [private layout](docs/lang/en-US/compiler-reference/index.md#structure-layout) preserves field order. Empty values occupy one byte. A complete aggregate load precedes a copy store, so aliases see C# value semantics. Embedded class references keep their identity.

The [ownership planner](docs/lang/en-US/assumptions/index.md#implications-for-phase-7-and-later-language-work) uses existing frame, caller-result and region storage. A closed set of local holders can protect leaf objects by inspecting nested field paths when selecting a reusable slot. More complex retained graphs use bounded or growing regions. A method with embedded references can keep unrelated sites alive longer than strictly necessary. Early retirement, slot sharing and moves are deliberately conservative where an interior or a copied reference can remain live. Repeated dynamic factory transfers with potentially surviving embedded references are diagnosed. No per-value header, runtime dependency or public composite ABI was added.

### Phase 7 verification

- From the clean `4f8fd2c` baseline to the Phase 7 implementation, the macOS ARM64 Release suite went from 157 to 185 passing cases with zero failures and three Windows-only skips in both runs. The Release builds had no warnings or errors.
- The [fixture](Catalyst.CCSC/Catalyst.CCSC.Tests/Programs/Structures.cs) matched a Roslyn-compiled .NET reference for seven functions on ten inputs at O0, O1, O2, O3, Os and Oz. It covers evaluation order, assignment through aliases, defensive copies, interior addresses, default versus explicit construction, static references, caller storage, retained links and slot reuse. Diagnostic cases include recursive layout, definite assignment, unsafe publication, lifetime escapes, unsupported forms and native boundaries.
- LLVM 23 assembled and verified 20 portable programs, including synthetic 32- and 64-bit layouts. The mixed record occupied 24 and 32 bytes respectively under those layouts. The portable script also emitted i386 Linux, x64 Linux and x64 Windows objects. Native execution was confined to macOS ARM64. Heap verification covered 4,096 lengths, two counter faults and 151 allocation failures.
- All 19 earlier fixtures were compared at O2. Main0, HelloWorld, HelloWorldWindows, Objects, OwnershipBench, Independent, Integration and Threads were also compared at the other five levels. The resulting 118 IR and object files matched the baseline byte for byte.
- The six optimization levels produced identical portable structure IR. On this host the O2 `Values` body reduced to two adds and a return. `History` used four reusable frame slots. Only the retained `Chain` needed heap calls. The combined object referenced malloc and free. An LLVM extraction of the other six functions and their static data had no undefined symbols.

### Reproduction

From the repository root in PowerShell with the .NET 11 SDK, LLVM 23 tools and an available host linker, run these commands. For baseline comparison, run the same compiler commands for the earlier programs at each revision and compare the hashes of the resulting IR and objects.

```powershell
$p = 'Catalyst.CCSC/Catalyst.CCSC.Tests'
$d = 'artifacts/phase7'
$c = 'artifacts/bin/Catalyst.CCSC/release/ccsc'
New-Item -ItemType Directory -Force -Path $d | Out-Null
dotnet build Catalyst.CCSC/Catalyst.CCSC.slnx -c Release
dotnet run --project $p -c Release --no-build
pwsh -NoProfile -File "$p/VerifyPortable.ps1" -OutputDirectory "$d/portable"
pwsh -NoProfile -File "$p/VerifyHeap.ps1" -OutputDirectory "$d/heap"
foreach ($level in 'O0','O1','O2','O3','Os','Oz') {
    & $c "$p/Programs/Structures.cs" "-$level" --emit-ir "$d/$level.ll" -o "$d/$level.o"
    Get-FileHash "$d/$level.ll"
}
llvm-objdump -dr "$d/O2.o"
llvm-nm -u "$d/O2.o"
```

### Remaining Phase 7 decisions

Composite native signatures, structure `sizeof` and `stackalloc`, and broader publication and reclamation require separate decisions. Asynchronous execution remains outside this pass.

## Phase 8 member subset

Construction, accessors, indexers, operators and conversions use Roslyn symbols and ordinary internal calls. See the [language reference](docs/lang/en-US/language-reference/index.md#members), [lowering notes](docs/lang/en-US/compiler-reference/index.md#member-lowering) and [vector example](docs/lang/en-US/examples/index.md#vector-arithmetic). Receiver and argument evaluation are shared by reads and updates. Worker analysis follows implicit calls. A stable target-typed construction can serve as a worker receiver. Implicit calls and embedded references can require distinct frame slots or caller storage. General graph publication and independently retiring aliases remain restricted.

### Verification on macOS ARM64

- Release at `bd5b6d4` passed 185 tests. The updated suite passed 195. Both runs had zero failures and three Windows-only skips. The solution built without warnings. NativeAOT publication succeeded with Roslyn trimming and native debug information warnings. Published and managed compilers emitted identical member IR and O2 objects.
- The member comparison used seven entry points with 133 input pairs each, including signed boundaries and a seeded generator. All 5,586 comparisons matched Roslyn execution across O0, O1, O2, O3, Os and Oz. Checks cover ordered side effects, short circuiting, nested reference initialization, ref access, defensive copies and vector arithmetic.
- LLVM 23 independently verified 21 portable modules and optimized both 32-bit and 64-bit layouts. Cross-generation produced 63 Linux i386, Linux x64 and Windows x64 objects. Only macOS ARM64 executed natively. Heap verification covered 4,096 lengths, two counter faults and 151 allocation failures per run.
- All 120 portable IR files and 120 host objects from the 20 existing fixtures at six optimization levels were byte-identical. All nine Integration O2 checksums matched. Median time for the sites case changed from 1.695 to 1.882 ns per iteration and replacement from 41.326 to 40.505 ns. Identical generated code precludes attributing that spread to an optimization.

### Vector measurements

On Apple ARM64, CCSC O2 emitted identical five-instruction functions for the translated squared length and the direct integer expression. Each used two adds, multiply, multiply-add and return. Neither needed calls, memory access, stack space, allocation, ownership operations or synchronization. The 648-byte object containing all seven functions had no undefined symbols. The host C driver linked only libSystem. LLVM eliminated the copies without a custom algebra rewrite or mandatory inlining.

| Implementation | Median ns per iteration | Linked bytes |
| --- | ---: | ---: |
| CCSC members | 1.537 | 33,512 |
| CCSC primitive | 1.524 | 33,512 |
| C reference | 1.539 | 33,512 |

The Apple C driver used O2, dead stripping, a volatile function pointer and a dependent checksum. Each run warmed up once, then measured five batches of ten million iterations. All returned 1136556409. A separate .NET 11 delegate driver using the same recurrence measured 1.792 ns with the JIT and 5.772 ns with NativeAOT (1,351,864 linked bytes). These include different invocation and timing mechanisms. They do not isolate language overhead. Startup was excluded. A separate published compiler invocation including startup took 0.04 seconds and peaked at 89,456,640 resident bytes. AddressSanitizer exercised the C driver only.

### Reproduction

Run from the repository root with LLVM 23 on PATH. The native driver commands use the macOS linker.

```powershell
$p = "Catalyst.CCSC/Catalyst.CCSC.Tests"
$d = "artifacts/members"
New-Item -ItemType Directory -Force $d
dotnet build Catalyst.CCSC/Catalyst.CCSC.slnx -c Release
dotnet run --project $p -c Release --no-build
dotnet publish Catalyst.CCSC/Catalyst.CCSC -c Release
$c = "artifacts/publish/Catalyst.CCSC/release/ccsc"
& "$p/VerifyPortable.ps1" -Compiler $c
& "$p/VerifyHeap.ps1" -Compiler $c
& $c "$p/Programs/Members.cs" -O2 --emit-ir "$d/m.ll" -o "$d/m.o"
llvm-objdump -d "$d/m.o"
foreach ($name in "Calculate","Primitive","Reference") {
    $inputArg = if ($name -eq "Reference") { "-DREFERENCE" } else { "$d/m.o" }
    cc -O2 "-Wl,-dead_strip" "-DKERNEL=$name" "$p/Programs/MemberBench.c" $inputArg -o "$d/$name"
    & "$d/$name"
}
```

At the initial Phase 8 revision, static auto-properties, runtime static initialization, checked arithmetic, unproven escaping class interiors and separate fresh results inside compound conversions were unsupported. The vector measurement cannot establish zero overhead for all members. Before Phase 9, review publication through nested accessors and result storage for independently owned graphs. No new native ABI, destruction policy or general class ownership model is implied.

## Phase 8 stabilization

### Acceptance boundary

The clean `3bff974` baseline on main passed 195 tests with three Windows skips. It reproduced the 5,586 member comparisons, 21 portable modules and 63 cross-target objects. All 240 earlier artifacts also matched the locally retained pre-Phase-8 sample. The stabilized subset supports the [member forms](docs/lang/en-US/language-reference/index.md#members) and [ownership cases](docs/lang/en-US/compiler-reference/index.md#storage-across-member-calls) described in the language and compiler references.

- An O0 factory reproducer returned the wrong difference between two child values. An assignment to a getter-only property in a constructor body had left a pointer into the constructor frame. Constructor storage now follows the containing result. The `Snapshots` comparison keeps both children live.
- Formal-to-actual substitution and read paths now cover implicit member calls and automatic backing fields. Non-null checks cover operator and conversion operands and explicit setter values. A borrowed parameter can supply an interior through a ref indexer and forwarding helper. Passing a local owner as an index argument could expose its address. That escape and unproven rebinding now produce diagnostics.
- A compound assignment can retain distinct operator and conversion results. Indexers and properties can replace a local holder while earlier copies retain their old references. A scratch object used only for direct scalar storage can stay in one reusable frame slot even when another result escapes. A single indexer result can transfer a dynamic history to its caller.
- Worker checks follow hidden calls and backing fields. Two independent roots can update their own automatic scalar properties. Negative cases cover ordinary conflicts hidden by indexers and conversions. General shared publication, concurrent interior access and unproven overlapping receivers remain restricted.

### Verification

Release and NativeAOT were exercised on Apple M4 Max, macOS ARM64 (Darwin 27.2), .NET SDK 11.0.101, LLVM 23.1.6 and Apple Clang 21.0.0. Release had zero warnings and errors. Publication retained Roslyn trim and native debug information warnings. The final suite passed 209 tests with zero failures and three Windows-only skips.

- `GeometryMatchesRoslyn` uses compact binary input and expected-output files. It compares 24 operations × 16,384 pairs × six levels = 2,359,296 cases. Together with the 5,586 original member cases the total is 2,364,882. Seed 817 follows a boundary product. Floating-point comparisons use the exact bits, including signed zero, except that two NaNs may differ in encoding. Inputs cover subnormals, infinities, cancellation, products, division, remainder and comparisons.
- At O0, O1, O2, O3, Os and Oz, SHA-256 comparisons matched all 126 portable IR files and 126 host objects from the 21 original fixtures. The managed and published compilers also matched byte for byte on all 36 IR and object outputs for Members, Geometry and MemberHistory.
- LLVM independently assembled and verified all 23 modules and optimized both integral pointer layouts. Cross-generation produced 69 i386 Linux, x64 Linux and x64 Windows objects plus 23 ARM64 Linux objects. Only macOS ARM64 executed natively.
- The guarded provider at O0 and O2 verified 4,096 input lengths, two counter faults and 152 injected allocation failures per run. A dynamic indexer history used one balanced allocation per positive length. Replacing getter and compound results at 4,096, 65,536 and 1,048,576 iterations kept old aliases valid with zero provider calls and zero provider bytes. Portable storage used three two-cell generations and three single-cell generations in separate functions. The static slots remain available to the invocation. Existing million-node unique, shared and cyclic cases peaked at 416, 272 and 224 provider bytes respectively.
- Clang O1 AddressSanitizer ran the guarded harness with `sanitize_address` on generated IR definitions. ThreadSanitizer ran 100 pairs of independent auto-property workers with `sanitize_thread` on target-bound IR. Both runs completed without reports. These were separate local verification copies.

### ARM64 generated code and timing

The table compares CCSC O2 with an unsigned wrapping C control compiled at O2. Instruction counts include return. Each ARM64 instruction occupies four bytes. Linked sizes are equal within each pair after dead stripping. Times are median nanoseconds per dependent iteration, with the CCSC range in parentheses.

| Kernel | Classification | Instructions CCSC / C | Linked bytes each | CCSC | C | .NET JIT | NativeAOT |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Calculate | Identical | 5 / 5 | 33,512 | 1.543 (1.448–1.769) | 1.531 | 1.799 | 5.678 |
| Transform | Identical | 4 / 4 | 33,520 | 0.839 (0.783–0.978) | 0.866 | 1.877 | 5.713 |
| Direct, primitive transform | Identical | 4 / 4 | 33,520 | 0.864 (0.779–0.965) | 0.872 | 3.609 | 2.308 |
| NestedTransform | Optimization gap | 13 / 11 | 33,544 | 2.757 (2.737–2.998) | 2.716 | 3.277 | 12.788 |
| Borrow | Identical | 2 / 2 | 33,520 | 0.748 (0.735–0.755) | 0.758 | 2.935 | 2.774 |
| Compound | Equivalent | 8 / 8 | 33,520 | 2.224 (2.216–2.374) | 2.192 | 8.776 | 7.545 |
| Retain | Optimization gap | 48 / 16 | 33,520 | 6.934 (6.912–7.074) | 4.688 | 41.410 | 34.469 |

All seven kernels have zero calls, heap operations, atomic instructions and reference-count changes. Only Retain keeps a frame (32 bytes), four memory instructions and nine branches in the CCSC body. The primitive vector form also emitted the same five instructions as Calculate. Compound differed in register choice and scheduling. NestedTransform retained two extra arithmetic instructions computing negated products. No custom algebra rewrite was introduced. Retain keeps an occupancy search because an older copy may still point into an earlier generation. Two trial three-slot selectors reduced code size but raised paired medians from about 6.8 ns to 11 and 15 ns. Both were discarded. Eliding the references entirely would require proving scalar replacement across the loop and its aliases.

Members, Geometry and MemberHistory objects measured 648, 2,136 and 608 bytes respectively. Geometry imports only `fmod` and `fmodf` for remainder. MemberHistory imports `malloc` and `free`. Native benchmark executables used libSystem. The separate combined NativeAOT benchmark measured 1,949,288 bytes and also linked Apple frameworks, Swift, ICU and Objective-C libraries.

The C driver used a volatile function pointer, seed zero, wrapping checksum and `clock()`. Each measurement discarded one warmup and used five samples of ten million iterations (one million for Retain). An independent .NET delegate driver used Stopwatch with the same recurrence and counts. Checksums matched across all implementations. Invocation, timing and runtime costs differ. Startup was excluded. Five separate published compiler invocations on Geometry including startup had median wall time 0.06 s and peak resident size 101,007,360 bytes.

Baseline and final Calculate medians were 1.528 and 1.543 ns. The Integration replacement medians were 42.733 and 39.815 ns. Thread handoff batch averages were 16,004 and 16,997 ns per call, two joins 17,784 and 18,355 ns, and 30,000 increments 177,090 and 178,385 ns. These are timing variations on unchanged objects.

### Reproduction

Run the Release, publication and verification commands above. For the additional macOS native measurements and generated-code inspection, use the same PowerShell variables.

```powershell
& $c "$p/Programs/Geometry.cs" -O2 --emit-ir "$d/geometry.ll" -o "$d/geometry.o"
llvm-objdump -d "$d/geometry.o"
nm -u "$d/geometry.o"
foreach ($k in "Transform","Direct","NestedTransform","Borrow","Compound","Retain") {
    $count = if ($k -eq "Retain") { 1000000 } else { 10000000 }
    foreach ($mode in "native","control") {
        $arg = if ($mode -eq "native") { "$d/geometry.o" } else { "-DCTRL_$k" }
        $exe = "$d/$k-$mode"
        cc -O2 "-Wl,-dead_strip" "-DKERNEL=$k" "-DITERATIONS=$count" "$p/Programs/MemberBench.c" $arg -o $exe
        & $exe
        (Get-Item $exe).Length
        otool -L $exe
        llvm-objdump -d $exe
    }
}
```

For the .NET comparison, create the following temporary driver under the output directory. Run the JIT and NativeAOT versions separately.

```powershell
$net = "$d/net"
New-Item -ItemType Directory -Force $net
Copy-Item "$p/Programs/Members.cs","$p/Programs/Geometry.cs" $net
'<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net11.0</TargetFramework><OutputType>Exe</OutputType><PublishAot>true</PublishAot></PropertyGroup></Project>' | Set-Content "$net/Bench.csproj"
@'
using System;
using System.Diagnostics;

foreach (Func<int, int, int> run in new Func<int, int, int>[] { Members.Calculate, Geometry.Transform, Geometry.Direct, Geometry.Compound, Geometry.NestedTransform, Geometry.Borrow, Geometry.Retain }) {
    for (int pass = 0; pass < 6; pass++) {
        int sum = 0;
        int count = run.Method.Name == "Retain" ? 1000000 : 10000000;
        Stopwatch watch = Stopwatch.StartNew();
        for (int i = 0; i < count; i++) {
            sum += run(i, sum);
        }
        watch.Stop();
        Console.WriteLine($"{run.Method.Name} {watch.Elapsed.TotalNanoseconds/count:F3} {(uint)sum}");
    }
}
'@ | Set-Content "$net/Program.cs"
dotnet publish "$net/Bench.csproj" -c Release -o "$net/out"
& "$net/out/Bench"
dotnet "$net/bin/Release/net11.0/osx-arm64/Bench.dll"
```

### Phase 9 assessment

Ready for class design within the existing closed ownership model. Generalized class implementation still requires [owner decisions](docs/lang/en-US/assumptions/index.md#readiness-for-phase-9). A dynamic transfer repeated through a member or composed with another dynamic compound stage needs separate owner lifetime and retirement proofs. Unproven escapes, automatic static storage, runtime type initialization, checked failure behavior and composite native signatures remain outside this acceptance boundary.

## Phase 6.75B

The acceptance boundary is a closed worker group with finite storage lifetimes. [Language coverage](docs/lang/en-US/language-reference/index.md#joined-workers), [native providers](docs/lang/en-US/compiler-reference/index.md#native-workers) and [execution and retirement](docs/lang/en-US/assumptions/index.md#execution-publication-and-retirement) describe the contracts. This is partial coverage of generalized concurrency.

### Execution and ownership

- A fixed callback can run directly, including an instance method and a scalar result. A source `Start` still creates a thread. Separate branches can start or join when the analysis establishes a unique handle and mandatory completion. A worker may repeatedly service a caller's requests. Join establishes quiescence for the complete reachable borrow.
- The caller owns the receiver and all monitor storage. Exclusive mutation can pass to a worker and back. Stable read sharing and monitor-protected mutation require no atomic owner count. Monitor protection follows the same receiver through nested value fields without embedded references. An atomic reference count would leave a race between acquiring a published pointer and its final release. Shared independent retirement, changing graph edges during overlap and atomic reference exchange remain unsupported.
- [Dispatch.cs](Catalyst.CCSC/Catalyst.CCSC.Tests/Programs/Dispatch.cs) uses a persistent consumer, explicit predicates, one-slot handoff, a two-item FIFO, drain or cancel on close, and multiple waiters. The producer controls admission. Pending cancellation leaves the unconsumed suffix in the caller's buffer. Work already taken finishes under the lock. The example capacities belong to these programs. No compiler capacity or public scheduler was introduced.
- NetCoreOLD's invocation caches, worker capture and ring admission motivated fixed bindings and separate publication. CATTRLIB's predicates and observer lifetime motivated explicit waiter selection before reuse. FDEFSPEC and FRELSPEC distinguish work, execution and routing conceptually. No conformance claim or runtime dependency follows. General posting, priorities and affinity routing need an owner-approved submission and completion contract. Native semaphores, events, parameterized callbacks, timed waits and general recursive monitors require additional lifetime, representation or failure proofs. No new terminal failure policy was added.

### Verification

Clean baseline `365f7ba` on main. Apple M4 Max, macOS 27.2.1 ARM64, SDK 11.0.101, LLVM 23.1.6 and Apple Clang 21.0.0. Both Release builds succeeded without warnings. Both NativeAOT compiler publications succeeded with Roslyn trimming and native debug information warnings. The suite went from 209 to 233 passes with zero failures and three Windows-only skips in each run. The existing Phase 8 differential checks remained enabled. New randomized inputs use seed 1847. The native test runner bounds each child process to 60 seconds.

| Check | Evidence |
| --- | --- |
| Portable and host regression | All 138 IR files and 138 host objects from the 23 original programs were byte-identical across O0, O1, O2, O3, Os and Oz. The new program also compiled and executed at all six levels. |
| Portability | 24 modules assembled and verified with both 32-bit and 64-bit integral-pointer layouts. 72 portable cross-objects for i386 Linux, x86-64 Linux and x86-64 Windows. Separate target-bound IR verified and compiled to objects for ARM64 Darwin, x86-64 Windows and both Linux 64-bit targets. Only macOS ARM64 ran natively. |
| Heap | Existing O0 and O2 guarded runs each covered 4,096 lengths, two counter faults and 152 allocation failures. Repeated allocation peaked at 136 live bytes for both 1,024 and 1,048,576 iterations. |
| Monitors | Separate O1 AddressSanitizer and ThreadSanitizer builds instrumented the bound IR and C driver. Both passed at 4,096, 65,536 and 1,048,576 operations with no reports. Both drain and pending cancellation ran at every scale. The website handoff example returned the expected sums for zero and 512 inputs. |
| Provider guards | 386 starts and joins, 1,384,690 acquisitions and releases, 630,702 wait attempts and 540,612 selected notifications in one run. Every seventh wait simulated an interruption. Median and p99 of the first 4,096 native wait calls were 5 and 11 microseconds including instrumentation. Injected create and join failures separately terminated with SIGTRAP. Windows close failure was not exercised. |

### Generated machinery and measurements

The O2 host compiler took 0.06 seconds and 94,011,392 bytes peak RSS to emit Dispatch IR and object in one run. Mach-O text bytes from `llvm-size` include the entire fixture. Instruction counts from ARM64 disassembly cover the named body only, excluding callees.

| Program | O2 / Oz text bytes | O2 observations |
| --- | ---: | --- |
| Main0 | 8 / 8 | Two instructions, no imports |
| HelloWorld / HelloWorldWindows | 72 / 72 and 172 / 172 | Unchanged host objects, including the Win32 import example |
| Geometry | 1,100 / 776 | Unchanged member code |
| Threads | 1,204 / 1,088 | Private gate 2 instructions, Atomic 11, Transfer 21, Pair 41. Only pthread creation and join imported. |
| Dispatch | 3,504 / 2,580 | Pump 93, Bounded 133, Broadcast 96. Adds lock, try, unlock, address wait and wake. No heap or scheduler import. |

A direct local callback and private gate emitted no thread, monitor or heap hooks even in portable IR. On this target a monitored binding uses two pointer words including the receiver, with one extra word when notifications are needed. Each active wait supplies a two-word stack record. Queue and waiter storage scale with the bounded live set. Native thread stacks, kernel state and allocator retention are separate. The Dispatch O2/Oz objects were 6,160/6,928 bytes and the dead-stripped drivers were 34,632/35,384 bytes. Oz reduced text but retained more out-of-line code records. The C-only handoff driver was 34,248 bytes and covered fewer operations.

Median nanoseconds from three process runs at 1,048,576 items after smaller sizes. Each row includes worker start and join amortized over the batch. The native C control uses pthread mutex and condition operations. Managed runs invoke the same C# fixture.

| Work | CCSC O2 | C O2 | .NET 11 | NativeAOT |
| --- | ---: | ---: | ---: | ---: |
| One-slot message | 4,230.81 | 4,137.58 | 5,351.31 | 5,455.77 |
| Two-slot FIFO item | 2,144.58 | — | 2,684.38 | 2,796.66 |
| Contended increment, three participants | 6.63 | — | 28.10 | 24.35 |

The two-slot program can amortize handoff over two values. A polling prototype took about 563 ns per message in one saturated run but repeatedly reacquired the lock when empty. Blocking preserves idle waiting. The full native driver had median wall time 9.58 seconds, 1.31 user and 8.86 system seconds, 1,835,008 bytes peak RSS, 4,464,793 involuntary context switches and 68.7 billion retired instructions. The drivers cover different checks, so whole-process counters cannot rank the implementations. No isolated idle-power, native stack high-water or full processor-count scaling result is claimed.

The existing ThreadBench medians across five runs were 12,327 / 13,172.5 / 12,598 ns for one handoff, 17,395 / 18,576 / 19,413 ns for two joins and 168,795 / 169,590 / 175,945 ns for 30,000 increments (baseline / final / C). The unchanged worker objects make scheduling variation relevant. The adjacent release CATTRLIB benchmark independently verified its callbacks, reporting 4,941.89 ns per synchronous dispatcher round trip and 13,125 ns per thread lifecycle. Its general dispatcher includes different accounting. NetCoreOLD was a design reference only.

### Reproduction on macOS ARM64

Use PowerShell 7 with the LLVM 23 tools on PATH. Run the artifact loop at each revision in separate output directories to compare hashes.

```powershell
$p = 'Catalyst.CCSC/Catalyst.CCSC.Tests'
$d = Join-Path $PWD 'artifacts/concurrency/final'
New-Item -Force -ItemType Directory $d | Out-Null
$env:CCSC_DISPATCH_IR = $d
dotnet build Catalyst.CCSC/Catalyst.CCSC.slnx -c Release
dotnet run --project $p -c Release --no-build
Remove-Item Env:CCSC_DISPATCH_IR
dotnet publish Catalyst.CCSC/Catalyst.CCSC -c Release
$c = 'artifacts/publish/Catalyst.CCSC/release/ccsc'
foreach ($file in Get-ChildItem "$p/Programs/*.cs") {
    $name = $file.BaseName
    if ($name -eq 'Numbers') { continue }
    $sources = @($file.FullName)
    if ($name -eq 'Procedures') { $sources += "$p/Programs/Numbers.cs" }
    foreach ($level in 'O0','O1','O2','O3','Os','Oz') {
        & $c @sources "-$level" --emit-ir "$d/$name-$level.ll" -o "$d/$name-$level.o"
    }
}
& "$p/VerifyPortable.ps1" -Compiler (Resolve-Path $c) -OutputDirectory "$d/Portable"
& "$p/VerifyHeap.ps1" -Compiler (Resolve-Path $c) -OutputDirectory "$d/Heap"
foreach ($target in 'arm64-apple-darwin','x86_64-pc-windows-msvc','x86_64-unknown-linux-gnu','aarch64-unknown-linux-gnu') {
    llc -filetype=obj "$d/$target.ll" -o "$d/$target.o"
}
# Current checkout only. Runs two intentional SIGTRAP probes in child processes.
& "$p/VerifyDispatch.ps1" -OutputDirectory $d
cc -O2 '-Wl,-dead_strip' "$p/Programs/DispatchBench.c" "$d/Dispatch-O2.o" -o "$d/dispatch"
cc -O2 '-Wl,-dead_strip' -DREFERENCE_C "$p/Programs/DispatchBench.c" -o "$d/reference"
1..3 | ForEach-Object {
    /usr/bin/time -l "$d/dispatch"
    /usr/bin/time -l "$d/reference"
}
llvm-size "$d/Dispatch-O2.o" "$d/Dispatch-Oz.o"
llvm-objdump -d "$d/Dispatch-O2.o"
nm -u "$d/Dispatch-O2.o"
```

For the .NET and NativeAOT controls use the same fixture and driver inputs. Run from the same PowerShell session.

```powershell
$net = "$d/managed"
New-Item -Force -ItemType Directory $net | Out-Null
Copy-Item "$p/Programs/Dispatch.cs" "$net/Dispatch.cs"
@'
<Project Sdk="Microsoft.NET.Sdk">
    <PropertyGroup>
        <OutputType>Exe</OutputType>
        <TargetFramework>net11.0</TargetFramework>
        <PublishAot>true</PublishAot>
    </PropertyGroup>
</Project>
'@ | Set-Content "$net/Bench.csproj"
@'
using System;
using System.Diagnostics;
if (Dispatch.Pump(0) != 0 || Dispatch.Pump(256) != 896) throw new Exception();
for (int n=4096;n<=1048576;n*=16) {
    long start=Stopwatch.GetTimestamp();
    if (Dispatch.Pump(n)!=n/8*28) throw new Exception();
    long mid=Stopwatch.GetTimestamp();
    if (Dispatch.Contend(n)!=n*3) throw new Exception();
    long end=Stopwatch.GetTimestamp();
    if (Dispatch.Bounded(n)!=n) throw new Exception();
    long last=Stopwatch.GetTimestamp();
    Console.WriteLine($"{n} {Stopwatch.GetElapsedTime(start,mid).TotalNanoseconds/n:F2} {Stopwatch.GetElapsedTime(mid,end).TotalNanoseconds/(3*n):F2} {Stopwatch.GetElapsedTime(end,last).TotalNanoseconds/n:F2}");
}
'@ | Set-Content "$net/Program.cs"
dotnet publish "$net/Bench.csproj" -c Release -o "$net/bin/aot"
1..3 | ForEach-Object {
    dotnet "$net/bin/Release/net11.0/osx-arm64/Bench.dll"
    & "$net/bin/aot/Bench"
}
```

### Remaining design decisions

Phase 9 design can use stable identity, value paths and joined publication. General ownership still needs rules for shared resource release, aliases surviving release, reference acquisition during replacement, reclamation of mutable graphs and the effects of future virtual calls. A public dispatcher needs decisions on admission, affinity, cancellation, timeout and completion ownership. Future async optimization can reuse direct calls, effect summaries and bounded storage. Real suspension requires durable continuation state and an approved completion, failure and resumption contract. This work adds no Task layout, asynchronous runtime or Phase 9 object ABI.

## Phase 6.75B stabilization

The accepted scope is a closed group of joined workers. The [language reference](docs/lang/en-US/language-reference/index.md#joined-workers) describes supported syntax and the [execution notes](docs/lang/en-US/assumptions/index.md#execution-publication-and-retirement) give the lifetime and synchronization arguments.

### Audit and changes

- At clean `57f384a`, an explicit `Monitor.Enter(this)` surrounding `lock (this)` emitted two acquisitions of a nonrecursive native lock. The compiler now processes acquisitions in source order and gives the outer region sole responsibility for the physical lock. The nested body can wait and reacquire without double enrollment. Branches bypassing explicit release remain invalid.
- A braced early exit could contribute a nonexistent fresh handle to a merge. The planner now visits those blocks, accepts mutually exclusive start sites, and folds private/internal pure join helpers. It checks each incoming state and extends receiver and reachable storage through all joins. Unproven aliases still conflict. Scalar accesses on proven disjoint fresh receivers have a narrower effect check.
- Eliminate isolated scalar locks outside overlapping worker intervals and notification storage when no waiter exists. When the entire module uses only try-acquisition, a Linux release cannot encounter a parked contender. It needs no futex wake. No class layout, exported signature, global optimization pipeline, runtime library or failure contract changed.
- NetCoreOLD's dispatcher, delegate queue, static pool and ring separate reservation, execution and completion. CATTRLIB retains awaited records through cancellation and coordinates predicate changes with enrollment. The compiler keeps those lifetimes without importing a dispatcher. Converting arbitrary source monitor operations to an atomic mailbox could change reentrancy, notification order and shutdown, so the optimization applies to the private waiter word only.

### Fresh verification

Apple M4 Max, 14 logical CPUs, macOS 27.2.1 ARM64, .NET SDK 11.0.101, LLVM 23.1.6 and Apple Clang 21.0.0. Release builds had zero warnings and errors. NativeAOT publication succeeded with existing Roslyn trim and native debug information warnings. Baseline 233 passes, final 244 passes, zero failures and three Windows-only skips in each. The original differential verification remained enabled. New checks include nested lock/wait/release, pulse without enrollment, repeated pulses, floating-point fields, disjoint objects, ambiguous aliases, repeated starts, branch bypass and forwarding completion.

SHA-256 comparisons across O0, O1, O2, O3, Os and Oz matched all 144 portable IR files and 138 of 144 native objects. Only the six Dispatch objects changed. Both runs verified 24 modules at both supported integral-pointer layouts and produced 72 portable cross-objects. Target-bound modules also verified and produced objects for Darwin ARM64, Windows x64 and GNU Linux x64 and ARM64. Native execution was limited to macOS ARM64. The i386 objects exercise portable lowering only.

Guarded heap checks at O0 and O2 each exercised 4,096 lengths, two counter faults and 152 allocation failures. The Darwin dispatch guard holds back the consumer through 4,096 injected interruptions, spurious successes, timeouts and unexpected failures. It then forces selection and notification before compare-and-park. One final run balanced 387 starts and joins, 1,299,012 acquisitions and releases and 540,822 enrollments, selections and retirements. It counted 4,856 wait attempts and 657 native signals. Separate create and join faults terminated with SIGTRAP. Windows close failure remains unexecuted. Independent O1 AddressSanitizer and ThreadSanitizer builds instrumented the target-bound IR and both C drivers. All completed without reports. The dispatch driver checks drain and cancellation up to 1,048,576 items. These runs sample schedules and cannot prove all interleavings.

### Wait experiments

[DispatchWait.c](Catalyst.CCSC/Catalyst.CCSC.Tests/Programs/DispatchWait.c) redirects only selection and parking in a copy of the baseline Darwin module. Each row reports medians of three runs. The batch distributes 65,536 messages across 1, 2, 4 or 8 independent pairs, including startup and join. Eight pairs oversubscribe this host. The one-pair CPU figure is aggregate process time. A separate one-word publication probe mixes immediate and delayed signals and measures receipt after publication, excluding the intentional delay. It includes a 250 ms idle interval. Tail columns are medians of run percentiles and maxima in microseconds across 1,024 observations. Wait/wake counts come from separate counted runs. Sizes cover the whole experimental driver, including the measurement code.

| Observation limit or strategy | ns/message 1 pair | ns/message 8 pairs | Burst p50/90/95/99/max µs | CPU / idle ms | Involuntary switches | Wait/wake | Code / file bytes |
| --- | ---: | ---: | --- | --- | ---: | --- | --- |
| -1 | 4180 | 3221 | 6/10/12/18/52 | 292.1 / 0.017 | 131076 | 131072/131072 | 4528 / 35224 |
| 0 | 4187 | 3215 | 6/10/11/16/36 | 291.9 / 0.02 | 131065 | 131067/131067 | 4580 / 35224 |
| 32 | 4178 | 3218 | 6/11/12/19/33 | 291.9 / 0.017 | 131006 | 131072/131072 | 4912 / 35224 |
| 128 | 4494 | 3190 | 6/11/12/19/35 | 312.1 / 0.017 | 131073 | 131069/131069 | 4632 / 35224 |
| 512 | 4861 | 2460 | 6/11/13/22/50 | 344.6 / 0.02 | 131068 | 131059/131059 | 4632 / 35224 |
| 2048 | 3407 | 1472 | 6/11/12/16/32 | 251.3 / 0.019 | 98038 | 131049/131049 | 4632 / 35224 |
| 8192 | 145 | 85 | 6/11/12/18/33 | 19.0 / 0.02 | 17 | 20/20 | 4632 / 35224 |
| RELAX | 2914 | 2435 | 6/10/12/18/34 | 209.2 / 0.014 | 73063 | 131070/131070 | 4640 / 35224 |
| BACKOFF | 249 | 63 | 6/11/13/18/31 | 32.6 / 0.023 | 19 | 14/14 | 4728 / 35232 |
| ADAPT | 4336 | 3210 | 7/11/12/19/40 | 302.1 / 0.017 | 131072 | 131039/131039 | 4772 / 51864 |

Minus one blocks immediately. Zero only checks for selection before parking. Positive budgets observe the flag before requesting a wake. RELAX adds an ARM yield, BACKOFF progressively increases yields, and ADAPT adjusts a per-thread budget from 32 to 2,048 based on observed success. Only ADAPT adds a thread-local word. No variant adds waiter storage. All completed checksum, FIFO and broadcast checks. Counter instrumentation can alter scheduling substantially, particularly near the parking threshold. The worst single observed immediate-blocking burst sample in this series was 6,544 µs.

On this machine 8,192 relaxed observations avoided most kernel transitions in sustained work without continual idle polling. Short budgets often paid both costs. Backoff was competitive at eight pairs but slower at one pair. The history-based rule could get stuck at a short budget and increased file size. The earlier polling prototype binary measured 497.55 ns/message across three reruns at 1,048,576 messages (median). Its repeated lock acquisition while idle rules it out. No target-independent spin policy follows from these data. Thread affinity, background load, heterogeneous cores and long gaps can change the tradeoff.

### Production results

Median of three full driver runs, O2 native objects with Apple Clang O2 and dead stripping. The final batch contains 1,048,576 messages or items and three participants for increments. Thread creation, normal shutdown and joins are included.

| Measurement | Baseline | Final |
| --- | ---: | ---: |
| One-slot ns/message | 4,230.95 | 165.78 |
| One-slot messages/s | 236,354 | 6,032,091 |
| FIFO ns/item | 2,122.39 | 96.26 |
| Contended ns/increment | 6.00 | 6.74 |
| Whole driver wall / user / system seconds | 9.52 / 1.34 / 8.84 | 0.46 / 0.79 / 0.06 |
| Involuntary context switches | 4,474,676 | 18,883 |
| Retired instructions | 68.73 billion | 6.05 billion |
| Peak resident bytes | 1,851,392 | 1,835,008 |

The increment measurement varied. Alternating 15 isolated runs after a 4,096-iteration warmup yielded 6.725 and 6.448 ns/increment respectively. The waiting change does not apply to the increment loop. No contention speedup is claimed. The pthread condition-variable control measured 4,033.71 ns/message in the final series. Single reruns of the same managed fixture measured 6,363.86 ns/message on .NET and 6,281.75 on NativeAOT. The adjacent release CATTRLIB benchmark verified its callbacks and measured 4,960.45 ns for its more general synchronous round trip. Those controls have different coordination and accounting costs.

### Native size and dependencies

Each cell gives baseline → final bytes. Code means the Mach-O object `__text` section alone. Linked drivers use the matching Clang optimization and dead stripping.

| Level | Code | Object | Linked |
| --- | ---: | ---: | ---: |
| O2 | 3000 → 2652 | 6160 → 5840 | 34632 → 34664 |
| O3 | 3024 → 2764 | 6184 → 5968 | 34632 → 34664 |
| Os | 2288 → 2356 | 5704 → 5776 | 34744 → 34744 |
| Oz | 1940 → 2012 | 6928 → 7000 | 35384 → 35384 |

Sharing a multiply used Darwin ARM64 wait reduced trial O2 object text from 3,376 to 2,652 bytes with similar handoff times. It added 32 linked bytes. The O2 disassembly shows a bounded load loop, an ARM64 CAS and a conditional call to the address wait. Relative to final O2, Oz outlined more helpers, with 44 versus 25 symbols and 164 versus 117 relocations. Compact unwind rose from 384 to 992 bytes and object exception-frame data from 512 to 640 bytes. Linked stubs remained 120 bytes. Both text segments occupy 16 KiB, so the instruction savings do not release an aligned page. Link metadata and additional records account for the larger file. Unwind and security requirements remain intact.

Separate O0/O2/Oz import probes found no native dependencies for primitive arithmetic, direct Action, private lock, integer atomic and fence-only modules. One or two plain workers imported only pthread creation and join. Shared locking added lock and unlock, try-only added trylock and unlock. Notification without any wait added no wake provider. The full Dispatch object adds compare-and-park and wake with no heap, TLS or scheduler dependency.

### Repeating the comparison

Run the [macOS reproduction commands](#reproduction-on-macos-arm64) once on `57f384a` with output in `artifacts/stabilize/base` and once on the current revision in `artifacts/stabilize/final`. Keep the baseline target-bound IR. The current verification script invokes the two expected fault traps in subprocesses. The managed driver is unchanged.

```powershell
$p = 'Catalyst.CCSC/Catalyst.CCSC.Tests'
$base = Join-Path $PWD 'artifacts/stabilize/base'
$final = Join-Path $PWD 'artifacts/stabilize/final'
& "$p/VerifyDispatch.ps1" -OutputDirectory $base -CompareWaits
& "$p/VerifyDispatch.ps1" -OutputDirectory $final
foreach ($dir in $base,$final) {
    Get-ChildItem $dir -File | Where-Object Name -Match '-O[0123sz]\.(ll|o)$' |
        Sort-Object Name | ForEach-Object { $_.Name + ' ' + (Get-FileHash $_.FullName).Hash } |
        Set-Content "$dir/hashes.txt"
    foreach ($level in 'O2','O3','Os','Oz') {
        $obj = "$dir/Dispatch-$level.o"
        cc "-$level" '-Wl,-dead_strip' "$p/Programs/DispatchBench.c" $obj -o "$dir/$level"
        llvm-size -m $obj "$dir/$level"
        llvm-objdump -r $obj
        nm $obj
        Get-Item $obj,"$dir/$level" | Select-Object Name, Length
    }
}
Compare-Object (Get-Content "$base/hashes.txt") (Get-Content "$final/hashes.txt")
```

### Acceptance boundary

Ready for Phase 9 design and implementation within the approved closed borrowing model. Shared destruction, publication of independently retiring references, mutable cross-thread graphs, arbitrary monitor aliases, permanent native failure policy and post-release alias semantics still need owner decisions. Escaping handles, detached threads, general join helpers, timed source waits and arbitrary recursive monitors remain unsupported. The next phase must preserve synchronization identity across surviving class aliases. Future async lowering can reuse direct invocation, merged lifetimes and selection versus retirement. Suspension beyond a frame still needs durable storage and an approved continuation and failure model. The measurements do not establish Windows or Linux speed or correctness, long-term energy use, all producer/consumer ratios or kernel resource retention.

## Phase 9 — ordinary classes and storage optimization

### Scope and audit

At `2b3894d` CCSC already bound ordinary and sealed classes, overloaded and delegating constructors, declaration and object initializers, properties, indexers and operators. The existing planner tracked aliases, borrowed inputs, fresh results, reachable fields, writes and lifetime intervals. LLVM used private target-derived aggregates, with distinct addresses for simultaneously observable empty objects. Scalar fields, frame reuse, hidden caller destinations, immutable static graphs, invocation regions, bounded node domains, closed cycles and joined publication already worked in selected cases. No layout, allocator, ABI, runtime, failure policy or global optimization pipeline changed.

The remaining restrictions included rejecting null at a guarded unannotated parameter, losing conditional capture facts, losing initialization before a struct copy, missing target-typed scalar candidates and identifying worker roots by local name. This pass propagates possibly null arguments to a fixed point, intersects capture facts on incoming paths, recognizes fresh factory returns and supports built-in class null patterns. It checks direct initialization before a struct copy and simple private nested field initializers. Unproven dereferences still fail. The exact field assignment, copy and mutation example returned 42 at all six levels.

Stable by-value worker aliases resolve to the same original slot for conflict analysis, locking, waiting and notification. Joins still extend reachable lifetimes. Ordinary classes have no monitor field. Rebinding, ambiguous ownership, arbitrary graph publication, independently retiring shared nodes and monitor recovery through arbitrary fields remain unsupported.

Target-typed constructions now share the existing field splitting, identity and snapshot proofs. A split constructor that only assigns by-value parameters to fields evaluates the arguments once in source order and directly initializes the selected fields. Reads through reference parameters follow normal argument lowering. Dead fields and identity comparisons cannot discard argument effects. LLVM handles promotion, call inlining, loop simplification and final dead storage elimination.

### Verification and measurements

Native host was an Apple M4 Max running macOS 27.2.1 arm64, .NET SDK 11.0.101, LLVM 23.1.6 and Apple Clang 21.0.0. Release build was clean. NativeAOT publish succeeded with the existing Roslyn trimming and Apple debug-map warnings. Baseline passed 244 tests. Final passed 258 with zero failures. Both skipped three Windows x64 executable tests. The class differential ran 14 methods on 133 input pairs each at six levels against Roslyn, including integer boundaries, seeded inputs, side effects, nulls, identity, nested holders, setters and indexers. Negative cases include unsafe forwarding, reassignment, premature copies, alias races and unstable worker roots.

All 25 portable modules assembled, verified, passed O2 verification with 32- and 64-bit pointer layouts and emitted 75 i386 Linux, x64 Linux and x64 Windows objects. Four bound dispatch modules also emitted objects for Darwin ARM64, Linux ARM64 and x64, and Windows x64. Only macOS ARM64 ran natively. Recompiling the 24 unchanged baseline sources gave identical portable IR and native objects across all six modes. For the revised alias handoff fixture, only the unoptimized object differed, adding 16 bytes of text. Every optimized dispatch object remained byte-identical.

The following size comparison uses the common eight-method subset of Classes.cs. Sizes are bytes. The complete process includes the timing harness and platform alignment. Native linking used `cc -O2 '-Wl,-dead_strip'`. None of these compiler objects had undefined symbols. The harness imports clock, printf and strtoul. The separately linked single-function C reference harness occupied 33,544 bytes.

| Level | Text before / after | Object before / after | Linked before / after |
| --- | ---: | ---: | ---: |
| O0 | 1028 / 792 | 2624 / 2312 | 33864 / 33864 |
| O1, O2, O3, Os each | 96 / 96 | 632 / 632 | 33672 / 33672 |
| Oz | 68 / 68 | 680 / 680 | 33720 / 33720 |

At O0 the Point addition stack frame shrank from 48 to 16 bytes and lost its constructor call. At O2 before and after, primitive, struct, Point and forwarded factory each emitted an add and return. Alias mutation returned the input directly. Distinct empty instances returned zero. The bounded counter became a mask. A separate signed count probe reduced to a sign mask and return. No allocation, synchronization, constructor or object runtime call survived in those functions. Median published compiler wall time was 0.04 s both ways over seven invocations at O2, measured to 0.01 s.

Seven runs of 50 million runtime iterations gave these median CPU times in ns per call, including loop overhead. Each checksum was 3738928320. The identical O2 object and changing C control indicate machine variation, so the timings establish no compiler speedup.

| Primitive | Struct | Class | Factory | C |
| ---: | ---: | ---: | ---: | ---: |
| 0.913 | 0.886 | 0.945 | 0.912 | 0.919 |
| 0.768 | 0.769 | 0.769 | 0.762 | 0.758 |

The first row is the baseline and the second the final run. For dynamic storage the guarded O0 and O2 runs each verified lengths 1–4096, 152 injected allocation failures and two counter faults. At 4096 nodes the exact region requested 98,304 bytes once and released once. The streaming region requested 196,688 bytes across 13 matched acquisitions and releases. At 1,048,576 iterations unique, shared and cyclic domains made 26, 16 and 7 matched calls respectively with 416, 272 and 224 peak live bytes. The arithmetic probes needed zero provider calls.

Repeated timing after initial variation used five alternating baseline/final runs of HeapBench.c at O2, each taking the median of seven trials of 1,048,576 operations. Median exact and streaming costs at length 32,768 were 1.215 / 1.344 ns per node before and 1.220 / 1.337 after. C measured 1.225 / 1.278. Unique, shared and cyclic costs were 1.410 / 2.025 / 3.492 ns per iteration before and 1.429 / 2.063 / 3.497 after. The benchmarked heap objects were byte-identical.

DispatchGuard joined 387 workers in each of normal O2, AddressSanitizer O1 and ThreadSanitizer O1 runs. Lock and waiter accounting balanced, both injected failure traps fired and no sanitizer issue was reported. Three O2 DispatchBench runs at 1,048,576 messages gave median handoff 183.22 to 186.32 ns, increment 6.89 to 6.29 ns and queued item 108.12 to 113.51 ns. The pthread reference measured 4190.80 to 4167.52 ns per handoff. Five additional alternating runs measured 180.97 to 189.98 ns per handoff. Scheduling differences remain visible even with identical optimized code. The dispatch object and linked benchmark stayed at 5840 and 34664 bytes.

### Reproduction

From the repository root with LLVM 23 on PATH, use the Release build and publish commands above. The comparison removes newer differential-only cases so the same probe can run on both published compilers. Use the same source and change the compiler path for the baseline.

```powershell
$p = 'Catalyst.CCSC/Catalyst.CCSC.Tests'
$c = 'artifacts/publish/Catalyst.CCSC/release/ccsc'
$d = 'artifacts/phase9/reproduction'
New-Item -ItemType Directory -Force $d | Out-Null
$text = (Get-Content -Raw "$p/Programs/Classes.cs").Replace("`r", "")
$text = $text -replace '(?s)class Snapshot .*?    public static int Primitive', "public static class Classes {`n    public static int Primitive"
$text = $text -replace '(?s)    public static int SnapshotValue.*?    public static int Different', '    public static int Different'
[System.IO.File]::WriteAllText("$d/Classes.cs", $text)
& $c "$d/Classes.cs" -O2 --emit-ir "$d/Classes.ll" -o "$d/Classes.o"
cc -O2 '-Wl,-dead_strip' "$p/Programs/ClassBench.c" "$d/Classes.o" -o "$d/bench"
cc -O2 '-Wl,-dead_strip' -DREFERENCE_C "$p/Programs/ClassBench.c" -o "$d/native"
1..7 | ForEach-Object { & "$d/bench" 50000000; & "$d/native" 50000000 }
$env:CCSC_DISPATCH_IR = (Resolve-Path $d).Path
dotnet run --project $p -c Release --no-build
& "$p/VerifyPortable.ps1" -Compiler (Resolve-Path $c) -OutputDirectory "$d/portable"
& "$p/VerifyHeap.ps1" -Compiler (Resolve-Path $c) -OutputDirectory "$d/heap"
& "$p/VerifyDispatch.ps1" -OutputDirectory $d
```

### Ownership decision

Phase 9B supersedes the proposed explicit destruction API. Ordinary object storage is reclaimed automatically within the supported ownership model. External resources have separate cleanup semantics.

## Phase 9B — compiler-directed automatic reclamation

### Design and audit

The owner approved automatic storage reclamation for supported ordinary objects. Programmers construct and share objects with C# expressions. The compiler keeps an explicit owner for each materialized allocation group. It can assign that responsibility to an invocation, a caller destination, a receiving loop iteration or a local region. No release syntax, ownership annotations, global bookkeeping, runtime object headers, general reference counting, new provider or tracing collector were added.

The baseline at `d67fb80` already used fixed-point reference and write summaries, scalar replacement, frame slot reuse, hidden result destinations, collective dynamic regions, independent node domains and joined worker contexts. Three conservative restrictions stood out. Extracting a known fresh child lost its precise origin. Unrelated outer references prevented iteration-local factory calls. Independent chains could all remain allocated until exit despite disjoint live intervals.

A private object initializer with a proven fresh field can now forward the child directly to the caller. Replacing or exposing the parent invalidates the proof. Returning a borrowed input or a fresh object on different branches retains the existing selected-pointer convention. The planner follows each eligible dynamic group through reference copies, reassignments, conditional expressions, interior links and calls to its last complete consuming statement. An internal link created within the same group does not extend the group's lifetime. A visited binding set terminates cyclic alias exploration. Rebinding alone does not retire an owner.

An early end is scheduled only at an outermost statement boundary with subsequent calls or loops. Prior returns still release their own active groups after evaluating results. Later returns omit the retired group. Exact storage uses a single conditional release without an extra loop block. Growing regions release their blocks iteratively. A loop can now consume a fresh transferred result alongside an unrelated outer graph when all derived aliases stay inside the iteration. Break, continue, fallthrough and return use existing cleanup edges. Unknown escapes still require a broader valid lifetime or a diagnostic.

### Verification

Apple M4 Max, macOS 27.2.1 ARM64, .NET SDK 11.0.101, LLVM 23.1.6, Apple Clang 21.0.0. Release builds passed cleanly. NativeAOT published with the existing trimming and debug-map warnings. Baseline 258 passed, final 266 passed, zero failures, three Windows executable skips in both. Six optimization levels ran the new six-method Roslyn differential with 133 input pairs per method. The dynamic differential included four more operations on 4096 seeded inputs per level. A changed initializer and a surviving loop interior are negative cases.

All 26 portable modules assembled and verified, including O2 verification with 32- and 64-bit pointer layouts and 78 objects across i386 Linux, x64 Linux and x64 Windows. Target-bound dispatch also emitted Darwin ARM64, Linux ARM64, Linux x64 and Windows x64 objects. Only Darwin ARM64 ran natively.

Guarded O0 and O2 heap runs covered lengths 1–4096, two counter faults and 155 deterministic allocation failures each. Three new faults interrupted successive acquisitions and checked that prior groups were already released. The normal-path checks match every release to a live allocation, verify guard bytes, poison the retiring payload and require zero retained bytes. A separate Clang O1 AddressSanitizer run instrumented all 102 generated heap verification definitions and the C provider. Dispatch passed normal O2, AddressSanitizer O1 and ThreadSanitizer O1 checks with 387 joins each, balanced lock and waiter accounting and both expected fault traps. No sanitizer findings were reported. These checks cover the exercised paths. The existing non-returning failure policy does not unwind normal owners.

### Reclamation measurements

Payload bytes exclude allocator overhead and instrumentation. At 4096 nodes per chain, the following cases kept the same total allocations and releases before and after. The overlapping case deliberately reads the earlier chain through an alias after replacement.

| Case | Logical nodes | Acquires / releases | Total bytes | Peak before | Peak after |
| --- | ---: | ---: | ---: | ---: | ---: |
| Three successive exact factory results | 12288 | 3 / 3 | 294912 | 294912 | 98304 |
| Two overlapping exact results | 8192 | 2 / 2 | 196608 | 196608 | 196608 |
| Two successive growing results | 8192 | 26 / 26 | 393376 | 393376 | 196688 |

Two local exact chains also peaked at one 98304-byte block. The new loop case retains one outer graph across break and continue. From 16 to 65536 requested rounds, peak live storage stayed at two blocks and 768 bytes. At the longest run it constructed 1048560 logical nodes, requested 25165440 bytes across 65535 acquisitions and released all 65535. At 1048576 iterations the original unique, shared and cyclic domains still peaked at 416, 272 and 224 bytes with 26, 16 and 7 matched calls respectively.

### Native results

The common sequential graph benchmark used published O2 objects and `cc -O2 '-Wl,-dead_strip'`. Five alternating runs per compiler, each with one warmup and seven measured CPU-time trials of 256 calls constructing three 4096-node chains, gave medians of 1.475 and 1.104 ns/node. Checksums matched. This improvement is specific to the measured sequential workload. The O2 probe module shrank from 3372 to 3320 bytes of text and 4328 to 4272 object bytes. Its sequence function's stack frame shrank from 80 to 64 bytes. Both linked executables occupied 33752 bytes. Only malloc and free were imported by the object, with atoi, clock and printf added by the harness.

Recompiling the original 25 programs gave identical native objects at O1, O2, O3, Os and Oz. At O0 only Heap, HeapExtent and MemberHistory changed, reducing text by 28, 4 and 4 bytes respectively. Classes.cs retained 220 bytes of O2 text and zero undefined symbols. Primitive, struct, class and forwarded factory additions still use an add and return, alias return uses four bytes, and distinct empty identities use eight bytes. Automatic.cs had 164 bytes of O2 text and zero imports. Two extracted children with an increment reduced to two adds and a return. The mixed borrowed/fresh mutation still used a 16-byte frame.

The Phase 9 arithmetic harness gave final medians of 0.771, 0.772, 0.770, 0.772 and 0.775 ns/call for primitive, struct, class, factory and C respectively. Median cold process invocation time for the published compiler remained 0.04 seconds at 0.01-second resolution. Five repeated HeapBench runs at length 32768 gave exact/streaming medians of 1.240/1.336 before, 1.213/1.347 after and 1.243/1.271 ns/node in C. Unique/shared/cyclic medians were 1.410/2.000/3.507 before and 1.441/2.002/3.509 ns per iteration after. Five repeated 1048576-message dispatch runs measured 182.21 to 189.85 ns per handoff, 7.24 to 6.65 ns per increment and 113.38 to 118.35 ns per queued item. The optimized code for these controls was identical. Timing variation does not establish a change in compiler performance or synchronization cost.

### Reproducing the sequential comparison

Use the Phase 9 Release verification commands above with the current test sources. For the comparison use the same probe with both published compilers. The two omitted methods are additional verification cases, including the batch lifetime that the baseline rejects. The complete suite uses the full file.

```powershell
$p = 'Catalyst.CCSC/Catalyst.CCSC.Tests'
$c = 'artifacts/publish/Catalyst.CCSC/release/ccsc'
$d = 'artifacts/phase9b/reproduce'
New-Item -ItemType Directory -Force $d | Out-Null
$heap = (Get-Content -Raw "$p/Programs/Heap.cs").Replace("`r", "")
$heap = $heap -replace '(?s)    \[CCSC.NativeExport\("heap_local_pair"\).*?(?=    \[CCSC.NativeExport\("heap_sequence"\))', ''
$heap = $heap -replace '(?s)    \[CCSC.NativeExport\("heap_batches"\).*?(?=    \[CCSC.NativeExport\("heap_received"\))', ''
[System.IO.File]::WriteAllText("$d/Heap.cs", $heap)
& $c "$d/Heap.cs" -O2 --emit-ir "$d/probe.ll" -o "$d/probe.o"
cc -O2 '-Wl,-dead_strip' -DAUTOMATIC "$p/Programs/HeapBench.c" "$d/probe.o" -o "$d/sequential"
& "$d/sequential" 4096
```

### Remaining boundaries

A non-replayable chain with unbounded retained input genuinely needs growing storage. Arbitrary pointer retention and concurrent mutation cannot be inferred from an opaque call. The outermost-statement restriction, conservative handling of embedded holders, unresolved alias merges and limited dynamic factory transfers are implementation limits. Richer field summaries, path-specific liveness and tighter bounds on surviving generations could remove more diagnostics. Some safe programs still need a guarded local or a clearer borrowing boundary. No supported ordinary object requires programmer-written release.

A join ends one worker's access, while other workers, aliases and waiters may still observe the object. Keep shared storage stable through every required completion. Early group release excludes worker participation. General cross-thread retirement and mutable publication remain unsupported. A future suspension would need a separate live set and durable ownership until completion, without burdening synchronous paths.

For native resources, a future approved `using` statement or declaration could bind a supported Dispose pattern through Roslyn, evaluate the resource once and emit reverse-order cleanup at lexical exits including returns and loop branches. Resource sharing, failure semantics and any interface or unwinding requirements need separate decisions. Last memory use cannot determine when to close an external handle.

Ready for Phase 10 design within the existing ordinary class subset. Stabilize broader escape and publication proofs before allowing virtual calls to participate in early release. Virtual layout, dispatch effects, resource cleanup, shared reclamation and permanent exhaustion behavior remain owner decisions.

## Phase 9C — bounded generations and physical storage reuse

### Storage decisions

At `899274c`, a repeated factory with no escaping result already released its owner on the iteration edge. Every new call still began with an empty cell. In the forwarded countdown workload, lengths zero through seven therefore acquired 0, 1, 2, 2, 3, 3, 3 and 3 growing blocks respectively. Each block held a predecessor and space for 1, 2 or 4 nodes. The batch workload allocated a fresh exact block for each independent result even though the length never changed.

The planner now follows count parameters backwards through direct forwarding, including recursion with unchanged parameters. It uses the existing iteration isolation proof before assigning each receiving call its own bounded array. Constant or masked inputs bound all paths. The exact induction variable or remaining countdown selects the slot without another cursor. A second call need not reserve the first call's maximum. For invariant runtime extents, the first actual construction acquires an exact block. The loop retains that owner until exit while a separately saved graph remains untouched. Changing sizes still retire each iteration. The last complete use of a group can now end inside a non-repeating branch when both the site and all aliases stay there.

For a closed single-site graph with unconditional periodic root resets, one countdown period supplies distinct slots. No edge can carry an observable object across the cut, including a back edge. This removes the corresponding tracing state even when other domains in the method still need ownership updates. The proof rejects bypasses and incomplete resets. Each new optimization has a conservative 512-byte array budget. There is no variable unbounded stack allocation, global cache or public ABI change.

### Measurements

Apple M4 Max, macOS 27.2.1 ARM64, .NET SDK 11.0.101, LLVM 23.1.6, Apple Clang 21.0.0. Release NativeAOT compilers, identical baseline source files at O2, native system linkage with `cc -O2 -Wl,-dead_strip`. Guarded provider measurements at O0 and O2 exclude harness overhead. Each successful acquisition had a matching release. Peak is simultaneous requested bytes. Frame sizes come from the O2 function prologues, excluding callees.

| Workload | Acquisitions before → after | Peak bytes | Frame bytes |
| --- | ---: | ---: | ---: |
| Forwarded chains | 2,228,224 → 0 | 136 → 0 | 64 → 112 |
| Width 16, 65,536 rounds | 65,535 → 2 | 768 → 768 | 96 → 96 |
| Closed cycles | 7 → 0 | 224 → 0 | 112 → 528 |
| Mixed domains | 23 → 16 | 664 → 384 | 176 → 336 |
| Unique chain | 26 → 26 | 416 → 416 | unchanged |
| Shared chain | 16 → 16 | 272 → 272 | unchanged |

Except for batches, runs used 1,048,576 iterations. Forwarding built 3,670,016 logical nodes, replacing 91,226,112 cumulative requested bytes with seven frame slots. The batch built 1,048,560 nodes and requested 768 bytes instead of 25,165,440. The peak remained two live blocks. At 16, 256, 4096 and 65,536 rounds, calls fell from rounds minus one to two. The cyclic case trades a larger fixed frame for direct indexing. Mixed domains eliminated 393,216 sweeps and 655,360 visits while preserving 3,276,800 retains and as many decrements. The nested branch test consumed two successive 384-byte results with one block live at a time.

Build `Programs/HeapBench.c` with `-DGENERATIONS` and link the Heap and Independent objects. Arguments `1048576 16` give one warmup then seven CPU-clock samples. Median ns per input unit, normalized by the first argument for all three columns, were 32.372 → 1.818 for forwarding, 1.435 → 0.692 for batches and 3.246 → 1.148 for cycles. Checksums matched from 16 through 4,194,304 inputs. Short runs approach clock resolution. A local C control using explicit seven- and 32-slot arrays took 2.032 and 1.113 ns respectively. These are sampled comparisons. No managed runtime speed comparison was made.

| Original O2 module | Text bytes | Object bytes |
| --- | ---: | ---: |
| Heap | 4056 → 4040 | 5144 → 5120 |
| Independent | 2840 → 2304 | 3584 → 2976 |
| Integration | 8436 → 8004 | 9696 → 9232 |

The linked O2 benchmark stayed 33,736 bytes with a 16 KiB text segment. At Oz it fell from 34,072 to 34,040 bytes. Heap O3 grew by 24 text bytes in the batch function, where LLVM generated additional conditional exit paths around retained storage. Other dynamic users still import malloc and free. Generations has no undefined symbols.

Of the 26 original programs only those three changed IR or objects at any of the six levels. Classes and Automatic retained 220 and 164 O2 text bytes and no imports. The four addition paths remain eight bytes each, alias return four, distinct identities eight and child extraction twelve. Primitive, struct, class and factory samples remained near 0.68 ns. Dispatch measured 193.41 → 192.69 ns/message at 1,048,576 messages (three-run medians). Identical code makes timing variation in unchanged programs inconclusive. Five separate compiler processes on a generated 80-step forwarding chain with 120 aliases and 120 construction sites had median wall times of 0.04 s both ways and peak resident medians of 93,814,784 → 93,782,016 bytes. These measurements include startup. Analysis iterations were not instrumented.

### Verification and remaining scope

Release build passed. NativeAOT published with existing trimming and Apple debug-map warnings. The suite moved from 266 to 272 passing cases, zero failures and three Windows-only skips. The new checks compare simultaneous chains, alias writes, named arguments, varying lengths, nested exits and dynamic reset periods with Roslyn. Five additional local variants covered unknown, oversized, exact, negative and mutated counts against the preserved compiler on 512 inputs each. Guarded runs covered lengths 1–4096, poisoned retirement, two counter faults and 157 injected failures per run, including both batch acquisitions and a dynamic cyclic fallback. Heap AddressSanitizer and dispatch AddressSanitizer and ThreadSanitizer runs passed. All 27 portable modules verified under both pointer layouts with 81 objects for i386 Linux, x64 Linux and x64 Windows. Four target-bound dispatch modules emitted objects. Only Darwin ARM64 ran natively.

The unique chain can grow with a different seed. A saved interior root can outlive a head reset in the shared chain. The latter could benefit from a proof separating the current chain and an older suffix. Replacement still needs a bound across a field read of the previous result and a second receiving context. The million-step replacement sample still made 2,752,512 requests. Other opportunities include disjoint branch slot sharing, partial subgraph retirement and avoiding redundant initialization where fields are definitely overwritten. Unbounded input and arbitrary escaping pointers cannot justify finite arrays.

Ready for Phase 10 design within the supported ordinary class model. A virtual call needs conservative effects over all possible targets before it can participate in these proofs. Stable shared roots must survive every worker and waiter. Future suspension must preserve live slots and owners outside a returning native frame and account for all completion paths. Shared retirement, unrestricted graphs, virtual representation, async and resource disposal remain separate work.

## Phase 10 — single inheritance and polymorphic calls

### Representation and call analysis

The earlier planner could size an object from its declared class and follow one callee per call. A derived object can add fields and change behavior through a base view. CCSC now orders fields base first, keeps hidden fields distinct and uses one receiver address. The private result convention accounts for concrete sizes and separate graph members. The compiler excludes uncertain base-shaped storage from ordinary slot coalescing.

The [language reference](docs/lang/en-US/language-reference/index.md#inheritance) describes construction, hiding and override semantics. Derived initializers run before the base constructor. The receiver already has its final dispatch behavior during a virtual call from that constructor. An explicit base call goes directly to the selected implementation.

A per-compilation plan caches Roslyn override chains and possible implementations. An immutable alias, exact construction or common implementation can yield a direct call. A two-way construction can preserve its original condition for direct dispatch after argument evaluation. The [compiler reference](docs/lang/en-US/compiler-reference/index.md#inheritance-and-dispatch) describes the remaining private pointer and table cases. Unused abstract prototypes disappear during portable IR cleanup. A surviving unresolved abstract call is an error.

The fixed-point analysis incorporates possible captures and null inputs across overrides. Worker conflict analysis follows the possible implementations. A fixed method group needs one concrete entry. A base alias of a stable worker root uses the same monitor as the derived view. The compiler rejects incompatible virtual return conventions instead of guessing ownership.

### Replacement and storage measurements

At `656e035` each replacement evaluated a scalar argument from the old head, acquired fresh growing blocks, then retired the old owner. The existing isolation proof excludes surviving aliases. For an uninterrupted countdown ending in a prepend, the final node sees count zero. An unchanged field assigned that count plus a constant therefore bounds the previous-result input. The mask contributes at most seven and the field at most one. The other call to the same factory takes an independent masked extent of at most 32. Neither bound depends on iteration count or seed.

The guarded provider ran the original replacement workload at seed 1847. The old peak was six live blocks and 336 requested bytes. Both compilers produced the same checksum at each size, including 1,048,577 at the largest size. Each acquisition had a matching release.

| Iterations | Old acquisitions | Old cumulative bytes | New acquisitions and requested bytes |
| ---: | ---: | ---: | ---: |
| 16 | 42 | 1,936 | 0 |
| 256 | 672 | 30,976 | 0 |
| 4,096 | 10,752 | 495,616 | 0 |
| 65,536 | 172,032 | 7,929,856 | 0 |
| 1,048,576 | 2,752,512 | 126,877,696 | 0 |

The replacement array reserves eight 16-byte nodes. The O2 function frame grew from 112 to 128 bytes and text shrank from 384 to 176 bytes. The second caller reserves 32 nodes. Its frame grew from 96 to 624 bytes while provider calls fell from 17 to 16 and peak provider bytes from 296 to 272. These are local frame adjustments excluding callees. Keeping that second graph out of the provider costs substantial stack for short inputs. A separate variable-result factory preserves the original replacement and failure paths.

Using identical original Integration sources, O2 text fell from 8004 to 7708 bytes and the object from 9232 to 8896 bytes. The complete module still imports calloc, malloc and free for other graphs. All 26 other original fixtures retained identical portable IR and native objects at O0, O1, O2, O3, Os and Oz. Classes, Automatic and Generations retained 220, 164 and 240 O2 text bytes with no undefined symbols. Four addition paths remain eight bytes each, alias return four, distinct identities eight and child extraction twelve. The forwarded and periodic workloads retained zero provider calls. The width-16 batch retained two calls and 768 peak bytes. Unique and shared chains still used 26 and 16 calls. A surviving historical reference can retain a suffix after the current head resets. This pass does not infer a universal bound from that sample.

### Verification and performance

Apple M4 Max, macOS 27.2.1 ARM64, .NET SDK 11.0.101, LLVM 23.1.6 and Apple Clang 21.0.0. Release build passed. NativeAOT publish retained the existing Roslyn trimming and Apple debug-map warnings. The suite moved from 272 to 287 passing, zero failures and three Windows-only skips. Roslyn differential checks include constructor-time overrides, hidden fields and slots, abstract and sealed methods, inherited automatic and explicit properties, virtual indexers, replacement, saved struct copies, different concrete result sizes, argument capture, borrowing and fresh results. Negative cases include illegal inheritance, downcasts, mixed ownership and unsynchronized worker mutation. A dead helper with no instantiated target exposed a premature abstract-call diagnostic and is now covered.

All 29 portable modules assembled and verified under both pointer layouts. Object generation produced 87 objects across i386 Linux, x64 Linux and x64 Windows, plus four target-bound dispatch objects. Only Darwin ARM64 executed natively. Guarded heap runs at O0 and O2 covered 4096 lengths, two counter faults and 157 injected failures each. Heap and inheritance AddressSanitizer runs passed. Dispatch guards passed under AddressSanitizer and ThreadSanitizer. The inherited monitor case also passed 2000 native iterations. The separate worker run did not instrument the inherited method with ThreadSanitizer.

At O2 the exact inherited addition is `add w0, w1, w0` and `ret`. The two-way Choice example uses four instructions and no dispatch metadata. The larger Inheritance object has 1068 bytes of instructions, 11 indirect call or tail-branch instructions and five constant tables with 19 pointer entries, 19 table relocations and 168 bytes including padding. Its other relocations are 16 in text, eight in compact unwind and twelve in exception frame data. The executable places the tables in `__DATA_CONST`. There are no generated thunks or undefined symbols in either object. A materialized Addition uses one pointer and two 32-bit fields, 16 bytes on this target. Dispatch, Ownership, Reassign and Factory reserve 80, 96, 128 and 48 frame bytes respectively.

| Optimization | Inheritance object bytes | Linked inheritance and choice benchmark bytes |
| --- | ---: | ---: |
| O0 | 10808 | 36136 |
| O1 | 4064 | 34696 |
| O2 | 4048 | 34696 |
| O3 | 4096 | 34696 |
| Os | 4032 | 34696 |
| Oz | 4184 | 34792 |

The local harness used O2 native objects, `cc -O2 -Wl,-dead_strip`, system linkage, one warmup and seven timed CPU-clock samples. The original replacement workload improved from 41.595 to 3.896 ns/iteration at 1,048,576 iterations. At four million calls the inherited addition, two-way choice, constructor, virtual factory, mixed ownership and combined dispatch/indexer workloads measured 0.769, 0.764, 0.751, 1.524, 2.034 and 7.089 ns/call. The cases have different responsibilities. A separate less predictable factory input stream used the low 16 bits of the iteration and high 16 bits of its product with 2654435761 modulo 2^32. All four implementations produced checksum 2068359198. CCSC measured 1.880, C with a function pointer 1.664, C++ virtual dispatch 1.972 and ordinary optimized .NET 3.503 ns/call. C++ linked libc++ only for that control. The .NET run used Stopwatch and managed allocation. The controls are local experiments, not portable performance guarantees.

At 1,048,576 messages, the native dispatch benchmark measured 193.83 before and 182.66 ns/message after in three-run medians. Dispatch code was identical. Ordinary primitive, struct, class and factory arithmetic measured 0.797, 0.773, 0.783 and 0.777 ns/call against 0.776 for C in the final run. Timing changes with identical objects are inconclusive.

Five compiler processes on the previous 80-forwarder fixture measured a median 0.05 s both ways and median maximum resident sizes of 93,814,784 and 94,109,696 bytes. A generated hierarchy with 96 chained classes, 64 siblings, 16 virtual methods and 240 calls measured 0.07 s and 111,198,208 bytes. These local measurements include startup.

Reproduce the inheritance harness from a Release publish on Darwin ARM64 with PowerShell.

```powershell
$p = 'Catalyst.CCSC/Catalyst.CCSC.Tests/Programs'
$c = 'artifacts/publish/Catalyst.CCSC/release/ccsc'
$d = 'artifacts/phase10/reproduce'
New-Item -ItemType Directory -Force $d | Out-Null
foreach ($name in 'Inheritance','Choice') {
    & $c "$p/$name.cs" -O2 --emit-ir "$d/$name.ll" -o "$d/$name.o"
}
& cc -O2 '-Wl,-dead_strip' -DINHERITANCE "$p/ClassBench.c" "$d/Inheritance.o" "$d/Choice.o" -o "$d/bench"
1..8 | ForEach-Object { & "$d/bench" 4000000 }
```

### Remaining work

The closed-world candidate set can retain unnecessary slots and sibling implementations. Alias-sensitive target refinement and smaller result buffers could reduce indirect calls and frame usage. Mixed fresh and borrowed virtual results, dynamically transferred virtual owners, certain nested base-constructor results, reference-bearing virtual automatic properties and multiple possible worker entries remain restricted. Broader polymorphic graphs and native Windows and Linux execution need stabilization.

Phase 11 design can reuse identity, resolved targets and effect propagation. Interface mapping and representation require their own approval. Generic specialization must resolve concrete layouts before slot selection. Suspension requires storage and ownership that outlive a returning frame and cover all completion paths. No interface, generic or asynchronous metadata is reserved.

## Phase 10B — polymorphic ownership and storage from `da2104f`

### Implemented subset

The earlier dispatch planner widened most factory and parameter receivers to every instantiated sibling. A worklist now joins concrete constructions at by-value bindings, fields and ordinary method returns. Unknown sources widen the result. Simple forwarding returns reuse the original arguments. Conditional getters and setters can use the selection already evaluated by the caller. A common inherited implementation needs only one call. The planner omits unneeded table entries and can bound a nonvirtual factory result by the layouts it produces. The common prefix includes a dispatch pointer even when a subclass introduces the family's first indirect slot.

Mixed virtual calls preserve the selected reference, including the identity of a borrowed argument. Compatible single-site virtual chains can transfer an owner to the caller. A nested allocation supplied to a base constructor can live in the caller's construction result. Virtual automatic properties support class references through backing-field read and write summaries. A method group can capture a selection of fresh frame objects before the source binding changes. A direct private worker entry uses the captured receiver's immutable slot. Concurrent effects include all candidate methods. Synchronized entries still need one stable monitor context.

The previous planner kept a bounded array even when callers could only observe the final head. A closed set of scalar consumers with no predecessor reads can now reuse one slot. This reduced the replacement and borrowing destinations from eight and 32 nodes respectively to one node each. The borrowing frame fell from 624 to 112 bytes on Darwin ARM64. The separate borrower chain still used 16 acquisitions with 272 peak requested bytes. A variable extent without the established bound still takes the dynamic path. Disjoint constructions can reuse compatible storage subject to the complete layout and observable lifetime, including outstanding joins.

A leaf reference can already survive indefinitely as a scalar snapshot in the History probe. For a single immutable chain with a periodic head reset and a separate saved cursor, two periods suffice when the cursor only takes the head, clears or advances down its own suffix. At each new period the compiler chooses the array outside the saved suffix. The original Shared workload reserves 32 nodes (512 payload bytes) and one index. At 1,024 and 1,048,576 iterations it went from 16 acquisitions and releases with 272 peak provider bytes to zero. This removes per-node count updates and release traversal. The previous Unique workload still uses 26 acquisitions and 416 peak bytes at seed 1. Other seeds can suppress all resets and grow the chain without a fixed bound. Mutable graphs and other historical roots still use checked counts, traversal or collective retirement where required.

### Measurements

Apple M4 Max, macOS ARM64, .NET SDK 11.0.101, LLVM 23 and Apple Clang. The measurements below compare the preserved Phase 10 compiler with the Phase 10B publish before the final conservative common-prefix sizing guard. Original Inheritance, Choice, Integration and Independent inputs were compiled independently at all six levels. The linked column uses the original ClassBench.c inheritance driver, system linkage and `cc -O2 -Wl,-dead_strip`. Values are bytes.

| Level | Inheritance object before | After | Linked before | After |
| --- | ---: | ---: | ---: | ---: |
| O0 | 10808 | 11152 | 36136 | 36072 |
| O1 | 4064 | 2976 | 34696 | 34424 |
| O2 | 4048 | 2632 | 34696 | 34424 |
| O3 | 4096 | 2664 | 34696 | 34424 |
| Os | 4032 | 2616 | 34696 | 34424 |
| Oz | 4184 | 2880 | 34792 | 34424 |

O2 Inheritance text fell from 1,068 to 720 bytes, constant dispatch data from 168 to 88 bytes including padding, surviving tables from five to four and pointer relocations from 19 to ten. Total relocation records fell from 55 to 25. The repeated baseline counted eleven `blr` calls and two `br` tail branches. The remaining `blr` selects the store behavior in Ownership. Neither object imported an external symbol. The five-instruction Factory uses `lsl`, `cmp`, `csneg`, `add`, `ret` with no stack frame. The new exact factory probe used addition and return. The conditional factory probe used multiplication, addition, comparison, conditional selection and return.

Medians in ns per call or loop step follow one warmup and seven alternating samples with matching checksums. The inheritance driver used four million calls and the chain driver used 1,048,576 steps with seed 1847 except Unique (seed 1). These are local CPU-clock measurements.

| O2 workload | Before | After |
| --- | ---: | ---: |
| Inherited addition | 0.767 | 0.767 |
| Virtual calls and indexers | 7.226 | 1.022 |
| Factory | 1.530 | 0.783 |
| Ownership | 2.039 | 1.535 |
| Replacement | 3.980 | 1.078 |
| Borrowing | 1.918 | 1.925 |
| Shared suffix | 2.100 | 2.552 |
| Unique | 1.464 | 1.444 |

The shared suffix exchanged provider activity for a larger fixed frame and slower execution. No speedup is claimed for that tradeoff or for small differences on unchanged code. On the previous unpredictable factory input stream, the checksum was 2068359198 throughout. CCSC measured 1.891 then 0.770 ns, the C function pointer control 1.705, the C++ virtual control 1.970 and optimized .NET 3.520. The latter controls use the Phase 10 harness and linkage. No NativeAOT application comparison was established. The hierarchy stress input from Phase 10 measured a median 0.07 seconds both ways including startup, with median peak resident bytes of 111083520 and 111181824.

### Evidence and open work

The Release suite grew from 287 to 300 passes with zero failures and three Windows-only skips. The new cases include Roslyn differential checks, native capture and monitor checks, and diagnostics for a possible conflicting override and unguarded nullable read. The guarded provider covered 4,096 lengths, two counter faults and 157 injected allocation failures at O0 and O2. The input-dependent reset case preserves the counted fallback checks. AddressSanitizer covered inheritance and the new polymorphic probes including 57,376 paired dynamic acquisitions and releases with eight peak blocks. Dispatch verification includes AddressSanitizer and ThreadSanitizer on the target-bound inherited and polymorphic worker methods. These runs cover the exercised schedules only.

The final Release build passed and NativeAOT publish retained the Roslyn trim and Apple debug-map warnings. The final Inheritance, Choice and Integration objects matched the measured Phase 10B objects at every optimization level. Compared with the original baseline, 26 of 29 existing programs had identical portable IR and native objects at every level, including Classes, Automatic, Generations, Choice and Dispatch. Independent gained a fallback fixture. The other changed programs were Inheritance and Integration.

Across seven standalone arithmetic runs the baseline and final primitive, struct, class and ordinary factory medians were 0.769/1.058, 0.759/1.056, 0.765/1.059 and 0.766/1.058 ns. The C control shifted from 0.773 to 1.059 ns between sessions. At 1,048,576 messages the median of three dispatch runs moved from 194.82 to 245.81 ns/message with byte-identical objects. These separate sessions cannot isolate a compiler effect.

The portable checks covered 33 modules, both integral pointer layouts and 99 objects for i386 Linux, x64 Linux and x64 Windows. Worker binding also covered ARM64 Linux and Darwin ARM64. Only macOS ARM64 was executed natively. Windows and Linux native loading, linking and synchronization remain unverified. Use the existing native host toolchain for the first three PowerShell commands below. The final command requires macOS ARM64.

```powershell
dotnet build Catalyst.CCSC/Catalyst.CCSC.slnx -c Release
$env:CCSC_DISPATCH_IR = (New-Item -ItemType Directory -Force artifacts/phase10b/reproduce).FullName
dotnet run --project Catalyst.CCSC/Catalyst.CCSC.Tests -c Release --no-build
pwsh -NoProfile -File Catalyst.CCSC/Catalyst.CCSC.Tests/VerifyDispatch.ps1 -OutputDirectory $env:CCSC_DISPATCH_IR
```

This remains a subset. Symbol-wide joins can conflate instances and call contexts. General path-correlated property, indexer and recursive virtual-return inference, globally minimal tables, incompatible dynamic destinations, deeper base-published graphs, arbitrary mutable suffix retirement, whole-call-chain stack budgeting and independently retiring shared storage remain open. The conservative fallbacks are implementation limits. Preserving aliases through their final use and every worker through its final join are semantic requirements.

For Phase 11, resolve each interface member against each candidate concrete type through Roslyn, including inherited and explicit implementations. Reuse the same identity, effect union and destination checks. Separate interface slot mapping from class override roots and consider a private object pointer with a shared witness table only where a direct call cannot be proven. Representation still needs approval. Specialize generic receivers before computing layouts. Future asynchronous summaries need to distinguish synchronous completion from suspension and carry surviving owners until every completion path is covered. No interface, generic or async metadata has been added.

## Phase 11

### Source interfaces

Starting from the Phase 10B implementation and the roadmap in `b8be411`, the compiler supports ordinary non-generic source contracts, multiple and diamond inheritance, explicit and implicit methods, overloads, properties, indexers, inherited implementations and reimplementation. See the [language subset](docs/lang/en-US/language-reference/index.md#interfaces) and [private dispatch rules](docs/lang/en-US/compiler-reference/index.md#interface-dispatch).

Object identity, worker captures, stable monitor aliases and storage ownership follow the concrete object. Dynamic implementation sets include ordinary class members and share compatible result conventions. A scalar automatic initializer alone no longer forces a separate embedded allocation for a directly returned single root. Struct implementation preserves ordinary copies. Conversions needing boxing, runtime discovery, external interface signatures, general shared retirement and incompatible result lifetimes remain unsupported.

### Verification

On an Apple M4 Max running macOS ARM64, .NET SDK 11.0.101, runtime 11.0.1 and LLVM 23, the Release baseline passed 300 tests. The expanded suite passed 310, with zero failures and the same three Windows-only skips. Release build and NativeAOT publish succeeded. Publish emitted trimming and native debug module warnings. Seeded differential checks use Roslyn as the reference at O0, O1, O2, O3, Os and Oz. Additional native checks covered signed zero, infinities, NaN, subnormal and largest finite doubles through copied interface fields at all six levels.

The 37 portable modules passed LLVM reparsing and verification with 32- and 64-bit layouts. LLVM generated 111 objects for i386 Linux, x64 Linux and x64 Windows. Separate worker modules were bound and compiled for ARM64 Darwin, ARM64 Linux, x64 Linux and x64 Windows. Only the Darwin ARM64 results establish native execution. All 372 IR and object hashes for the 31 unchanged Phase 10B programs matched across six levels.

Normal, AddressSanitizer and ThreadSanitizer dispatch runs included interface captures and monitor aliases. Guarded heap verification covered 4,096 lengths, two counter faults and 157 allocation failures. The batch case retained two acquisitions and releases with 768 peak bytes. A separate instrumented 65,536-call interface region sweep recorded 459,008 allocations and matching releases, zero outstanding after each call and 5,120 peak allocator bytes. The same sweep passed AddressSanitizer. These counts use redirected providers in verification copies.

### Darwin ARM64 measurements

Release CCSC at O2 produced these instruction sizes. Exact addition, the three-level override with a base call and diamond forwarding each took eight bytes. Identity reduced to a four-byte return. Conditional arithmetic used 20 bytes with a conditional select. Two explicit methods plus the public member folded to a constant in eight bytes. Mixed ownership used a 16-byte frame without a heap import. The general three-way fixture retained one indirect call and a 48-byte frame. The combined Interfaces object contained 284 instruction bytes and no separate dispatch data. The synthetic backend object had 160 instruction bytes, two two-entry tables, 32 bytes of constant data, four function relocations and one indirect call. Its static path used eight bytes. Neither object imported symbols. The region object used malloc and free.

A temporary scalar C driver linked by host cc at O2 with dead stripping measured 33,624 bytes with separately compiled C controls, 33,824 with the O2 interface object and 33,856 with Oz. Median CPU ns per call over three ten-million-call batches were 0.745 direct, 0.749 conditional, 1.596 indirect and 1.058 mixed ownership at O2. The corresponding C baselines were 0.769, 0.771, 0.773 and 0.765. The C control uses direct arithmetic selection. These driver-specific results include call overhead.

A generated multiple-interface diamond workload with independent exact constructions used 100, 500 and 1,000 source types. Published O2 compiler wall times were 0.04, 0.09 and 0.17 seconds, with peak RSS about 82, 106 and 127 MiB. Portable IR grew from 28,728 to 151,516 to 305,268 bytes. Linked executables measured 18,280, 24,664 and 32,728 bytes. These runs do not establish worst-case complexity for dense dynamic dispatch. Internal pass counts and per-analysis timings were not instrumented.

### Mathematics

Use the [PowerShell benchmark instructions](docs/lang/en-US/compiler-reference/index.md#mathematics-measurements). The optional original library ran on .NET from the owner's source tree. No original source is bundled. Each row reports median ns per iteration over seven batches of 1,048,576 after three warmups, seed 1847, O2 native object linked with host cc as a dynamic library. The .NET columns use the original generic vectors for the first three rows and the shared interface workloads for the last two.

| Workload | CCSC | .NET tiering off | CCSC in tiered run | .NET tiering on |
| --- | ---: | ---: | ---: | ---: |
| Move2 | 0.685 | 1.287 | 0.818 | 1.002 |
| Dot3 | 0.651 | 0.826 | 0.671 | 0.837 |
| Blend4 | 0.624 | 1.839 | 0.616 | 1.388 |
| Transform | 0.610 | 1.904 | 0.648 | 0.902 |
| ColorBlend | 0.636 | 1.314 | 0.643 | 1.339 |

Before implementation the three concrete CCSC loops measured 0.878, 0.902 and 0.871 ns with tiering off in the harness. Timing variation alone does not establish an optimization gain. All five final kernels contained four-lane ARM64 SIMD and no calls or undefined symbols. A negative seed exercised the alternate transform at all six optimization levels.

Ordinary vectors and the constrained struct control measured zero managed bytes. A shared interface box cost 24 bytes per batch. Both the local conversion loop and the escaping interface control measured 24 MiB per batch, with 21 process-wide generation-zero collections over seven batches each. The class interface kernels measured zero or 24 bytes per batch. Allocation is sensitive to JIT and escape behavior. These observations do not identify the source of GC activity in an application.

For Phase 12, specialize by complete closed type identity and reuse the existing member mapping before choosing storage. Prioritize constrained direct struct calls and preserve numeric operators and floating-point semantics. Original vector record structs, generic numeric contracts, static abstract members and enums exceed the current language subset. Their individual support requires future scope. Further work includes reducing connected table padding, improving joined target precision and scalarizing remaining mixed ownership temporaries.

## Phase 12

### Closed source generics

From `38e182c`, the [language subset](docs/lang/en-US/language-reference/index.md#generics) includes ordinary generic types and methods, inference, overloads, nested constructions, recursive methods, constraints, generic inheritance, interface implementations, static abstract operations, numeric identities and selected numeric conversions. See the [specialization pipeline](docs/lang/en-US/compiler-reference/index.md#compile-time-specialization). Storage, worker and ABI checks operate on closed bodies. No generic runtime or new package is required.

The frontend rebinds symbol-directed syntax nodes. A changed overload or hidden member can require rejection. The implementation conservatively visits ordinary members of requested types. It does not guarantee minimal discovery from exports alone. The expansion check detects repeated structural growth. More coverage is needed for complex recursive substitutions, implicit conversions and overload changes, especially constructors and operators. General cross-specialization body folding, virtual generic methods and full numeric contracts remain open.

The original Catalyst vectors and ranges use generic record structs. The color types also use records, generic contracts, rounding and clamping. Angle and quadrant depend on further language support including enums. Original files were used only for .NET comparison. The CCSC kernels use ordinary structs with equivalent arithmetic. Generic normalization uses a double square root and converts the scale back to float.

### Verification and reproduction

On Apple M4 Max Darwin ARM64 with SDK 11.0.101, .NET 11.0.1 and LLVM 23, Release build and NativeAOT publish succeeded. Publishing reported trimming and debug module warnings. The baseline passed 310 tests and the expanded run passed 313 with zero failures and the same three Windows-only skips. The suite includes seeded Roslyn differential checks, linked generic results, captured generic workers and expansion diagnostics. All six optimization levels were exercised. Portable verification covered 39 modules, both pointer layouts and 117 cross-target objects for i386 Linux, x64 Linux and x64 Windows. Target-bound workers also compiled for ARM64 Linux and Darwin. Native execution was limited to Darwin ARM64.

Normal dispatch, AddressSanitizer and ThreadSanitizer completed without reported sanitizer errors. Guarded heap checks covered 4,096 lengths, two counter faults and 157 allocation failures. These checks do not establish sanitizer coverage of every generic body. The Mathematics comparisons also passed with seed -1847 and 16,384 iterations at all six levels.

Run from the repository root with LLVM 23 on PATH. The dispatch script requires macOS ARM64. The optional environment variable points to the original Mathematics directory.

```powershell
$tests = './Catalyst.CCSC/Catalyst.CCSC.Tests'
$env:CCSC_DISPATCH_IR = (New-Item -Force -ItemType Directory artifacts/phase12/dispatch).FullName
dotnet build Catalyst.CCSC/Catalyst.CCSC.slnx -c Release
dotnet run --project $tests -c Release --no-build
dotnet publish Catalyst.CCSC/Catalyst.CCSC -c Release
$compiler = './artifacts/publish/Catalyst.CCSC/release/ccsc'
& "$tests/VerifyPortable.ps1" -Compiler $compiler
& "$tests/VerifyHeap.ps1" -Compiler $compiler
& "$tests/VerifyDispatch.ps1" -OutputDirectory $env:CCSC_DISPATCH_IR
& "$tests/MeasureMath.ps1" -Optimization O2 -Mathematics $env:CATALYST_MATHEMATICS
& "$tests/MeasureMath.ps1" -Optimization O2 -Mathematics $env:CATALYST_MATHEMATICS -Tiered
foreach ($level in 'O0','O1','O2','O3','Os','Oz') {
    & "$tests/MeasureMath.ps1" -Optimization $level -Seed -1847 -Count 16384
}
```

### Code generation and measurements

Comparing separate ARM64 objects for GenericMath and MathKernels with MathVectors, all instruction words in the three common kernels matched at O2 and Oz before linking. O2 emitted four-lane SIMD, with no calls, stack adjustments or undefined imports in GenericMath. Normalization also used vector square roots. The table reports instruction counts and median ns per iteration in the O2 .NET harness with tiering disabled, seed 1847, three warmups and seven batches of 1,048,576. The CCSC object was linked into a dynamic library with host cc.

| Kernel | O2 / Oz instructions | CCSC concrete | CCSC generic | .NET generic | Original .NET |
| --- | ---: | ---: | ---: | ---: | ---: |
| Move2 | 109 / 25 | 0.874 | 0.881 | 1.749 | 1.801 |
| Dot3 | 122 / 28 | 0.906 | 0.899 | 1.133 | 1.133 |
| Blend4 | 98 / 27 | 0.873 | 0.875 | 2.533 | 2.537 |
| Normalize2 | Separate generic kernel | — | 0.888 | 2.024 | 1.964 |

The generic loops measured zero managed bytes and collections. The escaping managed interface control allocated 24 MiB per batch with 21 generation-zero collections across seven batches. A separate temporary C driver measured generic O2 CPU times of 0.875, 0.896 and 0.875 ns for the three shared loops. Host cc O2 controls with contraction disabled measured 0.825, 0.833 and 0.825 ns. Checksums matched. Small timing differences alone do not establish a speedup.

O2 concrete and generic objects measured 2,040 and 2,624 bytes respectively. The latter includes normalization. With host cc O2 and dead stripping the three-loop executables measured 33,632 and 33,664 bytes, compared with 33,624 for C. Oz concrete and generic executables measured 33,664 and 33,696 bytes. These figures include the temporary driver, linkage and format overhead.

The Phase 11 backend fixture fell from 160 to 36 instruction bytes at O2. Two-way property dispatch became direct paths and LLVM removed both tables, the indirect call and 32 bytes of data. Inheritance remained at 720 instruction and 88 constant bytes despite changed IR. Of 444 prior IR and object hashes, 399 matched. Differences were confined to Backends, Inheritance and the two extended worker and region programs. Further mixed-result scalar replacement remains open.

A temporary scaling workload defined N distinct single-int structs, used each inside a generic holder and called the same generic identity function twice per exported wrapper. The published O2 compiler emitted exactly N internal definitions. On this host, single-run wall time, peak RSS, IR and object sizes were as follows. These runs include concurrent host activity and do not bound worst-case growth.

| N | Seconds | Peak MiB | IR bytes | Object bytes |
| ---: | ---: | ---: | ---: | ---: |
| 100 | 0.12 | 100 | 174,589 | 3,432 |
| 500 | 0.44 | 159 | 875,789 | 16,232 |
| 1,000 | 0.86 | 212 | 1,752,291 | 32,232 |

Phase 13 can build on the closed numeric path. Keep native-width arithmetic target-dependent and validate conversion boundaries before broadening numeric support.

## Phase 12B

### Specialization correctness

The Phase 12 compiler at `9a05b2e` returned 2 for a generic argument constrained to Parent passed to overloaded Choice constructors. The original binding selected Choice(Parent). Closing T with Child changed overload resolution because the original check only covered names. The frontend now retains applicable implicit reference views, records declaration identities independently of mapped line numbers and checks additional operation targets after rebinding. Constrained calls can resolve to a concrete implementation. The ARM64 O2 probe changed from returning 2 to returning 1.

[Specialization.cs](Catalyst.CCSC/Catalyst.CCSC.Tests/Programs/Specialization.cs) covers construction, competing implicit conversions, an overloaded method, indexer and operator, nested type parameters, a generic override and an explicit generic interface implementation. Nested types are assembled under closed containing classes. The specialization queue revisits virtual slots with known method arguments as new concrete types are discovered. Eligible ordinary methods on closed types are deferred. A separate probe with an unused expanding member on a reachable sealed generic type optimized to a single return.

The numeric subset adds primitive minimum and maximum, including floating-point NaN propagation and signed-zero tie breaking, and narrowing after supported small-integer generic unary operations. MeasureMath exports the generic kernels on Windows and adds independently checked signed and unsigned bounds. It can compare ARM64 instruction words with LLVM tools. The original Catalyst sources remain .NET references. Record structs, broader numeric contracts, rounding, clamping and enums still prevent direct compilation of the complete library.

### Verification and measurements

Repeat the Phase 12 PowerShell procedure above. For Darwin ARM64 instruction comparisons after publishing, use the following commands with LLVM 23 on PATH.

```powershell
foreach ($level in 'O2','Oz') {
    & "$tests/MeasureMath.ps1" -Compiler $compiler -Optimization $level -VerifyCode
}
```

The Release build succeeded. NativeAOT published with trimming and debug module warnings. On Apple M4 Max macOS ARM64, .NET SDK 11.0.101 and runtime 11.0.1, 313 tests passed, zero failed and three Windows-only cases were skipped. Existing parameterized tests gained additional differential cases. All six levels passed for the binding fixture. A temporary native comparison checked all pairs of ten floating-point inputs at both widths and all six levels, including signed zeros, NaNs, infinities, subnormals and extreme finite values. The 40 portable modules verified on both layouts and produced 120 cross-target objects for Linux i386, Linux x64 and Windows x64. Only Darwin ARM64 executed natively. The Windows export changes await native Windows validation.

Normal, ASan and TSan dispatch runs completed without reported sanitizer errors. Guarded heap verification covered 4,096 lengths, two counter faults and 157 allocation failures. Batch allocation remained at two acquisitions, two releases and 768 peak bytes. Of 468 Phase 12 portable IR and object hashes, 437 matched. Changes affected the two expanded generic programs and VirtualRegions. The synthetic backend retained 36 instruction bytes without dispatch data or indirect calls. Inheritance retained 720 instruction bytes and 88 constant bytes. Extra LLVM jump threading, scalar replacement and O3 passes did not remove the 16-byte mixed ownership frame.

The three shared kernel bodies matched instruction for instruction in separate concrete and generic objects at O2 and Oz. Instruction counts in Move2, Dot3 and Blend4 order were 109, 122 and 98 at O2 and 25, 28 and 27 at Oz. Combined-module Oz outlining changed the counts to 14, 13 and 9 on both sides. The O2 generic object including normalization and bounds used 2,096 instruction bytes, four-lane SIMD, no calls, no stack adjustment and no undefined imports.

Median CPU ns per iteration in the temporary Phase 12 native driver, three warmups and seven batches of 1,048,576 with seed 1847, host cc O2 with dead stripping and C controls compiled with contraction disabled, were as follows.

| ARM64 O2 | Move2 | Dot3 | Blend4 |
| --- | ---: | ---: | ---: |
| CCSC concrete | 0.878 | 0.898 | 0.875 |
| CCSC generic | 0.877 | 0.906 | 0.890 |
| Apple Clang 21 default | 0.836 | 0.839 | 0.826 |
| Apple Clang 21 generic CPU | 0.890 | 0.905 | 0.892 |
| Apple Clang 21 apple-m4 | 0.834 | 0.837 | 0.828 |

The tuned C object used 295 four-lane instruction forms and 22 stack references versus 125 and zero for generic-CPU C and 117 and zero for concrete CCSC. CPU tuning and unrolling account for much of the observed difference on this host. Clang and CCSC also use different LLVM versions. CCSC retains its target policy and strict floating-point settings. Complete O2 driver sizes were 33,624 bytes for C, 33,632 concrete and 33,664 generic. The generic object grew from 2,624 to 2,960 bytes with the extra bounds kernel. Managed benchmark runs measured zero managed allocation or collections for the generic kernels. The bounds kernel measured 0.907 ns per iteration versus 1.665 on .NET with tiering disabled in the optional Catalyst run.

The Phase 12 scaling workload produced 100, 500 and 1,000 internal definitions in 0.13, 0.45 and 0.93 seconds with 100, 155 and 206 MiB peak RSS. At 1,000 the portable IR was 1,710,291 bytes and the object remained 32,232 bytes. The earlier 0.86 second run does not establish a stable timing baseline. A second generated family used distinct single-int structs inside nested wrappers, an abstract generic base, a sealed generic implementation, diamond interfaces and two calls to the same generic reader per export. At 25, 100 and 250 families the compiler emitted 75, 300 and 750 internal definitions. The 250-family run took 0.43 seconds and 137 MiB peak RSS with 650,849 IR bytes and an 8,232-byte object. Cold startup affected the smallest run.

### Remaining work

Discovery still begins conservatively with non-generic declarations. Some ordinary members, initializers and potential interface implementations enter analysis even when unreachable. The syntax reconstruction approach checks more bindings but is not a complete proof of equivalence for arbitrary conversion chains, compound updates and implicit operations. Nested declarations inside structs, open runtime method types, general specialization sharing and complete checked numeric contracts remain unsupported. Further work includes alias-sensitive mixed-result scalar replacement, more precise dispatch through repeated calls and broader expansion analysis. Keep the next pass focused on documenting the binding and ownership invariants and clarifying the specialization code before extending the language.
