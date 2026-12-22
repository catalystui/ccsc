internal readonly struct Vector2 {

    public int X { get; }

    public int Y { get; }

    public Vector2(int x, int y) {
        X = x;
        Y = y;
    }

    public Vector2(int x) : this(x, x) { }

    public int LengthSquared => X * X + Y * Y;

    public static Vector2 operator +(Vector2 a, Vector2 b) => new(a.X + b.X, a.Y + b.Y);

    public static implicit operator Vector2(int n) => new(n);

    public static explicit operator int(Vector2 v) => v.LengthSquared;

}

internal class Box {

    public int X { get; set; } = 1;

    public int Trace;

    public ref int Slot => ref Trace;

    public int Amount { get; set => field = value + 1; }

    public int Mark(int digit) {
        Trace = Trace * 10 + digit;
        return digit;
    }

    public Box Receiver() {
        Mark(1);
        return this;
    }

    public int this[int i, int j] {
        get => X + Mark(4) + i + j;
        set => X = value + Mark(6);
    }

    public int this[int i] {
        get => X + i;
        set => X = value - i;
    }

}

internal struct Flag {

    public int Value { get; init; }

    public static bool operator true(Flag f) => f.Value != 0;

    public static bool operator false(Flag f) => f.Value == 0;

    public static Flag operator &(Flag a, Flag b) => b;

}

internal struct Counter {

    public int N;

    public int Next => ++N;

}

internal class Container {

    public Box Child { get; } = new();

}

public static class Members {

    public static int Order(int x, int y) {
        Box b = new() { X = x };
        b.Receiver()[j: b.Mark(2), i: b.Mark(3)] += b.Mark(5) + y;
        return b.X ^ b.Trace;
    }

    public static int Condition(int x, int y) {
        Flag a = new() { Value = x };
        if (a && new Flag { Value = ++y }) {
            return y;
        }
        return ~y;
    }

    private static int Copy(in Counter counter) => counter.Next + counter.N;

    public static int Aliases(int x, int y) {
        Box b = new() { Amount = x };
        ref int slot = ref b.Slot;
        slot = y;
        Counter counter = new() { N = x };
        return b.Trace + b.Amount + Copy(in counter) + counter.N;
    }

    public static int Nested(int x, int y) {
        Container c = new();
        Box b = c.Child;
        if (b == null) {
            return 0;
        }
        return b.X + x + y;
    }

    public static int Calculate(int x, int y) {
        Vector2 v = new(x, y);
        v += 3;
        return (int) v;
    }

    public static int Primitive(int x, int y) => (x + 3) * (x + 3) + (y + 3) * (y + 3);

    public static int Update(int x, int y) {
        Box b = new();
        b[x] += y;
        return b.X++;
    }

}
