#include <stdint.h>
#include <stdio.h>
#include <time.h>

#ifndef KERNEL
#define KERNEL Calculate
#endif

#ifdef REFERENCE
int KERNEL(int x, int y) {
    unsigned a = (unsigned)x + 3;
    unsigned b = (unsigned)y + 3;
    return (int)(a * a + b * b);
}
#else
extern int KERNEL(int x, int y);
#endif

int main(void) {
    int (*volatile run)(int, int) = KERNEL;
    for (int pass = 0; pass < 6; ++pass) {
        uint32_t sum = 0;
        clock_t start = clock();
        for (int i = 0; i < 10000000; ++i) {
            sum += (uint32_t)run(i, (int)sum);
        }
        printf("%.3f ns %u\n", (clock() - start) * 100.0 / CLOCKS_PER_SEC, (unsigned)sum);
    }
    return 0;
}
