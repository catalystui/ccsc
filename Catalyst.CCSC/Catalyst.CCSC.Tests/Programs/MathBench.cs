using System;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

#if CATALYST
using Catalyst.Mathematics.Color;
using Catalyst.Mathematics.Geometry;
using Point = Catalyst.Mathematics.Vector2<float>;
#else
using Point = Float2;
#endif

internal static class MathBench {

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate double Kernel(int count, int seed);

    private static void Measure(string label, Kernel kernel, int count, int seed, double expected) {
        const int SAMPLES = 7;
        double[] times = new double[SAMPLES];
        long[] bytes = new long[SAMPLES];
        for (int i = 0; i < 3; i++) {
            if (kernel(count, seed) != expected) {
                throw new InvalidOperationException(label + " failed warmup checksum");
            }
        }
        _ = GC.GetAllocatedBytesForCurrentThread();
        int gen0 = GC.CollectionCount(0);
        int gen1 = GC.CollectionCount(1);
        int gen2 = GC.CollectionCount(2);
        for (int i = 0; i < SAMPLES; i++) {
            long start = GC.GetAllocatedBytesForCurrentThread();
            long tick = Stopwatch.GetTimestamp();
            double result = kernel(count, seed);
            long elapsed = Stopwatch.GetTimestamp() - tick;
            bytes[i] = GC.GetAllocatedBytesForCurrentThread() - start;
            if (result != expected || !double.IsFinite(result)) {
                throw new InvalidOperationException($"{label} returned {result}, expected {expected}");
            }
            times[i] = elapsed * 1e9 / Stopwatch.Frequency / count;
        }
        int collections0 = GC.CollectionCount(0) - gen0;
        int collections1 = GC.CollectionCount(1) - gen1;
        int collections2 = GC.CollectionCount(2) - gen2;
        Array.Sort(times);
        Array.Sort(bytes);
        Console.WriteLine($"{label,-25} {times[SAMPLES / 2],8:F3} {bytes[SAMPLES / 2],12}   {collections0}/{collections1}/{collections2}   {expected:R}");
    }

    private readonly struct BlendValue : IColor {

        public float Blend(float t) => 5.75f - 1.75f * t;

    }

    private static IColor? _escaped;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static float Publish(IColor color, float t) {
        _escaped = color;
        return color.Blend(t);
    }

    private static double Constrained<T>(T color, int count, int seed) where T : struct, IColor {
        double sum = 0;
        for (int i = 0; i < count; i++) {
            sum += color.Blend(((i + seed) & 255) / 256f);
        }
        return sum;
    }

    private static double Local(int count, int seed) {
        double sum = 0;
        for (int i = 0; i < count; i++) {
            IColor color = new BlendValue();
            sum += color.Blend(((i + seed) & 255) / 256f);
        }
        return sum;
    }

    private static double Consume(int count, int seed, bool each) {
        IColor? shared = each ? null : new BlendValue();
        double sum = 0;
        for (int i = 0; i < count; i++) {
            IColor color = shared ?? new BlendValue();
            float t = ((i + seed) & 255) / 256f;
            sum += Publish(color, t);
        }
        return sum;
    }

    private static double Normalized(int count, int seed) {
        double sum = 0;
        for (int i = 0; i < count; i++) {
            float x = (i + seed) & 255;
            float y = i & 31;
            float square = x * x + y * y;
            float scale = square == 0 ? 0 : (float) (1.0 / Math.Sqrt(square));
            sum += x * scale + 3 * (y * scale);
        }
        return sum;
    }

    private static double Reference(string name, int count, int seed) {
        double sum = 0;
        for (int i = 0; i < count; i++) {
            int k = i + seed;
            int x = k & 255;
            int y = (k >> 3) & 127;
            int u = (k & 31) - 16;
            int v = (k & 15) - 8;
            sum += name switch {
                "Bounds" => (x < 103 ? -25 : x > 178 ? 50 : x - 128) + (x < 64 ? 64 : x > 160 ? 160 : x),
                "Transform" => x + 3 * y + (seed >= 0 ? 1 : -1) * (u + 3 * v) / 8.0,
                "Move2" => x + 3 * y + (u + 3 * v) / 8.0,
                "Dot3" => x * u + y * v + (k & 63) * ((k >> 5) & 31),
                "Blend4" or "ColorBlend" => 5.75 - 1.75 * x / 256.0,
                _ => throw new ArgumentException(name)
            };
        }
        return sum;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static object Box(Point point) => point;

    private static double Boxing(int count, int seed) {
        double sum = 0;
        for (int i = 0; i < count; i++) {
            Point point = (Point) Box(new Point((i + seed) & 255, i & 31));
            sum += point.X + point.Y;
        }
        return sum;
    }

#if CATALYST
    private static double Normalize2(int count, int seed) {
        double sum = 0;
        for (int i = 0; i < count; i++) {
            Point p = new Point((i + seed) & 255, i & 31).Normalize();
            sum += p.X + 3 * p.Y;
        }
        return sum;
    }

    private static double Color(int count, int seed) {
        Color128 a = new(1, 0, 0.25f, 1);
        Color128 b = new(0, 0.5f, 1, 0);
        double sum = 0;
        for (int i = 0; i < count; i++) {
            Color128 c = Color128.Lerp(a, b, ((i + seed) & 255) / 256f);
            sum += c.R + 2 * c.G + 3 * c.B + 4 * c.A;
        }
        return sum;
    }

    private static double Contains(int count, int seed) {
        Catalyst.Mathematics.Range<int> range = new(new(32, false), new(192, true));
        int hits = 0;
        for (int i = 0; i < count; i++) {
            if (range.Within((i + seed) & 255)) {
                hits++;
            }
        }
        return hits;
    }

    private static double Rotate(int count, int seed) {
        double sum = 0;
        for (int i = 0; i < count; i++) {
            sum += Angle.FromDegrees(((i + seed) & 1023) - 512).Normalize().Radians;
        }
        return sum;
    }
#endif

    public static void Main(string[] args) {
        int count = int.Parse(args[1]);
        int seed = int.Parse(args[2]);
        Console.WriteLine($"{RuntimeInformation.FrameworkDescription}, {RuntimeInformation.RuntimeIdentifier}, count={count}, seed={seed}");
        Console.WriteLine("Kernel                       ns/op  managed B/batch  GC 0/1/2   checksum");
        IntPtr library = NativeLibrary.Load(args[0]);
        void Compare(string name, Kernel managed) {
            double expected = Reference(name, count, seed);
            Kernel native = Marshal.GetDelegateForFunctionPointer<Kernel>(NativeLibrary.GetExport(library, name));
            Measure("CCSC " + name, native, count, seed, expected);
            bool contract = name is "Transform" or "ColorBlend";
            Measure((contract ? ".NET interface " : ".NET concrete ") + name, managed, count, seed, expected);
            if (contract) {
                return;
            }
            Kernel generic = name switch {
                "Move2" => GenericMath.GenericMove2,
                "Dot3" => GenericMath.GenericDot3,
                "Blend4" => GenericMath.GenericBlend4,
                _ => throw new ArgumentException(name)
            };
            Kernel specialized = Marshal.GetDelegateForFunctionPointer<Kernel>(NativeLibrary.GetExport(library, "Generic" + name));
            Measure("CCSC generic " + name, specialized, count, seed, expected);
            Measure(".NET generic " + name, generic, count, seed, expected);
#if CATALYST
            Kernel original = name switch {
                "Move2" => Original.MathKernels.Move2,
                "Dot3" => Original.MathKernels.Dot3,
                "Blend4" => Original.MathKernels.Blend4,
                _ => throw new ArgumentException(name)
            };
            Measure(".NET Catalyst " + name, original, count, seed, expected);
#endif
        }
        Compare("Move2", MathKernels.Move2);
        Compare("Dot3", MathKernels.Dot3);
        Compare("Blend4", MathKernels.Blend4);
        Compare("Transform", InterfaceMath.Transform);
        Compare("ColorBlend", InterfaceMath.ColorBlend);
        double bounds = Reference("Bounds", count, seed);
        Kernel bound = Marshal.GetDelegateForFunctionPointer<Kernel>(NativeLibrary.GetExport(library, "GenericBounds"));
        Measure("CCSC generic Bounds", bound, count, seed, bounds);
        Measure(".NET generic Bounds", GenericMath.GenericBounds, count, seed, bounds);
        double normalized = Normalized(count, seed);
        Kernel normalize = Marshal.GetDelegateForFunctionPointer<Kernel>(NativeLibrary.GetExport(library, "GenericNormalize2"));
        Measure("CCSC generic Normalize2", normalize, count, seed, normalized);
        Measure(".NET generic Normalize2", GenericMath.GenericNormalize2, count, seed, normalized);
#if CATALYST
        Measure(".NET Catalyst Color128", Color, count, seed, Reference("Blend4", count, seed));
        Measure(".NET Catalyst Normalize2", Normalize2, count, seed, normalized);
        Measure(".NET Catalyst Range", Contains, count, seed, Contains(count, seed));
        Measure(".NET Catalyst Angle", Rotate, count, seed, Rotate(count, seed));
#endif
        double blend = Reference("ColorBlend", count, seed);
        Measure(".NET constrained", (n, s) => Constrained(new BlendValue(), n, s), count, seed, blend);
        Measure(".NET local interface", Local, count, seed, blend);
        Measure(".NET shared box", (n, s) => Consume(n, s, false), count, seed, blend);
        Measure(".NET escaping interface", (n, s) => Consume(n, s, true), count, seed, blend);
        Measure(".NET boxing control", Boxing, count, seed, Boxing(count, seed));
        NativeLibrary.Free(library);
    }

}
