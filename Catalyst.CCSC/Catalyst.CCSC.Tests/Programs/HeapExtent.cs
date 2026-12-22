#nullable enable

public sealed class Item {

    public long Value;

    public Item? Next;

    public Item? Other;

}

internal static class Extent {

    [CCSC.NativeExport("heap_exact")]
    internal static int Exact(int n) {
        Item? head = null;
        for (int i = 0; i < n; i++) {
            head = new Item { Value = i, Next = head };
        }
        int sum = 0;
        while (head != null) {
            sum += (int) head.Value;
            head = head.Next;
        }
        return sum;
    }

}
