# Catalyst C# Compiler

`ccsc` compiles one or more C# source files together into verified LLVM IR or a native object for the host platform.
Roslyn parses and type-checks the source. LLVMSharp lowers the bound operations
to LLVM IR. Only object emission initializes the native target and applies its data layout. The generated functions
use the native C calling convention and require no .NET runtime or garbage collector.

## Compile a source file

For example, save the following as `Arithmetic.cs`.

```csharp
public static class Arithmetic {
    public static int DifferenceOfSquares(int a, int b) {
        int sum = a + b;
        int difference = a - b;
        return sum * difference;
    }
}
```

| Command                                                    | Output                                                                             |
|------------------------------------------------------------|------------------------------------------------------------------------------------|
| `ccsc Arithmetic.cs`                                       | Host object beside the source (`.o` on macOS/Linux, `.obj` on Windows)             |
| `ccsc Arithmetic.cs --arch x64`                            | x86-64 object for the host operating system                                        |
| `ccsc Arithmetic.cs --ir-only`                             | `Arithmetic.ll` beside the source, with no object or target-machine initialization |
| `ccsc Arithmetic.cs --emit-ir Arithmetic.ll`               | Host object and the same target-independent IR                                     |
| `ccsc Procedures.cs Numbers.cs --ir-only -o procedures.ll` | One module containing methods from both files                                      |

Use `-o <path>` to change the primary output path in either mode. The first
input supplies the default output name. Methods can call across files in any input order.
The default architecture is `host`. Architecture selection affects only object
emission. Both IR output modes remain target-independent.
IR-only compilation uses the LLVM library but requires no host code generator or linker.
A C caller can declare
`extern int32_t DifferenceOfSquares(int32_t, int32_t);` using `<stdint.h>`
and link this object with the host C compiler.

## Calling procedures and functions

Roslyn resolves static calls across the whole compilation, including overloads,
namespace aliases, qualified names, and accessibility. A method can call itself
or a method declared later. Arguments are evaluated once, from left to right
as written, including named arguments supplied out of parameter order.

Use the compiler-provided `CCSC.NativeImport` and `CCSC.NativeExport` attributes
to specify the C linker names at a native boundary. For example:

```csharp
namespace Example;

internal static class Bridge {
    [CCSC.NativeImport("record_value")]
    private static extern void Record(int value);

    [CCSC.NativeExport("record_square")]
    internal static void Square(int x) => Record(x * x);
}
```

A C caller can declare `void record_square(int32_t x)` and supply a definition
of `void record_value(int32_t value)` at link time. Imports have no C# body.
Exports have an ordinary body and remain subject to C# access checks when
called from C#. The attributes add no runtime dependency or marshaling.
Use a unique ASCII C identifier for each native name.

Other functions have LLVM internal linkage and deterministic names derived
from their namespace, containing types, method name and ordered parameter types,
including pointer depth, pointee type, and reference parameter modifiers.
For compatibility, a public method on a public top-level class in the global
namespace still exports its C# name when that method name is unique in the
compilation. Use an explicit export to keep a stable C name when adding overloads.

## Initial language subset

- Non-generic static methods in classes, with value, `ref`, `out`, and `in` parameters.
  Methods can use expression bodies or blocks containing multiple statements.
- Declare primitive locals with explicit types or `var`, assign to locals and
  by-value parameters with `=`, nest blocks, and return a value or `void`.
  Roslyn enforces lexical scope, definite assignment, and return conversions.
  Arithmetic, bitwise, and shift compound assignments evaluate the target once
  and convert the result back to its storage type. Prefix and postfix
  `++` and `--` return the updated and original value, respectively.
- Supported types are `bool`, `char`, the 8-, 16-, 32-, and 64-bit signed and
  unsigned integers, `float`, `double`, and `void` for method returns.
- Expressions support parameters, primitive literals, unary signs, addition,
  subtraction, multiplication, division, and remainder. Roslyn supplies
  C# numeric promotions. Supported conversions include integer widening and
  narrowing, integer to floating-point, and conversions between floating-point types.
- Compare primitive operands with `==` and `!=`, and numeric operands with
  `<`, `<=`, `>`, and `>=`. Floating-point comparisons follow C# NaN rules.
- Use `!`, eager Boolean or integer `&`, `|`, and `^`, integer complement `~`,
  and short-circuit `&&` and `||`. Shifts (`<<`, `>>`, `>>>`) mask the count
  to five or six bits according to the promoted left operand's width.
- Branch with `if` and `else`, iterate with `while` and `for`, and use
  `break` or `continue` inside loops. A `for` loop runs its iterator expressions
  on `continue`. Loop-local storage is allocated once per call, and initializers
  execute each time control reaches the declaration.
- Unchecked integer addition, subtraction, and multiplication wrap. Integer
  division or remainder by zero, and signed minimum divided or reduced modulo
  minus one, trap. Managed exceptions and checked arithmetic are unsupported.
- Fields, structures, instance members, generics, optional parameters, managed
  objects, pinning, and spans are outside this subset.

Errors go to standard error and return a nonzero exit code. Roslyn diagnostics
retain their `CS` codes. Subset diagnostics use `CCSC1001` and identify the
offending source location. Backend diagnostics use `CCSC2xxx`.

## Memory and pointers

CCSC source has an implicit unsafe context. Use pointers to supported primitive
types, `void*`, and pointers to pointers in signatures and locals. Roslyn checks
pointer conversions, definite assignment, readonly references, and ref escapes.
Use `&x`, `*p`, and `p[i]` for addressable storage. Assignments, compound
assignments and prefix/postfix updates evaluate the target address once.
Pointer arithmetic and subtraction use element units. Comparisons use addresses.
Null, pointer-to-pointer casts, and casts between pointers and supported
fixed-width integers are available.

A `ref` local binds to a storage location. Ordinary assignment writes through it,
and `= ref` changes the binding. Methods can return `ref` or `ref readonly`.
Native imports and exports pass reference parameters and reference returns as
addresses with no marshaling. For example, C can declare a CCSC
`ref int Cell(int* p, int index)` export as `int32_t *Cell(int32_t *p, int32_t index)`.

Use `sizeof(T)` for primitive and pointer sizes. Use `T* p = stackalloc T[n]`
for uninitialized storage, or `int* p = stackalloc[] { 2, 3, 5 };` to initialize
elements in source order. Ordinary local slots are allocated once per call.
Each execution of a stack allocation reserves storage until that call returns,
including allocations made inside loops. Raw pointers carry no lifetime or bounds
checks. The caller is responsible for supplying valid storage.

Portable IR uses LLVM element types and the consuming target’s data layout for
pointer strides and sizes. Indirect loads and stores permit byte alignment.
Supported targets have integral 32- or 64-bit pointers. Native-sized integer
values (`nint` and `nuint`) and checked arithmetic are currently diagnosed.
There is no heap allocator or managed runtime.

### Run HelloWorld

[HelloWorld.cs](Catalyst.CCSC/Catalyst.CCSC.Tests/Programs/HelloWorld.cs)
exports `main` and calls the C library’s `puts` with a null-terminated byte
buffer on the stack. From the repository root, with `ccsc` on PATH, run

```sh
ccsc Catalyst.CCSC/Catalyst.CCSC.Tests/Programs/HelloWorld.cs -o hello.o
cc hello.o -o hello
./hello
```

In a Windows Visual Studio developer shell, use `-o hello.obj`, then
`cl /nologo hello.obj /Fehello.exe /link libcmt.lib` and run `.\hello.exe`.
The expected output is `Hello, world!` followed by a newline.

## Build and publish

Use the .NET 11 SDK and the platform’s
[NativeAOT prerequisites](https://learn.microsoft.com/dotnet/core/deploying/native-aot/#prerequisites).

```sh
dotnet build Catalyst.CCSC/Catalyst.CCSC.slnx -c Release
dotnet publish Catalyst.CCSC/Catalyst.CCSC -c Release
```

Builds and test runs select the .NET SDK host's runtime identifier automatically
so NuGet includes its native LLVM libraries. In Rider, leave the unit test
session platform on **Automatic**.

Rider and the CLI write to `artifacts/` by default. Run the published compiler
from the Release output under `artifacts/publish/Catalyst.CCSC/` with its LLVM native libraries
alongside it. Roslyn reference metadata is embedded in the compiler. On macOS,
if the packaged LLVM library cannot load its dependencies, ccsc also looks
for Homebrew’s `llvm@23` in its standard location.

## Examples and tests

[LocalAssignments.cs](Catalyst.CCSC/Catalyst.CCSC.Tests/Programs/LocalAssignments.cs)
shows scoped variables, reassignment, and primitive conversions.
[PrimitiveControlFlow.cs](Catalyst.CCSC/Catalyst.CCSC.Tests/Programs/PrimitiveControlFlow.cs)
demonstrates operators, short-circuit side effects, and nested loops. Run the tests
from the repository root with `dotnet run --project Catalyst.CCSC/Catalyst.CCSC.Tests -c Release`.
The native execution tests link generated objects to small C callers. Floating-point remainder may require the platform
math library when linking (e.g. `-lm` on Linux).
The tests use `cc` on macOS/Linux and `cl` on Windows. If `cl` is absent
from PATH, the tests use `vswhere` to locate Visual Studio C++ Build Tools
and load the developer environment for the test runner's architecture. Install
the matching C++ tools and Windows SDK. Rider can then run the tests without a
developer shell. Set `CC` to use a different configured host C compiler.
