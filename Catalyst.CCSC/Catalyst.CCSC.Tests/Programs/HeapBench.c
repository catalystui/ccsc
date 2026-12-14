#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <time.h>

#if defined(REFERENCE_C)
#ifdef CATMM
#include "catmmlib.h"
static void *acquire(size_t bytes) {
    void *p = NULL;
    catmm_heap_alloc(&p, bytes);
    if (!p) abort();
    return p;
}
static void release(void *p) {
    if (catmm_heap_free(p).status) abort();
}
#else
static void *acquire(size_t bytes) {
    void *p = malloc(bytes);
    if (!p) abort();
    return p;
}
#define release free
#endif

typedef struct Node { int64_t value; struct Node *next, *back; } Node;
typedef struct Block { struct Block *previous; Node items[]; } Block;

static unsigned sum(Node *head) {
    unsigned result = 0;
    for (; head; head = head->next) result += (unsigned)head->value;
    return result;
}

int heap_exact(int n) {
    if (n <= 0) return 0;
    Node *data = acquire((size_t)n * sizeof(Node)), *head = NULL;
    for (int i = 0; i < n; i++) {
        data[i] = (Node){i, head, NULL};
        head = data + i;
    }
    unsigned result = sum(head);
    release(data);
    return (int)result;
}

int heap_stream(int n) {
    Block *block = NULL;
    Node *head = NULL;
    unsigned used = 0, capacity = 0;
    while (n-- > 0) {
        if (used == capacity) {
            capacity = capacity ? capacity * 2 : 1;
            Block *fresh = acquire(sizeof(Block) + capacity * sizeof(Node));
            fresh->previous = block;
            block = fresh;
            used = 0;
        }
        Node *next = &block->items[used++];
        *next = (Node){n, head, NULL};
        head = next;
    }
    unsigned result = sum(head);
    while (block) {
        Block *old = block;
        block = block->previous;
        release(old);
    }
    return (int)result;
}
#elif !defined(EXACT_ONLY)
extern int heap_exact(int), heap_stream(int);
#else
extern int heap_exact(int);
#endif

int main(void) {
    int (*cases[])(int) = {heap_exact,
#ifndef EXACT_ONLY
        heap_stream
#endif
    };
    for (int n = 1; n <= 32768; n *= 32768) {
        for (size_t i = 0; i < sizeof(cases)/sizeof(*cases); i++) {
            double times[7];
            unsigned checksum = 0;
            int repetitions = 1048576 / n;
            for (int trial = 0; trial < 7; trial++) {
                clock_t start = clock();
                for (int k = 0; k < repetitions; k++) checksum += (unsigned)cases[i](n);
                times[trial] = 1e9 * (clock() - start) / CLOCKS_PER_SEC / 1048576;
                for (int k = trial; k > 0 && times[k] < times[k - 1]; k--) {
                    double swap = times[k];
                    times[k] = times[k - 1];
                    times[k - 1] = swap;
                }
            }
            if (checksum != (unsigned)(n * (n - 1) / 2) * repetitions * 7u) return 1;
            printf("%d %s %.3f ns/node %u\n", n, i ? "stream" : "exact", times[3], checksum);
        }
    }
    return 0;
}
