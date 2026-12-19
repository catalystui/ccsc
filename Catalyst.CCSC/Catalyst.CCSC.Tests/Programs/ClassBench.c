#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <time.h>

#ifdef REFERENCE_C
typedef struct { int x, y; } Point;
#ifdef _MSC_VER
__declspec(noinline)
#else
__attribute__((noinline))
#endif
static int Native(int x, int y) {
    Point p = {x, y};
    return p.x + p.y;
}
#else
extern int Primitive(int, int), Structure(int, int), Add(int, int), Factory(int, int);
#endif

static void measure(const char *name, int (*run)(int, int), unsigned n) {
    unsigned sum = 0;
    clock_t start = clock();
    for (unsigned i = 0; i < n; i++) {
        sum += (unsigned)run(i & 65535, i >> 16);
    }
    printf("%s %.3f ns %u\n", name, 1e9 * (clock() - start) / CLOCKS_PER_SEC / n, sum);
}

int main(int argc, char **argv) {
    unsigned n = argc == 2 ? (unsigned)strtoul(argv[1], NULL, 10) : 50000000;
#ifdef REFERENCE_C
    measure("native", Native, n);
#else
    measure("primitive", Primitive, n);
    measure("struct", Structure, n);
    measure("class", Add, n);
    measure("factory", Factory, n);
#endif
}
