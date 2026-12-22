#include <pthread.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <time.h>

#ifdef REFERENCE_C
#include <stdatomic.h>

typedef struct
{
    int count;
    _Atomic int result;
} Work;

static void* increment(void* arg)
{
    Work* work = arg;
    for (int i = 0; i < work->count; i++)
    {
        atomic_fetch_add(&work->result, 1);
    }
    return NULL;
}

static void* transfer(void* arg)
{
    int* value = arg;
    *value *= 2;
    return NULL;
}

static int Transfer(int n)
{
    pthread_t t;
    if (pthread_create(&t, NULL, transfer, &n) || pthread_join(t, NULL)) abort();
    return n;
}

static int Shared(int n)
{
    Work work = {n, 0};
    pthread_t a, b;
    if (pthread_create(&a, NULL, increment, &work) || pthread_create(&b, NULL, increment, &work)) abort();
    increment(&work);
    if (pthread_join(a, NULL) || pthread_join(b, NULL)) abort();
    return atomic_load_explicit(&work.result, memory_order_relaxed);
}
#else
extern int Transfer(int), Shared(int);
#endif

static uint64_t now(void)
{
    struct timespec t;
    if (clock_gettime(CLOCK_MONOTONIC, &t)) abort();
    return (uint64_t)t.tv_sec * 1000000000 + t.tv_nsec;
}

static void measure(const char* name, int (*run)(int), int factor, int n, int iterations)
{
    for (int i = 0; i < 32; i++)
    {
        if (run(i) != factor * i) abort();
    }
    uint64_t start = now();
    for (int i = 0; i < iterations; i++)
    {
        if (run(n) != factor * n) abort();
    }
    printf("%s %.1f ns/call\n", name, (double)(now() - start) / iterations);
}

int main(void)
{
    measure("handoff", Transfer, 2, 17, 2000);
    measure("two joins", Shared, 3, 0, 1000);
    measure("30000 increments", Shared, 3, 10000, 200);
    return 0;
}
