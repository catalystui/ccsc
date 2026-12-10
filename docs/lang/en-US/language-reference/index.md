# Language Reference

CCSC uses existing C# syntax wherever possible. Unsafe contexts are implicit, allowing native pointers and memory operations without requiring the `unsafe` modifier.

| Feature | Status |
| --- | --- |
| Primitive numeric and Boolean types | Implemented |
| Variables, expressions, and statements | Implemented |
| Arithmetic, Boolean, and bitwise operations | Implemented |
| Conditional branching and loops | Implemented |
| Static methods and classes | Implemented |
| Namespaces and access modifiers | Implemented |
| Method overloading and recursion | Implemented |
| Multiple source files | Implemented |
| Native imports and exports | Implemented |
| Typed pointers and pointer arithmetic | Implemented |
| `ref`, `out`, and `in` parameters | Implemented |
| Reference locals and returns | Implemented |
| `sizeof` and `stackalloc` | Implemented |
| Field-only classes with primitive instance fields | Implemented |
| Structures | Planned |
| Instance methods | Planned |
| Constructors and properties | Planned |
| Operator overloading | Planned |
| Compiler-directed object storage and borrowing | Implemented for the subset below |
| Single inheritance and virtual dispatch | Planned |
| Abstract classes and interfaces | Planned |
| Compile-time generics | Planned |

Implemented features may retain limitations within the currently supported subset. Unsupported constructs produce compiler diagnostics rather than falling back to managed execution.

## Memory Management

CCSC provides direct access to native memory through pointers, references, and explicit stack allocation.

```csharp
public static class Mathematics {

    public static int Sum(int* values, int count) {
        int result = 0;

        for (int i = 0; i < count; i++) {
            result += values[i];
        }

        return result;
    }

}
```

For raw pointers, the application and its libraries remain responsible for ownership, validity, buffer extents, and resource lifetimes.

Heap allocation may be provided through native library imports. CCSC does not currently provide an intrinsic heap allocator or managed standard library.


### Compiler-directed object storage

Source classes can have primitive instance fields, an implicit parameterless constructor, and ordinary field initializers in a construction expression. Each construction starts with zero-valued fields. Initializer expressions run once in source order, even when the object itself disappears.

```csharp
internal sealed class Counter {
    public int Value;
}

public static class Counting {
    private static Counter Make(int start) => new Counter { Value = start };
    private static int Increment(Counter counter) => ++counter.Value;

    public static int Next(int start) {
        Counter counter = Make(start);
        Counter alias = counter;
        Increment(alias);
        return counter.Value;
    }
}
```

Here the caller owns the result of `Make`. Both locals refer to the same counter. Mutating either reference changes what the other observes. Each invocation has independent storage, including recursive invocations. Source classes have no public native layout or object header.

Before LLVM lowering, CCSC examines Roslyn's bound operations and symbols across the compilation. It identifies internal calls that can return a borrow, follows local aliases to fresh results, checks for reassignment and loop-carried references, and finds locals whose only uses select fields. These facts establish which execution context owns each object. The emitter then chooses a representation.

| What the compiler can establish | Representation and lifetime |
| --- | --- |
| A discarded construction or unused local has no observable identity | No object storage. Initializer side effects still execute. |
| A local initialized with `new` is used only through its fields | Independent slots for referenced fields. LLVM can promote these to SSA values and choose registers. Physical register allocation is target-dependent. |
| One materialized construction or factory call site fits the current invocation | A typed frame slot. All exits from the invocation release its storage implicitly. |
| Several materialized sites belong to the same invocation | A fixed-size frame region with a distinct, typed member for each site. LLVM lays out the members and their padding. There is no arena allocator or cursor. |
| A factory returns a fresh object | The caller passes a hidden result address. A factory may forward that destination or construct into it and return a stable local alias. |
| A call only needs access to an existing object | By-value internal parameters borrow the object. A result may select an unrebound input parameter or an immutable static object. No retain, release, or atomic operation is emitted. |
| A `static readonly` field is initialized directly with `new()` of its own class, with only readonly instance fields and no initializers | Each such static field has a distinct immutable object with program lifetime. Reading it requires no runtime initialization. |

Materialized objects with observable identity have distinct addresses while live, even when their classes are empty. Entry-block storage bounds repeated construction by the number and sizes of proven sites per invocation. Initialization still runs at each evaluation. If an enclosing loop could retain a previous reference in an outer binding, compilation fails. The check is conservative and may reject unrelated assignments in that loop. Large fixed frames and recursion still consume the target's stack.

**Current boundaries.** Object types are internal to the generated call graph. Native signatures, raw pointers to object references, by-reference object bindings, and interior field references are unsupported. So are nullable object values, reference-valued instance fields, user-defined constructors, field declaration initializers, and mixed fresh/borrowed returns. A static object may be shared because it is immutable. Mutable concurrent ownership has no implementation.

A factory with an unknown result origin, or a construction whose references may survive the available storage, receives a diagnostic. Heap allocation with static release, dynamic arenas, reference counting and its optimization, cycles, weak references, finalization, and exception unwinding remain unimplemented. Future heap and reclamation policies belong at the bound-operation ownership and escape analysis, before references become LLVM pointers. The current subset emits no dynamic lifetime operations at any optimization level.

## Primitive Types

| Type | Representation |
| --- | --- |
| `bool` | Boolean value |
| `byte`, `sbyte` | Unsigned/signed 8-bit integer |
| `short`, `ushort` | Signed/unsigned 16-bit integer |
| `int`, `uint` | Signed/unsigned 32-bit integer |
| `long`, `ulong` | Signed/unsigned 64-bit integer |
| `char` | 16-bit UTF-16 code unit |
| `float`, `double` | 32-bit and 64-bit floating point |
| `void` | No return value; also used in `void*` |

Native-sized integers (`nint`, `nuint`) are not currently supported. Boolean values are not interchangeable with platform-specific Boolean ABI types.

## Expressions and Control Flow

Primitive literals, explicitly typed or `var` locals, nested blocks, expression-bodied methods, return statements, arithmetic, comparisons, bitwise operations, conditional expressions, and short-circuit operators are supported within the implemented subset. Compound assignments and increment/decrement evaluate the target once; prefix and postfix updates return the updated and original value respectively.

Unchecked integer addition, subtraction, and multiplication wrap. Integer division/remainder by zero and signed minimum divided/reduced modulo minus one trap. Floating-point comparisons preserve C# NaN rules. Shift counts are masked to five or six bits according to the promoted left operand. Supported conversions include integer widening/narrowing, integer-to-floating-point, and floating-point width conversions; floating-to-integer and checked conversions are not yet supported.

Use `if`, `else`, `while`, `for`, `break`, and `continue`. A `for` loop executes its iterator expressions on `continue`.

## Procedures and Functions

Non-generic static methods support forward references, direct and mutual recursion, overloads, and calls across source files. Roslyn resolves names, conversions, and accessibility. Arguments are evaluated once from left to right in written order, including named arguments.

## Pointers and References

Typed pointers, `void*`, multiple indirection, address-of, dereferencing, indexing, arithmetic, subtraction, comparisons, null, and supported pointer casts are available. Pointer arithmetic uses element units. Indirect loads and stores permit byte alignment.

```csharp
public static class Storage {
    public static ref int Cell(int* values, int index) {
        return ref values[index];
    }
}
```

Reference locals bind to storage: ordinary assignment writes through the reference, and `= ref` changes the binding. `ref`, `out`, and `in` parameters and ref/readonly-ref returns are supported. Roslyn checks definite assignment, readonly references, pointer conversions, and applicable reference escapes.

`sizeof(T)` supports primitive and pointer sizes. `stackalloc` supports dynamic counts and ordered initializers. Ordinary local slots are allocated once per call; each explicit stack allocation persists until that call returns, including allocations inside loops.

## Current Limitations

Structures, instance methods, generic methods and types, optional parameters, general managed objects, pinning, spans, checked arithmetic, and managed exceptions are not currently supported. See [Assumptions](../assumptions/index.md) for the intended execution model.

Unsupported constructs produce diagnostics rather than silently falling back to managed execution.
