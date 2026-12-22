internal sealed class Node {

    internal int Value;

    internal Node Next;

}

internal sealed class Parent {

    internal Node Item;

}

internal struct Holder {

    internal Node Child;

}

public static class Automatic {

    private static Node Child(int value) {
        Parent parent = new() { Item = new Node { Value = value } };
        return parent.Item;
    }

    private static Node Forward(int value) => Child(value);

    public static int Extract(int x, int y) {
        Node first = Forward(x);
        Node second = Forward(y);
        second.Value++;
        return first == second ? 0 : first.Value + second.Value;
    }

    private static Node Choose(Node existing, bool fresh) {
        if (fresh) {
            return new Node { Value = 12 };
        }
        return existing;
    }

    public static int Select(int x, int y) {
        Node a = new() { Value = x };
        Node b = Choose(a, y > 0);
        b.Value += y;
        return a.Value + (a == b ? 1 : b.Value);
    }

    public static int Replace(int x, int y) {
        Node a;
        if (x > y) {
            a = new Node { Value = x };
        } else {
            a = new Node { Value = y };
        }
        Node b = a;
        Node c = b;
        a = new Node { Value = y };
        c.Value += x;
        return b.Value - a.Value;
    }

    public static int Share(int x, int y) {
        Node n = Child(x);
        Parent a = new() { Item = n };
        Parent b = new() { Item = n };
        Holder h = new() { Child = n };
        Holder copy = h;
        n.Value += y;
        return a.Item == b.Item && b.Item == copy.Child ? n.Value : 0;
    }

    public static int Recurse(int x, int y) {
        Node n = Child(y);
        if ((x & 7) == 0) {
            return n.Value;
        }
        return Recurse(x - 1, y + 1) + n.Value;
    }

    public static int Cycle(int x, int y) {
        Node a = new() { Value = x };
        Node b = new() { Value = y, Next = a };
        a.Next = b;
        Node alias = b.Next;
        a = null;
        return alias != null && alias.Next == b ? alias.Value + b.Value : 0;
    }

}
