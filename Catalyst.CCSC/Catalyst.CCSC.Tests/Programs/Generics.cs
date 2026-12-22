using System.Numerics;

interface ISource<T> {

    T Read();

}

abstract class Source<T> : ISource<T> {

    public abstract T Read();

}

sealed class Store<T> : Source<T> {

    public T Value;

    public Store(T value) {
        Value = value;
    }

    public override T Read() => Value;

    public U Choose<U>(U item) => item;

}

struct Wrapper<T> {

    public T Value;

    public Wrapper(T value) {
        Value = value;
    }

    public T this[int index] {
        get => Value;
        set => Value = value;
    }

    public static implicit operator Wrapper<T>(T value) => new(value);

}

interface ICombine<T> {

    static abstract T Combine(T left, T right);

}

struct Difference : ICombine<int> {

    public static int Combine(int left, int right) => left - right;

}

interface ISum<T> where T : ISum<T> {

    static abstract T operator +(T x, T y);

}

struct Amount : ISum<Amount>, ISource<int>, IAdditionOperators<Amount, Amount, Amount> {

    public int Value;

    public int Read() => Value;

    public static Amount operator +(Amount x, Amount y) => new Amount { Value = x.Value + y.Value };

}

public static class Generics {

    private static T Add<T>(T x, T y) where T : INumber<T> => x + y + T.Zero;

    private static T Product<T>(T x, T y) where T : IMultiplyOperators<T, T, T>, IMultiplicativeIdentity<T, T> => x * y * T.MultiplicativeIdentity;

    private static T Mix<T, U>(T x, T y) where U : ICombine<T> => U.Combine(x, y);

    private static T Plus<T>(T a, T b) where T : IAdditionOperators<T, T, T> => a + b;

    private static T Sum<T>(T x, T y) where T : ISum<T> => x + y;

    private static int Read<T>(T value) where T : struct, ISource<int> => value.Read();

    private static T Fetch<T>(ISource<T> source) => source.Read();

    private static T Create<T>() where T : new() => new T();

    private static T Left<T, U>(T value, U other) where T : notnull => value;

    private static T Swap<T>(ref T x, in T y, out T old) where T : unmanaged {
        old = x;
        x = y;
        return x;
    }

    private static T Smaller<T>(T a, T b) where T : INumber<T> => T.Min(a, b);

    private static T Larger<T>(T a, T b) where T : INumber<T> => T.Max(a, b);

    private static T Negate<T>(T x) where T : INumber<T> => -x;

    public static int Extremes(int x, int y) => Smaller(x, y) + (int) Larger((uint) x, (uint) y) + Negate((short) x);

    private static T PickMin<T>(T a, T b) where T : INumber<T> => a < b ? a : b;

    private static T Quotient<T>(T a, T b) where T : INumber<T> => a / b;

    public static int Numeric(int x, int y) => (int) PickMin((uint) x, (uint) y) + Quotient(x, (y & 63) + 1);

    private static T Even<T>(T a, T b, int n) => n == 0 ? a : Odd(b, a, n - 1);

    private static T Odd<T>(T a, T b, int n) => n == 0 ? b : Even(a, b, n - 1);

    private static T Pick<T>(T a, T b) => a;

    private static T Pick<T>(T a, int b, T c) => c;

    private static T Unused<T>(T value) => Unused(value);

    private static void Expand<T>() => Expand<Wrapper<T>>();

    private static void Unreachable() => Expand<int>();

    public static int Arithmetic(int x, int y) => Add(x, y) + Product<int>(x, y) + Add((byte) x, (byte) y);

    public static int Standard(int x, int y) => Plus(new Amount { Value = x }, new Amount { Value = y }).Value;

    public static int Contracts(int x, int y) => Read(Sum(new Amount { Value = x }, new Amount { Value = y })) + Mix<int, Difference>(x, y);

    public static int Instances(int x, int y) {
        Store<int> s = new Store<int>(x);
        Wrapper<Store<int>> a = new Wrapper<Store<int>>(s);
        Wrapper<Store<int>> b = a;
        Store<int> alias = b.Value;
        if (alias != null) {
            alias.Value += y;
        }
        return Fetch<int>(s) + s.Choose(y);
    }

    public static int Nested(int x, int y) {
        Amount zero = Create<Amount>();
        Wrapper<int> a = x;
        Wrapper<Wrapper<int>> b = new Wrapper<Wrapper<int>>(a);
        a[0] = y;
        return b.Value[0] - a[1] + zero.Value;
    }

    public static int Recursive(int x, int y) => Even(x, y, y & 15) + Odd(x, y, x & 15);

    public static int Overloads(int x, int y) => Pick(x, y) + Pick<int>(y, 2, x) + Left(y, (long) x);

    public static int Addresses(int x, int y) {
        int old;
        int next = Swap(ref x, in y, out old);
        return x + old + next;
    }

}
