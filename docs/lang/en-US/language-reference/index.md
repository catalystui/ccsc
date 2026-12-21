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
| Source classes with primitive, struct or source-class reference fields | Implemented |
| Ordinary structures | [Implemented subset](#structures) |
| Nonvirtual instance methods and instance constructors | Implemented for the subset below |
| Properties and indexers | [Implemented subset](#members) |
| Operators and conversions | [Implemented subset](#members) |
| Compiler-directed object storage and borrowing | Implemented for the subset below |
| Single inheritance, abstract classes and virtual dispatch | [Implemented subset](#inheritance) |
| Interfaces | [Implemented subset](#interfaces) |
| Compile-time generics | [Implemented subset](#generics) |

Implemented features may retain limitations within the currently supported subset. Unsupported constructs produce compiler diagnostics rather than falling back to managed execution.

## Inheritance

A source class can inherit from one other source class. Roslyn resolves access, overloads, inherited members and hiding. A derived-to-base conversion preserves identity. The base view observes the same fields and mutations as the derived view. A field declared with `new` has separate storage from the field it hides.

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

A virtual method, property or indexer selects the most-derived applicable override. A `sealed override` ends its override chain. A `new virtual` member starts another chain, selected through its own declaring type. An explicit `base` call uses the selected base implementation directly. Calls through `this` in that implementation can still dispatch to overrides.

A nondelegating class constructor runs its instance initializers in declaration order, then calls the selected base constructor before executing its own body. The base call can be implicit or written as `base(...)`. Delegation with `this(...)` runs each initializer once. An override called during base construction can observe derived initializers before the derived constructor body has run. Object initializer assignments follow construction.

A virtual factory may return an argument on one path and construct a new object on another. The result keeps the selected identity. A write through a borrowed result changes the original object. A write through a fresh result leaves it alone. Compatible virtual factories may also transfer a dynamically sized chain to the caller. CCSC diagnoses incompatible destination layouts, ownership policies and lifetimes.

Virtual automatic properties can hold source-class references. A setter keeps the assigned object reachable through the receiver. Read a possibly null result into a local and check it before dereferencing. A derived constructor may pass a fresh object to a base constructor that stores it when the caller can reserve the child's complete storage. A base constructor that itself publishes another result graph can still require an unsupported layout.

Class and interface layouts are private. Runtime type discovery, checked downcasts and class references in exported or imported native signatures remain unsupported.

## Interfaces

Source interfaces can declare abstract instance methods, properties and indexers. A class can implement several contracts. Interfaces can inherit multiple contracts, including a shared base. Roslyn binds overloads and selects the implementation for each declaration. An explicit implementation belongs to that interface, even when another member has the same signature. A derived override participates in virtual dispatch. A hidden method leaves the inherited mapping in place unless the derived class reimplements the contract.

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

Implicit class-to-interface and derived-to-base interface conversions preserve identity. Supported locals, by-value internal parameters, results, fields and struct copies can carry these references. Equality compares object identity where C# permits the comparison. A nullable input needs a proof of non-nullness before use. The usual [storage rules](#memory-management) apply to every alias, including those surviving a factory call. Compatible implementations may borrow a result, construct a fresh one or transfer a region. Incompatible lifetime or storage requirements produce a diagnostic.

A joined worker captures its selected receiver when the method group is formed. Reassigning the local afterward leaves that capture intact. A stable interface alias shares the same monitor as its object. [Worker restrictions](#joined-workers) still apply.

Structs can declare implementations and use their concrete members with ordinary value semantics. A conversion that needs boxing is unsupported. The subset excludes default bodies, static interface members other than supported static abstract contracts, events, runtime type queries, checked downcasts and native interface signatures. Existing restrictions on reference-bearing virtual properties and escaping storage apply.

## Generics

CCSC specializes ordinary source classes, structs, interfaces and methods for concrete type arguments. Roslyn checks inference, overloads, accessibility and constraints before specialization. Explicit arguments, multiple parameters, nested constructions, generic inheritance and ordinary recursive calls are supported within the existing member and storage rules.

```csharp
using System.Numerics;

public static class Arithmetic {
    private static T Add<T>(T left, T right) where T : INumber<T> => left + right;

    public static int AddInts(int x, int y) => Add(x, y);
    public static float AddFloats(float x, float y) => Add<float>(x, y);
}
```

Use non-generic wrappers for native entry points. A closed method can use supported ref, out and in parameters, fields, constructors, properties, indexers, conversions, operators and constrained calls. Constraints do not add runtime storage or enable boxing. A closed reference still follows ordinary object lifetime and worker rules.

Numeric support includes primitive arithmetic and comparisons, selected static identities, user-defined static abstract methods and operators, and square roots of float and double. Numeric creation supports conversions proven safe by the compiler, including integer to floating point, floating-point width changes and explicit truncating integer conversions. Checked narrowing that might require an exception is rejected. Full managed numeric interfaces are unavailable.

A nested type in a class can refer to both its own type parameters and those of its containing class. Generic virtual and interface calls can dispatch over a closed set of source implementations when all required method arguments are known at compile time. An argument constrained to a base class retains the overload selected by Roslyn, even when the concrete argument has a more specific overload. For example, given constructors accepting Parent and Child, passing a parameter constrained to Parent selects the Parent constructor when specializing with Child.

Primitive generic minimum and maximum preserve signed and unsigned ordering. Floating-point minimum and maximum propagate NaNs and distinguish negative and positive zero. Supported small-integer unary operations retain the generic result width.

Open or expanding specializations, runtime selection of method type arguments, types nested inside structs, generic native signatures and conversions requiring boxing are unsupported. A specialization can be rejected when closing the type would change the selected member or make its declarations ambiguous.

## Members

Instance field and auto-property initializers run in declaration order in the nondelegating constructor. A constructor can delegate with `this(...)`. The delegated body finishes first. Object initializers then perform their assignments in source order. Target-typed `new` uses the constructor selected by Roslyn. A struct's `default` skips construction.

Properties and indexers support explicit bodies, expression bodies and accessible `get`, `set` and `init` accessors. An automatic instance property or a property using `field` has a private backing field. Static computed properties need no new storage. Automatic static properties and runtime type initialization are unsupported.

For `a[i] += b`, CCSC evaluates the receiver and indices once, reads the old value, evaluates the right side, applies the bound operation and conversions, then stores the result. Named indices evaluate in source order. A ref getter supplies an address. A ref property or indexer can forward an interior of a borrowed receiver through helpers. The owner must survive every use. Returning an interior of a local object, including one passed as an index argument, is rejected. Reassigning a parameter can invalidate the borrowing proof. Readonly structs and readonly receivers retain value semantics, including defensive copies for mutating calls.

User-defined unary and binary operators, increments, compound updates and implicit and explicit conversions use the selected source methods. Conditional `&&` and `||` test the left operand with `false` or `true` before evaluating the right operand and invoking `&` or `|`. Checked arithmetic and lifted nullable operations remain unsupported. See the [vector example](../examples/index.md#vector-arithmetic).

A property can hide a call, a borrowed reference or a fresh allocation. Copying a struct preserves the identities of its embedded objects. Guard a local copy when the compiler cannot prove a reference is non-null. A setter provides no synchronization. Worker analysis follows member bodies and checks backing field conflicts. Workers on distinct stable roots can independently update automatic scalar properties on their own receivers. A getter that touches a shared referent still needs a conflict check. An operator and its result conversion can each create a fresh object. CCSC keeps their storage separate. Unproven publication, escaping aliases and compound stages that transfer dynamic regions can produce `CCSC1002`. Concurrent conflicts can produce `CCSC1004`. Roslyn enforces accessibility, overload resolution and init-only writes.

## Structures

An ordinary `struct` is a value. It can contain primitive fields, finite nested structures and references to source classes. A class can also contain structures. Static methods and nonvirtual instance methods use ordinary C# syntax. Existing static field restrictions still apply.

- `default(S)` and default-initialized fields contain recursive zero and null values. They skip field initializers and constructors.
- `new S()` uses the explicit parameterless constructor when present. The implicit default constructor produces the default value. Explicit constructors run declaration initializers in source order before the constructor body. Object initializer assignments follow construction. Roslyn checks definite assignment.
- Assignment, by-value arguments and returns copy the complete value. Copying a reference field preserves the identity of its target. Replacing one copy leaves the other copies unchanged. See the [copy example](../examples/index.md#structure-copies).
- A mutable receiver designates its original slot, including a nested field or a writable reference return. A temporary has its own storage. Calling a mutating member through a readonly receiver uses a defensive copy.
- Internal methods support `ref`, `out`, `in`, and reference returns subject to escape checks. A reference into a field borrows its containing storage. A raw pointer may address an unmanaged local structure or a primitive field while that storage remains valid. Raw pointers to structures containing references and unproven escaping interior addresses are rejected.

Embedded references use the existing [storage planner](../assumptions/index.md#implications-for-phase-7-and-later-language-work). A bounded factory can supply fresh referents through caller storage. Copying the returned value does not allocate another graph. If a nullable field cannot be proved non-null, copy it to a local and guard that local before dereferencing it. The planner can reject a safe program when a reference is written through a borrowed receiver, a repeated factory needs unbounded caller storage or a shared worker can observe a structure inside a class.

The subset excludes partial, ref and record structures, primary constructors, explicit layout, fixed buffers, pointer and ref fields, arrays of structures, nullable value types, boxing, runtime type tests and pattern matching. Structure `sizeof`, `stackalloc` and native signatures remain unsupported. See [layout and linkage](../compiler-reference/index.md#structure-layout).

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

Native imports remain available for explicitly managed raw storage. Supported source objects can also use [dynamic object storage](#dynamic-object-storage) automatically. Raw pointers do not acquire these lifetime guarantees.


### Compiler-directed object storage

Write ordinary C# construction and assignment. CCSC infers when supported object storage can be eliminated, reused or released. A variable can remain in scope after its last use. Conversely, a copied reference can keep an object live after its first variable has been reassigned. Ordinary object storage needs no manual release.

This rule covers storage created by the compiler. Applications remain responsible for native resources, including handles and memory acquired through explicit imports. Last use never calls a method named `Dispose`. Raw pointers still require valid storage and caller-established lifetimes.

Source classes can have primitive, struct and nullable source-class fields, instance constructors and instance methods. Fields start at zero or null. Supported declaration initializers run before the constructor body, and object initializer assignments follow construction in source order. A nullable reference can be copied, compared, reassigned, or cleared. A dereference requires proof that the receiver is non-null. When a field could change, copy it into a local and guard the local.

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

Built-in reference equality compares identities. Two fresh objects remain distinct even if empty or initialized with equal values. A user-defined equality operator still calls the selected method. Use `is null` or `is not null` to test a class reference independently of overloaded equality.

```csharp
private static int Read(Counter value) {
    if (value is null) {
        return 0;
    }
    return value.Value;
}
```

A call such as `Read(null)` can use this guard. CCSC follows possible null inputs through internal calls, including forwarding and recursive calls. A nullable annotation permits null and a non-null annotation alone cannot establish safety. Control-flow analysis follows local guards, assignments and conditional results. Reassigning a guarded local can invalidate the proof. If a dereference remains uncertain, compilation fails with `CCSC1002`.

A struct copy keeps each embedded class reference. For example, after `a.Item = new Counter(); Holder b = a;`, a write to `b.Item.Value` is visible through `a.Item.Value`. Replacing the field in the copy changes only that copy. The compiler recognizes a direct field initialization before a copy in the same block and selected nested field initializers on private objects. Conditional writes, escaping holders or calls that may replace fields can require a guarded local.

Before LLVM lowering, CCSC examines Roslyn's bound operations and symbols across the compilation. It identifies internal calls that can return a borrow, follows local aliases to fresh results, checks for reassignment and loop-carried references, and finds locals whose only uses select fields. For reassigned references, the compiler follows each read back to the last assignment on every incoming path, including loop backedges. An overwritten value can stay local when only its replacement escapes. Missing control-flow mappings retain the broader set of possible origins. These facts establish which execution context owns each object. The emitter then chooses a representation.

| What the compiler can establish | Representation and lifetime |
| --- | --- |
| A discarded construction or unused local has no observable identity and its constructor can be split into scalar operations | No aggregate object storage. Arguments, constructor effects and initializer expressions still execute in order. |
| A local and its proven aliases are used only to access fields, and construction can be split | Independent slots for referenced fields. LLVM can promote these to SSA values and choose registers. Physical register allocation is target-dependent. |
| One materialized construction or factory call site fits the current invocation | A typed frame slot. All exits from the invocation release its storage implicitly. |
| Several materialized sites belong to the same invocation | A fixed-size frame region. Compatible sites can share a typed slot after the last proven use in an earlier statement or on mutually exclusive paths. The compiler extends each child’s lifetime through its holders, including cycles. Separate classes with identical instance field type sequences can share a slot across disjoint lifetimes. The compiler groups wider slots first to reduce padding without reordering source fields or initializers. LLVM determines the actual target layout and padding. Loop-carried references can require additional slots as described below. |
| A factory returns a fresh object or bounded graph | The caller supplies a hidden destination. Reachable fresh objects share its lifetime. Where several roots can be live, the callee returns the selected pointer. |
| A call only needs access to an existing object | By-value internal parameters borrow the object. A result may select an unrebound input parameter or an immutable static object. No retain, release, or atomic operation is emitted. |
| A `static readonly` field directly constructs an immutable graph from constants and nested constructions. Constructors can assign constants, parameters or `this` to readonly fields. | Each construction has distinct program-lifetime storage. A later field in the same class declaration may alias an earlier immutable static object or use it as a constructor argument. Both uses preserve the original identity. A self-reference points back to its own object. No runtime initialization is needed. |

Materialized objects have distinct addresses while simultaneously live, including empty objects. Roslyn control flow and interprocedural reference summaries distinguish fresh results, borrowed inputs, and references reached through fields. An internal method can conditionally return a fresh object in its caller's destination or return an existing reference. Each recursive invocation owns its frame.

Both `Counter c = new();` and `Counter c = new Counter();` qualify for the same storage analysis. Scalar construction supports implicit constructors and a subset of user constructors with primitive parameters. A user constructor must use its receiver only for primitive field access. Local declarations, explicit returns, loops and pointer operations prevent this optimization. Other supported constructors use materialized storage. Instance methods can use the same primitive field slots across multiple statements when the receiver stays private, there are no local declarations or loops, and any return is a final primitive result. A static helper with one object parameter can read those slots in a single primitive return expression without calls or writes. Other arguments still execute in source order before the helper reads its fields.

The compiler can omit unobserved reference stores between stable locals, even when the stores form a cycle. It follows links from potentially observed objects first. This optimization requires a side-effect-free local or null on the right and keeps primitive field operations, argument evaluation and constructor effects.

When a conditional local selects between two stable locals and only accesses primitive fields directly or through eligible instance methods, the compiler can select the field addresses once. Writes through the selected reference then affect the original object. Reassigning the selected local or requiring a materialized identity prevents this optimization. Comparisons of local references with proven fresh origins or null can be constant when the operands have no effects. A single site in a loop may produce different identities, so sharing that site alone does not prove equality.

For example, a factory can return `new Node { Next = new Node() }`. The two nodes have separate addresses in one caller-owned destination. Alternative children with compatible layouts can share a slot when control flow proves that only one construction can execute. Local aliases, field assignments and writes through incoming parameters or their proven aliases can also connect fresh nodes, including cycles. For a conditional choice between borrowed references, the call summary includes every possible source and destination. Reading a child can keep the whole destination alive. A returned container may borrow an input or a child reached through that input. The compiler follows nested field reads back to the actual receiver or argument at each call. If recursion repeats the same read at the same call site, analysis falls back to all possible writes to that field. Reads of the same field on unrelated fresh receivers have separate origins. Direct recursive and mutually recursive returns can share a fixed caller destination. Calls may pass primitive values and borrow incoming objects, immutable static objects or null by value. A receiver or argument may also borrow a frame object when its reachable graph stays disjoint from the forwarded destination. This check follows reference fields and helper writes through cycles. A path into the destination or an unknown origin prevents forwarding. An early return inside a loop can build a caller graph when its construction blocks cannot repeat. Recursive calls still consume ordinary call frames unless the backend optimizes them. The compiler rejects recursive layouts that would require an unbounded sequence of nested destinations and stores whose borrowed input could outlive its owner.

For repeated construction, backward liveness over Roslyn control flow identifies which bindings can be read across a loop backedge before being overwritten. Only backedges in the same strongly connected component as the construction contribute to this decision when Roslyn maps the site to a block. Each right-hand side executes before its assignment kills the previous binding. Fields that retain earlier objects are accounted for separately.

- If loop-carried references only observe nullness and primitive fields that cannot change after publication, CCSC can save those field values and a presence bit per binding. Copies between those bindings carry the presence bit and the fields needed by subsequent readers, including across loop iterations. This removes the region and its counts. Identity comparisons and potentially observable mutation prevent this transformation.
- A site with one surviving local or one directly addressable field can select between two slots by comparing the retained address. Helpers can update fields on stable frame objects when every possible receiver is known. The compiler reserves those holders and reads the owning fields and locals before each iteration. For multiple owners, it skips every candidate generation containing a retained address. A temporary 64-bit mask suffices for up to 64 slots. Larger regions compare the candidate directly with each owner. This handles interior references without changing helper signatures. Temporary aliases and borrowed calls need no count.
- For several independently reassigned owners, a region can reserve one slot per possible surviving binding plus a slot for construction. Separate non-atomic counts track owning locals and stable member bindings. The proven maximum owner count selects an 8-, 16- or 32-bit counter. An assignment that changes the reference retains the new region member and releases the old one. Equal values skip both operations. When a local copy is the last read of its source on every successor path and the destination covers every source region, the destination takes over the source unit. Only additional destination regions need the usual ownership update. The source need not be explicitly cleared. Changing between nodes in one generation preserves the count. A zero count permits slot reuse. Region exhaustion, count underflow and exceeding the proven owner bound trap.
- When edges stay within one loop iteration's group of objects, external owners keep the entire group live. The group's storage can be reused once its last external owner disappears, even if members point to one another.
- Independent connected groups in a loop can use different storage policies. A temporary cycle may link the current and previous generations when the compiler proves that all surviving roots are replaced and backward edges are cleared before the next iteration. The compiler tracks outstanding resets separately for each root and fresh field, combines them at branch joins and checks every `continue` and fallthrough. A path ending in `break` or `return` does not repeat. Nested reuse requires confinement to the enclosing iteration.
- A single construction site can also retain a two-generation window. On every repeating path the previous root must lose its links to older nodes before replacement. The new root can retain that previous root, and the pair may link to each other. Two generations can survive on entry and construction needs a third slot. The compiler rotates those three slots without scanning the graph. This proof requires a single surviving local root and excludes nested loops around the site.
- For a changing graph in an outermost loop, the compiler can observe surviving local roots through several levels of fields. A saved interior reference is itself a root after the original binding disappears. The compiler can follow a mixture of borrowed and local references and account for helper writes with known receivers and sources. It checks the relevant roots before the body mutates anything, including when separate roots alias the same holder.
- This proof requires direct constructions with implicit constructors, at most one execution of each site per iteration and a complete set of incoming edges. A cycle may contain self-links or several objects from the same iteration. A link that can cross iterations must not participate in a cycle under this proof. For example, changing which pair a holder points to is safe when each pair links only to itself. A link back to an older holder can retain the entire history. Other proofs such as the sliding window or a trip bound may still apply.
- For a closed graph built once per countdown step, clearing every root on a regular power-of-two boundary can permit reuse of a fixed array, even with cycles. A surviving alias or a path that bypasses the reset defeats this proof.
- For supported cross-iteration chains and cycles, a proven trip bound permits sequential construction into a bounded region. If the graph is confined to one enclosing iteration, the next iteration can reuse the region. An outermost loop can also clear the surviving locals to null before any object access or call in its body. The last generation remains available after loop exit. Otherwise the invocation reclaims the region on exit. Recursion and large regions still consume target stack space.

For an `int` induction variable, a constant nonzero stride and an inclusive or exclusive bound can establish capacity in either direction. The start and limit may vary at runtime when the compiler can bound them statically. For example, `int count = input & 31;` followed by `for (int i = 0; i < count; i++)` needs at most 31 iterations if `count` stays unchanged. Earlier guards on unchanged `int` inputs can also bound a region. For example, after `if (n > 32) return;` the loop `for (int i = 0; i < n; i++)` runs at most 32 times if neither variable can be changed outside its intended updates. The bound must hold on all paths reaching the loop. Range analysis also handles narrow integer promotions, constant divisors for remainder, conditional values and sums or differences proven to fit in `int`. A guard joined with `&&` may shorten the run. For `||`, both alternatives must supply a bound. The compiler checks the final increment for wraparound, rejects potentially modified induction variables and checks nested capacity products before constructing the LLVM array. The portable size check includes materialized frame slots, distinct region arrays and their counters or cursors. It uses a conservative upper bound of eight bytes per padded field or empty object. It cannot establish that a particular thread has sufficient stack space.

For an outermost sequential region with a proven maximum, CCSC can reserve the actual number of slots for `for (int i = 0; i < n; i++)` or its reversed comparison `n > i`. An unchanged by-value `int` limit can size the region on entry. A previously initialized, unchanged `int` local or an implicitly promoted narrow integer parameter can size it immediately before the loop. For example, `int n = ReadOnce() & 255;` bounds the region at 255 slots. The compiler loads the stored result without calling `ReadOnce` again. A nonpositive count or an argument outside the established maximum selects one unused slot. Early exits can leave slots unused. Nested loops can reuse fixed storage when no older generation survives a reset.

### Limits of bounded storage

Consider an input stream that cannot be replayed. Each call to `Read()` returns an arbitrary integer, with a negative value signaling the end. Suppose the program must emit all preceding values in reverse order.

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

If the input length has no contract bound, every earlier value may still be needed at the end. For a length of *n* even binary input has 2ⁿ distinguishable sequences. No fixed number of bits can represent every length. A growable store or external backing is necessary under those assumptions. Recursion consumes stack in proportion to input and does not remove the requirement. A known maximum or a replayable input changes the problem. A chain diagnostic alone does not prove these assumptions.

Object layout and hidden caller storage are private to compiled methods. Native object signatures, unsafe interior escapes, finalizers, weak references, exception unwinding, and mutable cross-thread ownership remain outside the subset. Complex interprocedural member writes and graphs without a proven capacity or safe reuse point can receive a diagnostic. Heap backing does not relax those escape and access checks.

### Dynamic object storage

The reverse-stream example above can use a growing region when the chain stays within the invocation. For an outermost construction loop, CCSC looks for a cycle of reference relationships between allocation sites that can retain earlier iterations. For a local collective region it also requires evidence that a local reference to the graph is read after the loop. Existing elimination, frame, caller and bounded reuse proofs take priority. A failed trip-count proof alone does not select heap storage.

- A zero-based unit-step loop with a proven invariant runtime count can acquire one contiguous range on the first construction. Its induction variable indexes the slots. A skipped loop acquires nothing. A conditional construction or early exit can leave reserved slots unused.
- An incrementally constructed chain can acquire additional blocks as it grows. Existing nodes retain their addresses. Objects with several aliases or cyclic links share the owning region's lifetime. Dropping the last alias does not immediately return a slot.
- An internal factory can transfer a supported single-site chain to a caller. The factory prepends to one local and the caller receives a distinct owner for each supported call site. Interior references may remain live after a root is reassigned. Direct return chains can forward compatible destinations, including recursive forwarding with a concrete factory. A loop may receive fresh results when all aliases are confined to an iteration. It may also replace a single surviving owner with the result of a static factory taking scalar arguments. The old graph remains valid during argument evaluation and construction. A second surviving alias can prevent this optimization and cause a diagnostic.

For example, a factory can return `parent.Item` directly when a private parent initializes that field with a fresh child and the field cannot be replaced. The caller can supply storage for just the child. An alias that could replace the field prevents this proof.

A local or received region can end after the last statement that uses its graph, including within a branch that contains its entire lifetime. For example, after `int total = Sum(first);`, CCSC can release the first chain before building the next one if no surviving reference can observe it. Keeping an interior link for later use keeps the whole group alive. A loop can consume a new graph each iteration while an unrelated graph stays live outside the loop.

A repeated call can reuse storage when no result or interior reference survives the iteration. For example, a factory that prepends one node per countdown step can use seven caller slots when every call supplies a count such as `n & 7`. Two simultaneously observable chains still need separate storage. For a runtime count that stays constant throughout the loop, an exact region can keep its first block until loop exit. Zero iterations and empty results need no allocation for that call. Each construction initializes fresh fields even when the underlying bytes have been used before.

For other iteration-local results, fallthrough, continue and break release the blocks. Normal method exit releases any remaining owned blocks after evaluating the return expression. It can borrow objects backed by longer-lived storage. No per-node retain or release is needed. Recursive calls and independent threads use separate ownership state. The implementation does not support arbitrary independent lifetimes, mutable publication to other threads or tracing of general growing graphs. Long-lived invocations may retain disconnected nodes until exit.

### Independent node lifetimes

For a local graph that repeatedly replaces a root while building new nodes, the compiler can release nodes during execution. Multiple loops and multiple construction sites within a loop can use different policies in one method. The current proof requires implicit constructors, direct assignment to locals and known roots. Noncapturing calls can borrow nodes.

- A unique chain can push and pop nodes without counting. Several disjoint chains can reuse compatible dead slots.
- Shared chains and branching graphs can use reference counts when outgoing owning links are established at initialization and point into older generations. Two fields may own the same child. Release remains iterative even for deep graphs.
- Mutable cycles can span several node layouts. The compiler follows live local roots and supported incoming fields of stable frame objects. It can account for a helper that installs an edge when the receiver and source can both be established. A node may borrow an existing object whose storage outlives the domain, including an earlier factory result.

A repeated clear can enable a private cache. Its budget limits idle storage only. A list that stays live as it grows can still use a collective region. Multiple unresolved owners, hidden captures or incompatible storage lifetimes can prevent individual reclamation. With a proven common lifetime a region may retain disconnected objects until exit. Other unproven transfers are rejected. No bounded-memory guarantee applies to an indefinitely running invocation using collective storage.

**Experimental failure behavior.** A native allocation failure, an unrepresentable dynamic extent or a reported provider release failure terminates execution through a trap. Construction never silently produces null. This is an interim implementation boundary. It defines no recoverable exception, unwinding or finalization behavior. See the [compiler reference](../compiler-reference/index.md#dynamic-storage-linkage).

## Joined workers

Use a local `System.Threading.Thread` with a parameterless source method returning `void`. Supply a static method, a method on a stable fresh local receiver, a fixed `ThreadStart` or a parameterless lambda that only forwards to a static source procedure. A fixed local `ThreadStart`, `Action` or scalar-result `Func<T>` can call a parameterless method group directly on the caller. Explicit `Start()` creates a native worker. See the [worked examples](../examples/index.md#joined-workers).

A virtual method group can select among multiple implementations. The group captures the receiver when created. Reassigning the local before `Start()` does not redirect the worker. This requires provably live, non-null local storage. A monitored callback additionally requires a stable shared monitor context across all aliases and possible entries. Every possible implementation contributes to the concurrent access checks.

Declare the thread in a block. Mutually exclusive branches can start the same worker. Each path can start it at most once. Every started path must join exactly once before leaving the block. Both arms of an `if` can join independently. Use `Join()` or an infinite `Join(-1)` as a statement. A private or internal static void method with one by-value thread parameter and only that join in its body can forward completion, as in `private static void Finish(Thread t) => t.Join();`. A loop may repeat the complete lifetime or perform work inside it. Workers may start and join other workers. A return, break or continue must preserve every outstanding join.

Equality and inequality can compare fresh worker locals to one another or to `Thread.CurrentThread`. The current thread is alive. A fresh worker is inactive before start and after join. Observing liveness inside the interval, finite waits, general handle passing, detached workers, arbitrary captures and parameterized entries are unsupported.

Initialization before start is visible to the worker. Its completed writes are visible after join. A worker may exclusively update receiver fields, read a stable graph alongside other readers, share integer cells through explicit atomic operations or coordinate access under the same monitor. The caller retains storage through completion. A possible unsynchronized concurrent write, mixing ordinary and atomic access to the same field during overlap, or replacing a borrowed graph link receives a diagnostic. This analysis can reject safe programs when field aliases cannot be separated.

| Operation | Supported behavior |
| --- | --- |
| `Interlocked` | Integer overloads of `Increment`, `Decrement`, `Add`, `And`, `Or`, `Exchange`, `CompareExchange` and `Read` use sequential consistency. Arithmetic returns the updated value with wrapping. Bitwise operations, exchange and compare-exchange return the previous value. |
| `Interlocked.MemoryBarrier()`, `Thread.MemoryBarrier()` | Sequentially consistent fence. |
| `Volatile.Read` and `Volatile.Write` | Acquire load and release store. These operations do not make a compound operation indivisible. |
| `lock` | A fresh private gate can disappear. A shared receiver has one monitor. Nested lexical locks on the same identity share the outer acquisition, including inside a matched explicit enter/exit region. |
| `Monitor.Enter`, `Monitor.Exit` | Pair the single-argument calls on the same stable receiver in one block. |
| `Monitor.TryEnter` | A single-argument conditional acquisition requires a success block ending in `Exit`. |
| `Monitor.Wait` | Under the matching lock, release it, wait for selection, reacquire and return true. Recheck application state in a loop. |
| `Monitor.Pulse`, `Monitor.PulseAll` | Under that lock, select one or all current waiters. Notifications without a waiter are lost. |

Use the worker's local receiver or a stable local copy on the creating thread and `this` in its parameterless instance procedure. A chain of by-value local declarations can name one fresh receiver if none of the bindings are reassigned. Starting a worker through an alias, locking the original and notifying through a second alias uses one monitor. Two such names cannot establish independent access. Only direct access through that identity proves protection, including paths through ordinary value fields without embedded references. Exiting a lexical lock releases it. Explicit enter/exit pairs must remain balanced. Calls with unknown effects, multiple lock identities in a critical section, general recursion, timed monitor operations and arbitrary aliases cannot use this proof. Unsupported lifecycle or synchronization patterns generally report `CCSC1004`. An unproven object lifetime can report `CCSC1002`.

Atomic storage can be a naturally aligned `sbyte`, `byte`, `short`, `ushort`, `int`, `uint`, `long` or `ulong` local, by-value parameter or zero-initialized mutable static field declared without an initializer. These static fields require atomic access. Instance cells support these integers through 32 bits. Raw pointers and arbitrary reference arguments cannot supply this alignment and lifetime proof. Roslyn determines the available overloads. See [native linkage and failure behavior](../compiler-reference/index.md#native-workers).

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

Static methods support forward references, direct and mutual recursion, overloads, and calls across source files. Roslyn resolves names, conversions, and accessibility. Arguments are evaluated once from left to right in written order, including named arguments.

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

Runtime-checked downcasts, optional parameters, general managed objects, pinning, spans, checked arithmetic, and managed exceptions are not currently supported. See [Assumptions](../assumptions/index.md) for the intended execution model.

Unsupported constructs produce diagnostics rather than silently falling back to managed execution.
