# AGENTS.md

## 1. Structure

This file is the primary development context for the Catalyst C# Compiler (CCSC). Read and follow it whenever working in this repository.

Maintain exactly these eight top-level sections, in order:

1. Structure — purpose, organization, and editing rules.
2. Programming Contracts — compiler architecture and language guarantees.
3. Documentation — documentation contracts and conventions.
4. Dependencies — permitted libraries and dependency approval.
5. Implementation Files — source organization and filenames.
6. Code Formatting — source style and in-code documentation.
7. AI Context — persistent agent context and deviations.
8. Compiler-specific Context — durable knowledge specific to CCSC.

Do not change this structure or Sections 1–6 without explicit owner approval. Only the contents of Sections 7–8 may be edited independently; neither may override protected instructions or explicit approval requirements. Keep updates brief and remove obsolete or redundant context (protected instructions may only be compacted with approval). Prefer confirming changes with the owner.

## 2. Programming Contracts

### Development

- CCSC compiles an unmanaged subset of modern C# directly into LLVM IR and native code. Preserve C# syntax and applicable language semantics. The owner defines the supported subset, intentional semantic deviations, architecture, and contracts. Do not invent new syntax or silently substitute C semantics for C# semantics.
- Ask the owner whenever intent, scope, or design is uncertain. Explain the necessity and consequences of foundational changes, including representations, ABI, lifetime rules, compiler intrinsics, attributes, and runtime support; obtain explicit approval before introducing them. An approved phase authorizes its stated scope, not future phases.
- FDEFSPEC and FRELSPEC provide the conceptual foundation for Catalyst types and relations. Preserve their distinction from implementation-specific representations; do not claim specification conformance without verification. Do not impose Core's C90 ABI or 8-bit implementation requirements on the compiler without approval.
- Prefer simple, direct, explicit implementations without speculative abstractions, duplicated algorithms, or example-specific lowering. Reuse Roslyn and LLVM rather than reproducing their responsibilities. Before stability, legacy compatibility is not required unless explicitly retained by an approved contract; avoid obsolete shims and parallel APIs. Keep affected code, callers, verification, and references consistent.
- README.md is human-facing; do not use it as development context. Read this file, PROGRESS.md, and implementation sources instead. Editing README.md requires explicit approval except for synchronization under Section 3. Do not write or modify tests, CI workflows, or repository-level instructions without explicit approval, except Sections 7–8 of this file. Tests explicitly included in an approved implementation scope are authorized within that scope.
- Existing builds and verification programs may be run. Validate positive and negative cases, emitted IR, native ABI behavior, and observable execution results. Verify representative optimization levels and target layouts where affected. Report actual results, limitations, conflicts, and unverified behavior. Successful IR verification or cross-compilation does not establish correct native execution.
- Keep commits focused, authorized, and cohesive, with concise imperative subjects. Consolidate related implementation, verification, and documentation changes rather than committing incomplete intermediate work.

### Language and semantics

- Use Roslyn for parsing, binding, type checking, overload resolution, accessibility, conversions, definite assignment, and reference escape analysis. Lower bound operations and resolved symbols, not textual guesses. Preserve source locations and diagnostics when establishing implicit unsafe contexts.
- Unsafe contexts are implicit in CCSC source. Preserve applicable compile-time checks and ordinary C# invariants. Raw pointers do not introduce automatic lifetime or bounds checks; callers establish valid storage, extents, and lifetimes.
- Preserve fixed-width numeric representations, signedness, numeric promotions, evaluation order, short-circuit behavior, shift masking, conversion semantics, aliasing, and value/reference distinctions. Do not assume C's undefined behavior where C# defines behavior.
- Evaluate receivers, operands, arguments, and assignment targets exactly as required by C# semantics, including side effects and named-argument order. Use resolved symbol identity and deterministic structural mangling, not names or primitive type categories alone.
- Diagnose unsupported constructs explicitly. Never silently approximate checked arithmetic, exceptions, conversions, lifetime rules, or other unimplemented behavior.

### Intermediate representation and ABI

- LLVM IR is the independent compiler/backend contract. Emit verified target-independent IR before attaching a target triple or data layout, running target-dependent optimization, or preparing native executable linkage. `--ir-only` and `--emit-ir` preserve the same portable representation.
- Derive pointer widths, sizes, alignment, aggregate layout, and ABI decisions from the selected target, not the compiler host. Preserve the supported 32-/64-bit integral-pointer domain; extending that domain requires verification and approval. Do not assume arbitrary LLVM targets are already supported.
- Use LLVM element types and target layout for address calculation and pointer strides. Avoid unjustified `inbounds`, alignment, aliasing, overflow, fast-math, or lifetime assumptions. Preserve ordinary local storage and explicit `stackalloc` lifetime distinctions.
- Declare functions before emitting bodies. Preserve the approved native C calling convention, symbol linkage, complete parameter type identity, and explicit native names. Target-specific ABI limitations must be diagnosed or documented; do not claim universal C ABI compatibility.
- Apply target-dependent optimization only after target selection. Preserve observable behavior across optimization levels. Prefer LLVM passes and established native linkers to custom optimizers or linkers. Never specialize compilation for demonstration programs, hardcode their machine code, or remove required security and unwind information to reduce binary size.

### Execution and runtime

- Generated programs must not require a CLR, JIT, CIL execution, garbage collector, automatic reference counting, runtime reflection, runtime type identification, implicit boxing, or mandatory managed runtime. The compiler implementation itself is ordinary .NET C#; these exclusions apply to its generated programs.
- Memory allocation, ownership, lifetime, and destruction remain explicit. Do not introduce implicit allocation or cleanup contracts without owner approval. Native imports and exports do not perform marshaling.
- Compile-time type information and native virtual/interface dispatch are compatible with these goals; runtime-checked casts and type discovery are outside the intended model. Future generics use compile-time specialization, subject to an approved implementation contract.
- Distinguish compiler-generated platform support (e.g. stack probing, memory intrinsics, floating-point helpers) from a language runtime. Preserve required platform behavior. Report unresolved helpers and approve their minimal support/linkage contract rather than disabling protection or silently linking a runtime.
- Do not require a C runtime for every program. Native libraries, operating system APIs, and explicitly selected support libraries may be linked according to the application's requirements.

## 3. Documentation

- Synchronize README.md and PROGRESS.md with authorized changes to supported features, CLI options, build requirements, public compiler contracts, and examples in the same commit. Synchronization is limited to affected content and does not authorize underlying implementation changes.
- README.md is the human-facing introduction and usage guide. Preserve its centered heading, badges, development status, examples, AI-assisted development disclosure, and license section. Do not place persistent agent instructions or implementation task history there.
- PROGRESS.md records implemented features and approved planned work. Distinguish implemented, tested, planned, and unsupported behavior. Do not mark milestones complete based solely on implementation claims or successful compilation.
- Keep compiler contracts and durable agent context in this file. Avoid duplicating technical context across documents. All other documentation changes require explicit owner approval.
- Use exact terminology and reproducible PowerShell commands. Specify target, toolchain, optimization, linkage, dependencies, and verification limitations for executable-size or performance comparisons. Do not invent version numbers, CI status, measured results, or platform guarantees.

## 4. Dependencies

- Approved compiler infrastructure: .NET SDK/BCL, System.CommandLine, Microsoft.CodeAnalysis.CSharp (Roslyn), and LLVMSharp/LLVMSharp.Interop with their native LLVM libraries. Preserve the existing compiler and test build configuration.
- Existing platform toolchains (MSVC and Windows SDK on Windows; host C compiler on macOS/Linux) may be used for their established linking and verification purposes. Application-native imports are not compiler package dependencies.
- Prefer existing compiler facilities and approved Catalyst functionality where applicable. Before introducing any new dependency, identify the exact package, API, platform, purpose, necessity, alternatives, and build/link/runtime implications; obtain explicit owner approval. Existing usage in the compiler does not authorize introducing that dependency into generated programs.
- Do not silently add runtime libraries, compiler support libraries, native SDK dependencies, or package upgrades outside approved scope.

## 5. Implementation Files

- Preserve the existing solution and project organization under `Catalyst.CCSC/`. Compiler implementation lives in `Catalyst.CCSC/Catalyst.CCSC/`; verification lives in `Catalyst.CCSC/Catalyst.CCSC.Tests/`.
- `Program.cs` owns command-line orchestration and output handling. `Frontend/SourceCompiler.cs` owns Roslyn binding and source validation. `Backend/IrModule.cs` owns module-level IR generation; `Backend/MethodEmitter*.cs` owns bound-method lowering. `Backend/ObjectEmitter.cs` owns native target setup, optimization, and object emission. `Backend/WindowsLinker.cs` owns Windows executable linking.
- Preserve the existing partial-class divisions for MethodEmitter (`.ControlFlow.cs`, `.Memory.cs`, `.Operators.cs`). There is no source-file length limit. Do not introduce additional files, layers, or partial classes merely to shorten source; obtain approval for architectural reorganizations.
- Keep native verification source programs in `Catalyst.CCSC/Catalyst.CCSC.Tests/Programs/`; keep test logic in the associated test classes and reuse `NativeCaller.cs` for established native linking infrastructure.
- Keep generated output under `artifacts/` or the requested output path; do not commit incidental binaries, temporary linker files, or build artifacts.

## 6. Code Formatting

Follow existing CCSC source conventions rather than imposing an external style.

- Four-space indentation; block-scoped namespaces; same-line opening braces; closing braces on their own line, with `else`, `catch`, and `finally` on the closing-brace line. Prefer simple loops, early returns, and one executable statement per line.
- There is no line-length limit. Keep method declarations, signatures, and calls on a single line; do not wrap merely to meet a column count. Use line breaks for separate statements, logical phases, and distinct expression structure.
- Use explicit types rather than `var`, C# predefined type keywords, explicit accessibility modifiers, PascalCase types and methods, `I`-prefixed interfaces, `_camelCase` private fields, camelCase locals/parameters, and uppercase constant names in accordance with `.editorconfig`.
- Keep System imports first, separate import groups, and place using directives outside namespaces. Preserve existing organization and XML documentation conventions. Use concise comments for non-obvious intent and invariants, not narration of obvious code.
- Follow `.editorconfig` and `.gitattributes`: UTF-8, CRLF working tree, final newline, and no trailing whitespace.

## 7. AI Context

Record only essential, durable agent context that does not belong in protected instructions or compiler-specific context. Prefer asking the owner before deviating from established expectations. If consultation is unavailable and discretion is permitted, record any necessary deviation, its rationale, and whether it still needs review. This section is not authorization to bypass explicit approval requirements. Remove resolved or obsolete entries; do not maintain a task log.

No additional context.

## 8. Compiler-specific Context

### Current contracts

- Supported: non-generic static methods in classes, namespaces, primitive locals and parameters, `bool`, `char`, fixed-width signed/unsigned integers (8–64 bits), `float`, `double`, `void` returns, expression bodies, blocks, arithmetic, bitwise/Boolean operations, comparisons, shifts, conditional expressions, assignments/updates, `if`/`else`, `for`/`while`, `break`/`continue`, static calls, recursion, overloads, and multi-file compilations. Roslyn enforces accessibility and argument binding. Consult the emitters for exact operator/conversion coverage.
- Unchecked integer addition, subtraction, and multiplication wrap. Integer division/remainder by zero and signed minimum divided/reduced modulo minus one trap. Floating-point comparisons follow C# NaN rules. Integer widening/narrowing, integer-to-floating-point and floating-point-width conversions are supported; do not assume floating-to-integer or checked conversions.
- Implicit unsafe contexts, typed/void/multilevel pointers, address-of, dereference, indexing, pointer arithmetic/subtraction/comparison, supported pointer casts, `sizeof`, `stackalloc`, `ref`/`out`/`in` parameters, ref locals/rebinding, and ref/readonly-ref returns are implemented. Indirect loads/stores permit byte alignment. Explicit stack allocations persist until the current call returns, including allocations in loops. `nint`/`nuint` are not yet supported.
- `CCSC.NativeImport("symbol")`: extern declaration without a body. `CCSC.NativeExport("symbol")`: defined method with explicit native name. Use unique ASCII C identifiers. Ordinary methods have internal linkage and deterministic structural names; the existing compatibility rule exports uniquely named public methods on public top-level global-namespace classes. Preserve this rule unless approved otherwise.
- CLI: `ccsc <source...> [-o <path>] [--arch host|x64] [--emit-ir <path> | --ir-only] [-O0|-O1|-O2|-O3|-Os|-Oz]`. Default: host object (`.obj` on Windows, `.o` on macOS/Linux), `-O0`. IR-only defaults to `.ll`. Native optimization does not change portable IR output. Diagnostics: Roslyn `CS` codes, `CCSC000x` CLI, `CCSC1001` unsupported subset, `CCSC2xxx` backend.
- Windows x64 executable mode: `ccsc Program.cs --exe --entry start --lib kernel32.lib -Oz`. Entry must be an exported parameterless `void` method; `--lib` is repeatable. MSVC linker uses `/NODEFAULTLIB`, explicit entry, console subsystem, PE file alignment 512, ASLR/NX, and dead-code elimination/ICF. Size builds merge `.pdata` into `.rdata`; preserve Win64 unwind records. Toolchain discovery uses an existing x64 developer environment or `vswhere`/`VsDevCmd.bat`.
- LLVM 23 size modes currently use an O2 pass pipeline with `optsize` (`Os`) or `optsize` and `minsize` (`Oz`) attributes. Do not misrepresent the current implementation as a distinct LLVM `default<Oz>` pipeline.
- Known issue: Windows stack allocation may generate `__chkstk`; explicitly linking a compatible support library (e.g. `--lib libcmt.lib` in the owner's tested workflow) can resolve it. Do not make this a mandatory default or suppress stack probing. No managed standard library exists.

### Documentation layout

- Website documentation lives in `docs/lang/en-US/`, with `docs/manifest.json` defining navigation and `"alignment": "block"` on each page. README.md is a concise human-facing introduction and quick start; detailed usage, language contracts, compiler options, and examples belong in website documentation. Synchronize affected documentation with approved changes under Section 3. Use relative links between documentation pages and absolute GitHub links for repository files outside the documentation tree.

### Build and verification

- .NET 11 SDK; existing NativeAOT prerequisites and target toolchain. Package versions are defined by the project files. `dotnet build Catalyst.CCSC/Catalyst.CCSC.slnx -c Release`; `dotnet publish Catalyst.CCSC/Catalyst.CCSC -c Release`; `dotnet run --project Catalyst.CCSC/Catalyst.CCSC.Tests -c Release` from repository root.
- Output: `artifacts/`, published `ccsc` under `artifacts/publish/Catalyst.CCSC/` in the appropriate Release/RID directory, with LLVM native libraries alongside it. Runtime identifier defaults to SDK host; Rider tests use Automatic platform. Roslyn reference metadata is embedded. macOS can fall back to Homebrew `llvm@23` when packaged LLVM dependencies cannot load.
- Native tests use `cc` or MSVC `cl` with automatic VS discovery; `CC` selects a configured host C compiler. Floating-point remainder may require `-lm` on Linux. Preserve portable IR reparsing, native execution checks, diagnostics, and pointer-size checks under both supported layouts.
- Examples: `HelloWorld.cs` uses C `puts`; `HelloWorldWindows.cs` exports `start` and calls `GetStdHandle`, `WriteFile`, and `ExitProcess` directly. Compile the latter with `--exe --entry start --lib kernel32.lib -Oz`.

### Approved roadmap

- Phases 1–6: portable IR, variables/statements, primitive operations, control flow, procedures/functions, memory/pointers.
- Phase 6.5: optimization levels and CRT-free Windows x64 executable linking.
- Phase 6.75: compiler-directed execution and structured native workers. Preserve mandatory joins, stable reachable frame storage, atomic ordering and demand-driven target binding. See the language and compiler references for limits and the approved interim trap. Phase 6.75B extends path-sensitive joins and fixed calls. Shared monitors use one stable caller context per root. Keep waiter records live through selection and reacquisition. On Darwin ARM64 the park request and selection share one atomic word. Only selection under the reacquired gate completes a wait. Shared retirement, general dispatch APIs and async remain outside the implemented subset.
- Phase 7: ordinary structs use private target-aligned LLVM aggregates. Preserve whole-value copies, shallow class identity and the lifetime of embedded references. Keep composite native signatures, struct sizeof and struct stackalloc unsupported.
- Phase 8: a subset of construction, properties, indexers, operators and conversions is implemented. Preserve single evaluation of targets, defensive copies and implicit call effects. Keep fresh compound results in distinct slots and protect their whole generation through embedded aliases. See the language reference for limits.
- Phase 9: ordinary classes use the existing private storage model. Propagate possible null inputs from internal calls. Keep stable worker aliases on one canonical monitor and waiter context. Phase 9B approves automatic reclamation of ordinary storage. Keep owners explicit in compiler plans, follow aliases through the last observable use and preserve exit cleanup. Do not introduce programmer release requirements or implicit resource disposal. Phase 9C permits bounded caller arrays, periodic whole-graph reuse after proven root resets and lazy reuse of invariant exact regions. Preserve per-call bounds, alias isolation and zero-trip behavior. Shared retirement remains outside scope.
- Phase 10: source classes use a common base prefix and one identity. Resolve slots by Roslyn override chains. Preserve the most-derived receiver through construction and join all possible call effects before retiring storage. Private dispatch pointers and constant tables are approved only for families that need dispatch. Phase 10B permits compatible mixed virtual results, transferred regions and captured worker targets. Account for the complete family prefix when sizing results. Preserve saved suffixes across periodic resets. See the language reference for limits.
- Phase 11: source interfaces reuse one object address. Map slots through Roslyn before resolving overrides. Keep connected dynamic families at consistent offsets and include ordinary implementations in lifetime, worker and result analysis. Struct boxing remains unsupported.
- Phase 12: bind generic source with Roslyn, close requested source types and methods, then rebind before dispatch and storage planning. Keep specializations private and diagnose expanding constructions or changed member bindings. Preserve bound conversions and operation identities across specialization. Resolve constrained implementations by symbol and close virtual families over known method arguments. Generic mathematics supports a subset of static contracts and conversions.
- Phase 13: native-sized integers, enums, additional primitive types and conversions.
- Phase 14: arrays, spans, slicing and contiguous memory.
- Phase 15: strings, character encodings and string optimization.
- Phase 16: delegates, function objects, lambdas and closure elimination.
- Phase 17: async/await, compiler-directed continuations and asynchronous execution.
- Phase 18: resource management, using statements and declarations, disposal and cleanup semantics.
- Phase 19: additional modern C# language features.
- Phase 20: cross-platform native optimization, interoperability and stabilization.

### Current object contracts

- Source classes with supported fields, constructors and instance methods support compiler-directed storage under the approved private layout and internal by-value borrowing/caller-result convention. Keep object provenance on Roslyn operations until storage selection. Do not expose the layout through the native ABI. See the language reference for supported constructions and escape checks.
- On-demand heap backing is approved for invocation-owned regions, supported internal factory transfers and closed, thread-confined independent node domains. Keep provider binding after portable IR generation. See the compiler reference for the interim failure path. Diagnose lifetimes that require unsupported storage. Thread-confined bounded region counts and collective reclamation of closed groups are approved. Diagnose dereferences unless non-null is proven. Open generics, optional parameters, pinning, spans, exceptions, and runtime type discovery remain unsupported. Permanent exhaustion semantics and composite native ABI require separate approval.
