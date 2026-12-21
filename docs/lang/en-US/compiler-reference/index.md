# Compiler Reference

## Command-Line Options

| Option | Description |
| --- | --- |
| `<source...>` | One or more C# source files. |
| `-o`, `--output` | Specify the primary output path. |
| `--arch host` | Generate code for the host architecture. |
| `--arch x64` | Generate x86-64 native code for the host operating system. |
| `--ir-only` | Generate verified LLVM IR without emitting a native object. |
| `--emit-ir <path>` | Additionally generate target-independent LLVM IR. |
| `--exe` | Generate a native Windows x64 console executable. |
| `--entry <symbol>` | Specify the exported entry point for executable generation. |
| `--lib <library>` | Link a native library when generating an executable. Repeatable. |
| `--help` | Display command-line usage information. |

By default, CCSC generates a host-native object file beside the first source file (`.obj` on Windows or `.o` on macOS and Linux).

## Optimization

CCSC provides selectable optimization levels for native code generation.

| Option | Description |
| --- | --- |
| `-O0` | Unoptimized generation (default). |
| `-O1` | Basic optimization. |
| `-O2` | General-purpose optimization. |
| `-O3` | Aggressive optimization. |
| `-Os` | Optimize for code size. |
| `-Oz` | Prioritize minimal code size. |

For example:

```powershell
ccsc Arithmetic.cs -O3
```

Optimization is applied during native code generation after establishing the selected target's triple and data layout. With LLVM 23, the current size modes use the O2 pass pipeline with per-function `optsize` (Os) or `optsize` and `minsize` (Oz) attributes. Independently emitted LLVM IR remains target-independent.

Storage selection and lifetime analysis run before native optimization. Even at `-O0`, portable IR can use individual fields for eligible instance calls, share caller storage across mutually exclusive branches and replace read-only loop owners with values and presence bits. See [compiler-directed object storage](../language-reference/index.md#compiler-directed-object-storage) for the conditions.

Private slot ordering uses field widths as a portable alignment heuristic. It preserves the order of source field declarations and initializer evaluation. A smaller source-level region can still lead to a larger stack frame if the backend vectorizes a loop or spills registers. Compare native output for the intended target and workload. See the [ownership measurements](https://github.com/catalystui/ccsc/blob/main/PROGRESS.md#ownership-measurements) for a reproducible example.

## LLVM IR

Generate an independent LLVM IR module:

```powershell
ccsc Arithmetic.cs --ir-only
```

Alternatively, generate both a native object and LLVM IR:

```powershell
ccsc Arithmetic.cs --emit-ir Arithmetic.ll -O2
```

LLVM IR output can be consumed by external tools and compatible LLVM backends independently of CCSC's native object generation facilities.

Target-specific ABI and representation requirements still apply when lowering the intermediate representation into machine code.

### Structure layout

CCSC uses an unpacked LLVM aggregate in declaration order. The selected target determines offsets, padding, alignment and stride. An empty value has one byte so distinct addressable values can have different addresses. No object header or implicit lifetime counter is present. Portable IR uses typed field indices and carries no target layout. LLVM can eliminate aggregate storage and copies when the addresses and intermediate values are unobservable.

Internal by-value calls use aggregate operands and results. A variable receiver and reference parameters use addresses. When a value carries freshly constructed objects, an additional private destination can hold the referents independently of the returned value. The private layout does not establish a C ABI. Explicit imports, exports and compatibility exports with structure signatures receive `CCSC1001`. Use primitive boundary functions. A lifetime, capacity or escaping interior that cannot be proved safe receives `CCSC1002` or a Roslyn diagnostic.

### Dynamic storage linkage

Portable modules that require additional storage can declare these C calling convention functions. The names include dots to avoid conflicts with supported source-level native identifiers.

```llvm
declare ptr @ccsc.heap.acquire(i64)
declare void @ccsc.heap.release(ptr)
```

The argument is a positive byte extent. The provider must return disjoint writable storage aligned to at least eight bytes and stable until release, or null on failure. The contents need not be initialized. Release takes the original non-null base, once, in the same allocation family. Release must succeed or terminate. An independent IR consumer can implement these symbols or bind them to equivalent target functions before linking. A 32-bit consumer must preserve the checked conversion from i64. The portable declarations do not by themselves select a platform library.

Native emission binds these functions after setting the target data layout. On macOS and Linux heap-using objects reference `malloc` and `free` through the native system library. With a 64-bit matching ABI the compiler normally renames the declarations directly. On Windows x64 it uses `GetProcessHeap`, `HeapAlloc` and `HeapFree`, with a zero flags argument. Use `--lib kernel32.lib` when linking such an executable. No CRT startup is needed for the Windows provider. Incompatible native symbol definitions are diagnosed. The compiler adds no provider dependency to programs without reachable dynamic allocations.

The compiler verifies portable IR, removes unreachable internal definitions and unused declarations in modules requesting heap support, then verifies the result. Exported definitions remain roots. An unused private graph builder cannot by itself require native allocation. A source program's own imports are separate from compiler-generated storage support.

The compiler identifies release points before target binding. A local dynamic region or a received factory destination has one owner cell for its complete group. For eligible groups the planner follows reference copies, field reads, conditional selections and returned references to their consuming statements. Repeated uses of a binding are considered together. Links within the same construction group do not create extra owners.

The emitter can release the group at a statement boundary in the innermost non-repeating block containing the construction and all proven uses ahead of subsequent calls or loops. Earlier returns have their own cleanup after result evaluation. Later returns omit retired owners. An exact region requires one conditional release. A growing region iteratively releases blocks using the link read before each release. Failure traps remain non-returning and do not perform normal exit cleanup.

A closed family of repeated factory calls can pass an array through the private result destination. A countdown or exact induction variable indexes that array directly. Each receiving site reserves its own proven maximum at entry. This removes the owner, allocation checks, release paths and extra cursor for that destination. The portable module can still request a provider for other graphs. An invariant runtime-sized exact result instead keeps a nullable owner across iterations. Its first construction allocates, and loop exit or return releases the block.

If every receiving site observes only the final head of an eligible countdown chain, the factory can reuse one destination throughout. This proof excludes observable predecessor reads, independent aliases to earlier generations and unknown calls. A consumer that traverses the chain still requires storage for its reachable nodes.

A closed immutable chain with one saved cursor can use two fixed arrays within the 512-byte payload budget. The compiler proves a periodic head reset, one prepend per step and a cursor that can only take the current head, advance within the saved suffix or clear. At a period boundary it selects the array outside the saved suffix. The first partial period starts with empty roots. Neither the cursor's age nor the total iteration count bounds its lifetime. Unknown reset intervals and additional edges require other storage.

Independent nodes use the same two provider declarations. A method may contain several independent groups and collective regions. Each group has private state. Unique nodes need only their payload. Shared chains use a checked 8-, 16- or 32-bit trailing count. Branching immutable graphs use a checked 64-bit count whose storage can hold a pending link after the last release. No ownership update is atomic. Mutable traced nodes reserve 16 bytes before the payload for two links at eight-byte offsets. Separate typed worklists let the compiler select fields without runtime type tags.

On repeated clears, a free list may serve several sites. For eligible mixed layouts the compiler requests the maximum member size computed using LLVM target layout. The default idle budget is 512 bytes per eligible domain. Branching counted graphs and coupled layouts use 1,024 bytes. Conservative stride estimates can leave some budget unused. More widely differing layouts bypass shared reuse. These tuning choices never cap the number of live nodes. There is no provider startup or new public ABI.

The current failure path uses `llvm.trap`. Counter overflow and underflow also trap. The compiler checks dynamic sizes using target layout, keeps per-block growth within the portable range and rejects an exact request larger than the signed 32-bit addressable extent on a 32-bit layout. Windows release status is checked. This interim behavior has no cleanup guarantee on abnormal termination. It is not an implementation of C# exceptions.

## Native workers

The compiler embeds the SDK reference metadata for `System.Threading` and `System.Threading.Thread` alongside `System.Runtime`. Generated programs use no CLR threading assembly. Portable IR can declare `ptr @ccsc.thread.start(ptr, ptr)` and `void @ccsc.thread.join(ptr)`. The first argument is a direct source function or a private entry function that looks up the immutable virtual slot on the captured object. The second is null for a static entry, a borrowed receiver or a pointer to a monitored receiver slot. The opaque result belongs to exactly one join. These internal hooks require target binding before native linkage. Unreachable providers are removed even at O0.

| 64-bit native target | Binding |
| --- | --- |
| Windows x64 or ARM64 | `CreateThread`, `WaitForSingleObject` with an infinite wait, then `CloseHandle`. Link `kernel32.lib` explicitly for Windows executable mode. The adapter returns a zero DWORD. |
| Darwin x86-64 or ARM64 | `pthread_create` and `pthread_join` with a pointer handle and a callback returning null. macOS ARM64 enables Large System Extensions for atomic instructions. |
| GNU Linux x86-64 or AArch64 | POSIX calls with an unsigned long thread identifier. Link with `-pthread`. |

Portable `ccsc.monitor.*` operations use the same target-binding step. A monitored root has a stable receiver slot and a zeroed, aligned lock word. Waiting or notification also requires a queue tail. No common class header or extra heap owner is required. Each blocked call supplies its own queue link, selection flag and any native condition storage.

| Target | Exclusive lock | Blocking wait and wake |
| --- | --- | --- |
| Windows | Kernel32 exclusive SRW lock | Per-waiter condition variable with `SleepConditionVariableSRW` and `WakeConditionVariable` |
| macOS | libSystem unfair lock | `os_sync_wait_on_address_with_timeout` and `os_sync_wake_by_address_any` require macOS 14.4 or later |
| GNU Linux LP64 | Atomic acquire and release with a contended state | libc `syscall` for private futex waits and wakes on x86-64 or AArch64 |

On macOS ARM64 only, after releasing the lock a waiting thread checks its selection word up to 8,192 times. If still unselected it atomically requests parking. A pulse needs a kernel wake only when the waiter requested parking first. This budget is an implementation choice measured on Apple Silicon, without a timing or fairness guarantee. Other targets retain immediate blocking. See [the wait protocol](../assumptions/index.md#execution-publication-and-retirement).

Only reachable operations select providers. A Linux deployment must permit private futex operations. The compiler emits no kernel object creation or destruction for these lock records. A waiter checks its private selection flag under the lock after every wake. On Darwin and Linux a one-second native retry interval also handles missed native wakes. An interruption, retry or spurious wake cannot complete the source wait. Persistent OS errors can prevent progress or cause repeated retries. There is no source timeout or new synchronization failure trap.

Native binding uses the target triple and pointer width. Other worker targets are diagnosed. Atomic operations alone require no worker provider. Inspect undefined symbols for target-specific LLVM helpers before linking. Only macOS ARM64 was executed in the phase verification.

**Interim failure contract.** Creation failure, unsuccessful wait or join, and Windows handle-close failure execute a non-returning trap. A failed wait cannot release a borrow and continue. There is no exception propagation, recovery or unwinding guarantee.

## Native Interoperability

The compiler-provided `CCSC.NativeImport` and `CCSC.NativeExport` attributes establish explicit native linker names.

```csharp
using CCSC;

namespace Example {

    internal static class Bridge {

        [NativeImport("record_value")]
        private static extern void Record(int value);

        [NativeExport("record_square")]
        internal static void Square(int x) {
            Record(x * x);
        }

    }

}
```

The exported method can be accessed from C using its associated native declaration:

```c
#include <stdint.h>

extern void record_square(int32_t x);
```

The imported `record_value` function must be provided during native linking.

Use unique ASCII C identifiers for native names. Imports are extern declarations without bodies; exports have defined bodies and remain subject to C# accessibility checks. Internal methods use deterministic structural symbol names. For compatibility, uniquely named public methods on public top-level global-namespace classes are exported by their C# names; explicit exports are preferable for stable symbols.

Native imports and exports use the supported target's C calling convention and do not introduce runtime marshaling. Pointer and reference parameters can be passed directly across compatible native boundaries.

## Native Executables

Generate a Windows x64 console executable using an explicitly exported entry point:

```powershell
ccsc Program.cs --exe --entry start --lib kernel32.lib -Oz
```

The entry point must be an exported, parameterless method returning `void`; `--exe` requires `--entry` and cannot be combined with `--ir-only`. `--lib` accepts repeatable `.lib` names or paths. Applications using an explicit native entry point are responsible for their initialization, resource management, and termination.

CCSC does not automatically link the C runtime when generating an executable. Some operations may require compiler-generated platform support functions, such as Windows stack probing.

Where necessary, compatible support libraries can be explicitly linked:

```powershell
ccsc Program.cs --exe --entry start --lib kernel32.lib --lib libcmt.lib -Oz
```

On platforms without integrated executable linking, native objects can be linked using an appropriate external toolchain.


## Diagnostics

Errors are written to standard error and return a nonzero exit code.

| Code | Meaning |
| --- | --- |
| `CS...` | Roslyn source diagnostics |
| `CCSC000x` | Command-line, file, or configuration errors |
| `CCSC1001` | Unsupported language construct or type |
| `CCSC1002` | CCSC could not prove an object access, escape, capacity, or storage reuse safe |
| `CCSC1003` | A retained chain has no proven finite capacity under the current storage policy |
| `CCSC1004` | Unsupported worker lifecycle, callable use or potentially conflicting concurrent access |
| `CCSC2xxx` | Backend or native linking failures |

`CCSC1002` distinguishes lifetime, nullness, capacity and portable index or layout failures in its message. `CCSC1003` calls out a possible accumulating chain. Neither establishes that an allocator is the only solution. A tighter lifetime proof, caller-owned buffer or explicit bound can change the result.

Before lowering, CCSC checks region capacity against the root plan, verifies that observed paths have a selection point, and checks sliding-window and sequential storage invariants. For a changing graph, a path through several sites can end at a previously visited site only when the cycle preserves the generation. A failed proof can fall back to a trip bound. The compiler cannot infer a finite live set merely from a finite number of allocation sites.

A combined object frame diagnostic means the sum of conservative size bounds for materialized objects, region arrays and bookkeeping exceeds the signed 32-bit portable range. It can reject layouts that would fit a particular target. Passing this check gives no native stack budget guarantee. Scalar locals, explicit `stackalloc`, spills and recursion also consume resources. The target backend determines final layout and stack probing.

For a stack-backed runtime-sized sequential region the same check uses the proven maximum. Entry or the outer loop preheader selects a positive extent within that maximum before LLVM computes the target stride. Previously computed limits are read from initialized storage. A proof of a safe extent never authorizes replaying an effectful computation. The cursor starts at zero and is checked against the selected extent. A violation traps as an internal capacity failure. There is no fallback allocation or recoverable stack-exhaustion handler. Budget for simultaneous regions, target padding, saved registers, native callees, recursion and reentrant calls. Each activation needs its own storage until it returns. An operating system may terminate a thread or process on stack exhaustion even with correct probing.

An exported parameterless `void` entry has no specified process exit code. The Windows example calls `ExitProcess` explicitly. The Windows-only `WindowsEntryTermination` check compares that path with returning from the entry under a timeout. A cross-compiled return instruction alone cannot establish how the loader and remaining threads behave.

For an unresolved `__chkstk` on Windows, a compatible static support library can be supplied explicitly with `--lib libcmt.lib`. This does not imply full CRT initialization, and the exact dependency depends on the emitted code and toolchain. Do not disable stack probing.

## Class lowering

The compiler propagates possible null arguments to internal class parameters until the input sets stabilize. Branch facts intersect at merges. Conditional captures preserve the state at evaluation, so later rebinding cannot retroactively change a captured value. A null pattern lowers to a pointer comparison without type metadata.

Target-typed construction uses the resolved constructor and the same storage analysis as explicit construction. When a scalar constructor contains only direct copies from by-value parameters to instance fields, the emitter evaluates all arguments in source order and stores the last value for each observed field. Other fields retain their defaults. This removes redundant zero stores and parameter slots. A constructor that reads a field, takes a value through a reference or performs other work follows ordinary member lowering.

Stable worker aliases use the original receiver slot for lock, wait and notification operations. Conflict analysis uses that same identity when distinguishing independent workers. The private layout of an ordinary class gains no synchronization fields.

### Inheritance and dispatch

A derived class extends the ordered sequence of base fields. Field identity comes from the declaring symbol, including compiler-provided backing fields. LLVM determines offsets and padding. All views use the same receiver address. Caller-owned storage for a base result accounts for possible concrete layouts, and independent result members retain their own slots.

The planner follows Roslyn override chains to their original declarations. It resolves immutable aliases and exact constructions, caches candidate implementations by receiver type and slot, and collapses shared implementations to one direct call. An eligible two-way construction can reuse its evaluated condition to branch to direct calls after evaluating the arguments once. LLVM can then inline both paths.

Concrete type sets propagate through by-value assignments, fields, arguments and ordinary factory results until no set changes. The analysis joins assignments to each symbol. Unknown producers force conservative dispatch. A simple scalar forwarding return can use the caller's receiver set and evaluated arguments. Conditional accessors can reuse the original selection. For some two-target calls the compiler compares the stored function pointer and calls each candidate directly on its branch. Larger sets retain native indirect dispatch.

A mixed slot returns the actual reference and takes a private destination. A borrowing implementation ignores that destination. A transferring implementation uses the caller's owner cell. The caller releases only the blocks that were transferred. A virtual automatic setter publishes a backing-field write and a getter preserves that field in the reference path.

Only families with remaining indirect sites need a dispatch field. One unresolved slot uses a function pointer. Multiple slots use a pointer to a private constant sequence of function pointers. Identical vectors can share a table. Construction installs the dispatch value before any base call. The compiler removes unused definitions and prototypes and rejects any unresolved abstract call left in the module. No type identifier, startup registration or public class ABI is required.

### Interface dispatch

Each interface reference is one target pointer, four or eight bytes on the supported layouts. The frontend maps each declared slot with Roslyn and follows the override chain on the concrete receiver. It tracks construction origins across assignments and internal calls. Unknown inputs widen the candidate set. An ordinary implementation reached through a contract cannot rely exclusively on argument types from direct callers.

A single target can use a direct call. Eligible conditional constructions reuse the selecting branch. LLVM can then inline and eliminate temporary storage. Remaining dynamic calls use the existing private dispatch prefix. Connected class families share slot offsets. The object needs at most one dispatch pointer regardless of the number of views. A single entry can use a function pointer directly. Wider tables are immutable and can contain unused positions. No native ABI exposes these choices.

Effect analysis joins possible implementations before planning reclamation. Connected result slots agree on the private calling convention for mixed borrowed and fresh returns. Transferred regions retain a common owner cell. Captured method groups use the declared slot and the saved receiver.

### Compile-time specialization

Roslyn first binds the original source. A compilation-local queue tracks constructed symbols using Roslyn symbol equality. Requests can arise from explicit type arguments, inferred calls, members and method groups. The frontend builds closed Roslyn syntax nodes, retaining source annotations, and rebinds them before the ordinary operation pipeline. The compiler records source declaration identities independently of displayed diagnostic locations. It preserves applicable implicit reference conversions before overload resolution and compares annotated operations against their original declarations. Constrained calls can instead resolve to the corresponding concrete implementation. Closed virtual families share method names derived from arity and method arguments. The enclosing type and signature distinguish implementations. Specializations have internal linkage.

Discovery starts conservatively at non-generic type declarations. Eligible private helpers, ordinary members on selected closed types and generic methods are deferred. Nested declarations are assembled under their closed containing types. Generic slots are revisited as new source types become known. A requested type can bring additional ordinary members into analysis. LLVM removes unreachable internal definitions. Exact recursion reuses queued symbols and the frontend diagnoses repeated structural argument growth. Fully entry-driven analysis and general sharing of equivalent bodies remain open.

The dispatcher can use two direct paths for a property with two proven implementations. Matching implementation columns can share a dispatch slot. Trailing unused entries are omitted from each concrete table. Floating-point square roots lower to LLVM square-root intrinsics without fast-math flags.

### Mathematics measurements

After a Release build, use PowerShell from the repository root with .NET 11 and a configured native compiler.

```powershell
$tests = './Catalyst.CCSC/Catalyst.CCSC.Tests'
& "$tests/MeasureMath.ps1" -Optimization O2
& "$tests/MeasureMath.ps1" -Optimization O2 -Tiered -Mathematics $env:CATALYST_MATHEMATICS
```

Set `CATALYST_MATHEMATICS` to the optional original source directory for the second run. The original generic library runs on .NET only. The standalone run compares concrete and generic vectors, generic normalization, interface transforms and color interpolation using scalar batch boundaries. The script reports median time, calling-thread managed allocation per batch and process collection counts. Inspect `artifacts/math/O2/math.o` separately for native imports and vector instructions. Tiering, hardware and system load affect timings.

On Darwin ARM64 with LLVM tools on PATH, add `-VerifyCode` to compare instruction words in the three shared concrete and generic loops. Run it separately for O2 and Oz. This compares the current object at one optimization level, without requiring a particular instruction count. Native checksums separately verify observable results. The bounds workload uses signed and unsigned generic specializations with an independent scalar reference.

## Member lowering

Computed accessors, operators and conversions are private functions. Conversion names encode the result type as well as the input. Auto-accessors use the associated field in the target aggregate. A constructor that supplies fresh embedded objects can use additional caller storage next to its receiver. These layouts remain private to CCSC. No composite native ABI or property metadata is required.

The compiler removes unreachable internal definitions from member modules. After target selection LLVM can inline calls, promote aggregates and eliminate redundant copies. Observable getter effects, aliasing and synchronization constrain those transformations. A property access does not guarantee a particular instruction count.

### Storage across member calls

A member result can refer to an argument, to the receiver, to storage supplied by the caller or to a transferred heap region. The planner maps formal receivers and arguments back to source operations and tracks reads and writes through automatic backing fields. The constructor of an object that stores a newly constructed child in a property receives space for that child. The child survives the constructor call.

A compound update reserves one aggregate for the stages needing result storage. Each such conversion or operator gets a distinct field in evaluation order. A local reference into any field protects the entire aggregate. In a loop with a closed set of leaf references, the planner can inspect all relevant local fields and use one more generation than there are roots. It declines this proof for hidden owners such as escaping interior addresses. A separate temporary used exclusively for scalar storage can reuse its slot.

A direct member call can receive a dynamically allocated history once and retire its owner when the receiving method exits. Repeated transfers, further forwarding and compound stages requiring independent dynamic owners need stronger retirement proofs. The compiler diagnoses these cases where it cannot establish ownership. No new release operation is exposed to source code.
