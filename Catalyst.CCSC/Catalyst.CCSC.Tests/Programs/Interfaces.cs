interface IOperation {

    int Run(int x, int y);

}

interface ILeft : IOperation { }
interface IRight : IOperation { }
interface IBoth : ILeft, IRight { }

abstract class Arithmetic : IBoth {

    public abstract int Run(int x, int y);

}

sealed class Plus : Arithmetic {

    public override int Run(int x, int y) => x + y;

}

sealed class Product : IOperation {

    public int Run(int x, int y) => x * y;

}

sealed class Minus : IOperation {

    public int Run(int x, int y) => x - y;

}

interface IRead {

    int Value { get; }
    int this[int index] { get; set; }
    int F();

}

interface IWrite {

    int Value { set; }
    int F();

}

sealed class Cell : IRead, IWrite {

    public int Value { get; set; }

    public int this[int index] { get => Value + index; set => Value = value - index; }

    public int F() => 11;
    int IRead.F() => 3;
    int IWrite.F() => 7;

}

struct Pair : IOperation {

    public int Offset;

    public int Run(int x, int y) => x + y;

}

struct View {

    public IOperation Op;

}

sealed class Payload {

    public int Value { get; set; }

}

interface IProvider {

    Payload Get(Payload old);

}

sealed class Keep : IProvider {

    public Payload Get(Payload old) => old;

}

sealed class Replace : IProvider {

    public Payload Get(Payload old) => new Payload { Value = 7 };

}

class Parent : IOperation {

    public virtual int Run(int x, int y) => x + y;

}

class Derived : Parent {

    public sealed override int Run(int x, int y) => x - y;

}

sealed class Rebind : Derived, IOperation {

    int IOperation.Run(int x, int y) => x * y;

}

interface IOverload {

    int Weight { get; set; }
    int Call(int x);
    int Call(int x, int y);

}

class Original {

    public int Weight { get; set; }

    public int Call(int x) => x;

    public int Call(int x, int y) => x - y;

}

class ViaBase : Original, IOverload { }

sealed class Hidden : ViaBase {

    public new int Call(int x) => 0;

}

public static class Interfaces {

    private static int Recur(IOverload op, int x, int y, int n) {
        if (n == 0) {
            op.Weight = y;
            return op.Call(x) + op.Call(x, y) + op.Weight;
        }
        return Recur(op, x, y, n - 1);
    }

    public static int Overloads(int x, int y) => Recur(new Hidden(), x, y, x & 7);

    public static int Remap(int x, int y) {
        IOperation a = new Derived();
        IOperation b = new Rebind();
        return a.Run(x, y) + b.Run(x, y);
    }

    public static int Ownership(int x, int y) {
        IProvider provider = x > y ? new Keep() : new Replace();
        Payload original = new Payload { Value = x };
        Payload result = provider.Get(original);
        result.Value += y;
        return original == result ? original.Value : result.Value - original.Value;
    }

    private static IBoth Create() => new Plus();

    private static int Apply(IOperation op, int x, int y) => op.Run(x, y);

    private static IOperation Choose(bool flag) => flag ? new Product() : new Plus();

    public static int Direct(int x, int y) {
        IOperation op = new Plus();
        return op.Run(x, y);
    }

    public static int Factory(int x, int y) => Apply(Create(), x, y);

    public static int Either(int x, int y) => Apply(Choose(x > y), x, y);

    public static int Identity(int x, int y) {
        Cell c = new Cell();
        IRead r = c;
        IWrite w = c;
        w.Value = x;
        return r.Value;
    }

    public static int Explicit(int x, int y) {
        Cell c = new Cell();
        IRead r = c;
        IWrite w = c;
        r[y] = x;
        return r.F() * r[y] + w.F() + c.F();
    }

    public static int Diamond(int x, int y) {
        IBoth b = Create();
        ILeft l = b;
        IRight r = b;
        IOperation op = l;
        return op == r ? op.Run(x, y) : 0;
    }

    public static int Dynamic(int x, int y) {
        IOperation op = new Minus();
        if (x > 0) {
            op = new Product();
        } else if (y > 0) {
            op = new Plus();
        }
        View v = new View { Op = op };
        IOperation copy = v.Op;
        return copy != null ? copy.Run(x, y) : 0;
    }

    public static int Value(int x, int y) {
        Pair p = new Pair();
        Pair copy = p;
        copy.Offset = y;
        return p.Run(x, y) + p.Offset - copy.Offset;
    }

}
