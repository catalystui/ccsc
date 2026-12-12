# Catalyst C# Compiler progress

`ccsc` targets an unmanaged subset of C#. Generated code uses the host C calling convention and requires no .NET runtime
or garbage collector. See the [documentation](docs/lang/en-US/index.md) for build and usage instructions.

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

CCSC compiles source classes with primitive and reference fields, instance constructors, object initializers, and nonvirtual instance methods. Bound reference uses determine when storage can be eliminated, split into scalars, held in an invocation or its fixed-size region, supplied by a caller, or represented by an immutable static object. Internal calls support borrowing and fresh factory results. The native ABI is unchanged.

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
- Integer ranges can bound variable loop starts and limits. Sequential storage for an inner graph can be reused when the outermost body clears all surviving local roots before object access. Region capacity remains static.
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

### Pre-heap scope and limits

| Boundary | Consequence |
| --- | --- |
| Analysis precision | A repeated borrow path widens. Conditional writes lose correlations between inputs. Reference fields can retain historical writes even when a later store replaces them. Recursive forwarding excludes graphs that may reach the overwritten destination and unresolved field origins. A diagnostic can therefore reject a safe program. |
| Capacity | A retained chain of unknown length has no general finite bound. The [non-replayable stream example](docs/lang/en-US/language-reference/index.md#limits-of-bounded-storage) demonstrates a genuine need for growable or external storage. A specific chain may admit a stronger proof. |
| Reclamation | Closed groups and proven generation windows support cycles. Arbitrary changing graphs have no dynamic reachability collector. A collector could free dead nodes within a bounded region only when the compiler can establish all external roots and sufficient live capacity. |
| Platform | A portable size bound cannot establish available thread stack space. Recursion still needs call frames. Runtime-sized object arenas need a backing source, safe extent and failure policy. |
| Language and runtime | Mutable cross-thread publication, finalizers and exception cleanup have no supported contract. The private region policies assume thread confinement. |
| Verification | Windows process termination remains unresolved. Cross-target objects and layout checks do not establish native behavior. |

Heap work remains deferred. A growable provider would address variable live demand and independently lived objects. It would still need correct reachability, ownership transfer, failure handling and reclamation. The analysis and storage decisions are described in the [architecture notes](docs/lang/en-US/assumptions/index.md#execution-and-memory).

## Planned features

- [ ] Add structures and general instance members in Phase 7.
