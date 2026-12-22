#nullable enable

internal sealed class Item {

    public int Value;

    public Item(int value, ref int constructed) {
        constructed++;
        Value = value;
    }

    public int Read() => Value;

}

internal sealed class Link {

    public int Value;

    public Link? Next;

    public Item? Item;

}

internal sealed class Box {

    public Item? Current;

    public Box(Item? item) => Current = item;

    public void Replace(Item? item) => Current = item;

    public Item? Get() => Current;

}

internal sealed class Marker {

    public readonly int Value = 37;

}

public static class Lifetimes {

    private static readonly Marker First = new();

    private static readonly Marker Second = new();

    [CCSC.NativeExport("markers")]
    public static int Markers() => First == Second ? -1 : First.Value;

    private static Item? Choose(bool fresh, Item? input, ref int count) => fresh ? new Item(7, ref count) : input;

    private static Item? Forward(bool fresh, Item? input, ref int count) => Choose(fresh, input, ref count);

    private static Link? Child(Link p) => p.Next;

    [CCSC.NativeExport("boxed")]
    public static int Boxed(int value) {
        int count = 0;
        Item a = new Item(value, ref count);
        Item b = new Item(value + 1, ref count);
        Box box = new Box(a);
        if (box.Get() != a) {
            return -1;
        }
        box.Replace(b);
        Item? current = box.Get();
        if (current == null) {
            return -2;
        }
        box.Replace(null);
        return current.Read() + count;
    }

    [CCSC.NativeExport("mixed")]
    public static int Mixed(int n) {
        int count = 0;
        Item original = new Item(n, ref count);
        Item? old = Forward(false, original, ref count);
        Item? fresh = Forward(true, original, ref count);
        new Item(0, ref count);
        if (old != original || fresh == original || fresh == null) {
            return -1;
        }
        return fresh.Read() + count;
    }

    [CCSC.NativeExport("shared")]
    public static int Shared(int n) {
        Item? first = null, second = null;
        Link holder = new Link();
        int count = 0;
        for (int i = 0; i < n; i++) {
            Item current = new Item(i, ref count);
            if (i % 2 == 0) {
                first = current;
            }
            if (i % 3 == 0) {
                second = current;
            }
            if (i % 5 == 0) {
                holder.Item = current;
            }
            if (i % 7 == 0) {
                first = second;
            }
            if (i % 11 == 0) {
                second = null;
            }
            if (i % 13 == 0) {
                continue;
            }
            if (i == 1100) {
                break;
            }
        }
        Item? member = holder.Item;
        return (first != null ? first.Read() : 0) + (second != null ? second.Read() : 0) + (member != null ? member.Read() : 0) + count;
    }

    [CCSC.NativeExport("cycles")]
    public static int Cycles(int n) {
        Link? first = null, second = null;
        for (int i = 0; i < n; i++) {
            Link x = new Link { Value = i };
            Link y = new Link { Value = i + 2 };
            x.Next = y;
            y.Next = x;
            if (i % 2 == 0) {
                first = x;
            }
            if (i % 3 == 0) {
                second = y;
            }
        }
        Link? child = null;
        if (first != null) {
            child = Child(first);
        }
        if (child == null) {
            return 0;
        }
        Link? back = Child(child);
        if (back != first) {
            return -1;
        }
        return child.Value + (second != null ? second.Value : 0);
    }

    [CCSC.NativeExport("unique")]
    public static int Unique(int n) {
        Link last = new Link();
        while (n-- > 0) {
            Link next = new Link { Value = last.Value + 1 };
            if (last == next) {
                return -1;
            }
            last = next;
        }
        return last.Value;
    }

    [CCSC.NativeExport("aliases")]
    public static int Aliases(int n) {
        Link x = new Link { Value = n };
        Link y = x;
        y.Value++;
        return x.Value;
    }

    private static Link RecurA(int n) => n == 0 ? new Link { Value = 19 } : RecurB(n - 1);

    private static Link RecurB(int n) => n == 0 ? new Link { Value = 23 } : RecurA(n - 1);

    [CCSC.NativeExport("recur")]
    public static int Recur(int n) => RecurA(n).Value;

    [CCSC.NativeExport("temporary")]
    public static int Temporary(int n) {
        int count = 0, sum = 0;
        for (int i = 0; i < n; i++) {
            Link holder = new Link();
            Item item = new Item(i, ref count);
            holder.Item = item;
            Item? alias = holder.Item;
            if (alias != null) {
                sum += alias.Read();
            }
        }
        return sum + count;
    }

    [CCSC.NativeExport("transfer")]
    public static int Transfer(int n) {
        Link? current = null, saved = null;
        for (int i = 0; i < n; i++) {
            current = new Link { Value = i };
            if (i % 2 == 0) {
                saved = current;
                current = null;
            }
            if (i % 5 == 0) {
                current = saved;
            }
            if (i % 11 == 0) {
                saved = current;
            }
        }
        return saved != null ? saved.Value : -1;
    }

    [CCSC.NativeExport("chain")]
    public static int Chain(int n) {
        Link? head = null;
        for (int i = 0; i < 7; i++) {
            Link next = new Link { Value = i, Next = head };
            head = next;
            if (i == n) {
                break;
            }
        }
        int sum = 0;
        while (head != null) {
            Link copy = head;
            sum += copy.Value;
            head = copy.Next;
        }
        return sum;
    }

}
