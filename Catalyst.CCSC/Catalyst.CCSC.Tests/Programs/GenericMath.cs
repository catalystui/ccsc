using System;
using System.Numerics;

internal readonly struct Vec2<T> where T : struct, INumber<T> {

    public T X { get; }

    public T Y { get; }

    public Vec2(T x, T y) {
        X = x;
        Y = y;
    }

    public static Vec2<T> operator +(Vec2<T> a, Vec2<T> b) => new(a.X + b.X, a.Y + b.Y);

    public static Vec2<T> operator *(Vec2<T> a, T scale) => new(a.X * scale, a.Y * scale);

}

internal readonly struct Vec3<T> where T : struct, INumber<T> {

    public T X { get; }

    public T Y { get; }

    public T Z { get; }

    public Vec3(T x, T y, T z) {
        X = x;
        Y = y;
        Z = z;
    }

    public static T Dot(Vec3<T> a, Vec3<T> b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;

}

internal readonly struct Vec4<T> where T : struct, INumber<T> {

    public T X { get; }

    public T Y { get; }

    public T Z { get; }

    public T W { get; }

    public Vec4(T x, T y, T z, T w) {
        X = x;
        Y = y;
        Z = z;
        W = w;
    }

    public static Vec4<T> Lerp(Vec4<T> a, Vec4<T> b, T t) => new(
        a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t,
        a.Z + (b.Z - a.Z) * t, a.W + (b.W - a.W) * t);

}

public static class GenericMath {

    private static T Bound<T>(T x, T low, T high) where T : INumber<T> => T.Max(low, T.Min(x, high));

    public static double GenericBounds(int count, int seed) {
        double sum = 0;
        for (int i = 0; i < count; i++) {
            int k = (i + seed) & 255;
            sum += Bound(k - 128, -25, 50) + Bound((uint) k, 64u, 160u);
        }
        return sum;
    }

    private static Vec2<T> Normalize<T>(Vec2<T> value) where T : struct, INumber<T> {
        T square = value.X * value.X + value.Y * value.Y;
        if (square == T.Zero) {
            return value;
        }
        T inverse = T.CreateChecked(1.0 / Math.Sqrt(double.CreateChecked(square)));
        return value * inverse;
    }

    public static double GenericNormalize2(int count, int seed) {
        double sum = 0;
        for (int i = 0; i < count; i++) {
            Vec2<float> result = Normalize(new Vec2<float>((i + seed) & 255, i & 31));
            sum += result.X + 3 * result.Y;
        }
        return sum;
    }

    public static double GenericMove2(int count, int seed) {
        double sum = 0;
        for (int i = 0; i < count; i++) {
            int k = i + seed;
            Vec2<float> position = new(k & 255, (k >> 3) & 127);
            Vec2<float> velocity = new((k & 31) - 16, (k & 15) - 8);
            Vec2<float> next = position + velocity * 0.125f;
            sum += next.X + 3 * next.Y;
        }
        return sum;
    }

    public static double GenericDot3(int count, int seed) {
        double sum = 0;
        for (int i = 0; i < count; i++) {
            int k = i + seed;
            Vec3<float> a = new(k & 255, (k >> 3) & 127, k & 63);
            Vec3<float> b = new((k & 31) - 16, (k & 15) - 8, (k >> 5) & 31);
            sum += Vec3<float>.Dot(a, b);
        }
        return sum;
    }

    public static double GenericBlend4(int count, int seed) {
        double sum = 0;
        for (int i = 0; i < count; i++) {
            int k = i + seed;
            Vec4<float> a = new(1, 0, 0.25f, 1);
            Vec4<float> b = new(0, 0.5f, 1, 0);
            Vec4<float> c = Vec4<float>.Lerp(a, b, (k & 255) / 256f);
            sum += c.X + 2 * c.Y + 3 * c.Z + 4 * c.W;
        }
        return sum;
    }

}
