// Darwin ARM64 experiments on a redirected copy of target-bound monitor IR.
// The production compiler has no tuning flag or counters.
#include <os/os_sync_wait_on_address.h>
#include <pthread.h>
#include <stdatomic.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <sys/resource.h>
#include <time.h>
#include <unistd.h>

extern int Pump(int), Bounded(int), Broadcast(void);

#ifndef LIMIT
#define LIMIT -1
#endif

static _Atomic unsigned waits, wakes;
static _Thread_local unsigned budget = 512;

static uint64_t now(void)
{
    struct timespec t;
    if (clock_gettime(CLOCK_MONOTONIC, &t)) abort();
    return (uint64_t)t.tv_sec * 1000000000 + t.tv_nsec;
}

int observe(_Atomic unsigned* word, uint64_t expected, size_t size, uint32_t flags, uint32_t clock, uint64_t duration)
{
#if LIMIT >= 0
    unsigned limit = LIMIT;
#ifdef ADAPT
    limit = budget;
#endif
    for (unsigned i = 0; i < limit; ++i)
    {
        if (atomic_load_explicit(word, memory_order_relaxed) == 1) { 
#ifdef ADAPT
    if (budget < 2048) budget *= 2;
#endif
    return 0;
        }
#ifdef RELAX
    __asm__ volatile("yield");
#elif defined(BACKOFF)
    for (unsigned j = 0; j < (i >> 4); ++j) __asm__ volatile("yield");
#endif
    }
    unsigned zero = 0;
    if (!atomic_compare_exchange_strong(word, &zero, 2)) return 0;
    expected = 2;
#ifdef ADAPT
    if (budget > 32) budget /= 2;
#endif
#endif
    // Retry spurious returns without publishing the parked state twice.
    do
    {
#ifdef COUNT
        ++waits;
#endif
        os_sync_wait_on_address_with_timeout(word, expected, size, flags, clock, duration);
    }
    while (atomic_load(word) != 1);
    return 0;
}

int select_waiter(_Atomic unsigned* word, size_t size, uint32_t flags)
{
#if LIMIT >= 0
    if (atomic_exchange_explicit(word, 1, memory_order_release) != 2) return 0;
#else
    atomic_store_explicit(word, 1, memory_order_release);
#endif
#ifdef COUNT
    ++wakes;
#endif
    return os_sync_wake_by_address_any(word, size, flags);
}

static void* batch(void* arg)
{
    int n = *(int*)arg;
    if (Pump(n) != n / 8 * 28) abort();
    return NULL;
}

// A separate one-word protocol isolates time from publication to receipt.
// Signal completion before resetting the word, including native wake calls.
static _Atomic unsigned ticket, phase;
static uint64_t sent, samples[1024];

static void* sparse(void* arg)
{
    for (unsigned i = 0; i < 1024; i++)
    {
        atomic_store(&ticket, 0);
        atomic_store(&phase, 1);
        observe(&ticket, 0, 4, 0, 32, 1000000000);
        uint64_t received = now();
        while (atomic_load(&phase) != 2)
        {
        }
        samples[i] = received - sent;
        atomic_store(&phase, 0);
        while (atomic_load(&phase) != 3)
        {
        }
    }
    return NULL;
}

static int compare(const void* a, const void* b)
{
    uint64_t x = *(const uint64_t*)a, y = *(const uint64_t*)b;
    return (x > y) - (x < y);
}

int main(void)
{
    alarm(60);
    if (Broadcast() != 4 || Bounded(4096) != 4096 || Pump(256) != 896) abort();
    for (int pairs = 1; pairs <= 8; pairs *= 2)
    {
        pthread_t threads[8];
        int n = 65536 / pairs;
        waits = wakes = 0;
        struct rusage a, b;
        getrusage(RUSAGE_SELF, &a);
        clock_t cpu = clock();
        uint64_t start = now();
        for (int i = 0; i < pairs; ++i) if (pthread_create(&threads[i], NULL, batch, &n)) abort();
        for (int i = 0; i < pairs; ++i) if (pthread_join(threads[i], NULL)) abort();
        uint64_t elapsed = now() - start;
        double use = (clock() - cpu) * 1e3 / CLOCKS_PER_SEC;
        getrusage(RUSAGE_SELF, &b);
        printf("%d %.2f %.2f %ld %u %u\n", pairs, elapsed / 65536., use, b.ru_nivcsw - a.ru_nivcsw, waits, wakes);
    }
    pthread_t thread;
    if (pthread_create(&thread, NULL, sparse, NULL)) abort();
    for (int i = 0; i < 1024; ++i)
    {
        while (atomic_load(&phase) != 1)
        {
        }
        if (i == 0)
        {
            clock_t begin = clock();
            usleep(250000);
            printf("idle %.3f\n", (clock() - begin) * 1e3 / CLOCKS_PER_SEC);
        }
        else if (i % 8)
        {
            usleep(100);
        }
        sent = now();
        select_waiter(&ticket, 4, 0);
        atomic_store(&phase, 2);
        while (atomic_load(&phase) != 0)
        {
        }
        atomic_store(&phase, 3);
    }
    if (pthread_join(thread, NULL)) abort();
    qsort(samples, 1024, sizeof(*samples), compare);
    printf("burst %llu %llu %llu %llu %llu\n", samples[512], samples[921], samples[972], samples[1013], samples[1023]);
    return 0;
}
