# Getting Started

## Building from Source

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

## Platform Support

| Platform | Native objects | Direct executable linking |
| --- | --- | --- |
| Windows | Host, x64 | x64 |
| macOS | Host, x64 | External linker |
| Linux | Host, x64 | External linker |

LLVM IR generation is independent of native target initialization. The availability of an LLVM backend does not establish verified compiler or runtime support for every target.

Windows executable generation requires the Visual Studio C++ Build Tools and Windows SDK. CCSC automatically discovers and initializes the installed toolchain when an appropriate developer environment is not already available.

## Running without Publishing

The compiler can also be executed directly through the .NET SDK:

```powershell
dotnet run --project Catalyst.CCSC/Catalyst.CCSC -c Release -- Program.cs -Oz
```

The .NET SDK and runtime requirements of the compiler itself are independent of the requirements of its generated programs.


## First Native Object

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



For a portable IR module, use `ccsc Arithmetic.cs --ir-only`.

## First Executable

On Windows x64, the included [HelloWorldWindows.cs](https://github.com/catalystui/ccsc/blob/main/Catalyst.CCSC/Catalyst.CCSC.Tests/Programs/HelloWorldWindows.cs) can be compiled directly from the repository root:

```powershell
ccsc Catalyst.CCSC/Catalyst.CCSC.Tests/Programs/HelloWorldWindows.cs --exe --entry start --lib kernel32.lib -Oz -o hello.exe
.\hello.exe
```

For a program using the C standard library on macOS or Linux, generate an object and link it with the host C compiler:

```powershell
ccsc Catalyst.CCSC/Catalyst.CCSC.Tests/Programs/HelloWorld.cs -o hello.o
cc hello.o -o hello
./hello
```

On Windows, a C runtime-linked version can be built in a Visual Studio developer shell:

```powershell
ccsc Catalyst.CCSC/Catalyst.CCSC.Tests/Programs/HelloWorld.cs -o hello.obj
cl /nologo hello.obj /Fehello.exe /link libcmt.lib
.\hello.exe
```

Each prints `Hello, world!` followed by a newline.

See [Compiler Reference](../compiler-reference/index.md) for all options and [Examples and Verification](../examples/index.md) for further examples.
