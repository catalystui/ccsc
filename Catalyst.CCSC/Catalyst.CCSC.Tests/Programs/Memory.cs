using CCSC;
using IP = int*;

internal static class Memory {

    [NativeExport("pick")]
    static int PickAll(int* p) => Pick(p) + Pick(&p) + Pick(ref p) + Pick((byte*) p);

    static int Pick(IP p) => 1;

    static int Pick(int** p) => 2;

    static int Pick(ref int* p) => 4;

    static int Pick(byte* p) => 8;

    [NativeImport("native_alias")]
    static extern ref int Alias(ref int x, in int y, out int z);

    [NativeExport("ref_cell")]
    static ref int Cell(int* p, int n) => ref p[n];

    [NativeExport("memory")]
    static int Run(int* p) {
        ref int r = ref Cell(p, 0);
        ref int alias = ref r;
        r = ref p[1];
        alias = 10;
        r = 20;
        Alias(ref alias, in alias, out int written)++;
        int i = 0;
        p[i++] += i++;
        r += written;
        int** pp = &p;
        *(*pp + 2) = alias;
        byte* bytes = stackalloc byte[16];
        int* unaligned = (int*) (bytes + 1);
        *unaligned = 40;
        ++*unaligned;
        return r + alias + *unaligned + i;
    }

    [NativeExport("dist")]
    static long Distance(int** p, uint n) {
        int** q = n + p;
        q--;
        q += 2u;
        q -= 1;
        return p - q;
    }

    [NativeExport("ptr_size")]
    static int Size() => sizeof(byte**) + sizeof(int) + sizeof(bool);

    [NativeExport("stack")]
    static int Buffers(int n) {
        int i = 2;
        int* init = stackalloc[] { i++, i++, i };
        int* previous = null;
        for (int j = 0; j < 2; j++) {
            int* a = stackalloc int[n];
            a[0] = j + 10;
            if (j > 0) return previous[0] + a[0] + init[0] + init[1] + init[2];
            previous = a;
        }
        return 0;
    }

    static int Read(in int a, int b) => a + b;
    [NativeExport("arguments")]
    static int Args(int n) => Read(n, ++n) + Read(n + 1, ++n);

    static ref readonly int First(in int x) => ref x;

    static void Rebind(ref int x, ref int y) {
        x = ref y;
        x += 7;
    }

    static void Output(out int x) => x = 99;

    static long Widen(in long x) => x;

    static ref int Choose(bool left, ref int a, ref int b) => ref (left ? ref a : ref b);
    [NativeExport("reference_modes")]
    static long ReferenceModes() {
        int a = 3, b = 5;
        ref readonly int first = ref First(in a);
        Rebind(ref a, ref b);
        Output(out _);
        Output(out int _);
        Choose(false, ref a, ref b)++;
        return Widen((short) -4) + first * 10 + b;
    }

    [NativeExport("pointer_bits")]
    static bool Bits(void* p) {
        int* q = (int*) p;
        if (q == null) return default(int*) == null;
        return (void*) (ulong) q == p && q < q + 1 && q >= (int*) p;
    }

}
