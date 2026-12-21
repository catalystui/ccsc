# AGENTS.md

## 1. Structure

Read this file, [PROGRESS.md](PROGRESS.md) and relevant source before working on CCSC. Keep these eight sections in order. Changes to the structure or §§1–6 require explicit owner approval. Only §§7–8 may be maintained independently, subject to the same contracts. Prefer confirming changes.

## 2. Programming Contracts

- Compile the owner-defined unmanaged C# subset to LLVM IR and native code. Clarify uncertain scope or design. Explain consequences and obtain explicit approval for semantic deviations, architecture, representations, ABI, lifetime rules, intrinsics, attributes and runtime support. Phase approval covers only its stated scope. FDEFSPEC/FRELSPEC are conceptual foundations. Verify conformance claims and never assume Core's C90 ABI or 8-bit requirements.
- Require explicit approval for tests, CI and repository instructions except §§7–8. Tests expressly included in approved work qualify. Existing builds and checks may run. Verify diagnostics, execution, native ABI and portable IR across affected layouts and optimization levels. Separate cross-compilation from native evidence. Report gaps and conflicts.
- Prefer direct implementations. Reuse Roslyn, LLVM and native linkers. Avoid speculative layers, duplicated algorithms, fixture-specific lowering and pre-stability compatibility shims unless required. Update callers and references together. Use cohesive commits with imperative subjects and `Co-authored-by: Codex <noreply@openai.com>`.
- Lower Roslyn-bound operations and symbols. Preserve binding, accessibility, conversions, definite assignment, escape checks and source diagnostics under implicit unsafe. Respect C# evaluation order and counts, side effects, short-circuiting, numeric widths, promotions, shifts, aliasing and value/reference semantics. Diagnose unsupported cases explicitly. Callers ensure raw pointer validity, bounds and lifetime.
- Verify identical portable IR for `--ir-only` and `--emit-ir` before target binding, optimization or linking. Derive widths, layout, alignment, strides and ABI from LLVM target types and data layout. Extending 32/64-bit integral pointers requires approval and verification. Justify all alignment, alias, lifetime, overflow, `inbounds` and floating-point assumptions. Preserve behavior across levels. LLVM 23 Os/Oz use O2 with optsize and additionally minsize for Oz.
- Declare functions before bodies. Preserve native C linkage, explicit names, deterministic structural identity and existing compatibility exports. No marshaling. Keep unique ASCII C import/export names and the compatibility export for uniquely named public methods on public top-level global-namespace classes. Document target limits. Keep required security, stack probes and unwind data. Report unresolved helpers and seek approval for minimal linkage.
- Emit only needed support. No mandatory CRT, CLR, JIT, CIL execution, GC, ARC, reflection, runtime type discovery, checked downcasts or implicit boxing. Preserve approved automatic storage reclamation without programmer release or implicit disposal.

## 3. Documentation

- Replace stale material in place. Keep one source per fact. This file holds durable rules, PROGRESS holds current status and plans, the website holds detailed usage and contracts, and Git holds history. Remove superseded notes, resolved issues and old measurements. Never append session logs or phase reports.
- Synchronize affected README, PROGRESS and website content in the same commit for approved feature, CLI, build, contract or example changes. Other documentation edits require explicit approval. README is for users only. Preserve its centered heading, badges, status, examples, AI disclosure and license.
- Use reproducible PowerShell. Qualify measurements by target, tools, options, dependencies, linkage and verification limits. Keep website pages under `docs/lang/en-US/`, navigation in `docs/manifest.json`, alignment `block`, internal links relative and external repository links absolute on GitHub.

## 4. Dependencies

Preserve project and test configuration. Approved compiler dependencies are .NET SDK/BCL, System.CommandLine, Microsoft.CodeAnalysis.CSharp and LLVMSharp/Interop with native LLVM. Use MSVC/Windows SDK or host C tools for established linking and checks. Application imports are separate. Prefer existing facilities. For additions, upgrades or new generated-program dependencies, explain package/API, platform, need, alternatives and build/link/runtime effects and obtain explicit approval first.

## 5. Implementation Files

Under `Catalyst.CCSC/`, keep the existing projects and divisions. Architectural reorganization requires approval. Never split files solely for length.

- `Catalyst.CCSC/` — Program handles CLI/output, Frontend/SourceCompiler binding and analysis, Backend/IrModule IR, MethodEmitter lowering (ControlFlow, Memory, Operators), ObjectEmitter target optimization and objects, WindowsLinker executables.
- `Catalyst.CCSC.Tests/` — fixtures in Programs, assertions in associated classes, native linking via NativeCaller. Keep generated files under `artifacts/` or requested paths and out of Git.

## 6. Code Formatting

Follow local conventions, `.editorconfig` and `.gitattributes`. UTF-8, CRLF, final newline, no trailing whitespace. Four spaces, block namespaces, opening braces inline, closing braces on separate lines with following else/catch/finally inline. One statement per line. Keep signatures and calls on one line without width wrapping. Prefer simple loops and early returns.

Use explicit types and access, predefined C# keywords, PascalCase types/methods, I-prefixed interfaces, _camelCase fields, camelCase locals/parameters and uppercase constants. Group imports outside namespaces, System first. Retain XML conventions. Comment non-obvious intent and invariants.

## 7. AI Context

Keep only essential context absent elsewhere. Ask before deviations. Where discretion is allowed and consultation unavailable, briefly record the reason and review need, then remove when resolved. Never bypass approvals.

## 8. Compiler-specific Context

Consult the [language](docs/lang/en-US/language-reference/index.md) and [compiler](docs/lang/en-US/compiler-reference/index.md) references for limits. Preserve these invariants.

- Close requested generic symbols before dispatch and storage analysis. Check original operation and conversion identities after rebinding. Resolve constrained implementations by symbol, close virtual families over known arguments and diagnose binding changes or expanding constructions.
- Keep aggregates private, struct copies shallow and object identity stable through construction and interface views. Map Roslyn interface slots before overrides. Share offsets across connected families, size for the full prefix and join every candidate's effects. Emit dispatch data only where needed.
- Track provenance and owners through the last alias, embedded reference, worker join and exit. Require proven non-null dereferences. Protect distinct compound results, borrowed and caller-owned destinations, transferred regions and saved suffixes. Bind heap providers only for approved invocation regions, factory transfers and closed thread-confined domains. Reuse only within proven bounds and resets, respecting zero trips. Diagnose unproven lifetimes. Shared retirement remains unsupported. Explicit stackalloc lasts to return.
- Preserve mandatory joins, stable frames, atomic order and one monitor context per root. Keep waiters alive through selection and reacquisition. Darwin ARM64 shares one atomic word for parking and selection. Confirm selection under the reacquired gate.
