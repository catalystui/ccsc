# Architecture

CCSC compiles C# to native code ahead of time. Consider a method that creates an object, calls it through an interface and returns a number.

```csharp
interface IOperation {
    int Apply(int value);
}

sealed class Add : IOperation {
    public int Offset;

    public int Apply(int value) => value + Offset;
}

public static class Arithmetic {
    public static int Sum(int x, int y) {
        IOperation step = new Add { Offset = y };
        return step.Apply(x);
    }
}
```

The only result a caller can observe is `x + y`. To see why the compiler can reduce this method to an addition, follow the decisions it makes below.

## Who does what?

| Stage | Question | Responsible component |
| --- | --- | --- |
| Read the source | Which declarations and operations does the code mean? | Roslyn and CCSC's [source compiler](https://github.com/catalystui/ccsc/blob/main/Catalyst.CCSC/Catalyst.CCSC/Frontend/SourceCompiler.cs) |
| Plan calls and storage | Which methods can run, and how long must each value survive? | CCSC's call and lifetime analysis |
| Describe the program | How can those operations be expressed independently of the processor? | CCSC's [IR generator](https://github.com/catalystui/ccsc/blob/main/Catalyst.CCSC/Catalyst.CCSC/Backend/IrModule.cs) |
| Generate native code | Which instructions, memory layout and platform functions are appropriate? | CCSC's [object emitter](https://github.com/catalystui/ccsc/blob/main/Catalyst.CCSC/Catalyst.CCSC/Backend/ObjectEmitter.cs) and LLVM |
| Build an executable | Where do external functions come from? | The platform linker |

## Preserve the meaning of the source

Roslyn, the C# compiler used by .NET, reads all input files together. It determines that `step.Apply(x)` refers to `IOperation.Apply(int)`. CCSC uses that decision, including the argument conversions and evaluation order. It also checks whether the operation fits the [supported language](../language-reference/index.md).

Consider `items[Next()] += amount`. Rewriting it as a read and a separate assignment could call `Next()` twice. CCSC evaluates the index once and uses the same result for both operations. This matters even if the final machine code contains no indexer call.

## Choose the method to run

The interface tells us which operation was requested. In `Sum`, the only possible implementation is `Add.Apply`. CCSC can call it directly. LLVM can then put the arithmetic directly inside `Sum`. This is called **inlining**.

If input determines which object reaches the call, the compiler must preserve that choice. It can sometimes use a simple branch. Otherwise it looks up the method in a table of function addresses. This choice at the point of the call is called **dispatch**. Viewing an object through several interfaces still refers to the same object.

## Decide whether the object needs storage

In `Sum`, nobody keeps `step` or compares it with another object. Its only field holds `y`. Once the compiler can see the method body, it can use `y` directly. The object and its field can disappear while the addition remains.

Now suppose `Sum` passes `step` to a method that updates `Offset`. The caller must see that update. If two references name the same object, they are **aliases**. CCSC follows both references so it can preserve shared changes and keep the object alive until its last possible use.

## Keep returned objects alive

A method that returns a new object may finish long before the caller finishes using it. When CCSC knows how much space the result needs, the caller can reserve that space and the method can construct the object there. Returning an existing argument instead gives the caller another reference to the original.

A method can do either depending on its input. The compiler checks every possible result before it chooses storage. If it cannot keep the result valid, it reports a [diagnostic](../compiler-reference/index.md#diagnostics).

## Reuse memory in loops

A loop that creates a million points and keeps only the latest one may need space for just one point. Keeping the previous point as well can require a second location. The important quantity is how many values can still be read at the same time.

A linked list that keeps every earlier point grows with its input. For supported cases CCSC requests native memory as needed. It can release a group together or reclaim individual nodes after checking what the program can still reach. See [memory management](../language-reference/index.md#memory-management) for examples and limits.

## Compile generics for known types

Consider the [generic addition method](../language-reference/index.md#generics). `Add<int>` needs integer arithmetic. `Add<float>` needs floating-point arithmetic. CCSC builds versions for the concrete types it encounters, a process called **specialization**. Knowing the types lets the compiler use native instructions and gives LLVM the same optimization opportunities as handwritten arithmetic.

The original C# overload choice still matters. If a parameter `T` is constrained to `Parent` and the original call selected a constructor taking `Parent`, supplying `Child` must preserve that choice. A virtual call can still select an override. [Generic calls](../language-reference/index.md#generics) follow both rules.

## Share work safely

Suppose a worker reads `step.Offset`. The calling method can no longer treat its own last read as the end of the object's lifetime. CCSC checks that the caller waits for the worker with `Join()` on every path where it started. That gives the compiler a point after which the worker can no longer use the object.

A join says when work finishes. It cannot prevent two threads from changing the same field while both are running. For overlapping access, CCSC checks for exclusive use, a shared lock or supported atomic operations. See [joined workers](../language-reference/index.md#joined-workers).

## Generate code for the target

CCSC first writes and verifies LLVM intermediate representation (**IR**), a description of operations and data. Keeping that description independent of the machine lets the same input describe pointer arithmetic on both 32-bit and 64-bit targets. The target determines how many bytes each pointer occupies.

LLVM then optimizes for the selected target. It may simplify `Sum` to an addition and a return, or process several independent calculations with one vector instruction. The result depends on the target, [optimization level](../compiler-reference/index.md#optimization) and surrounding code. The instruction count can vary between builds.

## Link only the support the program uses

The compiler itself uses .NET. A compiled addition needs no .NET runtime, allocator or thread library. A program that starts a worker needs the operating system's thread functions. CCSC selects those functions when it knows the target. The linker connects the generated code to any required libraries.

The default output is a native object file. [Getting Started](../getting-started/index.md) shows how to turn one into an executable and when CCSC can do the linking directly.
