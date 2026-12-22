#include <stdio.h>
#include <time.h>

extern int window(int, unsigned), observe(int, unsigned), changing(int, unsigned), runtime_length(int);

int main(void)
{
    int (*cases[])(int, unsigned) = {window, observe, changing};
    const char* names[] = {"window", "observe", "changing", "runtime_length"};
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
                int n = i == 3 ? 2 * (1 + k % 128) : 100000 + k;
                count += n;
                checksum += (unsigned)(i == 3 ? runtime_length(n) : cases[i](n, k));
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
