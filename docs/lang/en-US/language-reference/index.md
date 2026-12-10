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
| Structures and fields | Planned |
| Instance methods | Planned |
| Constructors and properties | Planned |
| Operator overloading | Planned |
| Classes and explicit object lifetimes | Planned |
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

Memory ownership, pointer validity, buffer extents, and resource lifetimes remain the responsibility of the application and its associated libraries.

Heap allocation may be provided through native library imports. CCSC does not currently provide an intrinsic heap allocator or managed standard library.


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

Fields, structures, instance members, generic methods and types, optional parameters, managed objects, pinning, spans, checked arithmetic, and managed exceptions are not currently supported. See [Assumptions](../assumptions/index.md) for the intended execution model.

Unsupported constructs produce diagnostics rather than silently falling back to managed execution.
