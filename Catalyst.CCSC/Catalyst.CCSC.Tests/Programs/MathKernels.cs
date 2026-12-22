// Keep the batch boundary scalar. Each lane contributes to the checksum.
public static class MathKernels {

    public static double Move2(int count, int seed) {
        double sum = 0;
        for (int i = 0; i < count; i++) {
            int k = i + seed;
            Float2 position = new(k & 255, (k >> 3) & 127);
            Float2 velocity = new((k & 31) - 16, (k & 15) - 8);
            Float2 next = position + velocity * 0.125f;
            sum += next.X + 3 * next.Y;
        }
        return sum;
    }

    public static double Dot3(int count, int seed) {
        double sum = 0;
        for (int i = 0; i < count; i++) {
            int k = i + seed;
            Float3 a = new(k & 255, (k >> 3) & 127, k & 63);
            Float3 b = new((k & 31) - 16, (k & 15) - 8, (k >> 5) & 31);
            sum += Float3.Dot(a, b);
        }
        return sum;
    }

    public static double Blend4(int count, int seed) {
        double sum = 0;
        for (int i = 0; i < count; i++) {
            int k = i + seed;
            Float4 a = new(1, 0, 0.25f, 1);
            Float4 b = new(0, 0.5f, 1, 0);
            Float4 c = Float4.Lerp(a, b, (k & 255) / 256f);
            sum += c.X + 2 * c.Y + 3 * c.Z + 4 * c.W;
        }
        return sum;
    }

}
