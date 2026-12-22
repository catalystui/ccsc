#nullable enable

internal sealed class HeapNode {

    public long Value;

    public HeapNode? Next;

    public HeapNode? Back;

}

public static class Heap {

    private static int Sum(HeapNode? current) {
        int sum = 0;
        while (current != null) {
            sum += (int) current.Value;
            current = current.Next;
        }
        return sum;
    }

    private static HeapNode? Build(int n) {
        HeapNode? head = null;
        while (n-- > 0) {
            head = new HeapNode { Next = head, Value = n };
        }
        return head;
    }

    private static HeapNode? BuildExact(int n) {
        HeapNode? head = null;
        for (int i = 0; i < n; i++) {
            head = new HeapNode { Next = head, Value = i };
        }
        return head;
    }

    [CCSC.NativeExport("heap_local_pair")]
    public static int LocalPair(int n) {
        HeapNode? first = null;
        for (int i = 0; i < n; i++) {
            first = new HeapNode { Next = first, Value = i };
        }
        int sum = Sum(first);
        HeapNode? second = null;
        for (int j = 0; j < n; j++) {
            second = new HeapNode { Next = second, Value = j };
        }
        return sum + Sum(second);
    }

    [CCSC.NativeExport("heap_sequence")]
    public static int Sequence(int n, int mode) {
        HeapNode? first = BuildExact(n);
        HeapNode? alias = first;
        if (mode < 0) {
            return Sum(alias);
        }
        if (alias != null && mode != 0) {
            alias = alias.Next;
        }
        first = null;
        int sum = Sum(alias);
        HeapNode? second = BuildExact(n);
        sum += Sum(second);
        return sum + Sum(BuildExact(n));
    }

    [CCSC.NativeExport("heap_overlap")]
    public static int Overlap(int n) {
        HeapNode? first = BuildExact(n);
        HeapNode? alias = first;
        first = BuildExact(n);
        return Sum(alias) + Sum(first);
    }

    [CCSC.NativeExport("heap_stream_pair")]
    public static int StreamPair(int n) {
        int sum = Sum(Build(n));
        return sum + Sum(Build(n));
    }

    [CCSC.NativeExport("heap_nested")]
    public static int Nested(int n, int mode) {
        if (mode >= 0) {
            HeapNode? first = BuildExact(n);
            if (mode == 0) {
                return Sum(first);
            }
            int result = Sum(first);
            HeapNode? second = BuildExact(n);
            return result + Sum(second);
        }
        return -1;
    }

    [CCSC.NativeExport("heap_varying")]
    public static int Varying(int n, int rounds) {
        int sum = 0;
        while (rounds-- > 0) {
            HeapNode? current = BuildExact(n + rounds);
            sum += Sum(current);
        }
        return sum;
    }

    [CCSC.NativeExport("heap_batches")]
    public static int Batches(int n, int rounds) {
        HeapNode? saved = BuildExact(n);
        int sum = 0;
        while (rounds-- > 0) {
            HeapNode? current = BuildExact(n);
            HeapNode? view = current;
            if ((rounds & 3) == 1) {
                continue;
            }
            if (view != null && rounds == 2) {
                break;
            }
            sum += Sum(view);
        }
        return sum + Sum(saved);
    }

    [CCSC.NativeExport("heap_received")]
    public static int Received(int n) {
        HeapNode? left = Build(n);
        HeapNode? right = BuildExact(n);
        if (left == null || right == null) {
            return 0;
        }
        HeapNode? interior = left.Next;
        left = null;
        right.Value += 3;
        return Sum(interior) + Sum(right);
    }

    [CCSC.NativeExport("heap_exact")]
    public static int Exact(int n) {
        HeapNode? head = null;
        for (int i = 0; i < n; i++) {
            head = new HeapNode { Value = i, Next = head };
        }
        return Sum(head);
    }

    [CCSC.NativeExport("heap_stream")]
    public static int Stream(int n) {
        HeapNode? head = null;
        while (n-- > 0) {
            head = new HeapNode { Value = n, Next = head };
        }
        return Sum(head);
    }

    [CCSC.NativeExport("heap_graph")]
    public static int Graph(int n, uint state) {
        HeapNode anchor = new HeapNode { Value = -1 };
        HeapNode? head = anchor, saved = null;
        int digest = 0;
        while (n-- > 0) {
            state = state * 1664525u + 1013904223u;
            HeapNode item = new HeapNode { Next = head, Value = n };
            if (head != null && head != anchor) {
                head.Back = item;
            }
            if ((state & 8) != 0) {
                saved = head;
            }
            head = item;
            if ((state & 1023) == 0) {
                return Sum(head);
            }
        }
        HeapNode? prior = null;
        while (head != null && head != anchor) {
            if (head.Back != prior || head.Next == head) {
                return -1;
            }
            digest = digest * 31 + (int) head.Value + (saved == head ? 101 : 0);
            prior = head;
            head = head.Next;
        }
        return head == anchor ? digest : -2;
    }

    [CCSC.NativeExport("heap_recursive")]
    public static int Recursive(int n, int depth) {
        HeapNode? head = null;
        for (int i = 0; i < n; i++) {
            head = new HeapNode { Next = head, Value = i };
        }
        int nested = depth > 0 ? Recursive(n, depth - 1) : 0;
        return nested + Sum(head);
    }

    [CCSC.NativeExport("heap_shared")]
    public static int Shared(int n) {
        HeapNode? first = null, saved = null;
        for (int i = 0; i < n; i++) {
            HeapNode next = new HeapNode { Next = first, Value = i };
            first = next;
            if ((i & 31) == 0) {
                saved = first;
            }
        }
        if (saved != null) {
            saved.Value += 7;
        }
        return Sum(first);
    }

    [CCSC.NativeExport("heap_both")]
    public static int Both(int n) {
        HeapNode? first = null, second = null;
        for (int i = 0; i < n; i++) {
            first = new HeapNode { Value = i, Next = first };
        }
        while (n-- > 0) {
            second = new HeapNode { Value = n, Next = second, Back = first };
        }
        if (second == null) {
            return 0;
        }
        return second.Back == first ? Sum(second) + Sum(first) : -1;
    }

}
