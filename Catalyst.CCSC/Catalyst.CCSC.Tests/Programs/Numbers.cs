namespace Demo.Library;

internal static class Numbers {

    internal static long Factorial(int n) {
        if (n <= 1) return 1;
        return n * Factorial(n - 1);
    }

    internal static bool Even(int n) => n == 0 || global::Demo.Entry.Procedures.Odd(n - 1);

    internal static int Pick(int value) => value * 2;

    internal static long Pick(long value) => value + 10;

}
