# Getting Started

To run your first program, build CCSC and follow the [executable example](#first-executable) for your platform. For a walkthrough of how compilation works, see [Architecture](../architecture/index.md).

## Building from Source

The repository uses the **.NET 11 SDK**, Roslyn, LLVMSharp, and the platform's [NativeAOT prerequisites](https://learn.microsoft.com/dotnet/core/deploying/native-aot/#prerequisites).

Start in PowerShell by cloning the repository.

```powershell
git clone https://github.com/catalystui/ccsc.git
Set-Location ccsc
```

Build the solution to run CCSC through the SDK.

```powershell
dotnet build Catalyst.CCSC/Catalyst.CCSC.slnx -c Release
```

To use the standalone `ccsc` command in the examples, publish a native executable.

```powershell
dotnet publish Catalyst.CCSC/Catalyst.CCSC -c Release
```

Find `ccsc` under `artifacts/publish/Catalyst.CCSC/` in the directory for your build. Keep the LLVM libraries beside it and add that directory to your `PATH`, or use the full path to the executable.

On macOS, if the packaged LLVM library cannot load its dependencies, CCSC also searches for Homebrew's `llvm@23` installation.

## Platform Support

| Platform | Native objects | Direct executable linking |
| --- | --- | --- |
| Windows | Host, x64 | x64 |
| macOS | Host, x64 | External linker |
| Linux | Host, x64 | External linker |

The host is the machine running the compiler. Selecting `x64` changes the processor target while keeping the host operating system. Generating an object file does not verify that it will run on another machine.

Windows executable generation requires the Visual Studio C++ Build Tools and Windows SDK. CCSC automatically discovers and initializes the installed toolchain when an appropriate developer environment is not already available.

## Running without Publishing

To skip publishing, pass the source file and compiler options after `--`.

```powershell
dotnet run --project Catalyst.CCSC/Catalyst.CCSC -c Release -- Program.cs -Oz
```

This command runs the compiler through .NET. The generated object code has no .NET runtime dependency.

## First Native Object

Save the following example as `Arithmetic.cs`.

```csharp
public static class Arithmetic {

    public static int DifferenceOfSquares(int a, int b) {
        int sum = a + b;
        int difference = a - b;

        return sum * difference;
    }

}
```

Compile the source into a native object.

```powershell
ccsc Arithmetic.cs
```

This creates `Arithmetic.obj` on Windows or `Arithmetic.o` on macOS and Linux. An object file contains compiled functions. A linker combines them with other code to make an executable.

CCSC can also compile multiple source files together.

```powershell
ccsc Program.cs Mathematics.cs Memory.cs -O2
```

All provided source files participate in the same compilation, allowing methods to reference one another across files.

To see the intermediate representation (IR) before native code generation, run `ccsc Arithmetic.cs --ir-only`.

## First Executable

On Windows x64, the included [HelloWorldWindows.cs](https://github.com/catalystui/ccsc/blob/main/Catalyst.CCSC/Catalyst.CCSC.Tests/Programs/HelloWorldWindows.cs) can be compiled directly from the repository root.

```powershell
ccsc Catalyst.CCSC/Catalyst.CCSC.Tests/Programs/HelloWorldWindows.cs --exe --entry start --lib kernel32.lib -Oz -o hello.exe
.\hello.exe
```

For a program using the C standard library on macOS or Linux, generate an object and link it with the host C compiler.

```powershell
ccsc Catalyst.CCSC/Catalyst.CCSC.Tests/Programs/HelloWorld.cs -o hello.o
cc hello.o -o hello
./hello
```

On Windows, a C runtime-linked version can be built in a Visual Studio developer shell.

```powershell
ccsc Catalyst.CCSC/Catalyst.CCSC.Tests/Programs/HelloWorld.cs -o hello.obj
cl /nologo hello.obj /Fehello.exe /link libcmt.lib
.\hello.exe
```

Each prints `Hello, world!` followed by a newline.

See [Compiler Reference](../compiler-reference/index.md) for all options and [Examples and Verification](../examples/index.md) for further examples.
