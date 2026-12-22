#nullable enable

internal sealed class PairNode {

    public int Value;

    public PairNode? Peer;

}

internal sealed class Bucket {

    public PairNode? Item;

}

internal sealed class Anchor {

    public Bucket? Child;

}

public static class Reachability {

    private static void Redirect(Anchor root, Bucket next) {
        root.Child = next;
    }

    private static PairNode? Read(Anchor? root) {
        Bucket? child = root == null ? null : root.Child;
        return child == null ? null : child.Item;
    }

    [CCSC.NativeExport("topology")]
    public static int Topology(int n, uint seed) {
        Anchor? left = null, right = null;
        PairNode? saved = null;
        for (int k = 0; k < n; k++) {
            int i = k + 1;
            seed = seed * 1664525u + 1013904223u;
            PairNode a = new PairNode { Value = i };
            PairNode b = new PairNode { Value = -i, Peer = a };
            a.Peer = b;
            Bucket bucket = new Bucket { Item = a };
            Anchor next = new Anchor { Child = bucket };
            if ((seed & 64) != 0) {
                left = next;
            }
            if ((seed & 128) != 0) {
                right = left;
            }
            if (right != null && (seed & 256) != 0) {
                Redirect(right, bucket);
            }
            PairNode? x = Read(left);
            if (x != null && (seed & 512) != 0) {
                saved = x.Peer;
                left = null;
            }
            if ((seed & 1024) != 0) {
                right = null;
            }
            if ((seed & 2048) != 0) {
                saved = null;
            }
            PairNode? y = Read(right);
            PairNode? z = saved == null ? null : saved.Peer;
            if (x != null && (x == a) != (x.Value == i) ||
                y != null && (y == x) != (x != null && x.Value == y.Value) ||
                saved != null && (z == null || z.Peer != saved || z.Value != -saved.Value ||
                (x == z) != (x != null && x.Value == z.Value))) {
                return -1;
            }
        }
        PairNode? first = Read(left);
        PairNode? second = Read(right);
        return (first == null ? 0 : first.Value) * 65536 + (second == null ? 0 : second.Value) * 256 +
            (saved == null ? 0 : -saved.Value);
    }

    [CCSC.NativeExport("single_root")]
    public static int SingleRoot(int n, uint seed) {
        Bucket? root = null;
        int result = 0;
        for (int i = 0; i < n; i++) {
            seed = seed * 1664525u + 1013904223u;
            PairNode x = new PairNode { Value = i };
            PairNode y = new PairNode { Value = -i, Peer = x };
            x.Peer = y;
            Bucket next = new Bucket { Item = x };
            PairNode? old = root == null ? null : root.Item;
            if ((seed & 256) != 0) {
                root = next;
            } else if (root != null && (seed & 512) != 0) {
                root.Item = x;
            }
            PairNode? peer = old == null ? null : old.Peer;
            if (peer != null) {
                if (peer.Peer != old) {
                    return -1;
                }
                result = result * 31 + peer.Value;
            }
        }
        return result;
    }

    [CCSC.NativeExport("mixed_roots")]
    public static int MixedRoots(int n, uint seed) {
        Anchor input = new Anchor { Child = new Bucket { Item = new PairNode { Value = -3 } } };
        return Walk(input, n, seed);
    }

    private static int Walk(Anchor input, int n, uint seed) {
        Anchor current = input;
        Bucket? prior = null;
        int digest = 0;
        for (int i = 0; i < n; i++) {
            seed = seed * 1664525u + 1013904223u;
            PairNode? before = Read(current);
            Bucket? captured = current.Child;
            PairNode cell = new PairNode { Value = i };
            cell.Peer = cell;
            Bucket fresh = new Bucket { Item = cell };
            Anchor next = new Anchor { Child = prior };
            prior = fresh;
            current = (seed & 128) == 0 ? input : next;
            PairNode? after = captured == null ? null : captured.Item;
            if (before != after) {
                return -1;
            }
            digest = digest * 31 + (before == null ? 7 : before.Value);
        }
        return digest;
    }

    [CCSC.NativeExport("narrow_length")]
    public static int NarrowLength(int input) => Sum((sbyte) input);

    private static int Sum(sbyte n) {
        PairNode? head = null;
        for (int i = 0; n > i; i++) {
            head = new PairNode { Value = i, Peer = head };
        }
        int total = 0;
        while (head != null) {
            total += head.Value;
            head = head.Peer;
        }
        return total;
    }

    private static int Measure(int input, ref int calls) {
        calls++;
        return input;
    }

    [CCSC.NativeExport("computed")]
    public static int Computed(int input) {
        int calls = 0;
        int n = Measure(input, ref calls) & 255;
        PairNode? head = null;
        for (int i = 0; i < n; i++) {
            head = new PairNode { Value = i, Peer = head };
        }
        int total = calls * 100000;
        while (head != null) {
            total += head.Value;
            head = head.Peer;
        }
        return total;
    }

}
