# Compiler Reference

Use this page to choose output options, link native code and interpret errors. [Architecture](../architecture/index.md) explains how CCSC turns C# into machine code.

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

| Option | Description |
| --- | --- |
| `-O0` | Unoptimized generation (default). |
| `-O1` | Basic optimization. |
| `-O2` | General-purpose optimization. |
| `-O3` | Aggressive optimization. |
| `-Os` | Optimize for code size. |
| `-Oz` | Prioritize minimal code size. |

```powershell
ccsc Arithmetic.cs -O3
```

These switches control native code generation. CCSC already decides how to store objects and which methods can run before LLVM optimizes the program. You may therefore see fewer objects or calls than you wrote, even at `-O0`.

With LLVM 23, `-Os` and `-Oz` both use the O2 passes. CCSC marks functions with `optsize` for both and adds `minsize` for `-Oz`. Measure the linked executable on the intended target because instruction selection, padding and libraries also affect size.

## LLVM IR

Use `--ir-only` to inspect the verified intermediate representation (IR). Use `--emit-ir` to keep that same portable form alongside a native object.

```powershell
ccsc Arithmetic.cs --ir-only
```

```powershell
ccsc Arithmetic.cs --emit-ir Arithmetic.ll -O2
```

The saved IR precedes native optimization. To check whether LLVM removed a call, inspect the object file. An external IR consumer must supply the target layout and resolve any storage or worker functions listed below.

### Structure layout

Struct fields appear in declaration order. The target determines alignment, padding and the distance between consecutive values. Empty structs occupy one byte so two addressable values can have distinct addresses.

Internal calls can copy a struct as a value or pass its address for a reference parameter. The caller can provide separate space for objects referenced by the result. These details are private. Use primitive types or compatible pointers at a C boundary.

### Dynamic storage linkage

Only programs that need native heap storage require these internal functions. Independent IR consumers can supply compatible implementations before linking.

```llvm
declare ptr @ccsc.heap.acquire(i64)
declare void @ccsc.heap.release(ptr)
```

| Function | Required behavior |
| --- | --- |
| `acquire` | Accept a positive byte count. Return distinct writable storage aligned to at least eight bytes, or null on failure. Keep the address stable until release. |
| `release` | Accept the original non-null address once, through the same allocator. Succeed or terminate. |

On macOS and Linux, CCSC uses `malloc` and `free`. On Windows x64 it uses `GetProcessHeap`, `HeapAlloc` and `HeapFree` from `kernel32.lib`. A 32-bit target must check the 64-bit size before conversion. Allocation failure, invalid sizes, counter overflow or underflow and detected release failure currently stop execution with `llvm.trap`. Normal cleanup is not guaranteed after a trap.

### Choosing storage

| What must remain available? | What CCSC can do |
| --- | --- |
| Only an object's field values | Keep the values separately and omit the object if construction has no other observable effects. |
| An immutable object built from constants | Share eligible read-only storage. |
| An object used only during one call | Reserve space in that call's stack frame. |
| A new result needed after return | Let the caller supply space or transfer responsibility for a supported heap allocation. |
| A known maximum number of live items | Reuse a fixed set of locations once earlier values are no longer needed. |
| A growing list | Add blocks without moving existing nodes. |

For example, clearing the head of a list can make the whole list reusable. If a second variable still points into the middle, everything reachable from that variable must survive. CCSC checks the remaining references before reusing space.

### Reclaiming individual objects

Where all references stay within one thread, a unique chain can release items directly. Shared immutable links can use local counts to track remaining references. Cycles need a different check because two unreachable objects can still point to each other. CCSC can follow references from live variables to find which objects in a supported group must stay.

These strategies apply only to groups the compiler can analyze. A small pool of unused storage can reduce repeated allocations. Its limit applies to idle space, so it places no cap on the amount of live data.

## Native workers

`ccsc.thread.start` takes an entry function and its context. It returns a handle that `ccsc.thread.join` consumes exactly once. The context identifies the object captured when the worker was created. Static entries can use a null context. Atomic operations alone do not require a thread library.

| 64-bit native target | Binding |
| --- | --- |
| Windows x64 or ARM64 | `CreateThread`, `WaitForSingleObject` with an infinite wait, then `CloseHandle`. Link `kernel32.lib` explicitly for Windows executable mode. The adapter returns a zero DWORD. |
| Darwin x86-64 or ARM64 | `pthread_create` and `pthread_join` with a pointer handle and a callback returning null. macOS ARM64 enables Large System Extensions for atomic instructions. |
| GNU Linux x86-64 or AArch64 | POSIX calls with an unsigned long thread identifier. Link with `-pthread`. |

### Locks and notifications

Aliases of one shared object use the same lock. When code calls `Monitor.Wait`, the thread joins a queue and releases that lock. A pulse selects a waiting thread. After waking, the thread reacquires the lock and checks that it was selected. An unrelated wake cannot complete the wait.

| Target | Exclusive lock | Blocking wait and wake |
| --- | --- | --- |
| Windows | Kernel32 exclusive SRW lock | Per-waiter condition variable with `SleepConditionVariableSRW` and `WakeConditionVariable` |
| macOS | libSystem unfair lock | `os_sync_wait_on_address_with_timeout` and `os_sync_wake_by_address_any` require macOS 14.4 or later |
| GNU Linux LP64 | Atomic acquire and release with a contended state | libc `syscall` for private futex waits and wakes on x86-64 or AArch64 |

On macOS ARM64, a waiter briefly checks for a pulse before asking the operating system to block it. This can save a system call for short waits. Darwin and Linux also retry native waits periodically. Those retries do not give `Monitor.Wait` a timeout or guarantee fairness.

### Worker failures

Native worker execution has been verified on macOS ARM64. Other listed targets have separate platform bindings. Unsupported worker targets receive a diagnostic. Failure to start a thread, wait for completion, join it or close its Windows handle currently stops execution. Continuing after a failed join could free memory still in use. Persistent errors during monitor waits can prevent progress.

## Native Interoperability

The application below exports `record_square` for a C caller and imports `record_value` from native code. The linker must be able to find a definition of `record_value`.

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

The C caller declares the exported function as follows.

```c
#include <stdint.h>

extern void record_square(int32_t x);
```

Use unique ASCII C identifiers. An import is an `extern` declaration without a body. An export needs a body. CCSC also exports uniquely named public methods on public top-level classes in the global namespace for compatibility. Explicit export names remain stable when you rename a C# method.

Both sides must agree on the target's application binary interface (**ABI**), including how functions receive arguments and return values. CCSC passes supported values, pointers and references directly. It does not translate managed objects into C data. Check integer widths and pointer lifetimes on both sides.

## Native Executables

For a Windows x64 console executable, export a parameterless `void` method and supply its native name with `--entry`.

```powershell
ccsc Program.cs --exe --entry start --lib kernel32.lib -Oz
```

`--exe` requires `--entry` and cannot be combined with `--ir-only`. Repeat `--lib` for each required library. Your application handles initialization, resources and termination. Returning from a `void` entry does not specify an exit code. The [Windows example](../examples/index.md#hello-world-on-windows) calls `ExitProcess` explicitly.

### Windows stack probing

Large stack allocations may require `__chkstk`. If the linker cannot find it, explicitly link a compatible support library. Keep stack probing enabled.

```powershell
ccsc Program.cs --exe --entry start --lib kernel32.lib --lib libcmt.lib -Oz
```

CCSC does not link the C runtime by default. Supplying this library does not initialize the full C runtime. On macOS and Linux, link the object with the [host toolchain](../getting-started/index.md#first-executable).

## Diagnostics

Errors go to standard error and produce a nonzero exit code.

| Code | Meaning |
| --- | --- |
| `CS...` | Roslyn source diagnostics |
| `CCSC000x` | Command-line, file, or configuration errors |
| `CCSC1001` | Unsupported language construct or type |
| `CCSC1002` | An object may be null, outlive its storage or need more space than CCSC can guarantee |
| `CCSC1003` | A chain of linked objects may keep growing beyond the space CCSC can reserve |
| `CCSC1004` | A worker may outlive its data, use an unsupported callback or conflict with another thread |
| `CCSC2xxx` | Backend or native linking failures |

For `CCSC1002`, check whether a value could be null or a reference could outlive its storage. For `CCSC1003`, look for links that retain earlier loop iterations. For `CCSC1004`, trace every path from `Start` to `Join` and check which threads can write each shared field.

### Stack limits

CCSC checks whether its estimated object storage and bookkeeping fit the portable signed 32-bit size range. Passing that check cannot guarantee that a thread has enough stack. Local variables, padding, explicit `stackalloc`, native calls and recursion can all increase actual usage.

## Class lowering

**Lowering** means translating a C# construct into simpler operations. For a class, CCSC tracks which fields a method reads or writes, whether an argument may be null and which references can survive the call. These answers determine whether the method needs an address for the object or just its field values.

### Inheritance and dispatch

Derived objects begin with their base fields. This lets a base method access the same fields even when the caller holds a derived reference. Storage for a returned object must fit the largest possible result, including any pointer needed to select virtual methods.

### Interface dispatch

CCSC uses Roslyn to find the implementation of each interface member, then follows overrides. A reference to an interface uses one pointer. When several implementations remain possible, a shared position in each type's method table lets the caller locate the right function.

A property with two possible implementations may use a branch instead. Identical table entries across a family can share a position, and the compiler can drop unused entries at the end of a table.

### Compile-time specialization

CCSC records requests for concrete generic types and methods. A recursive call with the same arguments reuses the existing request. A sequence such as `F<T>` calling `F<Box<T>>` can grow forever, so the compiler checks for repeated growth and reports a diagnostic.

Roslyn checks the concrete version again. CCSC compares selected declarations and conversions with the original source and resolves constrained calls against the concrete type. Some unused members still enter analysis, and distinct specializations can produce separate copies of equivalent code.

### Mathematics measurements

After a Release build, run the first command with .NET 11 and a host C compiler. The second run also requires `CATALYST_MATHEMATICS` to point to the original Catalyst source directory, which the harness runs under .NET.

```powershell
$tests = './Catalyst.CCSC/Catalyst.CCSC.Tests'
& "$tests/MeasureMath.ps1" -Optimization O2
& "$tests/MeasureMath.ps1" -Optimization O2 -Tiered -Mathematics $env:CATALYST_MATHEMATICS
```

The script reports median time, managed bytes allocated on the calling thread and process-wide collection counts. Inspect `artifacts/math/O2/math.o` separately for native imports and vector instructions. On macOS ARM64 with LLVM tools on PATH, add `-VerifyCode` to compare the concrete and generic instruction words. Repeat with `-Optimization Oz` to compare size builds.

## Member lowering

A computed property, conversion or operator can execute arbitrary supported source code. CCSC treats it as a call when checking side effects. An automatic property uses a private field. These checks prevent an optimization from skipping a getter that changes state.

### Storage across member calls

A compound assignment may call both an operator and a conversion. Each can create a different object. If the conversion keeps a reference to the operator's result, both objects must survive. CCSC reserves separate space when necessary and accounts for references held through the final result.
