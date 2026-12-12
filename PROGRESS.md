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

The bounded graph extension adds caller storage for reachable fresh nodes, distinct slots for simultaneously live result candidates, and propagation of reference writes through stable parameters. It also adds scalar lowering for eligible constructors, constant constructor evaluation for immutable statics, frame slot reuse across statements, checked region accounting and reuse of bounded inner graphs confined to an outer iteration.

[Graphs.cs](Catalyst.CCSC/Catalyst.CCSC.Tests/Programs/Graphs.cs) exercises fresh children, alternative roots, interior results, forwarded writes, constructor effects and a million graph generations. On macOS ARM64 these positive cases passed at all six optimization levels. The initial extended suite passed 85 tests with two Windows-only skips.

Native boundary cases on macOS ARM64 exercised 255 simultaneous owners with byte counters and 256 with 16-bit counters, including repeated release and reuse.

[OwnershipBench.cs](Catalyst.CCSC/Catalyst.CCSC.Tests/Programs/OwnershipBench.cs) compares the same selection and arithmetic using six representations. Eligible read-only loop owners now carry primitive fields and nullness across iterations. Native tests exercise conditional publication, clearing and initializer effects. LLVM O2 removes the remaining scalar slots in the shared benchmark.

Receiver-specific field analysis and call summaries track borrowed fields in fresh results. Graphs.cs exercises wrapped arguments, forwarded children and independent same-field reads across all six native optimization levels.

Recursive and mutually recursive graph forwarding share one finite destination across eligible tail calls. Native tests cover independent destinations and a negative case rejects recursive graph growth.

Backward control-flow analysis removes overwritten bindings from the region owner set. The transfer example uses two slots without counters. Mutually exclusive factory and construction sites share compatible frame storage. Tests check IR and execute the branch and overwrite cases at all six levels.

Loop regions are partitioned by reference edges. A temporary cross-generation cycle ran for a million iterations in two slots without counts at all six levels. Negative cases exercise a continue path bypassing the reset.

Region bounds support guarded ascending and descending constant strides. Negative cases cover wrapping final updates, nested capacity overflow and portable size limits. CCSC1003 identifies an unproven retained-chain capacity.

Immutable static graphs support shared constructor arguments, distinct equal-valued children and self-references. Native tests cover identity at all levels and reject a mutable child.

Ownership exits and last-use copies are planned before LLVM emission. Native tests compare deterministic reassignment sequences to a scalar model and exercise repeated inner-region resets.

A single stable scalar field can select between two generations without a count. Entry-initialized owning locals avoid redundant release checks for null declarations outside loops.

The current proof covers invocation-private storage. General interprocedural capture, arbitrary cross-generation cycles, mutable sharing across threads, finalization, and exception cleanup remain open. Heap management is outside this pass. See the [language reference](docs/lang/en-US/language-reference/index.md#compiler-directed-object-storage) for the supported rules.

## Planned features

- [ ] Add structures and general instance members in Phase 7.
