internal abstract class Operation {

    public int X;

    public abstract int Apply(int y);

    public virtual int Value { get => X; set => X = value; }

    public virtual int this[int i] { get => Value + i; set => Value = value - i; }

    public int Read(int y) => Apply(y);

    public int Hidden() => X;

}

internal class Addition : Operation {

    public int Y;

    public override int Apply(int y) => X + Y + y;

    public override int Value { get => base.Value + Y; set => base.Value = value + 1; }

    public new int Hidden() => Y;

}

internal sealed class Twice : Addition {

    public sealed override int Apply(int y) => base.Apply(y) * 2;

    public override int this[int i] { get => base[i] * 3; set => base[i] = value + 4; }

}

internal class Difference : Operation {

    public override int Apply(int y) => X - y;

}

internal abstract class Parent {

    protected int state = 11;

    public int Stamp;

    public int Field;

    protected Parent(int input) {
        Stamp = Observe();
        Field = input;
    }

    protected abstract int Observe();

    public int Original() => Field;

}

internal class Child : Parent {

    private int offset = 7;

    public new int Field;

    public Child(int x, int y) : this(x) { Field += y; }

    private Child(int x) : base(x + 1) { Field = x; }

    protected override int Observe() => state + offset + Field;

}

internal class Slot {

    public virtual int Number() => 1;

}

internal class HiddenSlot : Slot {

    public new virtual int Number() => 2;

}

internal class FinalSlot : HiddenSlot {

    public sealed override int Number() => 3;

}

internal sealed class Further : FinalSlot { }

internal struct View {

    public Operation Item;

}

internal sealed class Box {

    public int X;

}

internal abstract class Maker {

    public abstract Box Make(int n);

    public abstract Box Same(Box input);

    public abstract void Save(Box input);

    public Box Child;

}

internal sealed class Keep : Maker {

    public override Box Make(int n) => new Box { X = n };

    public override Box Same(Box input) => input;

    public override void Save(Box input) { Child = input; }

}

internal sealed class Ignore : Maker {

    public override Box Make(int n) => new Box { X = n + 1 };

    public override Box Same(Box input) => input;

    public override void Save(Box input) { }

}

internal class Seed {

    public int X;

    public Seed() { X = 7; }

    public virtual int Current { get; set; }

}

internal sealed class Seedling : Seed {

    public override int Current { get; set; }

}

public static class Inheritance {

    private static Box Pass(Maker m, int x) => m.Make(x);

    private static void Store(Maker m, Box input) => m.Save(input);

    public static int Implicit(int x, int y) {
        Seed a = new Seedling { Current = x };
        a.Current += y;
        return a.X + a.Current;
    }

    public static int Ownership(int x, int y) {
        Maker m = x > y ? new Keep() : new Ignore();
        Box b = Pass(m, x);
        Store(m, b);
        Box other = new Box { X = y };
        Box child = m.Child;
        return m.Same(b) == b && child != null ? child.X + other.X : b.X;
    }

    public static int Hiding(int x, int y) {
        HiddenSlot value = x > y ? new Further() : new FinalSlot();
        Slot first = value;
        return first.Number() * x + value.Number() * y;
    }

    public static int Reassign(int x, int y) {
        Operation a = new Difference { X = x };
        View v = new View { Item = a };
        View saved = v;
        for (int i = 0; i < 32; i++) {
            if (i == (x & 15)) {
                a = new Twice { X = x, Y = y };
            }
            v.Item = a;
        }
        Operation old = saved.Item;
        return old != null && old != a ? old.Apply(y) + a.Apply(x) : -1;
    }

    private static int Invoke(Operation value, int x) => value.Apply(x);

    private static Operation Create(int x, int y) => x > y ? new Addition { X = x, Y = y } : new Difference { X = x };

    public static int Add(int x, int y) {
        Operation a = new Addition { X = x, Y = y };
        return a.Apply(0);
    }

    public static int Dispatch(int x, int y) {
        Operation a = x > y ? new Twice { X = x, Y = y } : new Difference { X = y };
        a[2] += x;
        return a.Read(y) + a[3] + Invoke(a, x);
    }

    public static int Identity(int x, int y) {
        Addition a = new Twice { X = x, Y = y };
        Operation b = a;
        b.X += y;
        return a == b ? a.Hidden() + b.Hidden() + a.Apply(x) : 0;
    }

    public static int Construct(int x, int y) {
        Child child = new Child(x, y);
        Parent parent = child;
        return child.Field + parent.Original() + parent.Stamp;
    }

    public static int Factory(int x, int y) {
        Operation a = Create(x, y);
        return Invoke(a, y);
    }

}
