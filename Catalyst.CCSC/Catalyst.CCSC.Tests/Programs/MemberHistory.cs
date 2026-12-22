#nullable enable

internal class Sample {

    public int Value;

    public Sample? Next;

}

internal readonly struct Series {

    public Sample? this[int n] => Build(n);

    private static Sample? Build(int n) {
        Sample? head = null;
        for (int i = 0; i < n; ++i) {
            head = new Sample { Value = i, Next = head };
        }
        return head;
    }

}

public static class MemberHistory {

    public static int HistorySum(int n) {
        Series series = default;
        Sample? sample = series[n];
        int total = 0;
        while (sample != null) {
            total += sample.Value;
            sample = sample.Next;
        }
        return total;
    }

}
