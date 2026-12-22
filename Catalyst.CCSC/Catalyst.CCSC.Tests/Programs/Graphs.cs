#nullable enable

internal sealed class Node {

    public int Value;

    public Node? Next;

    public Node? Other;

}

internal sealed class Effect {

    public int Value;

    public Effect(int value, ref int count) {
        count++;
        Value = value;
    }

}

internal sealed class Container {

    public Node Child;

    public Container(Node child) => Child = child;

}

internal sealed class Frozen {

    public readonly Frozen? Left;

    public readonly Frozen? Right;

    public readonly Frozen Self;

    public readonly int Number;

    public Frozen(int number, Frozen? child) {
        Number = number;
        Left = child;
        Right = child;
        Self = this;
    }

}

public static class Graphs {

    private static readonly Frozen A = new Frozen(4, new Frozen(9, null));

    private static readonly Frozen B = new Frozen(4, new Frozen(9, null));

    [CCSC.NativeExport("frozen")]
    public static int StaticGraph() {
        Frozen? child = A.Left;
        if (A == B || child == null || child == B.Left || child != A.Right || child.Self != child || A.Self != A) {
            return -1;
        }
        return A.Number + child.Number;
    }

    private static Container Wrap(Node input) => new Container(input);

    private static Container ForwardWrap(Node input) => Wrap(input);

    private static Container WithChild(int n) => ForwardWrap(new Node { Value = n });

    private static Node? ReadNext(Node n) => n.Next;

    private static Node? Selected(int n) {
        Node result = new Node { Next = new Node { Value = 91 } };
        Node unrelated = new Node();
        for (int i = 0; i < n; i++) {
            unrelated.Next = new Node { Value = i };
        }
        return ReadNext(result);
    }

    [CCSC.NativeExport("wrapped")]
    public static int Wrapped(int n) {
        Container a = WithChild(n);
        Container b = WithChild(n + 1);
        Node? first = a.Child;
        Node? second = b.Child;
        Node? selected = Selected(n);
        if (first == null || second == null || selected == null || first == second || selected.Value != 91) {
            return -1;
        }
        Container alias = ForwardWrap(first);
        first.Value++;
        return alias.Child == first && second.Value == first.Value ? first.Value : -2;
    }

    private static Node Even(int n) => n <= 0 ? new Node { Next = new Node { Value = 42 } } : Odd(n - 1);

    private static Node Odd(int n) => n <= 0 ? Pair(37) : Even(n - 1);

    private static Node Recurse(int n) => n <= 0 ? Grow() : Recurse(n - 1);

    [CCSC.NativeExport("recursive_graph")]
    public static int RecursiveGraph(int n) {
        Node a = Even(n);
        Node b = Odd(n);
        Node? child = Recurse(n).Next;
        Node? x = a.Next;
        Node? y = b.Next;
        if (child == null || x == null || y == null || x == y || x == child || y == child) {
            return -1;
        }
        return x.Value * 100 + y.Value;
    }

    private static Node Grow() => new Node { Next = new Node() };

    private static Node Escape(bool b) {
        Node a = new Node();
        if (b) {
            return a;
        }
        return new Node();
    }

    private static void Set(Node parent, Node child) => parent.Next = child;

    private static void ForwardSet(Node parent, Node child) => Set(parent, child);

    private static Node Pair(int value) {
        Node parent = Escape(value > 0);
        Node child = new Node { Value = value };
        ForwardSet(parent, child);
        parent.Other = child;
        child.Next = parent;
        return parent;
    }

    private static Node Forward(int value) => Pair(value);

    private static Node? Interior(int value) => Forward(value).Next;

    private static Node Mixed(bool fresh, Node other) => fresh ? Forward(27) : other;

    [CCSC.NativeExport("graphs")]
    public static int Check(int value) {
        Node a = Grow();
        Node b = Grow();
        Node? child = a.Next;
        if (child == null || child == a || child == b.Next || a == b) {
            return -1;
        }
        Node first = Forward(value);
        Node second = Forward(-value);
        Node? x = first.Next;
        Node? y = second.Next;
        if (x == null || y == null || x == y || first == second || x.Next != first || y.Next != second) {
            return -2;
        }
        if (x != first.Other || x.Value != value || y.Value != -value) {
            return -3;
        }
        x.Value++;
        Node? alias = first.Other;
        if (alias == null || alias.Value != value + 1 || Mixed(false, first) != first || Mixed(true, first) == first) {
            return -4;
        }
        Node? inner = Interior(value);
        if (inner == null || inner.Value != value || inner.Next == null) {
            return -5;
        }
        int count = 0;
        new Effect(++count, ref count) { Value = ++count };
        Effect effect = new Effect(++count, ref count);
        return count * 10 + effect.Value;
    }

    [CCSC.NativeExport("graph_loop")]
    public static int Loop(int n) {
        Node? a = null, b = null, c = null;
        for (int i = 0; i < n; i++) {
            Node? old = a;
            a = null;
            Node parent = Pair(i);
            Node? current = parent.Next;
            if (current == null || current == old || current.Next != parent) {
                return -1;
            }
            if (old != null && old.Value != i - 1) {
                return -2;
            }
            a = current;
            if (i % 2 == 0) {
                b = parent;
                b = current;
            }
            if (i % 3 == 0) {
                c = current;
            }
        }
        return (a == null ? 0 : a.Value) + (b == null ? 0 : b.Value) + (c == null ? 0 : c.Value);
    }

    private static int Bump(Node node) => ++node.Value;

    private static Node Make(int n) => new Node { Value = n };

    [CCSC.NativeExport("branches")]
    public static int Branches(int n) {
        Node selected;
        if (n < 0) {
            selected = Make(-n);
        } else {
            selected = new Node { Value = n };
        }
        int first = Bump(selected);
        return first + Bump(Make(3));
    }

    [CCSC.NativeExport("churn")]
    public static int Churn(int n, uint seed) {
        Node? a = null, b = null, c = null;
        for (int i = 1; i <= n; i++) {
            seed = seed * 1664525u + 1013904223u;
            Node item = new Node { Value = i };
            if ((seed & 128) != 0) {
                a = item;
            }
            if ((seed & 256) != 0) {
                c = b;
                b = item;
            }
            if ((seed & 512) != 0) {
                b = a;
            }
            if ((seed & 1024) != 0) {
                a = null;
            }
            if ((seed & 2048) != 0) {
                continue;
            }
            if ((seed & 4096) != 0) {
                c = a;
            }
        }
        return (a == b ? 1 : 0) + (b == c ? 2 : 0) + (a == null ? 0 : a.Value * 3) +
            (b == null ? 0 : b.Value * 5) + (c == null ? 0 : c.Value * 7);
    }

    [CCSC.NativeExport("nested_graphs")]
    public static int NestedGraphs(int n) {
        int sum = 0;
        for (int i = 0; i < n; i++) {
            Node? head = null;
            for (int j = 0; j < 7; j++) {
                head = new Node { Next = head, Value = j };
                if (j == i % 7) {
                    break;
                }
            }
            while (head != null) {
                sum += head.Value;
                head = head.Next;
            }
        }
        return sum;
    }

    [CCSC.NativeExport("field_owner")]
    public static int FieldOwner(int n) {
        Node holder = new Node();
        for (int i = 0; i < n; i++) {
            Node? previous = holder.Next;
            Node fresh = new Node { Value = i };
            if (previous == fresh) {
                return -1;
            }
            if (i % 2 == 0) {
                holder.Next = fresh;
            }
        }
        Node? last = holder.Next;
        return last == null ? 0 : last.Value;
    }

    [CCSC.NativeExport("loop_scope")]
    public static int LoopScope(int n) {
        int sum = 0;
        for (int k = 0; k < n; k++) {
            int i = 0;
            for (Node? a = null, b = null; i < 8; i++) {
                Node fresh = new Node { Value = i };
                if (a != null && a == b) {
                    sum += a.Value;
                }
                a = fresh;
                if (i % 2 == 0) {
                    b = a;
                    continue;
                }
                if (k % 2 == 0 && i == 5) {
                    break;
                }
            }
        }
        return sum;
    }

    [CCSC.NativeExport("bounded")]
    public static int Bounded(int n) {
        Node? head = null;
        for (int i = 10; i >= 0 && i > n; i -= 2) {
            head = new Node { Value = i, Next = head };
        }
        int sum = 0;
        while (head != null) {
            sum += head.Value;
            head = head.Next;
        }
        return sum;
    }

    [CCSC.NativeExport("sliding_cycle")]
    public static int SlidingCycle(int n) {
        Node? last = null;
        int sum = 0;
        for (int i = 0; i < n; i++) {
            Node fresh = new Node { Value = i, Next = last };
            if (last != null) {
                last.Next = fresh;
                Node? back = fresh.Next;
                if (back == null || back == fresh || back.Next != fresh || back.Value != i - 1) {
                    return -1;
                }
                sum++;
            }
            fresh.Next = null;
            last = fresh;
        }
        return sum;
    }

    [CCSC.NativeExport("separate_groups")]
    public static int SeparateGroups(int n) {
        Node? chain = null, cycle = null;
        for (int i = 0; i < 12; i++) {
            chain = new Node { Next = chain, Value = i };
            Node a = new Node { Value = n };
            a.Other = a;
            if (i % 2 == 0) {
                cycle = a;
            }
        }
        if (cycle == null || cycle.Other != cycle) {
            return -1;
        }
        int sum = cycle.Value;
        while (chain != null) {
            sum += chain.Value;
            chain = chain.Next;
        }
        return sum;
    }

    [CCSC.NativeExport("overwrite")]
    public static int Overwrite(int n) {
        Node? a = null, b = null, c = null;
        int sum = 0;
        for (int i = 0; i < n; i++) {
            a = new Node { Value = i };
            if (i % 3 == 0) {
                continue;
            }
            b = a;
            c = b;
            if (c != a) {
                return -1;
            }
            sum += c.Value;
        }
        return sum;
    }

    [CCSC.NativeExport("snapshots")]
    public static int Snapshots(int n) {
        Node? first = null, second = null;
        int effects = 0;
        for (int i = 0; i < n; i++) {
            Node item = new Node { Value = ++effects };
            if (i % 2 == 0) {
                first = item;
            }
            if (i % 3 == 0) {
                second = item;
            }
            if (i % 5 == 0) {
                first = null;
            }
        }
        return effects + (first == null ? 0 : first.Value) + (second != null ? second.Value : 0);
    }

}
