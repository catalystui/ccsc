#nullable enable

internal sealed class Chain {

    public Chain? Next;

    public int Value;

}

internal sealed class Fork {

    public Fork? Left, Right;

    public int Value;

}

internal sealed class Hub {

    public Hub? Previous;

    public Spoke? Link;

    public int Value;

}

internal sealed class Spoke {

    public long Value;

    public Hub? Owner;

}

internal sealed class Borrower {

    public Borrower? Next;

    public Chain? Item;

}

internal sealed class Anchor {

    public Hub? Root;

}

public static class Integration {

    private static Chain? Factory(int n) {
        Chain? head = null;
        while (n-- > 0) {
            head = new Chain { Next = head, Value = n + 1 };
        }
        return head;
    }

    [CCSC.NativeExport("replace_owner")]
    public static int Replace(int n, uint state) {
        Chain? head = null;
        int sum = 0;
        while (n-- > 0) {
            state = state * 1664525u + 1013904223u;
            head = Factory((int) (state & 7) + (head == null ? 0 : head.Value));
            if (head != null) {
                sum += head.Value;
            }
        }
        return head == null ? sum : sum + 1;
    }

    private static Chain? VariableFactory(int n) {
        Chain? head = null;
        while (n-- > 0) {
            head = new Chain { Next = head, Value = (n & 7) + 1 };
        }
        return head;
    }

    [CCSC.NativeExport("replace_variable")]
    public static int VariableReplace(int n, uint state) {
        Chain? head = null;
        int sum = 0;
        while (n-- > 0) {
            state = state * 1664525u + 1013904223u;
            head = VariableFactory((int) (state & 7) + (head == null ? 0 : head.Value));
            if (head != null) {
                sum += head.Value;
            }
        }
        return head == null ? sum : sum + 1;
    }

    private static void Save(Anchor holder, Hub node) {
        holder.Root = node;
    }

    [CCSC.NativeExport("frame_root")]
    public static int Frame(int n, uint state) {
        Anchor holder = new Anchor();
        Hub? head = null;
        int sum = 0;
        while (n-- > 0) {
            state = state * 1664525u + 1013904223u;
            head = new Hub { Previous = head, Value = n };
            if ((state & 31) == 0) {
                Save(holder, head);
                head.Previous = head;
            }
            if ((n & 7) == 0) {
                head = null;
            }
            Hub? alias = holder.Root;
            if (alias != null) {
                sum += alias.Value;
            }
        }
        return sum;
    }

    [CCSC.NativeExport("many_sites")]
    public static int Many(int n, uint state) {
        Chain? head = null;
        int sum = 0;
        while (n-- > 0) {
            state = state * 1664525u + 1013904223u;
            if ((state & 8) == 0) {
                head = new Chain { Next = head, Value = n };
            } else {
                head = new Chain { Next = head, Value = -n };
            }
            sum += head.Value;
            if ((n & 15) == 0) {
                head = null;
            }
        }
        return head == null ? sum : sum + head.Value;
    }

    [CCSC.NativeExport("many_edges")]
    public static int Dag(int n, uint state) {
        Fork? head = null, saved = null;
        int sum = 0;
        while (n-- > 0) {
            state = state * 1664525u + 1013904223u;
            head = new Fork { Left = head, Right = saved, Value = n };
            if ((state & 4) != 0) {
                saved = head;
            }
            if ((state & 8) != 0) {
                saved = head.Right;
            }
            Fork? prior = head.Left;
            if (prior != null) {
                sum += prior.Value + (prior == saved ? 7 : 0);
            }
            if ((n & 31) == 0) {
                head = null;
                saved = null;
            }
        }
        return sum;
    }

    private static void Connect(Hub a, Spoke b) {
        a.Link = b;
    }

    [CCSC.NativeExport("many_layouts")]
    public static int Graph(int n, uint state) {
        Hub? head = null;
        Spoke? item = null, saved = null;
        int sum = 0;
        while (n-- > 0) {
            state = state * 1664525u + 1013904223u;
            head = new Hub { Value = n, Previous = head, Link = item };
            item = new Spoke { Value = n, Owner = head };
            Connect(head, item);
            if ((state & 32) != 0) {
                saved = item;
            }
            if (saved != null) {
                Hub? owner = saved.Owner;
                if (owner != null) {
                    sum += owner.Value + (owner.Link == saved ? 3 : 0);
                }
            }
            if ((n & 7) == 0) {
                head = null;
                item = null;
            }
        }
        return sum;
    }

    [CCSC.NativeExport("many_loops")]
    public static int Loops(int n, uint state) {
        Chain? head = null;
        int sum = 0;
        for (int pass = 0; pass < 2; pass++) {
            int left = n;
            while (left-- > 0) {
                head = new Chain { Next = head, Value = left };
                if ((left & 15) == 1) {
                    head = null;
                }
            }
            if (head != null) {
                sum += head.Value;
            }
        }
        Hub? cycle = null;
        while (n-- > 0) {
            cycle = new Hub { Previous = cycle, Value = n };
            if ((n & 15) == 0) {
                cycle.Previous = cycle;
                cycle = null;
            }
            if (head != null) {
                sum += head.Value;
            }
        }
        if (state == 0) {
            return sum + Loops(n, 1);
        }
        return sum;
    }

    [CCSC.NativeExport("nested_owner")]
    public static int Nested(int n, uint state) {
        int sum = 0;
        while (n-- > 0) {
            Chain? first = null, second = null;
            int count = n & 15;
            while (count-- > 0) {
                first = new Chain { Next = first, Value = count };
                second = new Chain { Next = second, Value = n };
                if ((count & 7) == 3) {
                    first = null;
                    second = null;
                }
            }
            if (first == null || second == null) {
                continue;
            }
            sum += first.Value + second.Value;
        }
        return sum;
    }

    [CCSC.NativeExport("borrow_region")]
    public static int Borrow(int n, uint state) {
        Chain? chain = Factory((n & 31) + 1);
        Borrower? root = null;
        int sum = 0;
        while (n-- > 0) {
            root = new Borrower { Next = root, Item = chain };
            if ((n & 7) == 0) {
                chain = null;
            }
            Borrower? prior = root.Next;
            if (prior != null) {
                Chain? borrowed = prior.Item;
                if (borrowed != null) {
                    sum += borrowed.Value;
                }
            }
            if ((n & 15) == 1) {
                root = null;
            }
        }
        return sum;
    }

    [CCSC.NativeExport("many_domains")]
    public static int Mixed(int n, uint state) {
        Chain? head = null;
        Fork? tail = null, saved = null;
        Hub? cycle = null;
        int sum = 0;
        while (n-- > 0) {
            state = state * 1664525u + 1013904223u;
            head = new Chain { Next = head, Value = n };
            tail = new Fork { Left = tail, Right = saved, Value = n };
            cycle = new Hub { Previous = cycle, Value = n };
            if ((state & 16) != 0) {
                saved = tail;
                cycle.Previous = cycle;
            }
            if (saved != null) {
                sum += saved.Value + head.Value + cycle.Value;
            }
            if ((n & 7) == 0) {
                head = null;
                tail = null;
                cycle = null;
                saved = null;
            }
        }
        return sum;
    }

}
