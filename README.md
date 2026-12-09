# Catalyst C# Compiler

`ccsc` compiles one C# source file into a native object for the host platform.
Roslyn parses and type-checks the source. LLVMSharp lowers the bound operations
to LLVM IR, verifies the module, and emits the object. The generated functions
use the native C calling convention and require no .NET runtime or garbage collector.

## Compile a source file

For example, save the following as `Arithmetic.cs`.

```csharp
public static class Arithmetic {
    public static int DifferenceOfSquares(int a, int b) => (a + b) * (a - b);
}
```

```sh
ccsc Arithmetic.cs --emit-ir Arithmetic.ll
```

The default output is `Arithmetic.o` on macOS and Linux or `Arithmetic.obj` on
Windows. Use `-o <path>` to choose the object path. The optional `--emit-ir`
file contains the verified IR. A C caller can declare
`extern int32_t DifferenceOfSquares(int32_t, int32_t);` using `<stdint.h>`
and link this object with the host C compiler. Each method exports its C#
name. Names must be unique across the source file, including across classes.

## Initial language subset

- Non-generic static methods in classes, with ordinary by-value parameters.
  A body can contain a single return statement, use expression-bodied syntax,
  or be empty for a void method.
- Supported types are `bool`, `char`, the 8-, 16-, 32-, and 64-bit signed and
  unsigned integers, `float`, `double`, and `void` for method returns.
- Expressions support parameters, primitive literals, unary signs, addition,
  subtraction, multiplication, division, and integer remainder. Roslyn supplies
  C# numeric promotions. Supported conversions include integer widening and
  narrowing, integer to floating-point, and conversions between floating-point types.
- Unchecked integer addition, subtraction, and multiplication wrap. Integer
  division or remainder by zero, and signed minimum divided or reduced modulo
  minus one, trap. Managed exceptions and checked arithmetic are unsupported.
- Unsafe compilation is enabled by default. Pointer operations, allocation,
  fields, locals, method calls, control flow, and managed types are outside
  this first subset.

Errors go to standard error and return a nonzero exit code. Roslyn diagnostics
retain their `CS` codes. Subset diagnostics use `CCSC1001` and identify the
offending source location. Backend diagnostics use `CCSC2xxx`.

## Build and publish

Use the .NET 11 SDK specified in `global.json` and the platform’s
[NativeAOT prerequisites](https://learn.microsoft.com/dotnet/core/deploying/native-aot/#prerequisites).

```sh
dotnet build Catalyst.CCSC/Catalyst.CCSC.slnx -c Release
dotnet publish Catalyst.CCSC/Catalyst.CCSC -c Release
```

Rider and the CLI write to `artifacts/` by default. Run the published compiler
from `artifacts/publish/Catalyst.CCSC/release/` with its LLVM native libraries
alongside it. Roslyn reference metadata is embedded in the compiler. On macOS,
if the packaged LLVM library cannot load its dependencies, ccsc also looks
for Homebrew’s `llvm@23` in its standard location.
