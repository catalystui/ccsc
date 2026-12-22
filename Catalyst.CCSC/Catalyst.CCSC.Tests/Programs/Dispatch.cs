using System;
using System.Threading;

internal struct Buffer {

    internal int First;

    internal int Second;

    internal int Count;

}

internal sealed class Channel {

    internal Buffer Queue;

    internal int Limit;

    internal int Total;

    internal int State;

    internal int Payload;

    internal void Add() {
        for (int i = 0; i < Limit; i++) {
            lock (this) {
                lock (this) {
                    Total++;
                }
            }
        }
    }

    internal void Consume() {
        bool done = false;
        while (!done) {
            lock (this) {
                while (State == 0) {
                    Monitor.Wait(this);
                }
                if (State == 1) {
                    Total += Payload;
                    State = 0;
                    Monitor.Pulse(this);
                } else if (State == 2) {
                    done = true;
                }
            }
        }
    }

    internal void Arrive() {
        lock (this) {
            Total++;
            Monitor.PulseAll(this);
            while (State == 0) {
                Monitor.Wait(this);
            }
            Total++;
        }
    }

    internal void Drain() {
        while (true) {
            lock (this) {
                while (Queue.Count == 0 && State == 0) {
                    Monitor.Wait(this);
                }
                if (Queue.Count == 0 || State == 2) {
                    return;
                }
                if (Queue.First != Total) {
                    Payload++;
                }
                Total++;
                Queue.First = Queue.Second;
                Queue.Count--;
                Monitor.Pulse(this);
            }
        }
    }

    internal void Leave() {
        lock (this) {
            Total++;
            return;
        }
    }

    internal int Read() => Total;

    internal void Double() {
        Total = Limit * 2;
    }

}

public static class Dispatch {

    public static int Contend(int n) {
        Channel c = new Channel { Limit = n };
        ThreadStart run = c.Add;
        Thread a = new(run);
        Thread b = new(run);
        a.Start();
        b.Start();
        for (int i = 0; i < n; i++) {
            if (Monitor.TryEnter(c)) {
                c.Total++;
                Monitor.Exit(c);
            } else {
                Monitor.Enter(c);
                c.Total++;
                Monitor.Exit(c);
            }
        }
        b.Join();
        a.Join();
        return c.Total;
    }

    public static int Pump(int n) {
        Channel c = new Channel();
        Channel alias = c;
        Channel receiver = alias;
        Thread worker = new(receiver.Consume);
        worker.Start();
        int i = 0;
        while (i <= n) {
            lock (alias) {
                while (c.State != 0) {
                    Monitor.Wait(receiver);
                }
                c.Payload = i & 7;
                c.State = i == n ? 2 : 1;
                Monitor.Pulse(c);
                i++;
            }
        }
        worker.Join();
        return c.Total;
    }

    // A negative count closes admission and cancels pending work.
    public static int Bounded(int count) {
        Channel c = new Channel();
        Thread worker = new(c.Drain);
        worker.Start();
        int n = count < 0 ? -count : count;
        for (int i = 0; i < n; i++) {
            lock (c) {
                while (c.Queue.Count == 2) {
                    Monitor.Wait(c);
                }
                if (c.Queue.Count == 0) {
                    c.Queue.First = i;
                } else {
                    c.Queue.Second = i;
                }
                c.Queue.Count++;
                Monitor.Pulse(c);
            }
        }
        lock (c) {
            c.State = count < 0 ? 2 : 1;
            Monitor.PulseAll(c);
        }
        worker.Join();
        if (c.Payload != 0 || count >= 0 && c.Queue.Count != 0) {
            return -1;
        }
        return c.Total + c.Queue.Count;
    }

    public static int Broadcast() {
        Channel c = new Channel();
        Thread a = new(c.Arrive);
        Thread b = new(c.Arrive);
        a.Start();
        b.Start();
        lock (c) {
            while (c.Total != 2) {
                Monitor.Wait(c);
            }
            c.State = 1;
            Monitor.PulseAll(c);
        }
        a.Join();
        b.Join();
        return c.Total;
    }

    public static int Choose(int n) {
        Channel c = new Channel { Limit = n };
        ThreadStart invoke = c.Double;
        Thread t = new(invoke);
        Thread u = new(c.Double);
        if (n < 0) {
            invoke();
        } else {
            t.Start();
            if (n == 0) {
                t.Join(-1);
            } else {
                t.Join();
            }
        }
        u.Start();
        u.Join();
        Func<int> read = c.Read;
        return t != u && !t.IsAlive && !u.IsAlive && Thread.CurrentThread.IsAlive ? read() : -1;
    }

    private static void Barrier() => Thread.MemoryBarrier();

    public static int Forward() {
        Thread worker = new(static () => Barrier());
        worker.Start();
        worker.Join();
        Channel c = new Channel();
        Thread second = new(c.Leave);
        second.Start();
        c.Leave();
        second.Join();
        return c.Total;
    }

    public static int Narrow(int n) {
        byte a = 0;
        short b = 0;
        Volatile.Write(ref a, (byte) n);
        Volatile.Write(ref b, (short) n);
        Thread.MemoryBarrier();
        return Interlocked.Exchange(ref a, 0) + Interlocked.CompareExchange(ref b, 0, (short) n);
    }

}
