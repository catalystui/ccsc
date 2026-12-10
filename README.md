# Catalyst C# Compiler

`ccsc` compiles one C# source file into verified LLVM IR or a native object for the host platform.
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

| Command | Output |
| --- | --- |
| `ccsc Arithmetic.cs` | Host object beside the source (`.o` on macOS/Linux, `.obj` on Windows) |
| `ccsc Arithmetic.cs --arch x64` | x86-64 object for the host operating system |
| `ccsc Arithmetic.cs --ir-only` | `Arithmetic.ll` beside the source, with no object or target-machine initialization |
| `ccsc Arithmetic.cs --emit-ir Arithmetic.ll` | Host object and the same target-independent IR |

Use `-o <path>` to change the primary output path in either mode.
The default architecture is `host`. Architecture selection affects only object
emission. Both IR output modes remain target-independent.
IR-only compilation uses the LLVM library but requires no host code generator or linker.
A C caller can declare
`extern int32_t DifferenceOfSquares(int32_t, int32_t);` using `<stdint.h>`
and link this object with the host C compiler. Each method exports its C#
name. Names must be unique across the source file, including across classes.

## Initial language subset

- Non-generic static methods in classes, with ordinary by-value parameters.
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
- Unsafe compilation is enabled by default. Pointer operations, allocation,
  fields, method calls, and managed types are outside
  this first subset.

Errors go to standard error and return a nonzero exit code. Roslyn diagnostics
retain their `CS` codes. Subset diagnostics use `CCSC1001` and identify the
offending source location. Backend diagnostics use `CCSC2xxx`.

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
The native execution tests link generated objects to small C callers. Floating-point remainder may require the platform math library when linking (e.g. `-lm` on Linux).
The tests use `cc` on macOS/Linux and `cl` on Windows. If `cl` is absent
from PATH, the tests use `vswhere` to locate Visual Studio C++ Build Tools
and load the developer environment for the test runner's architecture. Install
the matching C++ tools and Windows SDK. Rider can then run the tests without a
developer shell. Set `CC` to use a different configured host C compiler.
