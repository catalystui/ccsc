# Language Reference

CCSC accepts a subset of C# and compiles it to native code. Use the examples below to check how a feature behaves. For the reasoning behind these rules, see [Architecture](../architecture/index.md).

| Working with | Start here |
| --- | --- |
| Numbers and methods | [Primitive types](#primitive-types), [expressions](#expressions-and-control-flow), [functions](#procedures-and-functions) |
| Objects and values | [Classes](#classes), [structures](#structures), [members](#members) |
| Reusable code | [Inheritance](#inheritance), [interfaces](#interfaces), [generics](#generics) |
| Storage and concurrency | [Memory management](#memory-management), [pointers](#pointers-and-references), [workers](#joined-workers) |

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
| `void` | No return value. Also used in `void*` |

Native-sized integers (`nint`, `nuint`) are not currently supported. Check the native library’s definition of a Boolean before passing a `bool` across a native boundary.

## Expressions and Control Flow

Use literals, explicitly typed or `var` locals, nested blocks, `if`/`else`, `while`, `for`, `break`, `continue` and `return`. In a `for` loop, `continue` runs the iterator expressions before testing the condition again. Conditional expressions and short-circuit operators evaluate only the required operands.

| Operation | Behavior |
| --- | --- |
| Unchecked integer `+`, `-`, `*` | Results wrap at the result type's width. |
| Integer `/` and `%` | A zero divisor or the signed minimum paired with `-1` stops execution. |
| Shifts | The promoted left operand determines whether the low five or six bits of the count are used. |
| Floating-point comparison | C# rules apply, including comparisons with NaN. |
| Numeric conversions | Integer widening and narrowing, integer to floating point and changes in floating-point width are supported. Floating point to integer and general checked conversions are unsupported. |

## Procedures and Functions

Static methods support forward references, direct and mutual recursion, overloads, and calls across source files. Roslyn resolves names, conversions, and accessibility. Arguments are evaluated once from left to right in written order, including named arguments.

Methods can use block or expression bodies. To call a native library or expose a function to C, see [native interoperability](../compiler-reference/index.md#native-interoperability).

## Classes

Classes can contain primitive values, structs and references to other source objects. Fields start at zero or null. Assigning a class variable copies the reference. In this example, changing `alias.Value` changes what `counter.Value` reads.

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

`Next(4)` returns `5`. Both names refer to the object returned by `Make`. Assigning a different object to `alias` would leave `counter` pointing to the first one.

### Null checks

You can copy, compare, replace or clear a nullable reference. CCSC must be able to tell that a reference is non-null when you use it. If a property or field could change between reads, save the value in a local and check that same local.

```csharp
private static int Read(Counter value) {
    if (value is null) {
        return 0;
    }
    return value.Value;
}
```

## Structures

Assigning or passing a struct by value copies all its fields. Changing a coordinate in one copy leaves the other unchanged. A field of class type inside a struct still points to the same object in both copies. See [structure copies](../examples/index.md#structure-copies).

`default(S)` zeroes the fields and skips the constructor. `new S()` calls an explicit parameterless constructor if one exists. A mutating call on a writable variable changes that variable. On a readonly receiver, C# can make a temporary copy instead.

### Structure limits

Ordinary structs can contain primitive values, finite nested structs and source object references. The subset excludes partial, ref and record structs, primary constructors, explicit layout, fixed buffers, pointer and ref fields, nullable value types and boxing. Structs cannot appear in native signatures or be used with `sizeof` or `stackalloc`.

## Members

### Construction

Instance fields and automatic property initializers run in declaration order. A class constructor then calls its base constructor before its own body runs. When a constructor delegates with `this(...)`, the target constructor completes first and the initializers run only once. Object initializer assignments follow construction in source order.

### Properties and indexers

Properties and indexers can use `get`, `set` and `init` with block or expression bodies. Automatic instance properties and properties using `field` have private storage. Static computed properties are supported. Automatic static properties and runtime type initialization are unavailable.

For `a[i++] += b`, the index advances once. The compiler reads the old value, evaluates `b`, applies the operator and conversions, then writes to the same location. A getter returning `ref` gives direct access to that location. The [containing object must survive](../examples/index.md#forwarding-a-borrowed-field) every use.

### Operators and conversions

User-defined unary and binary operators, increments, compound updates and conversions follow C# overload selection. Prefix updates return the new value and postfix updates return the old one. For overloaded `&&` and `||`, the left operand's `false` or `true` operator determines whether to evaluate the right side. See [vector arithmetic](../examples/index.md#vector-arithmetic).

## Inheritance

A class can inherit from one source class. A base reference still points to the derived object. In `Run`, the variable has type `Operation`, but the object is an `Add`, so the call returns `x + y`.

```csharp
abstract class Operation {
    public int Offset;
    public abstract int Apply(int value);
}

sealed class Add : Operation {
    public override int Apply(int value) => Offset + value;
}

public static class Example {
    public static int Run(int x, int y) {
        Add step = new Add { Offset = x };
        Operation operation = step;
        return operation.Apply(y);
    }
}
```

### Overrides and hiding

Virtual methods, properties and indexers use the most-derived applicable override. A `sealed override` ends that chain. A `new virtual` member starts a separate chain. A field declared with `new` has separate storage from the field it hides.

An explicit `base` call chooses the base implementation directly. Calls through `this` inside it may still reach an override. During base construction, that override can see derived field initializers before the derived constructor body has run.

## Interfaces

A class can implement multiple interfaces. An interface can inherit from others, including two that share a base. The following method returns its input because the reader and writer refer to the same cell.

```csharp
interface IReader { int Read(); }
interface IWriter { void Write(int value); }

sealed class Cell : IReader, IWriter {
    private int value;
    int IReader.Read() => value;
    public void Write(int next) { value = next; }
}

public static class Example {
    public static int Echo(int input) {
        Cell cell = new Cell();
        IWriter writer = cell;
        IReader reader = cell;
        writer.Write(input);
        return reader.Read();
    }
}
```

An explicit implementation such as `IReader.Read` is available through that interface. A derived override can change the implementation. Hiding a method leaves the inherited choice intact unless the class implements the interface again.

Structs can implement interfaces and use their members directly. Converting a struct to an interface would require boxing, which CCSC rejects. Default interface bodies, events and native interface signatures are unsupported.

## Generics

Classes, structs, interfaces and methods can take type arguments. Supply them explicitly or let C# infer them. Constraints describe the operations a method can use. Here `INumber<T>` lets the same method add integers and floating-point values.

```csharp
using System.Numerics;

public static class Arithmetic {
    private static T Add<T>(T left, T right) where T : INumber<T> => left + right;

    public static int AddInts(int x, int y) => Add(x, y);
    public static float AddFloats(float x, float y) => Add<float>(x, y);
}
```

### Choosing an implementation

CCSC needs concrete types at compile time. Multiple type parameters, nested constructions, generic inheritance and recursive calls are supported within that limit. A type nested in a class can use its enclosing type's parameters. Generic virtual and interface calls require known method arguments and a known set of possible implementations.

An overload selected for a parameter constrained to `Parent` stays selected when the caller supplies a `Child`. CCSC can reject ambiguous or changed bindings and recursion that continually creates larger types. Use a non-generic method for a native entry point.

### Generic mathematics

Supported operations include primitive arithmetic, comparisons, selected identities such as `T.Zero`, minimum and maximum, and square roots for `float` and `double`. Floating-point min and max propagate NaNs and distinguish signed zeros. Supported small-integer unary operations retain the generic result width.

Source interfaces can declare supported static abstract methods and operators. Only part of `System.Numerics` is available. Numeric creation supports proven-safe conversions and explicit truncating integer conversions. Checked narrowing that could require an exception is rejected.

## Memory Management

Use ordinary `new` and assignment. CCSC manages storage for supported objects automatically. Your program is still responsible for memory, files and handles acquired through native calls. Reclaiming storage does not call `Dispose`.

### Compiler-directed object storage

An object stays usable through every reference to it, including references held in structs, returned from methods or passed to joined workers. Reassigning one variable cannot invalidate another reference. Built-in object equality compares identity, even when two objects hold identical fields.

A method can return an existing argument or a fresh object. Changing an existing result also changes the original. Returning a reference to a field of a local object is different because the field needs the original storage. CCSC rejects a reference that would outlive it.

### Limits of bounded storage

Suppose `Read()` returns a negative number at the end of a stream. This fragment keeps every earlier value so it can write them in reverse order.

```csharp
Node? head = null;
int value = Read();
while (value >= 0) {
    head = new Node { Value = value, Next = head };
    value = Read();
}
while (head != null) {
    Write(head.Value);
    head = head.Next;
}
```

If the stream has no known length and cannot be read again, a fixed buffer may run out of room. The list needs space for every value still waiting to be written. A loop that keeps only the latest value can often reuse the same space.

### Dynamic object storage

CCSC can request native memory for a growing local list or a supported list returned by a method. When the size is known at runtime, one allocation can suffice. Otherwise the list can grow in blocks without moving existing items.

CCSC still checks that every use is valid. If it cannot establish this, compilation can fail with `CCSC1002` or `CCSC1003`. If a native allocation fails at runtime, execution stops. Construction never silently returns null. See [dynamic storage linkage](../compiler-reference/index.md#dynamic-storage-linkage).

### Independent node lifetimes

If a list keeps growing at one end while dropping old items at the other, CCSC can sometimes reuse individual items. It must know which references still reach them. This analysis supports selected chains, branches and cycles confined to one thread. It does not guarantee immediate release after each assignment.

## Pointers and References

CCSC treats source as implicitly unsafe. A pointer carries no length, so the caller must ensure that `values` below points to at least `count` readable integers for the duration of the call.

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

Typed pointers, `void*`, multiple levels of indirection, address-of, dereferencing, indexing, arithmetic, subtraction, comparisons, null and supported casts are available. Pointer arithmetic counts elements. Indirect loads and stores permit byte alignment. You cannot take a raw pointer to a struct containing object references.

### References and stack allocation

Assignment through a `ref` local writes to the current location. `= ref` changes which location it names. Methods can use `ref`, `out` and `in` parameters and return writable or readonly references subject to C# lifetime checks.

`sizeof` supports primitives and pointers. `stackalloc` accepts dynamic counts and ordered initializers. Every explicit stack allocation lasts until the method returns, even inside a loop. Repeated allocations can exhaust the stack.

## Joined workers

Create a local `System.Threading.Thread` with a parameterless `void` method. Each path that calls `Start()` must call `Join()` or `Join(-1)` exactly once before leaving the block. The worker sees initialization done before start. The caller can read completed results after joining. See [worked examples](../examples/index.md#joined-workers).

### Starting and joining

Use a static method, a method on a stable local object, a fixed `ThreadStart` or a parameterless lambda that only forwards to a static procedure. Creating a method group captures the original object. Assigning another object to the variable later cannot redirect the worker. Calling a supported local `Action`, `ThreadStart` or scalar-result `Func<T>` directly runs on the caller.

Branches may start or join independently. Loops can repeat a complete start/join pair, and workers can start other workers. Returns, breaks and continues must leave no required join behind. A private or internal static helper taking one thread can forward the join if that is its only operation.

### Sharing data

One worker may update its own fields while the caller waits. Several threads may read unchanged data. If one writes while another can access the same location, use the same lock or supported atomic operations. A property setter alone provides no synchronization. CCSC rejects potential conflicts, including mixing ordinary and atomic operations during overlap.

| Operation | Supported behavior |
| --- | --- |
| `Interlocked` | Integer overloads of `Increment`, `Decrement`, `Add`, `And`, `Or`, `Exchange`, `CompareExchange` and `Read` use sequential consistency. Arithmetic returns the updated value with wrapping. Bitwise operations, exchange and compare-exchange return the previous value. |
| `Interlocked.MemoryBarrier()`, `Thread.MemoryBarrier()` | Keep memory operations on opposite sides of the barrier in order. |
| `Volatile.Read` and `Volatile.Write` | A read uses acquire ordering and a write uses release ordering. A read followed by a write can still be interrupted, so use `Interlocked.Increment` for a shared counter. |
| `lock` | Only one thread at a time can enter code protected by the same object. Nested locks on that object share the outer lock. |
| `Monitor.Enter`, `Monitor.Exit` | Pair the single-argument calls on the same stable receiver in one block. |
| `Monitor.TryEnter` | If the single-argument call succeeds, end that branch with `Monitor.Exit`. |
| `Monitor.Wait` | Release the lock, wait for a notification and reacquire the lock before returning `true`. |
| `Monitor.Pulse`, `Monitor.PulseAll` | Under that lock, select one or all current waiters. Notifications without a waiter are lost. |

### Locks and waits

Several stable local names for one object share one lock. The worker can use `this` and the caller can use the original variable. Keep an explicit enter and exit balanced in the same block. Check the condition in a loop after `Wait` because another thread may have changed the data before you regained the lock.

CCSC can reject code that mixes locks on different objects, calls methods whose effects it cannot determine, or uses aliases it cannot trace. Timed monitor operations are unsupported.

### Atomic fields

Use naturally aligned integer locals, by-value parameters or zero-initialized mutable static fields declared without an initializer. These static fields require atomic access. Instance fields support integers up to 32 bits. The available overloads depend on the type. Arbitrary pointers and reference arguments cannot establish the required alignment and lifetime.

### Worker limits

CCSC supports comparing fresh worker locals with each other or `Thread.CurrentThread`. A worker is inactive before start and after join. Checking liveness between those points, finite timeouts, detached workers, arbitrary captures and parameterized entry methods are unsupported. Unverified synchronization usually produces `CCSC1004`. See [native workers](../compiler-reference/index.md#native-workers) for platform and failure details.

## Current Limitations

The subset excludes runtime type discovery, checked downcasts, optional parameters, pinning, arrays, spans, general strings, checked arithmetic, managed exceptions and `async`/`await`. Types nested inside structs and runtime selection of generic arguments are unsupported. See [diagnostics](../compiler-reference/index.md#diagnostics) for how to interpret a rejected program.
