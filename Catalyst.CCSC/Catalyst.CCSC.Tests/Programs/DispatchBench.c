#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <time.h>

#ifdef REFERENCE_C
#include <pthread.h>

typedef struct
{
    pthread_mutex_t lock;
    pthread_cond_t change;
    int state, payload, total;
} Channel;

static void* consume(void* data)
{
    Channel* c = data;
    for (;;)
    {
        if (pthread_mutex_lock(&c->lock)) abort();
        while (!c->state)
        {
            if (pthread_cond_wait(&c->change, &c->lock)) abort();
        }
        int done = c->state == 2;
        if (!done)
        {
            c->total += c->payload;
            c->state = 0;
            if (pthread_cond_signal(&c->change)) abort();
        }
        if (pthread_mutex_unlock(&c->lock)) abort();
        if (done) return NULL;
    }
}

static int Pump(int n)
{
    Channel c = {PTHREAD_MUTEX_INITIALIZER, PTHREAD_COND_INITIALIZER, 0, 0, 0};
    pthread_t worker;
    if (pthread_create(&worker, NULL, consume, &c)) abort();
    for (int i = 0; i <= n; ++i)
    {
        if (pthread_mutex_lock(&c.lock)) abort();
        while (c.state)
        {
            if (pthread_cond_wait(&c.change, &c.lock)) abort();
        }
        c.payload = i & 7;
        c.state = i == n ? 2 : 1;
        if (pthread_cond_signal(&c.change) || pthread_mutex_unlock(&c.lock)) abort();
    }
    if (pthread_join(worker, NULL) || pthread_cond_destroy(&c.change) || pthread_mutex_destroy(&c.lock)) abort();
    return c.total;
}
#else
extern int Forward(void), Bounded(int), Broadcast(void), Contend(int), Pump(int), Choose(int), Narrow(int);
#endif

static uint64_t now(void)
{
    struct timespec t;
    if (clock_gettime(CLOCK_MONOTONIC, &t)) abort();
    return (uint64_t)t.tv_sec * 1000000000 + t.tv_nsec;
}

int main(void)
{
#ifndef REFERENCE_C
    for (int i = -200; i <= 200; ++i)
    {
        if (Broadcast() != 4 || Choose(i) != i * 2 || Narrow(i) != (uint8_t)i + (int16_t)i) return 1;
    }
    if (Forward() != 2 || Contend(0) || Bounded(0)) return 2;
#endif
    if (Pump(0) || Pump(256) != 896) return 3;
    for (int n = 4096; n <= 1048576; n *= 16)
    {
        uint64_t start = now();
        if (Pump(n) != n / 8 * 28) return 4;
        uint64_t end = now();
        printf("%d %.2f ns/message\n", n, (double)(end - start) / n);
#ifndef REFERENCE_C
        start = now();
        if (Contend(n) != 3 * n) return 5;
        uint64_t middle = now();
        if (Bounded(n) != n) return 6;
        end = now();
        if (Bounded(-n) != n) return 7;
        printf("%d %.2f ns/increment %.2f ns/queued item\n", n, (double)(middle - start) / (3 * n),
               (double)(end - middle) / n);
#endif
    }
    return 0;
}
