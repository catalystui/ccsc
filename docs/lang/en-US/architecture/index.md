# Architecture

CCSC is an ahead-of-time compiler for an unmanaged subset of C#. Roslyn establishes the meaning of the source, CCSC determines how to represent the program in native memory, and LLVM generates machine code for the selected target. The compiler runs on .NET. Generated programs use native functions and operating system services directly.

The central design decision is to resolve calls, object lifetimes and synchronization while C# type and ownership information is still available. CCSC records those decisions in the code it emits. This allows a program to use classes, interfaces and generics without requiring a managed runtime to interpret them.

## Compilation pipeline

All source files supplied to one invocation form a single compilation. The compiler can follow a call across files, inspect its possible implementations and account for the references they return. An imported native function sits outside that analysis, so its signature and the caller's memory guarantees define the boundary.

| Stage | Input | Result |
| --- | --- | --- |
| Binding | C# source and reference metadata | Resolved types, members, conversions and operations |
| Specialization | Generic declarations and concrete type arguments | Methods and types with known representations |
| Program analysis | Method bodies and possible call targets | Per-method plans for storage, cleanup and worker access |
| IR generation | Bound operations and their plans | Verified, target-independent LLVM intermediate representation (IR) |
| Native emission | Portable IR and a target | An object file with machine instructions and external symbols |
| Linking | Object files and native libraries | An executable with its external dependencies resolved |

Compilation can stop at the portable IR or native object stage. Direct executable generation currently uses the Windows x64 linker. Other targets use an external toolchain.

## Source semantics

### Binding and evaluation order

Roslyn resolves overloads, accessibility, conversions and reference escape rules. CCSC works with the resulting operations and declaration identities. This preserves distinctions that disappear in the written expression, such as whether a property returns a value or a writable reference.

For `items[Next()] += amount`, the receiver and index are evaluated once. A value-returning indexer requires a read, the selected arithmetic operation and conversions, then a write through the setter. A reference-returning indexer supplies the address to update. Calling `Next()` again for the write would change the program.

### Generic specialization

CCSC tracks each requested combination of a generic declaration, its containing type and its type arguments. Repeated requests reuse the same specialization. Recursive calls with unchanged arguments can therefore refer to an existing method. Recursion that continually expands the argument, such as `F<T>` calling `F<Box<T>>`, may require infinitely many methods and is diagnosed when detected.

The compiler reconstructs the concrete declarations and asks Roslyn to bind them again. It checks selected members and conversions against the original bindings. For example, a constructor chosen for a parameter constrained to `Parent` must remain selected when `T` becomes `Child`. A constrained interface call, by contrast, requires the implementation supplied by the concrete type.

### Generic arithmetic

For a supported numeric constraint, specializing `T` as `float` gives CCSC enough information to emit floating-point arithmetic directly. The result type still comes from the generic contract. For example, ordinary C# addition promotes two `byte` operands to `int`, while a generic addition operator returning `T` must produce a `byte` when specialized for that type.

## Calls and object identity

### Value and reference representations

A struct is an ordered collection of fields. Assignment copies the value, including any references it contains. Two copies can therefore have independent coordinates while referring to the same object. When an address is required, the target determines field offsets, padding and alignment.

A class instance has one identity across its class, base-class and interface references. Derived instances begin with the base fields, which lets a base method access its fields through the same address. The layout remains private to CCSC so the compiler can omit unused dispatch information or eliminate storage altogether.

### Virtual and interface dispatch

`DispatchPlan` follows concrete types through constructions, assignments and calls. For an interface member, Roslyn identifies the implementing declaration, including explicit and inherited implementations. CCSC then follows the override chain. A hidden member and an override can share a name while representing different calls.

| Known at the call site | Available implementation |
| --- | --- |
| All possible receivers select one method | Call that method directly. |
| A known condition selects between two eligible targets | Evaluate the condition once and branch to direct calls. |
| Several implementations remain possible | Read a function address from the object or a shared table. |

Types participating in the same indirect call agree on the position of its function address. CCSC can share identical tables and omit unused trailing entries. A single required entry can hold the function address directly.

### Effects across method calls

Knowing which methods can run also determines which objects must survive. CCSC summarizes where each method's results can come from and which fields it can modify. It propagates this information through callers until repeated analysis produces no new possibilities. This accounts for recursive calls and for methods with multiple implementations.

Consider two implementations of the same interface.

```csharp
sealed class Payload {
    public int Value { get; set; }
}

interface IProvider {
    Payload Get(Payload current);
}

sealed class Keep : IProvider {
    public Payload Get(Payload current) => current;
}

sealed class Replace : IProvider {
    public Payload Get(Payload current) => new Payload { Value = 7 };
}
```

After `Payload result = provider.Get(original)`, a write to `result.Value` may also change `original.Value`. The caller must preserve that possibility and provide storage for a new result when needed. The [interface verification program](https://github.com/catalystui/ccsc/blob/main/Catalyst.CCSC/Catalyst.CCSC.Tests/Programs/Interfaces.cs) exercises both paths.

## Storage and lifetime

### Storage selection

`ObjectPlan` tracks where an object was created, which references can reach it and when those references are last used. Two references to the same object are aliases. A reference to one of its fields also keeps the containing storage in use, even after the original variable is reassigned.

| Requirement | Storage strategy |
| --- | --- |
| Only field values are observable | Keep individual values and preserve any constructor side effects. |
| An eligible immutable object is built from constants | Share static storage. |
| The object remains within a call | Reserve space in the method's stack frame. |
| A bounded result survives the call | Construct it in space reserved by the caller. |
| A supported collection has no known size limit | Acquire native memory as construction proceeds. |

### Returning and borrowing objects

A method that borrows an object can access it while the caller retains responsibility for its storage. Returning the same reference extends the caller's use of that object. Returning a new object requires storage that survives the method. CCSC can pass a hidden destination to the method or transfer responsibility for a supported heap allocation to the caller.

The distinction also applies to structs. A returned struct can contain a reference to a newly constructed child. Copying the struct transfers the reference value, so the child needs storage that survives independently of the method's local copy.

### Reuse across iterations

The number of simultaneous live objects determines how much storage a loop needs. A loop that replaces a point may reuse one location. Retaining the previous point while constructing the next can require two. A linked list can retain an entire sequence through a single variable.

CCSC checks references that survive each iteration before reusing space. Clearing a list's head can make the entire allocation reusable, unless another reference still points into the list. In that case the remaining portion must survive the reset.

### Heap allocation and reclamation

A **region** is a group of allocations released together. A known runtime count can allow one allocation on the first construction. An unknown count can require several linked blocks, keeping earlier addresses stable as the group grows. A loop that never constructs an item makes no allocation for it.

Some thread-confined collections benefit from releasing individual nodes sooner. A unique chain can release nodes directly. Shared immutable links can use local reference counts. For supported mutable cycles, CCSC generates code that follows references from live variables to find the remaining nodes. These checks apply to the specific collection and require no process-wide garbage collector.

### Lifetime boundaries

Ordinary object storage is reclaimed automatically. Native handles, explicitly acquired buffers and other external resources remain the application's responsibility. Releasing an object's storage never implicitly calls `Dispose`. Raw pointers carry no lifetime or bounds information.

When the compiler cannot establish a safe lifetime or compatible result layout, it can reject otherwise valid C#. Moving an object to the heap alone cannot determine when its last reference disappears.

## Native execution

### Worker lifetime

A worker captures its receiver when the method group is created. CCSC checks that every path which starts the worker joins it exactly once before leaving the enclosing block. The caller retains the receiver and any reachable storage the worker needs until that join completes.

Starting the worker makes prior initialization visible to it. Joining makes completed writes visible to the caller. During the interval between them, CCSC checks the reads and writes of every possible worker implementation for conflicts with other active code.

### Synchronization

Supported integer atomics operate on suitably aligned storage. A shared lock instead protects a sequence of operations. CCSC associates a single monitor with the object, so a caller using an interface reference and a worker using `this` can synchronize on the same lock.

`Monitor.Wait` registers the waiter before releasing the lock. A pulse selects a registered waiter. After waking, the waiter reacquires the lock and checks its selection before returning. This prevents an unrelated operating system wake from completing the wait. Application code still needs to recheck its own condition because another thread may have changed it.

## Native code generation

### Portable LLVM IR

CCSC declares functions before emitting their bodies, allowing forward references and mutual recursion. Internal names distinguish overloads by their signatures. The emitter translates C# operations into LLVM instructions, including the checks needed for defined arithmetic behavior, cleanup and synchronization.

The compiler verifies the module before attaching a target. It removes unreachable internal code and unused declarations where needed so an unused method cannot introduce an allocator or thread dependency. Both `--ir-only` and `--emit-ir` expose this portable stage.

### Target selection and optimization

LLVM's target description supplies pointer width, alignment and layout. CCSC uses it to connect internal storage and threading operations to the platform. A heap allocation can become a call to `malloc` on Linux or `HeapAlloc` on Windows. If no reachable code needs heap storage, CCSC omits those calls.

Storage selection and call analysis also run at `-O0`. Higher optimization levels give LLVM additional opportunities to inline calls, remove temporary copies and combine independent arithmetic into vector instructions. The [mathematics benchmarks](../compiler-reference/index.md#mathematics-measurements) compare concrete and generic implementations at the instruction level.

### Native boundaries and failure behavior

Imports and exports use the target's C calling convention. The linker resolves external names, and both sides must agree on representation and lifetime. CCSC keeps class layouts, interface tables and hidden result destinations internal. The [Compiler Reference](../compiler-reference/index.md#native-interoperability) documents supported signatures and linking options.

CCSC currently emits a trap if allocation, worker creation or a join fails. Continuing after a failed join could release memory still in use. These paths provide no exception unwinding or normal cleanup guarantee.

## Implementation map

| Source | Responsibility |
| --- | --- |
| [Program.cs](https://github.com/catalystui/ccsc/blob/main/Catalyst.CCSC/Catalyst.CCSC/Program.cs) | Command-line options, compilation requests and output files |
| [SourceCompiler.cs](https://github.com/catalystui/ccsc/blob/main/Catalyst.CCSC/Catalyst.CCSC/Frontend/SourceCompiler.cs) | Roslyn binding, specialization, dispatch, storage and worker analysis |
| [IrModule.cs](https://github.com/catalystui/ccsc/blob/main/Catalyst.CCSC/Catalyst.CCSC/Backend/IrModule.cs) | Function declarations, symbol names, reachability and module verification |
| [MethodEmitter.cs](https://github.com/catalystui/ccsc/blob/main/Catalyst.CCSC/Catalyst.CCSC/Backend/MethodEmitter.cs) | Method bodies, calls and expression evaluation |
| [MethodEmitter.ControlFlow.cs](https://github.com/catalystui/ccsc/blob/main/Catalyst.CCSC/Catalyst.CCSC/Backend/MethodEmitter.ControlFlow.cs) | Branches, loops and control transfers |
| [MethodEmitter.Operators.cs](https://github.com/catalystui/ccsc/blob/main/Catalyst.CCSC/Catalyst.CCSC/Backend/MethodEmitter.Operators.cs) | Arithmetic, conversions and atomic instructions |
| [MethodEmitter.Memory.cs](https://github.com/catalystui/ccsc/blob/main/Catalyst.CCSC/Catalyst.CCSC/Backend/MethodEmitter.Memory.cs) | Object layout, allocation, reclamation and worker operations |
| [ObjectEmitter.cs](https://github.com/catalystui/ccsc/blob/main/Catalyst.CCSC/Catalyst.CCSC/Backend/ObjectEmitter.cs) | Platform bindings, LLVM optimization and native object generation |
| [WindowsLinker.cs](https://github.com/catalystui/ccsc/blob/main/Catalyst.CCSC/Catalyst.CCSC/Backend/WindowsLinker.cs) | Windows x64 executable linkage |
