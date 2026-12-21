class Cell {
    public Cell Next;
    public int Value;
}
interface ICreator {
    Cell Build(int n);
}
abstract class Creator : ICreator {
    public abstract Cell Build(int n);
}
class Up : Creator {
    public override Cell Build(int n) {
        Cell h = null;
        while (n-- > 0) {
            h = new Cell { Next = h, Value = n };
        }
        return h;
    }
}
class Down : Creator {
    public override Cell Build(int n) {
        Cell h = null;
        while (n-- > 0) {
            h = new Cell { Next = h, Value = -n };
        }
        return h;
    }
}
public static class VirtualRegions {
    public static int Sum(int x, int y) {
        Creator factory = x > y ? new Up() : new Down();
        Cell current = factory.Build(x & 255);
        int total = 0;
        while (current != null) {
            total += current.Value;
            current = current.Next;
        }
        return total;
    }

    public static int SumInterface(int x, int y) {
        ICreator factory = x > y ? new Up() : new Down();
        Cell current = factory.Build(x & 255);
        int total = 0;
        while (current != null) {
            total += current.Value;
            current = current.Next;
        }
        return total;
    }
}
