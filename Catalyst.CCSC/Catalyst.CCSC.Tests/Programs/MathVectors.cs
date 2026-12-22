// Concrete controls for the generic Catalyst.Mathematics workloads.
internal readonly struct Float2 {

    public float X { get; }

    public float Y { get; }

    public Float2(float x, float y) {
        X = x;
        Y = y;
    }

    public static Float2 operator +(Float2 a, Float2 b) => new(a.X + b.X, a.Y + b.Y);

    public static Float2 operator *(Float2 a, float scale) => new(a.X * scale, a.Y * scale);

}

internal readonly struct Float3 {

    public float X { get; }

    public float Y { get; }

    public float Z { get; }

    public Float3(float x, float y, float z) {
        X = x;
        Y = y;
        Z = z;
    }

    public static float Dot(Float3 a, Float3 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;

}

internal readonly struct Float4 {

    public float X { get; }

    public float Y { get; }

    public float Z { get; }

    public float W { get; }

    public Float4(float x, float y, float z, float w) {
        X = x;
        Y = y;
        Z = z;
        W = w;
    }

    public static Float4 Lerp(Float4 a, Float4 b, float t) => new(
        a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t,
        a.Z + (b.Z - a.Z) * t, a.W + (b.W - a.W) * t);

}
