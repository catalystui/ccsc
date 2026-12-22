# Examples and Verification

## Hello World on Windows

Save this program as `HelloWorldWindows.cs`. It asks Windows for the standard output handle, writes 15 bytes including the line ending and returns an exit code of zero if the full message was written.

```csharp
using CCSC;

internal static class HelloWorldWindows {

    [NativeImport("GetStdHandle")]
    private static extern void* GetStdHandle(int standardHandle);

    [NativeImport("WriteFile")]
    private static extern int WriteFile(void* handle, byte* buffer, uint length, out uint written, void* overlapped);

    [NativeImport("ExitProcess")]
    private static extern void ExitProcess(uint code);

    [NativeExport("start")]
    internal static void Start() {
        byte* message = stackalloc byte[] {
            (byte)'H', (byte)'e', (byte)'l', (byte)'l', (byte)'o', (byte)',', (byte)' ',
            (byte)'w', (byte)'o', (byte)'r', (byte)'l', (byte)'d', (byte)'!', 13, 10
        };

        int ok = WriteFile(GetStdHandle(-11), message, 15, out uint written, null);

        ExitProcess(ok != 0 && written == 15 ? 0u : 1u);
    }

}
```

Build and run it from the directory containing the file.

```powershell
ccsc HelloWorldWindows.cs --exe --entry start --lib kernel32.lib -Oz
.\HelloWorldWindows.exe
```

```text
Hello, world!
```

The resulting executable requires Windows system libraries but does not require the .NET runtime or C runtime initialization.

## Executable Size

Initial Windows x64 experiments demonstrate that CCSC can produce small native executables from ordinary C# source code.

| Program | Optimization | Executable size |
| --- | --- | ---: |
| Hello World | `-O0` | 2.5 KiB |
| Hello World | `-Os` | 2.0 KiB |
| Hello World | `-Oz` | 2.0 KiB |
| ASCII Mandelbrot renderer | `-Oz` | 3.5 KiB |

The Mandelbrot renderer performs double-precision floating-point calculations across a 100 × 40 character grid with up to 100 iterations per point. It uses nested loops, function calls, pointers, and stack-allocated buffers to generate its output.

These sizes come from individual builds. The target, linker and libraries all affect the final size. The Mandelbrot build linked `libcmt.lib` for stack probing. Its source is unavailable in this repository.

## Structure copies

```csharp
internal struct Point {
    internal int X;
    internal int Y;

    internal void Move(int n) {
        X += n;
    }
}

public static class Example {
    public static int Copy() {
        Point first = new Point { X = 3, Y = 2 };
        Point second = first;
        second.Move(4);
        return first.X * 10 + second.X;
    }
}
```

`Copy()` returns 37. The two values have independent coordinates. If a field contains a class reference, both copies initially refer to the same object. Reassigning that field changes only its containing value. The [structure fixture](https://github.com/catalystui/ccsc/blob/main/Catalyst.CCSC/Catalyst.CCSC.Tests/Programs/Structures.cs) exercises these cases alongside constructors, references to fields and copies kept between loop iterations.

## Vector arithmetic

Translate a point by three units along both axes and compute its squared distance from the origin. The implicit conversion makes the scalar offset a vector. The explicit conversion reads the computed property.

```csharp
internal readonly struct Vector2 {
    public int X { get; }
    public int Y { get; }

    public Vector2(int x, int y) {
        X = x;
        Y = y;
    }

    public Vector2(int x) : this(x, x) {}
    public int LengthSquared => X * X + Y * Y;
    public static Vector2 operator +(Vector2 a, Vector2 b) => new(a.X + b.X, a.Y + b.Y);
    public static implicit operator Vector2(int n) => new(n);
    public static explicit operator int(Vector2 v) => v.LengthSquared;
}

public static class Geometry {
    public static int DistanceSquared(int x, int y) {
        Vector2 point = new(x, y);
        point += 3;
        return (int)point;
    }
}
```

For `(0, 1)`, the translated point is `(3, 4)` and the result is `25`.

## Forwarding a borrowed field

```csharp
internal class Gauge {
    private int reading;
    public ref int Reading => ref reading;
}

public static class Measurements {
    private static ref int Access(Gauge gauge) => ref gauge.Reading;

    public static int Adjust(int delta) {
        Gauge gauge = new();
        ref int slot = ref Access(gauge);
        slot += delta;
        return gauge.Reading;
    }
}
```

`slot` names the field itself, so adding `delta` updates `gauge.Reading`. This works because `Adjust` keeps the gauge alive. If `Access` created its own local gauge and returned a reference to its field, CCSC would reject the return.

## Joined workers

`Twice(6)` returns `12`. The caller sets `Count` before starting the worker and waits for `Join()` before reading `Result`. The two threads never need to update the same field at once.

```csharp
using System.Threading;

internal sealed class Work {
    internal int Count;
    internal int Result;

    internal void Transfer() {
        Result = Count * 2;
    }
}

public static class Example {
    public static int Twice(int n) {
        Work work = new Work { Count = n };
        Thread worker = new(work.Transfer);
        worker.Start();
        worker.Join();
        return work.Result;
    }
}
```

The [threading fixture](https://github.com/catalystui/ccsc/blob/main/Catalyst.CCSC/Catalyst.CCSC.Tests/Programs/Threads.cs) also demonstrates recursive traversal, nested workers, independent results and shared atomic increments. See the [language restrictions](../language-reference/index.md#joined-workers) and [measurement commands](https://github.com/catalystui/ccsc/blob/main/PROGRESS.md#phase-675).

### Sending work to a persistent worker

The shared slot holds one number. The producer waits while the slot is full, and the worker waits while it is empty. Each checks the condition again under the lock after waking. The producer waits for the last number to be consumed before closing the slot.

```csharp
using System.Threading;

internal sealed class Slot {
    internal int Value;
    internal int Total;
    internal bool Full;
    internal bool Closed;

    internal void Consume() {
        while (true) {
            lock (this) {
                while (!Full && !Closed) {
                    Monitor.Wait(this);
                }
                if (Closed) return;
                Total += Value;
                Full = false;
                Monitor.Pulse(this);
            }
        }
    }
}

public static class Example {
    public static int Sum(int n) {
        Slot slot = new Slot();
        Thread worker = new(slot.Consume);
        worker.Start();
        for (int i = 0; i < n; i++) {
            lock (slot) {
                while (slot.Full) Monitor.Wait(slot);
                slot.Value = i;
                slot.Full = true;
                Monitor.Pulse(slot);
            }
        }
        lock (slot) {
            while (slot.Full) Monitor.Wait(slot);
            slot.Closed = true;
            Monitor.Pulse(slot);
        }
        worker.Join();
        return slot.Total;
    }
}
```

[Dispatch.cs](https://github.com/catalystui/ccsc/blob/main/Catalyst.CCSC/Catalyst.CCSC.Tests/Programs/Dispatch.cs) also shows how to wake multiple workers, limit the queue to two values and decide whether to finish pending work before joining. See [target requirements](../compiler-reference/index.md#native-workers).

## Repository Examples and Tests

The repository includes source programs demonstrating supported language features.

| Example | Description |
| --- | --- |
| [Main0.cs](https://github.com/catalystui/ccsc/blob/main/Catalyst.CCSC/Catalyst.CCSC.Tests/Programs/Main0.cs) | Minimal function returning zero. |
| [LocalAssignments.cs](https://github.com/catalystui/ccsc/blob/main/Catalyst.CCSC/Catalyst.CCSC.Tests/Programs/LocalAssignments.cs) | Variables, assignments, scopes, and conversions. |
| [PrimitiveControlFlow.cs](https://github.com/catalystui/ccsc/blob/main/Catalyst.CCSC/Catalyst.CCSC.Tests/Programs/PrimitiveControlFlow.cs) | Arithmetic, operators, branching, and loops. |
| [Procedures.cs](https://github.com/catalystui/ccsc/blob/main/Catalyst.CCSC/Catalyst.CCSC.Tests/Programs/Procedures.cs) | Function calls, recursion, and native interoperability. |
| [Memory.cs](https://github.com/catalystui/ccsc/blob/main/Catalyst.CCSC/Catalyst.CCSC.Tests/Programs/Memory.cs) | Pointers, references, indirect storage, and stack allocation. |
| [HelloWorld.cs](https://github.com/catalystui/ccsc/blob/main/Catalyst.CCSC/Catalyst.CCSC.Tests/Programs/HelloWorld.cs) | Native output through the C standard library. |
| [HelloWorldWindows.cs](https://github.com/catalystui/ccsc/blob/main/Catalyst.CCSC/Catalyst.CCSC.Tests/Programs/HelloWorldWindows.cs) | Native Windows output without C runtime initialization. |

Run the verification suite from the repository root.

```powershell
dotnet run --project Catalyst.CCSC/Catalyst.CCSC.Tests -c Release
```

The suite checks diagnostics, reads generated LLVM IR back in, verifies 32-bit and 64-bit layouts and runs linked programs on the host. A successful cross-compilation alone cannot confirm native behavior.

Native tests need a host C compiler. Set `CC` to select one. Windows tests can discover the Visual Studio tools automatically. Use the Automatic test platform in Rider. Floating-point remainder can require `-lm` on Linux. See [Getting Started](../getting-started/index.md) for build requirements.
