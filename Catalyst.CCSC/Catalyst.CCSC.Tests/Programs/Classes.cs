sealed class Point {

    public int X, Y;

    public Point(int x, int y) {
        X = x;
        Y = y;
    }

}

struct Pair {

    public int X, Y;

}

class Counter {

    public int Value;

    public void Increment() {
        Value++;
    }

}

class Empty { }

class Snapshot {

    public int Value;

    public Snapshot(ref int value) {
        Value = value;
    }

}

class Envelope {

    public Counter Child;

}

struct Holder {

    public Counter Item;

}

sealed class Record {

    public Pair Data;

    public int Trace = 1;

    public int Extra { get; set; }

    public Record(int n) {
        Data.X = n;
        Trace = Trace * 10 + 2;
    }

    public Record(int x, int y) : this(x) {
        Data.Y = y;
        Trace = Trace * 10 + 3;
    }

    public int this[int i] {
        get => Data.X + i;
        set => Data.X = value - i;
    }

}

public static class Classes {

    private static int Read(Point p) {
        if (p == null) {
            return 0;
        }
        return p.X;
    }

    private static int Relay(Point p) => Read(p);

    public static int Guard(int x, int y) {
        Point p = x < 0 ? null : Create(x, y);
        Point q = p is not null ? p : Forward(y, x);
        return q.Y + Relay(p) + Relay(null) + (p is null || p.X == y ? 7 : 9);
    }

    public static int Composition(int x, int y) {
        Record r = new(x, y) { Extra = x + y };
        r[x] += y;
        Holder a = new Holder { Item = new Counter { Value = r.Trace } };
        Holder b = a;
        Counter item = b.Item;
        if (item != null) {
            item.Increment();
        }
        return r[x] + r.Extra + r.Data.Y + (a.Item == item && item != null ? item.Value : 0);
    }

    public static int Copies(int x, int y) {
        Counter node = new Counter();
        Holder a = new Holder();
        a.Item = node;
        Holder b = a;
        b.Item.Value = x;
        Envelope box = new() { Child = new Counter { Value = y } };
        return a.Item.Value + box.Child.Value;
    }

    public static int Effects(int x, int y) {
        Record a = new(x++) { Extra = ++x };
        Record b = new(y++) { Extra = ++y };
        Record c = x > y ? a : b;
        c.Extra++;
        return (a != b && c == a ? x : y) + a.Extra + b.Extra + c.Trace;
    }

    public static int Primitive(int x, int y) => x + y;

    public static int Structure(int x, int y) {
        Pair p = new Pair { X = x, Y = y };
        return p.X + p.Y;
    }

    public static int Add(int x, int y) {
        Point p = new(x, y);
        return p.X + p.Y;
    }

    public static int Count(int x, int y) {
        Counter counter = new();
        for (int i = 0; i < (x & 255); i++) {
            counter.Increment();
        }
        return counter.Value;
    }

    static Point Create(int x, int y) => new Point(x, y);

    static Point Forward(int x, int y) => Create(x, y);

    public static int Factory(int x, int y) {
        Point p = Forward(x, y);
        return p.X + p.Y;
    }

    public static int Alias(int x, int y) {
        Counter a = new();
        Counter b = a;
        b.Value = x;
        return a.Value;
    }

    public static int SnapshotValue(int x, int y) {
        Snapshot s = new(ref x);
        x += y;
        return s.Value;
    }

    public static int Ordered(int x, int y) {
        Point p = new(y: ++x, x: ++x);
        Point a = new(++y, ++y);
        Point b = new(++y, ++y);
        return a == b ? 0 : p.X - p.Y + y;
    }

    public static int Different(int x, int y) {
        Empty a = new();
        Empty b = new();
        return a == b ? 1 : 0;
    }

    public static int Repeated(int x, int y) {
        int total = 0;
        for (int i = 0; i < (x & 31); i++) {
            Point p = new(i, y);
            total += p.X + p.Y;
        }
        return total;
    }

}
