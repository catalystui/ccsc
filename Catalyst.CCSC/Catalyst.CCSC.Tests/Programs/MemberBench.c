#include <stdint.h>
#include <stdio.h>
#include <time.h>

#ifndef KERNEL
#define KERNEL Calculate
#endif

#ifndef ITERATIONS
#define ITERATIONS 10000000
#endif

#if defined(CTRL_Transform) || defined(CTRL_Direct)
int KERNEL(int x, int y)
{
    unsigned a = (unsigned)x, b = (unsigned)y;
    return (int)((2 * a - 3 * b) + (4 * a + 5 * b));
}
#elif defined(CTRL_NestedTransform)
int KERNEL(int x, int y)
{
    unsigned a = (unsigned)x, b = (unsigned)y;
    unsigned u = a * a + b * b, v = -a * a - b * b;
    return (int)((a & 1) ? -a * u - b * v : a * u + b * v);
}
#elif defined(CTRL_Compound)
int KERNEL(int x, int y)
{
    unsigned first = ((unsigned)x + (unsigned)y) ^ 7;
    unsigned second = (first + (unsigned)x) ^ 7;
    return (int)((unsigned)x + first * 3 + second * 11);
}
#elif defined(CTRL_Borrow)
int KERNEL(int x, int y)
{
    return (int)((unsigned)x + (unsigned)y);
}
#elif defined(CTRL_Retain)
int KERNEL(int x, int y)
{
    unsigned current = (unsigned)y, saved = current;
    for (int i = 0; i < (x & 15); ++i)
    {
        if (!(i & 7)) saved = current;
        current = (current + (unsigned)i) ^ 7;
    }
    return (int)(saved ^ current);
}
#elif defined(REFERENCE)
int KERNEL(int x, int y)
{
    unsigned a = (unsigned)x + 3;
    unsigned b = (unsigned)y + 3;
    return (int)(a * a + b * b);
}
#else
extern int KERNEL(int x, int y);
#endif

int main(void)
{
    int (*volatile run)(int, int) = KERNEL;
    for (int pass = 0; pass < 6; ++pass)
    {
        uint32_t sum = 0;
        clock_t start = clock();
        for (int i = 0; i < ITERATIONS; ++i)
        {
            sum += (uint32_t)run(i, (int)sum);
        }
        printf("%.3f ns %u\n", (clock() - start) * 1e9 / CLOCKS_PER_SEC / ITERATIONS, (unsigned)sum);
    }
    return 0;
}
