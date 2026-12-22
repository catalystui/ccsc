#nullable enable

internal sealed class Sample {

    public int Value;

    public Sample? Next;

}

public static class OwnershipBench {

    private static int Read(Sample item) => item.Value;

    private static Sample Make(int value) => new Sample { Value = value };

    [CCSC.NativeExport("bench_primitive")]
    public static int Primitive(int n) {
        int first = 0, second = 0;
        for (int i = 0; i < n; i++) {
            int value = i * 17 ^ (i >> 3);
            if (i % 2 == 0) {
                first = value;
            }
            if (i % 3 == 0) {
                second = value;
            }
        }
        return first ^ second;
    }

    [CCSC.NativeExport("bench_scalar")]
    public static int Scalar(int n) {
        int first = 0, second = 0;
        for (int i = 0; i < n; i++) {
            int value = i * 17 ^ (i >> 3);
            Sample item = new Sample { Value = value };
            if (i % 2 == 0) {
                first = item.Value;
            }
            if (i % 3 == 0) {
                second = item.Value;
            }
        }
        return first ^ second;
    }

    [CCSC.NativeExport("bench_borrow")]
    public static int Borrow(int n) {
        int first = 0, second = 0;
        for (int i = 0; i < n; i++) {
            int value = i * 17 ^ (i >> 3);
            Sample item = new Sample { Value = value };
            if (i % 2 == 0) {
                first = Read(item);
            }
            if (i % 3 == 0) {
                second = Read(item);
            }
        }
        return first ^ second;
    }

    [CCSC.NativeExport("bench_factory")]
    public static int Factory(int n) {
        int first = 0, second = 0;
        for (int i = 0; i < n; i++) {
            int value = i * 17 ^ (i >> 3);
            Sample item = Make(value);
            if (i % 2 == 0) {
                first = item.Value;
            }
            if (i % 3 == 0) {
                second = item.Value;
            }
        }
        return first ^ second;
    }

    [CCSC.NativeExport("bench_shared")]
    public static int Shared(int n) {
        int first = 0, second = 0;
        Sample? a = null, b = null;
        for (int i = 0; i < n; i++) {
            int value = i * 17 ^ (i >> 3);
            Sample item = new Sample { Value = value };
            if (i % 2 == 0) {
                a = item;
            }
            if (i % 3 == 0) {
                b = item;
            }
        }
        if (a != null) {
            first = a.Value;
        }
        if (b != null) {
            second = b.Value;
        }
        return first ^ second;
    }

    [CCSC.NativeExport("bench_cycle")]
    public static int Cycle(int n) {
        int first = 0, second = 0;
        Sample? a = null, b = null;
        for (int i = 0; i < n; i++) {
            int value = i * 17 ^ (i >> 3);
            Sample item = new Sample { Value = value };
            Sample peer = new Sample();
            item.Next = peer;
            peer.Next = item;
            if (i % 2 == 0) {
                a = item;
            }
            if (i % 3 == 0) {
                b = peer;
            }
        }
        if (a != null) {
            first = a.Value;
        }
        if (b != null) {
            b = b.Next;
        }
        if (b != null) {
            second = b.Value;
        }
        return first ^ second;
    }

}
