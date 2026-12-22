class Parent { }
sealed class Child : Parent { }

struct Choice {

    public int Value;

    public Choice(Parent item) {
        Value = 1;
    }

    public Choice(Child item) {
        Value = 2;
    }

    public int this[Parent item] => 3;

    public int this[Child item] => 4;

    public static int operator +(Choice left, Parent right) => 5;

    public static int operator +(Choice left, Child right) => 6;

    public static implicit operator Choice(Parent item) => new Choice(item);

    public static implicit operator Choice(Child item) => new Choice(item);

}

class Outer<T> {

    public struct Inner<U> {

        public T Value;

        public U Other;

        public T Read() => Value;

    }

}

interface ISelect {

    T Choose<T>(T x, T y);

}

sealed class First : ISelect {

    public T Choose<T>(T x, T y) => x;

}

sealed class Last : ISelect {

    T ISelect.Choose<T>(T x, T y) => y;

}

abstract class VirtualChoice {

    public abstract T Choose<T>(T first, T second);

}

sealed class Override : VirtualChoice {

    public override T Choose<T>(T first, T second) => second;

}

public static class Specialization {

    public static int Virtual(int x, int y) {
        VirtualChoice choice = new Override();
        return choice.Choose(x, y);
    }

    private static int Inspect(Parent item) => 7;

    private static int Inspect(Child item) => 8;

    private static int Pick<T>(T item) where T : Parent => new Choice(item).Value;

    private static int Bound<T>(T item) where T : Parent {
        Choice choice = new(item);
        return Inspect(item) * 100 + choice[item] * 10 + (choice + item);
    }

    private static int Converted<T>(T item) where T : Parent {
        Choice choice = item;
        return choice.Value;
    }

    public static int Constructor(int x, int y) => Pick(new Child());

    public static int Overloads(int x, int y) => Bound(new Child());

    public static int Conversion(int x, int y) => Converted(new Child());

    public static int Nested(int x, int y) {
        Outer<int>.Inner<long> value = new Outer<int>.Inner<long> { Value = x, Other = y };
        ISelect op = x > y ? new First() : new Last();
        return op.Choose(value.Read(), y);
    }

}
