#include <stdio.h>
#include <time.h>

extern int topology(int, unsigned), mixed_roots(int, unsigned), single_root(int, unsigned), computed(int);

int main(void)
{
    int (*cases[])(int, unsigned) = {topology, mixed_roots, single_root};
    const char* names[] = {"topology", "mixed_roots", "single_root", "computed"};
    for (int i = 0; i < 4; ++i)
    {
        double samples[7];
        unsigned checksum = 0;
        for (int trial = 0; trial < 7; ++trial)
        {
            int count = 0;
            clock_t start = clock();
            for (int k = 0; k < (i == 3 ? 8192 : 10); ++k)
            {
                int n = i == 3 ? 1 + k % 255 : 100000 + k;
                count += n;
                checksum += (unsigned)(i == 3 ? computed(n) : cases[i](n, k));
            }
            samples[trial] = 1e9 * (clock() - start) / CLOCKS_PER_SEC / count;
            for (int j = trial; j > 0 && samples[j] < samples[j - 1]; --j)
            {
                double swap = samples[j];
                samples[j] = samples[j - 1];
                samples[j - 1] = swap;
            }
        }
        printf("%s %.3f ns/iteration checksum %u\n", names[i], samples[3], checksum);
    }
    return 0;
}
