internal abstract class Unused {

    public abstract int Missing();

}

internal abstract class Value {

    public abstract int Read();

}

internal sealed class Left : Value {

    public override int Read() => 2;

}

internal sealed class Right : Value {

    public override int Read() => 3;

}

public static class Choice {

    private static int Uncalled(Unused item) => item.Missing();

    public static int Choose(int x, int y) {
        Value value = x > y ? new Left() : new Right();
        return value.Read();
    }

}
