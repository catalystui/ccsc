# Assumptions

CCSC is an experimental compiler for a subset of C#. These assumptions explain what a program can rely on. [Architecture](../architecture/index.md) follows one method from C# to native code.

## Design Philosophy

A programmer can describe a calculation using objects, interfaces and generic methods. If the compiler can determine the result without creating those objects or looking up those methods at runtime, it can omit that work. The program must still produce the same observable results, including side effects.

The distinction between what a type means and how a machine represents it draws on Catalyst's [Foundational Definitions Specification](https://catalystui.org/specifications/languages/fdefspec/) and [Foundational Relations Specification](https://catalystui.org/specifications/languages/frelspec/).

## Compilation Model

CCSC considers the source files supplied together. It can use the implementations it sees to decide which methods might run. Native libraries interact through explicit function signatures. They cannot introduce new subclasses into a compiled program.

The [Language Reference](../language-reference/index.md) describes the current subset. A valid C# program can still receive a diagnostic when CCSC lacks an implementation or cannot establish that an operation is safe.

## Execution and Memory

Ordinary objects use compiler-managed storage. A reference stays valid while the program can still use it. Scope alone is a poor guide to lifetime because another variable, a returned value or a worker might still refer to the same object.

Raw pointers carry no size or lifetime information. Code that uses them must supply valid addresses and stay within the available storage. Applications also remain responsible for resources obtained from native libraries.

### Additional backing storage

Some calculations need more space as their input grows. Reversing a stream that can be read only once requires remembering every item until the last arrives. CCSC can use [native heap storage](../language-reference/index.md#dynamic-object-storage) for supported cases. Neither stack nor heap capacity is unlimited.

### Independent reclamation

Removing an item from a list does not prove that it can be freed. A second list might still point to it. CCSC can reclaim individual items when it can track all remaining references within one thread. Otherwise it may keep a group alive together or reject the operation.

<a id="implications-for-phase-7-and-later-language-work"></a>

### Class lifetime boundaries

Copying a struct copies its fields. If a field refers to an object, both copies can still use that object. A reference to a particular field also needs the containing object to stay alive. See [structure copies](../examples/index.md#structure-copies).

<a id="readiness-for-phase-9"></a>

### Polymorphic lifetime boundaries

An object keeps its identity when viewed through a base class or interface. A call might return the original object or create a new one. The compiler must account for either outcome when deciding how long the original must survive.

### Execution, publication and retirement

Starting a worker makes earlier initialization visible to it. Joining makes its completed changes visible to the caller. While both run, shared writes need protection. A lock protects data only when all participants use the same lock.

### Future asynchronous execution

`async` and `await` are planned. Current workers must finish before their enclosing block exits. A future operation that pauses and resumes would also need to preserve any values used after it resumes.

## Portability and Interoperability

The compiler uses .NET to build programs. The resulting programs call native functions directly. Pointer sizes, data layout and calling conventions depend on the target. A valid LLVM module alone cannot demonstrate that a native library is present or compatible. Check [platform support](../getting-started/index.md#platform-support) before linking.
