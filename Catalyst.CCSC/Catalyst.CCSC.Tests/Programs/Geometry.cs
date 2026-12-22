internal readonly struct Point {

    public int X { get; }

    public int Y { get; }

    public Point(int x, int y) {
        X = x;
        Y = y;
    }

    public int this[int i] => i == 0 ? X : Y;

    public static Point operator +(Point a, Point b) => new(a.X + b.X, a.Y + b.Y);

    public static Point operator -(Point a, Point b) => new(a.X - b.X, a.Y - b.Y);

    public static Point operator -(Point a) => new(-a.X, -a.Y);

    public static Point operator ++(Point a) => a + new Point(1, 1);

    public static int operator *(Point a, Point b) => a.X * b.X + a.Y * b.Y;

    public int Cross(Point other) => X * other.Y - Y * other.X;

}

internal struct Step {

    public int Value;

    public void operator +=(int delta) => Value += delta;

    public void operator ++() => ++Value;

}

internal readonly struct Matrix {

    private readonly Point first;

    private readonly Point second;

    public Matrix(Point a, Point b) {
        first = a;
        second = b;
    }

    public static Point operator *(Matrix m, Point p) => new(m.first * p, m.second * p);

    public int Determinant => first.Cross(second);

}

internal class Cell {

    private int value;

    public Cell(int n) => value = n;

    public ref int Slot => ref value;

    public ref int this[int unused] => ref Slot;

    public ref readonly int View => ref Slot;

    public static Cell Fresh => new(7);

}

internal class Snapshot {

    public Cell Value { get; }

    public Snapshot(int n) => Value = new Cell(n);

}

internal class Holder {

    public Cell Item { get; set; }

}

internal class Scratch {

    public int Value { get; set; }

}

internal struct Weight {

    public Cell Data;

    public Weight(int n) => Data = new Cell(n);

    public int Read() {
        Cell c = Data;
        return c == null ? 0 : c.View;
    }

    public static Change operator +(Weight a, int b) => new(a.Read() + b);

    public static implicit operator Weight(Change c) => new(c.Read() ^ 7);

}

internal struct Change {

    private Cell data;

    public Change(int n) => data = new Cell(n);

    public int Read() {
        Cell c = data;
        return c == null ? 0 : c.View;
    }

}

internal class ScaleBox {

    public Weight Value { get; set; }

}

internal struct Scale {

    public Weight Value { get; set; }

    public Weight this[int index] {
        get => Value;
        set => Value = value;
    }

}

internal readonly struct Real {

    public double Value { get; }

    public Real(double value) => Value = value;

    public static Real operator +(Real a, Real b) => new(a.Value + b.Value);

    public static Real operator *(Real a, Real b) => new(a.Value * b.Value);

    public static Real operator /(Real a, Real b) => new(a.Value / b.Value);

    public static Real operator %(Real a, Real b) => new(a.Value % b.Value);

}

internal readonly struct FloatPair {

    public float A { get; }

    public float B { get; }

    public FloatPair(float a, float b) {
        A = a;
        B = b;
    }

    public float Ratio => A / B;

    public float Residual => A % B;

    public float Norm => A * A + B * B;

}

public static class Geometry {

    public static int Dot(int x, int y) => new Point(x, y) * new Point(y, x);

    public static int Cross(int x, int y) => new Point(x, y).Cross(new Point(y, x));

    public static int Distance(int x, int y) {
        Point delta = new Point(x, y) - new Point(3, 5);
        return delta * delta;
    }

    public static int Transform(int x, int y) {
        Matrix m = new(new Point(2, -3), new Point(4, 5));
        Point p = m * new Point(x, y);
        return p.X + p.Y;
    }

    public static int Direct(int x, int y) => (2 * x - 3 * y) + (4 * x + 5 * y);

    public static int NestedTransform(int x, int y) {
        Point p = new(x, y);
        Matrix m = new(p, -p);
        return (m * (m * p))[x & 1];
    }

    public static int Orientation(int x, int y) {
        Matrix m = new(new Point(x, y), new Point(y, 1));
        return m.Determinant < 0 ? -1 : m.Determinant > 0 ? 1 : 0;
    }

    public static int Advance(int x, int y) {
        Step step = new() { Value = x };
        step += y;
        ++step;
        return step.Value;
    }

    public static int Copy(int x, int y) {
        Point p = new(x, y);
        Point old = p++;
        return old * p;
    }

    private static ref int Forward(Cell c) => ref c[0];

    private static ref int Again(Cell c) => ref Forward(c);

    public static int Borrow(int x, int y) {
        Cell c = new(x);
        ref int n = ref Again(c);
        n += y;
        return c.View;
    }

    private static void Publish(Holder owner, Cell replacement) => owner.Item = replacement;

    private static Snapshot Capture(int n) => new(n);

    public static int Snapshots(int x, int y) {
        Snapshot a = Capture(x);
        Snapshot b = Capture(y);
        Cell first = a.Value;
        Cell second = b.Value;
        if (first == null || second == null) {
            return 0;
        }
        return first.View - second.View;
    }

    public static int Share(int x, int y) {
        Holder h = new() { Item = new Cell(x) };
        Cell old = h.Item;
        Publish(h, new Cell(y));
        Cell next = h.Item;
        if (old == null || next == null) {
            return 0;
        }
        next.Slot += 3;
        return old.View ^ next.View;
    }

    private static Weight Build(int n, int seed) {
        for (int i = 0; i < n; i++) {
            Scratch scratch = new();
            scratch.Value = seed + i;
            seed ^= scratch.Value;
        }
        return new Weight(seed);
    }

    public static int Separate(int x, int y) => Build(x & 31, y).Read();

    public static int ReplaceValue(int x, int y) {
        ScaleBox box = new() { Value = new Weight(x) };
        Weight before = box.Value;
        box.Value += y;
        return before.Read() ^ box.Value.Read();
    }

    public static int Compound(int x, int y) {
        Scale holder = new() { Value = new Weight(x) };
        Weight old = holder.Value;
        holder[0] += y;
        Weight first = holder.Value;
        holder.Value += x;
        return old.Read() + first.Read() * 3 + holder.Value.Read() * 11;
    }

    public static int Retain(int x, int y) => History(x & 15, y);

    private static int History(int count, int seed) {
        Scale scale = new() { Value = new Weight(seed) };
        Weight saved = scale.Value;
        for (int i = 0; i < count; i++) {
            if ((i & 7) == 0) {
                saved = scale.Value;
            }
            scale[0] += i;
        }
        return saved.Read() ^ scale.Value.Read();
    }

    public static int Stress(int n, int seed) => History(n, seed) + ReplaceMany(n, seed);

    public static int Replace(int x, int y) => ReplaceMany(x & 15, y);

    private static int ReplaceMany(int count, int y) {
        Cell current = Cell.Fresh;
        Cell saved = current;
        for (int i = 0; i < count; ++i) {
            if ((i & 3) == 0) {
                saved = current;
            }
            current = Cell.Fresh;
            current.Slot += y + i;
        }
        return saved.View ^ current.View;
    }

    public static double Divide(double x, double y) => (new Real(x) / new Real(y)).Value;

    public static double Residue(double x, double y) => (new Real(x) % new Real(y)).Value;

    public static double ProductSum(double x, double y) => (new Real(x) * new Real(y) + new Real(x)).Value;

    public static double Compare(double x, double y) => new Real(x).Value < new Real(y).Value ? x : y;

    public static float Ratio(float x, float y) => new FloatPair(x, y).Ratio;

    public static float Residual(float x, float y) => new FloatPair(x, y).Residual;

    public static float Norm(float x, float y) => new FloatPair(x, y).Norm;

}
