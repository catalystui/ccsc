#nullable enable
using System.Threading;

internal sealed class Work {

    internal int Count;

    internal int Result;

    internal Work? Next;

    internal void Transfer() {
        Result = Count * 2;
    }

    internal void Traverse() {
        Result = Read(Next);
    }

    private static int Read(Work? node) => node == null ? 0 : node.Count + Read(node.Next);

    internal void Increment() {
        for (int i = 0; i < Count; i++) {
            Interlocked.Increment(ref Result);
        }
    }

}

public static class Threads {

    private static int count;

    private static long wide;

    private static void Step() => Interlocked.Increment(ref count);

    private static void Nested() {
        ThreadStart step = Step;
        Thread t = new(step);
        t.Start();
        t.Join();
    }

    public static int Repeat(int n) {
        Volatile.Write(ref count, 0);
        for (int i = 0; i < n; i++) {
            Thread t = new Thread(Nested);
            t.Start();
            ThreadStart action = Step;
            action();
            t.Join();
        }
        return Volatile.Read(ref count);
    }

    public static int Transfer(int n) {
        Work work = new Work { Count = n };
        Thread t = new Thread(work.Transfer);
        t.Start();
        t.Join();
        return Thread.CurrentThread != t ? work.Result : -1;
    }

    public static int Graph(int n) {
        Work leaf = new Work { Count = n };
        Work root = new Work { Next = leaf };
        Thread t = new Thread(root.Traverse);
        t.Start();
        int original = leaf.Count;
        t.Join();
        return original + root.Result;
    }

    public static int Pair(int n) {
        Work a = new Work { Count = n };
        Work b = new Work { Count = n + 1 };
        Thread first = new(a.Transfer);
        Thread second = new(b.Transfer);
        first.Start();
        second.Start();
        second.Join();
        first.Join();
        return a.Result + b.Result;
    }

    public static int Shared(int n) {
        Work work = new Work { Count = n };
        Thread first = new Thread(work.Increment);
        Thread second = new Thread(work.Increment);
        first.Start();
        second.Start();
        work.Increment();
        first.Join();
        second.Join();
        return work.Result;
    }

    public static long Atomic(long value) {
        Interlocked.Exchange(ref wide, value);
        long before = Interlocked.CompareExchange(ref wide, 7, value);
        Interlocked.MemoryBarrier();
        return before + Interlocked.Add(ref wide, 3);
    }

    public static int Private(int n) {
        Work gate = new Work();
        lock (gate) {
            return n + 1;
        }
    }

}
