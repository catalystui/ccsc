#nullable enable

internal sealed class Sample {

    public int Value;

    public Sample(int value) {
        Value = value;
    }

    public Sample? Previous;

}

internal static class Input {

    [CCSC.NativeImport("read_sample")]
    private static extern int Read();

    [CCSC.NativeImport("write_sample")]
    private static extern void Write(int value);

    [CCSC.NativeExport("reverse_samples")]
    internal static void Reverse() {
        Sample? head = null;
        for (int value = Read(); value >= 0; value = Read()) {
            head = new Sample(value) { Previous = head };
        }
        while (head != null) {
            Write(head.Value);
            head = head.Previous;
        }
    }

}
