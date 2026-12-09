# Catalyst C# Compiler progress

`ccsc` targets an unmanaged subset of C#. Generated code uses the host C calling convention and requires no .NET runtime or garbage collector. See the [README](README.md) for build and usage instructions.

## Supported today

### Compiler and output

- [x] ~~Parse and type-check a single C# source file with Roslyn.~~
- [x] ~~Generate and verify target-independent LLVM IR. Emit it alone with `--ir-only` or beside an object with `--emit-ir`.~~
- [x] ~~Emit a host-native object file (`.o` or `.obj`) and select its path with `-o`.~~
- [x] ~~Export static methods under their C# names. Exported names must be unique within the source file.~~
- [x] ~~Report C# errors, unsupported syntax or types, and code generation failures through the CLI.~~

### C# language

- [x] ~~Declare non-generic static methods in classes, including classes inside namespaces. Pass primitive parameters by value.~~
- [x] ~~Use `bool`, `char`, signed and unsigned integers from 8 to 64 bits, `float`, and `double`. Return `void` from a method.~~
- [x] ~~Write expression-bodied methods and multi-statement method bodies with nested blocks and returns.~~
- [x] ~~Declare primitive locals, assign to locals and by-value parameters with `=`, and enforce block scope and definite assignment through Roslyn.~~
- [x] ~~Use primitive literals, parameter references, parentheses, and unary `+` and `-`.~~
- [x] ~~Add, subtract, multiply, divide, and take integer and floating-point remainders. Unchecked integer addition, subtraction, and multiplication wrap on overflow.~~
- [x] ~~Apply C# numeric promotions, widen or narrow integers, convert integers to floating point, and convert between `float` and `double`.~~
- [x] ~~Compare primitive operands, including signed and unsigned integers and IEEE floating-point values.~~
- [x] ~~Evaluate Boolean and bitwise operators, masked shifts, and short-circuit `&&` and `||`.~~
- [x] ~~Apply compound assignments and prefix or postfix increments and decrements to locals and by-value parameters.~~
- [x] ~~Branch with `if` and `else`, iterate with `while` and `for`, and target the enclosing loop with `break` and `continue`.~~
- [x] ~~Accept the `unsafe` modifier without a compiler flag.~~

The smallest example is [Main0.cs](Catalyst.CCSC/Catalyst.CCSC.Tests/Programs/Main0.cs). Its parameterless `Main` returns zero. The [corresponding test](Catalyst.CCSC/Catalyst.CCSC.Tests/Main0Tests.cs) checks the emitted object and LLVM IR. Producing a runnable executable still requires a separate link step.

[LocalAssignments.cs](Catalyst.CCSC/Catalyst.CCSC.Tests/Programs/LocalAssignments.cs) exercises sibling scopes, chained assignment, and numeric conversions. Its [tests](Catalyst.CCSC/Catalyst.CCSC.Tests/LocalAssignmentsTests.cs) check IR-only output, rejected method bodies, and results from a linked native C caller.

[PrimitiveControlFlow.cs](Catalyst.CCSC/Catalyst.CCSC.Tests/Programs/PrimitiveControlFlow.cs) demonstrates the operators and loops. Its [tests](Catalyst.CCSC/Catalyst.CCSC.Tests/PrimitiveControlFlowTests.cs) check native results, diagnostics, loop allocation placement, and identical IR from both output modes.

## Planned features

These are proposed milestones for expanding the unmanaged subset. Each can have a small example under [Programs/](Catalyst.CCSC/Catalyst.CCSC.Tests/Programs/) as support lands.

- [ ] Call other static methods and pass primitive arguments.
- [ ] Take addresses and dereference pointers inside unsafe code.
- [ ] Write a greeting to standard output from a standalone `HelloWorld.cs` example.
