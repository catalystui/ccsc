public static class PrimitiveControlFlow {

    public static int Compare(double a, double b) {
        int mask = 0;
        if (a == b) mask |= 1;
        if (a != b) mask |= 2;
        if (a < b) mask |= 4;
        if (a <= b) mask |= 8;
        if (a > b) mask |= 16;
        if (a >= b) mask |= 32;
        return mask;
    }

    public static bool Ordered(long left, uint middle, ulong right) {
        return left < middle && middle <= right;
    }

    public static int Logic(bool first, bool second) {
        int hits = 0;
        bool lazy = first && (second || ++hits == 1);
        bool eager = (lazy & (++hits > 0)) | (!second ^ first);
        if (eager != lazy) hits += 4;
        return hits;
    }

    public static bool Toggle(bool a, bool b) {
        a &= !b;
        b |= a;
        a ^= !b;
        return a == b && a;
    }

    public static int Small(sbyte value, char letter) {
        value /= -1;
        letter++;
        return value + letter;
    }

    public static bool Guard(int divisor) {
        return divisor == 0 || (100 / divisor >= 10 && 100 % divisor == 0);
    }

    public static long Shift(long value, int count) {
        return (value >> count) ^ (value >>> count) ^ (value << count);
    }

    public static bool ShiftSigns(int value, int count) {
        return (value >> count) < 0 && (value >>> count) >= 0;
    }

    public static uint Bits(uint value, int count) {
        value <<= count;
        value >>= 1;
        value >>>= 1;
        value &= 0xff;
        value ^= 3;
        value |= 4;
        return ~value;
    }

    public static int Update(byte b, short s, int x) {
        int old = b++;
        int next = --s;
        b += (byte) 2;
        s *= (short) 3;
        x += (x = 5);
        x -= b;
        x /= 2;
        x %= 7;
        return old + next + s + x;
    }

    public static double Floating(double value) {
        double old = value--;
        double next = ++value;
        value %= 2.5;
        return old + next + value;
    }

    public static int Loops(int limit) {
        int total = 0;
        for (int i = 0; i < limit; ++i) {
            int fresh = 1;
            if (i == 1) continue;
            int j = 0;
            while (j < 5) {
                ++j;
                if (j == 2) continue;
                if (j == 4) break;
                else fresh += j;
            }
            total += fresh;
            if (i >= 5) break;
        }
        return total;
    }

    public static int Count(int n) {
        for (;;) {
            if (n <= 0) return n;
            int previous = n--;
            if (previous == 1) break;
        }
        return n;
    }

}
