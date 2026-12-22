internal abstract class Op {

    public abstract int Run(int x, int y);

}

internal class Sum : Op {

    public override int Run(int x, int y) => x + y;

}

internal sealed class Plus : Sum {

    public override int Run(int x, int y) => base.Run(x, y);

}

internal sealed class Product : Op {

    public override int Run(int x, int y) => x * y;

}

internal sealed class Minus : Op {

    public override int Run(int x, int y) => x - y;

}

internal class Node {

    public int Value;

}

internal abstract class Provider {

    public abstract Node Get(Node old);

}

internal sealed class Fresh : Provider {

    public override Node Get(Node old) => new Node { Value = 7 };

}

internal sealed class Borrow : Provider {

    public override Node Get(Node old) => old;

}

public static class Polymorphism {

    private static Op Make() => new Plus();

    private static Op Select(bool flag) => flag ? new Product() : new Plus();

    private static int Apply(Op op, int x, int y) => op.Run(x, y);

    public static int Exact(int x, int y) => Make().Run(x, y);

    public static int Either(int x, int y) => Apply(Select(x > y), x, y);

    public static int Other(int x, int y) => new Minus().Run(x, y);

    private static bool Choose(ref int value) {
        value++;
        return value > 0;
    }

    public static int Once(int x, int y) {
        Op selected = Select(Choose(ref x));
        x += y;
        return Apply(selected, x, y);
    }

    public static int Multi(int x, int y) {
        Op selected = new Minus();
        if (x > 0) {
            selected = new Product();
        } else if (y > 0) {
            selected = new Plus();
        }
        return selected.Run(x, y);
    }

    public static int Mixed(int x, int y) {
        Provider p = x > y ? new Fresh() : new Borrow();
        Node old = new Node { Value = x };
        Node result = p.Get(old);
        result.Value += y;
        return result == old ? old.Value : result.Value - old.Value;
    }

    public static int History(int x, int y) {
        Node saved = null;
        int total = 0;
        for (int i = 0; i < (x & 255); i++) {
            Node current = new Node { Value = i };
            if (i == (y & 31)) saved = current;
            if (saved != null) total += saved.Value + current.Value;
        }
        return total;
    }

}
