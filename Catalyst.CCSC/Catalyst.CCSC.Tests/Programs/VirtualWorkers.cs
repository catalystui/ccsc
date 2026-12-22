using System.Threading;

interface IWork {

    void Run();
    void Sync();

}

abstract class Work : IWork {

    public int X;

    public abstract void Run();

    public abstract void Sync();

}

sealed class First : Work {

    public override void Run() { X += 3; }

    public override void Sync() { lock (this) { X += 3; } }

}

sealed class Second : Work {

    public override void Run() { X += 7; }

    public override void Sync() { lock (this) { X += 7; } }

}

sealed class Worker<T> {

    public T Value;

    public T Saved;

    public void Copy() {
        Saved = Value;
    }

}

public static class VirtualWorkers {

    public static int GenericCapture(int n) {
        Worker<int> worker = new Worker<int> { Value = n };
        Thread t = new(worker.Copy);
        t.Start();
        t.Join();
        return worker.Saved;
    }

    public static int Inherited(int n) {
        First derived = new First { X = n };
        Work alias = derived;
        Thread t = new(alias.Sync);
        t.Start();
        lock (derived) {
            derived.X++;
        }
        t.Join();
        return derived.X;
    }

    public static int InterfaceCapture(int n) {
        Work saved = n > 0 ? new First() : new Second();
        IWork selected = saved;
        Thread t = new(selected.Run);
        selected = new First();
        t.Start();
        t.Join();
        return saved.X;
    }

    public static int Capture(int n) {
        Work w = n > 0 ? new First() : new Second();
        Work saved = w;
        Thread t = new(w.Run);
        w = new First();
        t.Start();
        t.Join();
        return saved.X + w.X * 10;
    }

    public static int InterfaceMonitor(int n) {
        Work saved = n > 0 ? new First() : new Second();
        IWork alias = saved;
        Thread t = new(alias.Sync);
        t.Start();
        lock (saved) {
            saved.X++;
        }
        t.Join();
        return saved.X;
    }

    public static int MonitorAlias(int n) {
        Work w = n > 0 ? new First() : new Second();
        Work saved = w;
        Thread t = new(w.Sync);
        t.Start();
        lock (saved) {
            saved.X++;
        }
        t.Join();
        saved.Sync();
        return w.X;
    }

}
