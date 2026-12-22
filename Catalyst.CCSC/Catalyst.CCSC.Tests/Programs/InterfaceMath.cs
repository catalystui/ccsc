interface ITransform {

    float Apply(float value);

}

interface IScale {

    float Factor { get; }

}

sealed class Forward : ITransform, IScale {

    public float Factor => 0.125f;
    float ITransform.Apply(float value) => value * Factor;

}

sealed class Reverse : ITransform {

    public float Apply(float value) => value * -0.125f;

}

interface IColor {

    float Blend(float t);

}

sealed class Color : IColor {

    public float Blend(float t) {
        float r = 1 - t;
        float g = 0.5f * t;
        float b = 0.25f + 0.75f * t;
        float a = 1 - t;
        return r + 2 * g + 3 * b + 4 * a;
    }

}

public static class InterfaceMath {

    private static ITransform Select(bool forward) => forward ? new Forward() : new Reverse();

    public static double Transform(int count, int seed) {
        ITransform operation = Select(seed >= 0);
        double sum = 0;
        for (int i = 0; i < count; i++) {
            int k = i + seed;
            float x = (k & 255) + operation.Apply((k & 31) - 16);
            float y = ((k >> 3) & 127) + operation.Apply((k & 15) - 8);
            sum += x + 3 * y;
        }
        return sum;
    }

    public static double ColorBlend(int count, int seed) {
        IColor color = new Color();
        double sum = 0;
        for (int i = 0; i < count; i++) {
            sum += color.Blend(((i + seed) & 255) / 256f);
        }
        return sum;
    }

}
