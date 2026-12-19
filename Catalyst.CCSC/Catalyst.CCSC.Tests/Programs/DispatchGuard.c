// macOS verification only. Redirect calls in a copy of target-bound IR.
#include <os/lock.h>
#include <os/os_sync_wait_on_address.h>
#include <pthread.h>
#include <stdatomic.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <time.h>

extern int Forward(void), Pump(int), Bounded(int), Broadcast(void), Contend(int);

static int fault;
static _Atomic unsigned started, joined, acquired, released, waited, signalled;
static uint64_t samples[4096];
static _Atomic unsigned recorded;

static uint64_t now(void) {
    struct timespec t;
    if (clock_gettime(CLOCK_MONOTONIC, &t)) abort();
    return (uint64_t)t.tv_sec * 1000000000 + t.tv_nsec;
}

int checked_create(pthread_t *t, const pthread_attr_t *attr, void *(*fn)(void *), void *arg) {
    if (fault == 1) return 1;
    int error = pthread_create(t, attr, fn, arg);
    if (!error) ++started;
    return error;
}

int checked_join(pthread_t t, void **result) {
    if (fault == 2) return 1;
    int error = pthread_join(t, result);
    if (!error) ++joined;
    return error;
}

void checked_lock(os_unfair_lock_t lock) {
    os_unfair_lock_lock(lock);
    ++acquired;
}

bool checked_trylock(os_unfair_lock_t lock) {
    if (!os_unfair_lock_trylock(lock)) return false;
    ++acquired;
    return true;
}

void checked_unlock(os_unfair_lock_t lock) {
    ++released;
    os_unfair_lock_unlock(lock);
}

int checked_wait(void *address, uint64_t value, size_t size, uint32_t flags, uint32_t clock, uint64_t duration) {
    // Force a retry before some native waits. This must never complete Wait.
    if (++waited % 7 == 0) return -1;
    unsigned index = recorded++;
    uint64_t begin = index < 4096 ? now() : 0;
    int result = os_sync_wait_on_address_with_timeout(address, value, size, flags, clock, duration);
    if (index < 4096) samples[index] = now() - begin;
    return result;
}

int checked_signal(void *address, size_t size, uint32_t flags) {
    ++signalled;
    return os_sync_wake_by_address_any(address, size, flags);
}

static int compare(const void *a, const void *b) {
    uint64_t x = *(const uint64_t *)a, y = *(const uint64_t *)b;
    return (x > y) - (x < y);
}

int main(int argc, char **argv) {
    if (argc == 2) fault = atoi(argv[1]);
    if (Forward() != 2 || fault) return 1;
    for (int i = 0; i < 64; ++i) {
        if (Pump(4096) != 14336 || Broadcast() != 4 || Bounded(-256) != 256 || Contend(1024) != 3072) return 2;
    }
    if (recorded < 4096 || started != joined || started != 386 || acquired != released || waited < signalled) return 3;
    qsort(samples, 4096, sizeof(*samples), compare);
    printf("%u joined, %u releases, %u waits, %u signals, native wait median %llu p99 %llu ns\n",
           joined, released, waited, signalled, (unsigned long long)samples[2048], (unsigned long long)samples[4055]);
    return 0;
}
