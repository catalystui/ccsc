#nullable enable

internal sealed class Link {

    public int Value;

    public Link? Next;

}

internal sealed class Branch {

    public int Value;

    public Branch? Left, Right;

}

public static class Independent {

    [CCSC.NativeExport("node_unique")]
    public static int Unique(int n, uint seed) {
        Link? head = null;
        int sum = 0;
        while (n-- > 0) {
            if (head != null && (n & 7) == 0) {
                sum += head.Value;
                head = head.Next;
                continue;
            }
            head = new Link { Next = head, Value = n };
            if ((seed & 1) != 0 && (n & 31) == 1) {
                head = null;
            }
        }
        return head == null ? sum : sum + head.Value;
    }

    [CCSC.NativeExport("node_shared")]
    public static int Shared(int n, uint seed) {
        Link? head = null, saved = null;
        int sum = 0;
        while (n-- > 0) {
            seed = seed * 1664525u + 1013904223u;
            head = new Link { Next = head, Value = n };
            if ((seed & 8) != 0) {
                saved = head;
            }
            if ((n & 15) == 0) {
                head = null;
            }
            if (saved != null) {
                sum += saved.Value;
                if ((seed & 64) == 0) {
                    saved = saved.Next;
                }
            }
        }
        return saved == head ? sum : sum + 1;
    }

    // The reset interval is unknown. Retain the counted fallback and
    // exercise it under allocation and counter fault injection.
    [CCSC.NativeExport("node_unbounded")]
    public static int Unbounded(int n, uint seed) {
        Link? head = null, saved = null;
        while (n-- > 0) {
            head = new Link { Next = head, Value = n };
            if ((n & 1) != 0) {
                saved = head;
            }
            if ((n & seed) == 0) {
                head = null;
            }
        }
        return saved == null ? -1 : saved.Value;
    }

    [CCSC.NativeExport("node_cycles")]
    public static int Cycles(int n, uint seed) {
        Link? head = null, saved = null;
        int sum = 0;
        while (n-- > 0) {
            seed = seed * 1664525u + 1013904223u;
            head = new Link { Next = head, Value = n };
            if ((seed & 2) != 0) {
                saved = head;
            }
            if (saved != null) {
                if ((seed & 32) != 0) {
                    saved.Next = head;
                }
                sum += saved.Value;
            }
            if ((n & 7) == 0) {
                head.Next = head;
                head = null;
                if ((n & 31) == 0) {
                    saved = null;
                }
            }
        }
        return saved == head ? sum : sum + 1;
    }

    [CCSC.NativeExport("node_dynamic")]
    public static int Dynamic(int n, uint seed) {
        Link? head = null, saved = null;
        int reset = (seed & 1) != 0 ? 31 : 63;
        int sum = 0;
        while (n-- > 0) {
            seed = seed * 1664525u + 1013904223u;
            head = new Link { Next = head, Value = n };
            if ((seed & 2) != 0) {
                saved = head;
            }
            if (saved != null) {
                if ((seed & 32) != 0) {
                    saved.Next = head;
                }
                sum += saved.Value;
            }
            if ((n & 7) == 0) {
                head.Next = head;
                head = null;
                if ((n & reset) == 0) {
                    saved = null;
                }
            }
        }
        return saved == head ? sum : sum + 1;
    }

    private static int Read(Branch? node) => node == null ? 0 : node.Value;

    [CCSC.NativeExport("node_branch")]
    public static int Branches(int n, uint seed) {
        Branch? head = null, saved = null, interior = null;
        int sum = 0;
        while (n-- > 0) {
            seed = seed * 1664525u + 1013904223u;
            head = new Branch { Value = n, Left = head, Right = saved };
            if ((seed & 32) != 0) {
                interior = head.Left;
            }
            if ((seed & 4) != 0) {
                head.Left = head;
            }
            if ((seed & 16) != 0) {
                saved = head;
            }
            if ((n & 7) == 0) {
                head = null;
            }
            sum += Read(interior) + Read(saved);
            if ((seed & 1023) == 0) {
                return sum;
            }
        }
        return sum + Read(head);
    }

    private static Link? Build(int n) {
        Link? head = null;
        while (n-- > 0) {
            head = new Link { Next = head, Value = n };
        }
        return head;
    }

    private static Link? Forward(int n, int depth) => depth > 0 ? Bounce(n, depth - 1) : Build(n);

    private static Link? Bounce(int n, int depth) => Forward(n, depth);

    [CCSC.NativeExport("node_repeat")]
    public static int Repeat(int n) {
        int sum = 0;
        while (n-- > 0) {
            Link? root = Forward(n & 7, 2);
            if (n == 0) {
                break;
            }
            if ((n & 7) == 1) {
                continue;
            }
            while (root != null) {
                sum += root.Value;
                root = root.Next;
            }
        }
        return sum;
    }

}
