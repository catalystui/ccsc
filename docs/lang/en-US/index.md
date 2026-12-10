<div style="text-align:center;padding:1.4rem 0.65rem 1.15rem;margin-bottom:1.2rem;border-bottom:1px solid color-mix(in srgb, currentColor 15%, transparent);">

# Catalyst C# Compiler

<p style="font-size:1.22em;font-weight:600;line-height:1.4;margin:0.75rem 0 0.35rem;">The expressiveness of C#. The freedom of native code.</p>
<p style="font-style:italic;opacity:0.85;margin:0 0 1.2rem;">A native, unmanaged C# compiler for systems and application development.</p>

<div style="display:flex;flex-wrap:wrap;justify-content:center;align-items:center;gap:0.4rem;margin:0.4rem auto 1.2rem;">
  <a href="https://github.com/catalystui/ccsc/blob/main/LICENSE"><img style="display:block;width:auto;height:20px;max-width:100% !important;padding:0 !important;margin:0;" src="https://img.shields.io/badge/License-Apache--2.0-blue?style=flat-square&amp;logo=apache&amp;logoColor=white" alt="License: Apache-2.0"></a>
  <img style="display:block;width:auto;height:20px;max-width:100% !important;padding:0 !important;margin:0;" src="https://img.shields.io/badge/Language-C%23-512BD4?style=flat-square&amp;logo=dotnet&amp;logoColor=white" alt="Language: C#">
  <img style="display:block;width:auto;height:20px;max-width:100% !important;padding:0 !important;margin:0;" src="https://img.shields.io/badge/Backend-LLVM-262D3A?style=flat-square&amp;logo=llvm&amp;logoColor=white" alt="Backend: LLVM">
  <img style="display:block;width:auto;height:20px;max-width:100% !important;padding:0 !important;margin:0;" src="https://img.shields.io/badge/Interface-C%20ABI-00599C?style=flat-square&amp;logo=c&amp;logoColor=white" alt="Interface: C ABI">
  <img style="display:block;width:auto;height:20px;max-width:100% !important;padding:0 !important;margin:0;" src="https://img.shields.io/badge/Build-.NET%2011-512BD4?style=flat-square&amp;logo=dotnet&amp;logoColor=white" alt="Build: .NET 11">
  <a href="https://github.com/catalystui/ccsc/commits/main"><img style="display:block;width:auto;height:20px;max-width:100% !important;padding:0 !important;margin:0;" src="https://img.shields.io/github/last-commit/catalystui/ccsc/main?style=flat-square&amp;logo=github&amp;logoColor=white" alt="Last commit"></a>
</div>

<div style="display:flex;flex-wrap:wrap;justify-content:center;align-items:center;gap:0.5rem 1.35rem;font-weight:600;margin:0.5rem 0 0.2rem;">

[View source on GitHub](https://github.com/catalystui/ccsc)

[Understand the design](assumptions/index.md)

[Get started](getting-started/index.md)

</div>
</div>

The Catalyst C# Compiler (`ccsc`) is a native compiler for an unmanaged subset of the C# programming language, developed as part of the [CatalystUI](https://catalystui.org/) ecosystem.

CCSC aims to combine the expressiveness, readability, and organizational capabilities of modern C# with direct memory access, native interoperability, and compiler-directed object storage.

Rather than compiling C# into Common Intermediate Language (CIL), CCSC uses Roslyn to parse and semantically analyze source code, then lowers the resulting operations directly into LLVM Intermediate Representation (LLVM IR). This representation can be consumed independently or compiled into native machine code.

Generated programs do not require the .NET runtime, a garbage collector, a virtual machine, or a mandatory language runtime. Native libraries and operating system services can be accessed directly through the target's C ABI.

CCSC is not intended to replace the .NET ecosystem or reproduce its managed execution environment. Its purpose is to make the C# language available to developers in environments where managed execution is unnecessary, undesirable, or unavailable.

## Development Status

> [!NOTE]
> CCSC is in early experimental development. Phase 6.5 introduces native executable generation and optimization alongside the existing procedural language and memory functionality. Language coverage, compiler behavior, and native ABI stability are not yet guaranteed.

The current compiler supports primitive types, variables, arithmetic, control flow, static methods, recursion, overloads, multiple source files, pointers, reference parameters, stack allocation, native imports and exports, and optimized native code generation.

Field-only classes support [compiler-directed object storage](language-reference/index.md#compiler-directed-object-storage) and internal calls with reference semantics. Structures, instance methods, heap-backed objects, inheritance, interfaces, and compile-time generics remain planned.

Runtime reflection, runtime type identification, garbage collection, and mandatory managed execution are outside the intended scope of CCSC.

For detailed implementation progress, see [PROGRESS.md](https://github.com/catalystui/ccsc/blob/main/PROGRESS.md).


## Explore CCSC

| Topic | Description |
| --- | --- |
| [Assumptions](assumptions/index.md) | Design philosophy, compiler architecture, and execution model. |
| [Getting Started](getting-started/index.md) | Build the compiler and compile a first program. |
| [Examples and Verification](examples/index.md) | Native programs, measured sizes, and verification. |
| [Language Reference](language-reference/index.md) | Supported C# constructs, memory, and limitations. |
| [Compiler Reference](compiler-reference/index.md) | Command-line options, optimization, native interoperability, and linking. |

## AI-Assisted Development

CCSC is developed with AI assistance under human direction. AI coding agents assist with implementation and repository maintenance, while the project owner defines the compiler's architecture, requirements, language contracts, and design decisions.

AI-assisted contributions are subject to the same expectations for correctness, maintainability, attribution, and licensing as human-written contributions. Their presence does not imply independent line-by-line human review.


## License

The original source code and documentation in this repository are licensed under the [Apache License 2.0](https://github.com/catalystui/ccsc/blob/main/LICENSE).
