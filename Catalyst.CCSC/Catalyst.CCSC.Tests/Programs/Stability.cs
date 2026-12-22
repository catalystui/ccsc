#nullable enable

internal sealed class EntryNode {

    public int Value;

    public EntryNode? Next;

    public int Change(int delta) {
        Value += delta;
        if (Value < 0) {
            Value = -Value;
        }
        return Value;
    }

}

internal sealed class Tiny {

    public byte Value;

}

internal sealed class Wide {

    public long Value;

}

internal sealed class Handle {

    public EntryNode? Child;

}

internal sealed class Config {

    public readonly int Code;

    public readonly Config? Parent;

    public Config(int code, Config? parent) {
        Code = code;
        Parent = parent;
    }

}

public static class Stability {

    private static readonly Config Root = new Config(37, null);

    private static readonly Config Alias = Root;

    private static readonly Config Linked = new Config(11, Alias);

    private static readonly Config Separate = new Config(37, null);

    private static int Project(EntryNode item, int x) => item.Value * 3 + x;

    [CCSC.NativeExport("projection")]
    public static int Projection(int n) {
        EntryNode a = new EntryNode { Value = n };
        EntryNode b = new EntryNode { Value = n + 2 };
        EntryNode selected = (++n & 1) == 0 ? a : b;
        int result = Project(selected, selected.Change(n));
        return result + a.Value - b.Value + (a == b ? 1 : 0);
    }

    [CCSC.NativeExport("unobserved")]
    public static int Unobserved(int n) {
        EntryNode a = new EntryNode { Value = ++n };
        EntryNode b = new EntryNode { Value = ++n };
        a.Next = b;
        b.Next = a;
        return a.Value * 3 + b.Value;
    }

    private static EntryNode Replace(EntryNode input, int n) {
        EntryNode item = new EntryNode { Value = n };
        if (n > 0) {
            item = input;
        } else {
            item = Alias == Root ? input : input;
        }
        return item;
    }

    private static EntryNode Tree(int n) {
        while (n > 0) {
            if ((n & 1) == 0) {
                return new EntryNode { Next = new EntryNode { Value = n } };
            }
            n--;
        }
        return new EntryNode { Next = new EntryNode { Value = -3 } };
    }

    private static EntryNode? Child(EntryNode root) => root.Next;

    private static EntryNode? Leaf(EntryNode root) {
        EntryNode? child = Child(root);
        return child == null ? null : Child(child);
    }

    private static EntryNode Box(EntryNode root) => new EntryNode { Next = Leaf(root) };

    private static EntryNode Build(int depth, EntryNode input) {
        if (depth == 0) {
            return new EntryNode { Next = new EntryNode { Value = input.Value } };
        }
        EntryNode temporary = new EntryNode { Value = input.Value + 1 };
        temporary.Next = temporary;
        return Build(depth - 1, temporary);
    }

    [CCSC.NativeExport("provenance")]
    public static int Provenance(int n) {
        EntryNode a = Tree(n);
        EntryNode b = Tree(n + 4);
        EntryNode parent = new EntryNode { Next = a };
        EntryNode? first = Box(parent).Next;
        EntryNode? second = b.Next;
        if (first == null || second == null || first == second || first != a.Next || Replace(a, n) != a) {
            return -1;
        }
        EntryNode? result = Build(n & 7, first).Next;
        return result == null ? -2 : result.Value * 13 + second.Value;
    }

    [CCSC.NativeExport("configuration")]
    public static int Configuration(int n) {
        return Root == Alias && Linked.Parent == Root && Root != Separate ? Root.Code + n : -1;
    }

    private static void Publish(EntryNode a, EntryNode b, EntryNode? value, bool flag) {
        EntryNode destination = flag ? a : b;
        destination.Next = value;
    }

    [CCSC.NativeExport("observe")]
    public static int Observe(int n, uint seed) {
        EntryNode a = new EntryNode();
        EntryNode b = new EntryNode();
        int sum = 0;
        for (int i = 0; i < n; i++) {
            seed = seed * 1664525u + 1013904223u;
            EntryNode item = new EntryNode { Value = i };
            Publish(a, b, item, (seed & 64) != 0);
            if ((seed & 128) != 0) {
                Publish(a, b, null, (seed & 256) != 0);
            }
            EntryNode? x = a.Next;
            EntryNode? y = b.Next;
            sum += (x == null ? 1 : x.Value) ^ (y == null ? 2 : y.Value);
        }
        return sum;
    }

    [CCSC.NativeExport("window")]
    public static int Window(int n, uint seed) {
        EntryNode? head = null;
        int sum = 0;
        for (int i = 0; i < n; i++) {
            EntryNode fresh = new EntryNode { Value = i, Next = head };
            seed = seed * 1664525u + 1013904223u;
            if (head != null) {
                EntryNode? prior = head.Next;
                if (prior != null) {
                    sum += prior.Value ^ head.Value;
                }
                head.Next = (seed & 64) == 0 ? fresh : null;
            }
            head = fresh;
        }
        return sum;
    }

    private static int Packed(Tiny a, Wide b, Tiny c) => a.Value + (int) b.Value + c.Value;

    [CCSC.NativeExport("packing")]
    public static int Packing(int n) {
        Tiny a = new Tiny { Value = (byte) n };
        Wide b = new Wide { Value = n };
        Tiny c = new Tiny { Value = (byte) (n + 1) };
        return Packed(a, b, c);
    }

    [CCSC.NativeExport("overlap")]
    public static int Overlap(int n, uint seed) {
        EntryNode? a = null, b = null, saved = null, other = null;
        int sum = 0;
        for (int i = 0; i < n; i++) {
            seed = seed * 1664525u + 1013904223u;
            EntryNode x = new EntryNode { Value = i };
            EntryNode y = new EntryNode { Value = -i };
            if ((seed & 64) != 0) {
                a = x;
                saved = x;
            }
            if ((seed & 128) != 0) {
                b = y;
                other = y;
            }
            if (a == saved && b != other) {
                sum++;
            }
            if ((seed & 256) != 0) {
                b = a;
                a = null;
            }
            if (b != null) {
                sum += b.Value;
            }
        }
        return sum;
    }

    [CCSC.NativeExport("reset_chain")]
    public static int ResetChain(int n) {
        EntryNode? head = null;
        int sum = 0;
        for (int i = 0; i < n; i++) {
            head = null;
            int count = (i & 7) + 1;
            for (int j = 0; j < count; j++) {
                head = new EntryNode { Value = j, Next = head };
            }
            while (head != null) {
                sum += head.Value;
                head = head.Next;
            }
        }
        return sum;
    }

    [CCSC.NativeExport("changing")]
    public static int Changing(int n, uint seed) {
        Handle? a = null, b = null;
        EntryNode? saved = null;
        int digest = 0;
        for (int i = 0; i < n; i++) {
            seed = seed * 1664525u + 1013904223u;
            EntryNode node = new EntryNode { Value = i };
            node.Next = node;
            Handle fresh = new Handle { Child = node };
            if ((seed & 64) != 0) {
                a = fresh;
            }
            if ((seed & 128) != 0) {
                b = a;
            }
            if (b != null && (seed & 256) != 0) {
                b.Child = node;
            }
            if (a != null && (seed & 512) != 0) {
                saved = a.Child;
                a = null;
            }
            if ((seed & 1024) != 0) {
                b = null;
            }
            if ((seed & 2048) != 0) {
                saved = null;
            }
            EntryNode? x = a == null ? null : a.Child;
            EntryNode? y = b == null ? null : b.Child;
            if (x != null && x.Next != x || y != null && y.Next != y || saved != null && saved.Next != saved) {
                return -1;
            }
            digest = digest * 31 + (x == null ? 1 : x.Value) + (y == null ? 2 : y.Value) +
                (saved == null ? 3 : saved.Value) + (x == y ? 4 : 0) + (saved == y ? 8 : 0);
        }
        return digest;
    }

    [CCSC.NativeExport("runtime_length")]
    public static int RuntimeLength(int n) {
        if (n > 256) {
            return -1;
        }
        EntryNode? head = null;
        for (int i = 0; i < n; i++) {
            head = new EntryNode { Value = i, Next = head };
            if (i == 97 && (n & 1) != 0) {
                break;
            }
        }
        int sum = 0;
        while (head != null) {
            sum += head.Value;
            head = head.Next;
        }
        return sum;
    }

    [CCSC.NativeExport("ranges")]
    public static int Ranges(int n) {
        if (n > 35) {
            return -1;
        }
        EntryNode? head = null;
        for (int i = 0; i < n; i += 2) {
            head = new EntryNode { Value = i, Next = head };
        }
        int sum = 0;
        while (head != null) {
            sum += head.Value;
            head = head.Next;
        }
        return sum;
    }

    [CCSC.NativeExport("copies")]
    public static int Copies(int n, uint seed) {
        EntryNode? a = null, b = null, c = null;
        for (int i = 0; i < n; i++) {
            seed = seed * 1664525u + 1013904223u;
            EntryNode item = new EntryNode { Value = i };
            c = b;
            b = a;
            if ((seed & 32) != 0) {
                a = null;
            } else {
                a = item;
            }
        }
        return (a == null ? 1 : a.Value) + (c == null ? 3 : c.Value);
    }

}
