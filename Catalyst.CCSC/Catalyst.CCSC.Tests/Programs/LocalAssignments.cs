public static class LocalAssignments {

    public static long Calculate(byte start, int delta) {
        int subtotal, original = start;
        {
            var adjustment = delta + original;
            subtotal = adjustment * 2;
        }
        {
            int adjustment = 1;
            subtotal = subtotal + adjustment;
        }
        long result = subtotal;
        return result;
    }

    public static int AssignmentOrder(int x) {
        int y;
        return (y = x = x + 1) + (x = 2) + y;
    }

    public static int Narrow(int x) {
        short narrow = (short) x;
        int wide = narrow;
        return wide;
    }

    public static uint Remainder(uint x, uint divisor) {
        var remainder = x % divisor;
        return remainder;
    }

    public static double Average(float x, double y) {
        double sum = x + y;
        return sum / 2;
    }

    public static void Finish(int x) {
        x = x + 1;
    }

}
