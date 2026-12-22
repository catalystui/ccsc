#nullable enable

internal sealed class Generation {

    public Generation? Next;

    public int Value;

}

public static class Generations {

    private static Generation? Make(int count, int seed) {
        Generation? top = null;
        while (count-- > 0) {
            top = new Generation { Next = top, Value = seed ^ count };
        }
        return top;
    }

    private static Generation? Forward(int seed, int count) => Make(seed: seed, count: count);

    public static int Chains(int x, int y) {
        int result = 0;
        for (int i = 0; i < 37; i++) {
            Generation? first = Forward(x, (y + i) & 15);
            Generation? alias = first;
            Generation? second = Make(3, i);
            if (alias != null) {
                alias.Value += i;
            }
            if (first == second) {
                return -1;
            }
            while (first != null) {
                result = result * 31 + first.Value;
                first = first.Next;
            }
            if (second != null) {
                result ^= second.Value;
            }
        }
        return result;
    }

}
