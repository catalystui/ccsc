#nullable enable

internal struct Empty { }

internal struct Point {

    internal int X = Seed();

    internal int Y;

    public Point() {
        Y = 3;
    }

    internal Point(int x, int y) {
        X = x;
        Y = y;
    }

    internal static int Seed() => 4;

    internal int Move(int n) {
        X += n;
        return X;
    }

    internal void Reset() {
        this = default;
    }

}

internal struct RecordValue {

    internal byte Tag;

    internal long Number;

    internal Point Position;

    internal Empty End;

}

internal sealed class Item {

    internal int N;

}

internal struct Holder {

    internal Item? Value;

    internal Holder(Item item) {
        Value = item;
    }

}

internal struct Envelope {

    internal Holder Inner;

}

internal sealed class Container {

    internal Envelope State;

    internal Point Position;

}

internal sealed class Constant {

    internal readonly int Value = 13;

}

internal struct Reference {

    internal static readonly Constant Shared = new Constant();

    internal Constant? Target;

}

internal struct Fresh {

    internal Item? Target = new Item { N = 12 };

    internal Point P = new Point(7, 2);

    public Fresh() {
        P.Move(1);
    }

}

internal struct LinkValue {

    internal LinkNode? Node;

}

internal sealed class LinkNode {

    internal LinkValue Previous;

    internal int Number;

}

public static unsafe class Structures {

    private static ref Point Select(ref Point point) => ref point;

    private static int Observe(in Point point) => point.Move(3) + point.X;

    private static void Set(out Point point) {
        point = new Point();
    }

    private static Point Change(Point point) {
        point.Move(5);
        return point;
    }

    public static int Values(int n) {
        Point original;
        Set(out original);
        RecordValue record = new RecordValue { Tag = 1, Number = n, Position = original, End = new Empty() };
        ref int x = ref record.Position.X;
        x += n;
        Select(ref record.Position).Move(2);
        Point copy = Change(record.Position);
        ref Point alias = ref copy;
        copy = alias;
        int* y = &copy.Y;
        *y += 7;
        Point* p = &copy;
        p->X += 1;
        Point zero = default(Point);
        zero.Reset();
        return original.X + Observe(in record.Position) + record.Position.X + copy.X + copy.Y + zero.X + new Point(n, 2).Move(1);
    }

    private static Envelope Make(int n) => new Envelope { Inner = new Holder(new Item { N = n }) };

    private static Envelope Forward(Envelope value) => value;

    public static int Share(int n) {
        Envelope value = Forward(Make(n));
        Container owner = new Container { State = value, Position = new Point() };
        owner.Position.Move(1);
        Envelope copy = owner.State;
        value = default;
        owner.State = Make(9);
        Item? a = copy.Inner.Value;
        Item? b = owner.State.Inner.Value;
        if (a == null || b == null) return -1;
        a.N++;
        Envelope second = copy;
        Item? alias = second.Inner.Value;
        if (alias == null) return -2;
        return alias.N + b.N + owner.Position.X;
    }

    public static int History(int n) {
        Holder current = default;
        Holder previous = default;
        for (int i = 0; i < n; i++) {
            previous = current;
            current = new Holder(new Item { N = i });
        }
        Item? item = previous.Value;
        return item == null ? -1 : item.N;
    }

    private static ref readonly Point Read(in Point p) => ref p;

    public static int Overlap(int n) {
        Envelope left = Make(n);
        Envelope right = Make(8);
        ref Envelope alias = ref left;
        alias = (n & 1) == 0 ? right : left;
        Envelope saved = alias;
        alias = Make(4);
        Item? old = saved.Inner.Value;
        Item? current = left.Inner.Value;
        if (old == null || current == null) return -1;
        Point point = new Point(2, 3);
        return old.N + current.N + Read(in point).Move(1) + point.X;
    }

    public static int Identity(int n) {
        Holder first = new Holder { Value = new Item { N = n } };
        Holder second = first;
        second.Value!.N++;
        Reference constant = new Reference { Target = Reference.Shared };
        return first.Value!.N + constant.Target!.Value;
    }

    public static int Chain(int n) {
        LinkValue head = default;
        for (int i = 0; i < n; i++) {
            head = new LinkValue { Node = new LinkNode { Number = i, Previous = head } };
        }
        int sum = 0;
        LinkNode? p = head.Node;
        while (p != null) {
            sum += p.Number;
            p = p.Previous.Node;
        }
        return sum;
    }

    private static int Step(ref int n) => ++n;

    public static int Order(int n) {
        Fresh f = new Fresh();
        Fresh zero = default;
        Item? target = f.Target;
        if (target == null || zero.Target != null) return -1;
        Point p = new Point(y: Step(ref n), x: Step(ref n));
        Point q = new Point { Y = Step(ref n), X = Step(ref n) };
        Empty a = default;
        Empty b = default;
        return (&a == &b ? 0 : 1) + p.X * 10 + p.Y + q.X * 100 + q.Y + target.N + f.P.X + zero.P.X;
    }

}
