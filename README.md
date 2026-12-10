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

The Catalyst C# Compiler (`ccsc`) is a native compiler for an unmanaged subset of the C# programming language, developed as part of the [CatalystUI](https://catalystui.org/) ecosystem.

CCSC aims to combine the expressiveness, readability, and organizational capabilities of modern C# with the explicit memory management, native interoperability, and minimal execution overhead traditionally associated with C and C++.

Rather than compiling C# into Common Intermediate Language (CIL), CCSC uses Roslyn to parse and semantically analyze source code, then lowers the resulting operations directly into LLVM Intermediate Representation (LLVM IR). This representation can be consumed independently or compiled into native machine code.

Generated programs do not require the .NET runtime, a garbage collector, a virtual machine, or a mandatory language runtime. Native libraries and operating system services can be accessed directly through the target's C ABI.

CCSC is not intended to replace the .NET ecosystem or reproduce its managed execution environment. Its purpose is to make the C# language available to developers in environments where managed execution is unnecessary, undesirable, or unavailable.

## Design Philosophy

CCSC is founded on the principle that the expressiveness of a programming language and the execution model of its compiled programs are separate concerns.

High-level language constructs do not inherently require high-level execution overhead. Where a construct can be resolved at compile time, CCSC aims to resolve it at compile time. Where an abstraction can be represented through native operations, CCSC aims to represent it through native operations.

The compiler draws inspiration from the foundational concepts established by the [Foundational Definitions Specification (FDEFSPEC)](https://catalystui.org/specifications/languages/fdefspec/) and [Foundational Relations Specification (FRELSPEC)](https://catalystui.org/specifications/languages/frelspec/).

Its primary design objectives are:

- **Expressiveness** — Preserve modern C# syntax and applicable language semantics.
- **Performance** — Generate efficient native machine code through LLVM.
- **Minimalism** — Avoid mandatory runtime dependencies and unnecessary execution overhead.
- **Interoperability** — Provide direct compatibility with native C ABI libraries and operating system services.
- **Portability** — Preserve an independently consumable intermediate representation without tying source code to a particular instruction set.
- **Explicitness** — Provide developers with direct control over memory, resource ownership, and execution.

## Development Status

> [!NOTE]
> CCSC is in early experimental development. Phase 6.5 introduces native executable generation and optimization alongside the existing procedural language and memory functionality. Language coverage, compiler behavior, and native ABI stability are not yet guaranteed.

The current compiler supports primitive types, variables, arithmetic, control flow, static methods, recursion, overloads, multiple source files, pointers, reference parameters, stack allocation, native imports and exports, and optimized native code generation.

Structures, instance members, classes with instance semantics, inheritance, interfaces, and compile-time generics are planned.

Runtime reflection, runtime type identification, garbage collection, and mandatory managed execution are outside the intended scope of CCSC.

For detailed implementation progress, see [PROGRESS.md](PROGRESS.md).

## Native Execution

CCSC produces native code without requiring a managed execution environment. Programs may access native operating system functionality directly, without requiring managed bindings or runtime marshaling.

For example, the following program writes a message directly to the Windows standard output handle:

```csharp
using CCSC;

internal static class HelloWorldWindows {

    [NativeImport("GetStdHandle")]
    private static extern void* GetStdHandle(int standardHandle);

    [NativeImport("WriteFile")]
    private static extern int WriteFile(void* handle, byte* buffer, uint length, out uint written, void* overlapped);

    [NativeImport("ExitProcess")]
    private static extern void ExitProcess(uint code);

    [NativeExport("start")]
    internal static void Start() {
        byte* message = stackalloc byte[] {
            (byte)'H', (byte)'e', (byte)'l', (byte)'l', (byte)'o', (byte)',', (byte)' ',
            (byte)'w', (byte)'o', (byte)'r', (byte)'l', (byte)'d', (byte)'!', 13, 10
        };

        int ok = WriteFile(GetStdHandle(-11), message, 15, out uint written, null);

        ExitProcess(ok != 0 && written == 15 ? 0u : 1u);
    }

}
```

Compile and execute the program:

```powershell
ccsc HelloWorldWindows.cs --exe --entry start --lib kernel32.lib -Oz
.\HelloWorldWindows.exe
```

```text
Hello, world!
```

The resulting executable requires Windows system libraries but does not require the .NET runtime or C runtime initialization.

### Executable Size

Initial Windows x64 experiments demonstrate that CCSC can produce small native executables from ordinary C# source code.

| Program | Optimization | Executable size |
| --- | --- | ---: |
| Hello World | `-O0` | 2.5 KiB |
| Hello World | `-Os` | 2.0 KiB |
| Hello World | `-Oz` | 2.0 KiB |
| ASCII Mandelbrot renderer | `-Oz` | 3.5 KiB |

The Mandelbrot renderer performs double-precision floating-point calculations across a 100 × 40 character grid with up to 100 iterations per point. It uses nested loops, function calls, pointers, and stack-allocated buffers to generate its output.

These measurements represent initial local experiments, not guaranteed executable sizes or comprehensive performance benchmarks. Output size depends on the target, compiler configuration, linker, optimization level, application functionality, and linked dependencies.

## Language Support

CCSC uses existing C# syntax wherever possible. Unsafe contexts are implicit, allowing native pointers and memory operations without requiring the `unsafe` modifier.

| Feature | Status |
| --- | --- |
| Primitive numeric and Boolean types | Implemented |
| Variables, expressions, and statements | Implemented |
| Arithmetic, Boolean, and bitwise operations | Implemented |
| Conditional branching and loops | Implemented |
| Static methods and classes | Implemented |
| Namespaces and access modifiers | Implemented |
| Method overloading and recursion | Implemented |
| Multiple source files | Implemented |
| Native imports and exports | Implemented |
| Typed pointers and pointer arithmetic | Implemented |
| `ref`, `out`, and `in` parameters | Implemented |
| Reference locals and returns | Implemented |
| `sizeof` and `stackalloc` | Implemented |
| Structures and fields | Planned |
| Instance methods | Planned |
| Constructors and properties | Planned |
| Operator overloading | Planned |
| Classes and explicit object lifetimes | Planned |
| Single inheritance and virtual dispatch | Planned |
| Abstract classes and interfaces | Planned |
| Compile-time generics | Planned |

Implemented features may retain limitations within the currently supported subset. Unsupported constructs produce compiler diagnostics rather than falling back to managed execution.

### Memory Management

CCSC provides direct access to native memory through pointers, references, and explicit stack allocation.

```csharp
public static class Mathematics {

    public static int Sum(int* values, int count) {
        int result = 0;

        for (int i = 0; i < count; i++) {
            result += values[i];
        }

        return result;
    }

}
```

Memory ownership, pointer validity, buffer extents, and resource lifetimes remain the responsibility of the application and its associated libraries.

Heap allocation may be provided through native library imports. CCSC does not currently provide an intrinsic heap allocator or managed standard library.

## Getting Started

### Building from Source

The repository uses the **.NET 11 SDK**, Roslyn, LLVMSharp, and the platform's [NativeAOT prerequisites](https://learn.microsoft.com/dotnet/core/deploying/native-aot/#prerequisites).

Clone the repository:

```powershell
git clone https://github.com/catalystui/ccsc.git
Set-Location ccsc
```

Build the compiler:

```powershell
dotnet build Catalyst.CCSC/Catalyst.CCSC.slnx -c Release
```

Publish the compiler as a native executable:

```powershell
dotnet publish Catalyst.CCSC/Catalyst.CCSC -c Release
```

Build and publish output is placed under `artifacts/`. The published compiler is available under `artifacts/publish/Catalyst.CCSC/` in the corresponding configuration and runtime identifier directory.

Keep the associated LLVM native libraries alongside the published compiler.

On macOS, if the packaged LLVM library cannot load its dependencies, CCSC also searches for Homebrew's `llvm@23` installation.

### Platform Support

| Platform | Native objects | Direct executable linking |
| --- | --- | --- |
| Windows | Host, x64 | x64 |
| macOS | Host, x64 | External linker |
| Linux | Host, x64 | External linker |

LLVM IR generation is independent of native target initialization. The availability of an LLVM backend does not establish verified compiler or runtime support for every target.

Windows executable generation requires the Visual Studio C++ Build Tools and Windows SDK. CCSC automatically discovers and initializes the installed toolchain when an appropriate developer environment is not already available.

### Running without Publishing

The compiler can also be executed directly through the .NET SDK:

```powershell
dotnet run --project Catalyst.CCSC/Catalyst.CCSC -c Release -- Program.cs -Oz
```

The .NET SDK and runtime requirements of the compiler itself are independent of the requirements of its generated programs.

## Using CCSC

### Compiling Source Code

Save the following example as `Arithmetic.cs`:

```csharp
public static class Arithmetic {

    public static int DifferenceOfSquares(int a, int b) {
        int sum = a + b;
        int difference = a - b;

        return sum * difference;
    }

}
```

Compile the source into a native object:

```powershell
ccsc Arithmetic.cs
```

The resulting object can be linked into a native application using the target platform's toolchain.

CCSC can also compile multiple source files together:

```powershell
ccsc Program.cs Mathematics.cs Memory.cs -O2
```

All provided source files participate in the same compilation, allowing methods to reference one another across files.

### Command-Line Options

| Option | Description |
| --- | --- |
| `<source...>` | One or more C# source files. |
| `-o`, `--output` | Specify the primary output path. |
| `--arch host` | Generate code for the host architecture. |
| `--arch x64` | Generate x86-64 native code for the host operating system. |
| `--ir-only` | Generate verified LLVM IR without emitting a native object. |
| `--emit-ir <path>` | Additionally generate target-independent LLVM IR. |
| `--exe` | Generate a native Windows x64 console executable. |
| `--entry <symbol>` | Specify the exported entry point for executable generation. |
| `--lib <library>` | Link a native library when generating an executable. Repeatable. |
| `--help` | Display command-line usage information. |

By default, CCSC generates a host-native object file beside the first source file (`.obj` on Windows or `.o` on macOS and Linux).

### Optimization

CCSC provides selectable optimization levels for native code generation.

| Option | Description |
| --- | --- |
| `-O0` | Unoptimized generation (default). |
| `-O1` | Basic optimization. |
| `-O2` | General-purpose optimization. |
| `-O3` | Aggressive optimization. |
| `-Os` | Optimize for code size. |
| `-Oz` | Prioritize minimal code size. |

For example:

```powershell
ccsc Arithmetic.cs -O3
```

Optimization is applied during native code generation after establishing the selected target's triple and data layout. Independently emitted LLVM IR remains target-independent.

### LLVM IR

Generate an independent LLVM IR module:

```powershell
ccsc Arithmetic.cs --ir-only
```

Alternatively, generate both a native object and LLVM IR:

```powershell
ccsc Arithmetic.cs --emit-ir Arithmetic.ll -O2
```

LLVM IR output can be consumed by external tools and compatible LLVM backends independently of CCSC's native object generation facilities.

Target-specific ABI and representation requirements still apply when lowering the intermediate representation into machine code.

### Native Interoperability

The compiler-provided `CCSC.NativeImport` and `CCSC.NativeExport` attributes establish explicit native linker names.

```csharp
using CCSC;

namespace Example {

    internal static class Bridge {

        [NativeImport("record_value")]
        private static extern void Record(int value);

        [NativeExport("record_square")]
        internal static void Square(int x) {
            Record(x * x);
        }

    }

}
```

The exported method can be accessed from C using its associated native declaration:

```c
#include <stdint.h>

extern void record_square(int32_t x);
```

The imported `record_value` function must be provided during native linking.

Native imports and exports use the supported target's C calling convention and do not introduce runtime marshaling. Pointer and reference parameters can be passed directly across compatible native boundaries.

### Native Executables

Generate a Windows x64 console executable using an explicitly exported entry point:

```powershell
ccsc Program.cs --exe --entry start --lib kernel32.lib -Oz
```

The entry point must be an exported, parameterless method returning `void`. Applications using an explicit native entry point are responsible for their initialization, resource management, and termination.

CCSC does not automatically link the C runtime when generating an executable. Some operations may require compiler-generated platform support functions, such as Windows stack probing.

Where necessary, compatible support libraries can be explicitly linked:

```powershell
ccsc Program.cs --exe --entry start --lib kernel32.lib --lib libcmt.lib -Oz
```

On platforms without integrated executable linking, native objects can be linked using an appropriate external toolchain.

## Examples and Verification

The repository includes source programs demonstrating supported language features.

| Example | Description |
| --- | --- |
| [Main0.cs](Catalyst.CCSC/Catalyst.CCSC.Tests/Programs/Main0.cs) | Minimal function returning zero. |
| [LocalAssignments.cs](Catalyst.CCSC/Catalyst.CCSC.Tests/Programs/LocalAssignments.cs) | Variables, assignments, scopes, and conversions. |
| [PrimitiveControlFlow.cs](Catalyst.CCSC/Catalyst.CCSC.Tests/Programs/PrimitiveControlFlow.cs) | Arithmetic, operators, branching, and loops. |
| [Procedures.cs](Catalyst.CCSC/Catalyst.CCSC.Tests/Programs/Procedures.cs) | Function calls, recursion, and native interoperability. |
| [Memory.cs](Catalyst.CCSC/Catalyst.CCSC.Tests/Programs/Memory.cs) | Pointers, references, indirect storage, and stack allocation. |
| [HelloWorld.cs](Catalyst.CCSC/Catalyst.CCSC.Tests/Programs/HelloWorld.cs) | Native output through the C standard library. |
| [HelloWorldWindows.cs](Catalyst.CCSC/Catalyst.CCSC.Tests/Programs/HelloWorldWindows.cs) | Native Windows output without C runtime initialization. |

Run the verification suite from the repository root:

```powershell
dotnet run --project Catalyst.CCSC/Catalyst.CCSC.Tests -c Release
```

Verification includes LLVM IR generation and validation, compiler diagnostics, native object generation, and execution through linked native callers.

Native execution tests require an appropriate host C compiler. Set the `CC` environment variable to select an alternative configured toolchain where applicable.

## AI-Assisted Development

CCSC is developed with AI assistance under human direction. AI coding agents assist with implementation and repository maintenance, while the project owner defines the compiler's architecture, requirements, language contracts, and design decisions.

AI-assisted contributions are subject to the same expectations for correctness, maintainability, attribution, and licensing as human-written contributions. Their presence does not imply independent line-by-line human review.

## License

The original source code and documentation in this repository are licensed under the [Apache License 2.0](LICENSE).
