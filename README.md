# Catalyst C# Compiler

`ccsc` is the console entry point for the Catalyst C# Compiler. With no arguments it
prints its name and exits. Use `ccsc --help` for usage or `ccsc --version`
for the version. The project references Roslyn for future C# parsing
and LLVMSharp for future LLVM code generation.

## Build and publish

Use the .NET 11 SDK specified in `global.json`. Publishing also requires the
[NativeAOT prerequisites for your platform](https://learn.microsoft.com/dotnet/core/deploying/native-aot/#prerequisites).

From the repository root, build the existing solution and publish for the host
platform with the following commands.

```sh
dotnet build Catalyst.CCSC/Catalyst.CCSC.slnx -c Release
dotnet publish Catalyst.CCSC/src/Catalyst.CCSC -c Release
```

Rider and the .NET CLI use the repository’s `artifacts/` directory by default.
Build outputs go under `artifacts/bin/Catalyst.CCSC/<configuration>/`.

After publishing, run `./artifacts/publish/Catalyst.CCSC/release/ccsc` on macOS
or Linux, or `.\artifacts\publish\Catalyst.CCSC\release\ccsc.exe` on Windows. The native executable does not
require a separately installed .NET runtime.

Application sources live in `Catalyst.CCSC/src/Catalyst.CCSC/`. The project
inherits the solution's shared settings from `Catalyst.CCSC/Directory.Build.props`.
