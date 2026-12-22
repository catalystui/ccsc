#include <stdio.h>
#include <time.h>

extern int bench_primitive(int), bench_scalar(int), bench_borrow(int);
extern int bench_factory(int), bench_shared(int), bench_cycle(int);

int main(void)
{
    int (*cases[])(int) = {bench_primitive, bench_scalar, bench_borrow, bench_factory, bench_shared, bench_cycle};
    const char* names[] = {"primitive", "scalar", "borrow", "factory", "shared", "cycle"};
    for (int i = 0; i < 6; ++i)
    {
        for (int n = 0; n < 1000; ++n)
            if (cases[i](n) != bench_primitive(n)) return i + 1;
        double samples[7];
        int checksum = 0;
        for (int trial = 0; trial < 7; ++trial)
        {
            clock_t start = clock();
            for (int k = 0; k < 100; ++k)
                checksum ^= cases[i](100000 + k);
            samples[trial] = 1e9 * (clock() - start) / CLOCKS_PER_SEC / 10004950;
            for (int j = trial; j > 0 && samples[j] < samples[j - 1]; --j)
            {
                double swap = samples[j];
                samples[j] = samples[j - 1];
                samples[j - 1] = swap;
            }
        }
        printf("%s %.3f ns/iteration checksum %d\n", names[i], samples[3], checksum);
    }
    return 0;
}
