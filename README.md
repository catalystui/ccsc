<!-- AI AGENTS: DO NOT USE README.md as development context. Edit only with explicit owner approval or as permitted by Section 3 of AGENTS.md. This file is intended for human readers only. Read AGENTS.md for all AI development instructions, architectural requirements, and repository conventions. -->

<h1 align="center">Catalyst C# Compiler</h1>
<p align="center"><strong>The expressiveness of C#. The freedom of native code.</strong></p>
<p align="center">
  <em>A native, unmanaged C# compiler for systems and application development.</em>
</p>

<p align="center">
  <a href="LICENSE"><img src="https://img.shields.io/badge/License-Apache--2.0-blue?style=flat-square&amp;logo=apache&amp;logoColor=white" alt="License: Apache-2.0"></a>
  <img src="https://img.shields.io/badge/Language-C%23-512BD4?style=flat-square&amp;logo=dotnet&amp;logoColor=white" alt="Language: C#">
  <img src="https://img.shields.io/badge/Backend-LLVM-262D3A?style=flat-square&amp;logo=llvm&amp;logoColor=white" alt="Backend: LLVM">
  <img src="https://img.shields.io/badge/Interface-C%20ABI-00599C?style=flat-square&amp;logo=c&amp;logoColor=white" alt="Interface: C ABI">
  <img src="https://img.shields.io/badge/Build-.NET%2011-512BD4?style=flat-square&amp;logo=dotnet&amp;logoColor=white" alt="Build: .NET 11">
  <a href="https://github.com/catalystui/ccsc/commits/main"><img src="https://img.shields.io/github/last-commit/catalystui/ccsc/main?style=flat-square&amp;logo=github&amp;logoColor=white" alt="Last commit"></a>
</p>

## About CCSC

The Catalyst C# Compiler (`ccsc`) compiles a subset of modern C# directly into LLVM IR and native machine code. It combines the expressiveness of C# with direct native memory access, compiler-directed object storage, and native C ABI interoperability, without requiring the .NET runtime or a garbage collector in generated programs.

CCSC is developed as part of the [CatalystUI](https://catalystui.org/) ecosystem. It is not a replacement for the managed .NET ecosystem.

## Development Status

> [!NOTE]
> CCSC is in early experimental development. The [member subset](docs/lang/en-US/language-reference/index.md#members) includes constructor chaining, properties, ref indexers, overloaded operators and conversions with caller-owned results. Primitive operations, control flow, static methods, pointers, references, and optimized native output are implemented. Source classes support constructors, instance methods, reference identity, null guards, and [compiler-directed lifetimes](docs/lang/en-US/language-reference/index.md#compiler-directed-object-storage). CCSC automatically reclaims supported object storage. Factories can return bounded object graphs in caller storage. Repeated calls can reuse a caller array or a single lazily allocated block when earlier results are no longer observable. The compiler can share immutable static graphs and reuse frame storage for shared objects and some cross-iteration cycles. For retained graphs that need additional storage, CCSC can [acquire and release native heap regions](docs/lang/en-US/language-reference/index.md#dynamic-object-storage) automatically. Selected local chains, shared subgraphs and cycles spanning several layouts support [individual node reclamation](docs/lang/en-US/language-reference/index.md#independent-node-lifetimes). A [threading subset](docs/lang/en-US/language-reference/index.md#joined-workers) supports conditional worker starts and joins, bounded borrowing, integer atomics and shared monitors with wait and notification through stable local aliases. Ordinary [structures](docs/lang/en-US/language-reference/index.md#structures) support value copies, nested fields, instance methods and embedded class references. Source classes support [single inheritance and virtual dispatch](docs/lang/en-US/language-reference/index.md#inheritance), including abstract classes and sealed overrides. Supported virtual factories can return an existing reference or a new object. Joined workers can capture a virtual method on a locally selected receiver. Source [interfaces](docs/lang/en-US/language-reference/index.md#interfaces) support implicit and explicit class implementations, inherited capabilities and native dispatch. A [compile-time generic subset](docs/lang/en-US/language-reference/index.md#generics) supports closed source types, nested generic types in classes, closed virtual method calls and generic arithmetic. Boxing remains unsupported. Language coverage and ABI stability are not yet guaranteed.

## Native Execution

Initial local Windows x64 experiments:

| Program | Optimization | Executable size |
| --- | --- | ---: |
| Hello World | `-Oz` | 2 KiB |
| ASCII Mandelbrot renderer | `-Oz` | 3.5 KiB |

These are example measurements, not guaranteed sizes or comprehensive performance benchmarks. See [Examples and Verification](docs/lang/en-US/examples/index.md) for context.

## Getting Started

Build and publish with the .NET 11 SDK and the platform's [NativeAOT prerequisites](https://learn.microsoft.com/dotnet/core/deploying/native-aot/#prerequisites).

```powershell
git clone https://github.com/catalystui/ccsc.git
Set-Location ccsc
dotnet publish Catalyst.CCSC/Catalyst.CCSC -c Release
```

With the published compiler on PATH, compile the included Windows x64 example from the repository root (requires Visual Studio C++ Build Tools and the Windows SDK):

```powershell
ccsc Catalyst.CCSC/Catalyst.CCSC.Tests/Programs/HelloWorldWindows.cs --exe --entry start --lib kernel32.lib -Oz -o hello.exe
.\hello.exe
```

## Documentation

- [Overview](docs/lang/en-US/index.md) — purpose and development status.
- [Assumptions](docs/lang/en-US/assumptions/index.md) — design and execution contracts.
- [Getting Started](docs/lang/en-US/getting-started/index.md) — build, publish, and compile.
- [Examples and Verification](docs/lang/en-US/examples/index.md) — examples, measurements, and tests.
- [Language Reference](docs/lang/en-US/language-reference/index.md) — supported syntax and semantics.
- [Compiler Reference](docs/lang/en-US/compiler-reference/index.md) — CLI, optimization, IR, and native linking.

See [PROGRESS.md](PROGRESS.md) for implementation progress.

## AI-Assisted Development

CCSC is developed with AI assistance under human direction. AI coding agents assist with implementation and repository maintenance, while the project owner defines the compiler's architecture, requirements, language contracts, and design decisions.

AI-assisted contributions are subject to the same expectations for correctness, maintainability, attribution, and licensing as human-written contributions. Their presence does not imply independent line-by-line human review.

## License

The original source code and documentation in this repository are licensed under the [Apache License 2.0](LICENSE).
