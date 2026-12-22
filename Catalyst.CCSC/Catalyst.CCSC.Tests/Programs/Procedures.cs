using CCSC;
using Numbers = Demo.Library.Numbers;

namespace Demo.Entry;

internal static class Procedures {

    [NativeExport("exercise")]
    public static long Exercise(int n) {
        int i = 1;
        int order = Pack(second: i++, first: i++);
        Record(order);
        if (Numbers.Even(n) && n != 0) Record(Parity(n - 1));
        return Numbers.Factorial(n) + Numbers.Pick((short) -3) + Numbers.Pick(4L) + order;
    }

    private static int Pack(int first, int second) => first * 10 + second;

    internal static bool Odd(int n) => n != 0 && Numbers.Even(n - 1);

    private static int Parity(int n) {
        if (Odd(n)) return 1;
        return 0;
    }

    [NativeImport("record_value")]
    private static extern void Record(int value);

    [NativeImport("adjust_small")]
    private static extern sbyte Adjust(sbyte value, byte amount);

    [NativeExport("adjust_twice")]
    private static sbyte Twice(sbyte value) => Adjust(Adjust(value, 2), 3);

}
