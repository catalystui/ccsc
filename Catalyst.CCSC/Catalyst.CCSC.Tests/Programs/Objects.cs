internal sealed class Cell {

    public int Value;

    public long Tag;

}

internal sealed class Token { }

public static class Objects {

    private static readonly Token First = new();

    private static readonly Token Second = new();

    private static int Advance(ref int n) => ++n;

    [CCSC.NativeExport("eliminate")]
    public static int Eliminate() {
        new Cell();
        return 23;
    }

    [CCSC.NativeExport("effects")]
    public static int Effects() {
        int n = 0;
        Cell unused = new Cell { Value = Advance(ref n), Tag = Advance(ref n) };
        new Cell { Value = Advance(ref n) };
        return n;
    }

    [CCSC.NativeExport("scalars")]
    public static long Scalars(int n) {
        Cell cell = new Cell { Tag = n };
        cell.Value += n;
        return cell.Tag + cell.Value;
    }

    private static Cell Make(int n) {
        Cell result = new Cell();
        Cell alias = result;
        alias.Value = n;
        return alias;
    }

    private static Cell Choose(bool first, Cell a, Cell b) => first ? a : b;

    private static Token Shared() => First;

    private static Cell Forward(int n) => Make(n);

    private static int Bump(Cell cell) => ++cell.Value;

    private static bool Same(Cell a, Cell b) => a == b;

    private static bool Same(Token a, Token b) => a == b;

    [CCSC.NativeExport("frame")]
    public static int Frame(int n) {
        Cell a = new Cell { Value = n };
        Cell alias = a;
        Bump(alias);
        return a.Value;
    }

    [CCSC.NativeExport("region")]
    public static int Region(int n) {
        Cell a = Forward(n);
        Cell b = Make(n + 1);
        Cell selected = Choose(n > 0, a, b);
        Bump(selected);
        if (Same(a, b)) return -100;
        if (Same(selected, a)) return a.Value;
        return b.Value;
    }

    [CCSC.NativeExport("singletons")]
    public static bool Singletons() => Same(Shared(), First) && !Same(First, Second);

    [CCSC.NativeExport("repeat")]
    public static int Repeat(int n) {
        int sum = 0;
        for (int i = 0; i < n; i++) {
            Cell a = Make(i);
            if (i == 1) continue;
            sum += Bump(a);
            if (i == 3) break;
        }
        return sum;
    }

    [CCSC.NativeExport("reset")]
    public static int Reset(int n) {
        int sum = 0;
        while (n-- > 0) {
            Cell cell = new Cell();
            sum += Bump(cell);
        }
        return sum;
    }

    [CCSC.NativeExport("ordered")]
    public static long Ordered() {
        int n = 1;
        Cell cell = new Cell { Tag = Advance(ref n), Value = Advance(ref n) };
        return cell.Tag * 10 + cell.Value;
    }

    private static int Nested(Cell outer, int depth) {
        Cell inner = Make(depth);
        if (Same(inner, outer)) return -100;
        if (depth == 0) return Bump(outer);
        return Nested(inner, depth - 1) + outer.Value;
    }

    [CCSC.NativeExport("nested")]
    public static int Reentrant() => Nested(Make(5), 2);

}
