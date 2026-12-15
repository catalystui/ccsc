/* Instrumentation for copies of portable IR only. */
#include <assert.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <setjmp.h>

extern int heap_exact(int), heap_stream(int), heap_both(int), heap_shared(int);
extern int heap_recursive(int,int), heap_graph(int,unsigned), heap_received(int);

extern int node_unique(int,unsigned), node_shared(int,unsigned), node_cycles(int,unsigned), node_repeat(int);

typedef struct {
    unsigned char *data;
    size_t bytes;
} Block;

static Block live[256];
static int acquired, released, fail_at;
static size_t requested, peak;
static jmp_buf failure;

void *test_acquire(uint64_t bytes) {
    assert(bytes && bytes <= SIZE_MAX - 32);
    if (++acquired == fail_at) return NULL;
    unsigned char *base = malloc((size_t)bytes + 32);
    assert(base && ((uintptr_t)base & 7) == 0);
    memset(base, 0xa5, (size_t)bytes + 32);
    for (size_t i = 0; i < sizeof(live)/sizeof(*live); i++) {
        if (live[i].data) continue;
        live[i].data = base + 16;
        live[i].bytes = (size_t)bytes;
        requested += (size_t)bytes;
        if (requested > peak) peak = requested;
        return live[i].data;
    }
    abort();
}

void test_release(void *address) {
    assert(address);
    for (size_t i = 0; i < sizeof(live)/sizeof(*live); i++) {
        if (live[i].data != address) continue;
        unsigned char *base = live[i].data - 16;
        for (size_t j = 0; j < 16; j++) {
            assert(base[j] == 0xa5 && base[16 + live[i].bytes + j] == 0xa5);
        }
        requested -= live[i].bytes;
        live[i].data = NULL;
        released++;
        free(base);
        return;
    }
    abort();
}

void test_failure(void) {
    assert(fail_at && acquired == fail_at);
    longjmp(failure, 1);
}

static void check(int count) {
    assert(!requested && acquired == released && acquired == count);
    acquired = released = 0;
    peak = 0;
}

int main(void) {
    assert(!heap_exact(0) && !heap_stream(-1) && !heap_received(0));
    check(0);
    assert(heap_exact(1) == 0 && peak == 24);
    check(1);
    assert(heap_recursive(100,3) == 19800 && peak == 9600);
    check(4);
    for (int n = 1; n <= 4096; n++) {
        int blocks = 0, sum = n * (n - 1) / 2;
        for (int i = n; i; i >>= 1) blocks++;
        assert(heap_exact(n) == sum && peak == 24u * n);
        check(1);
        assert(heap_shared(n) == sum + 7);
        check(1);
        assert(heap_stream(n) == sum);
        assert(peak == 24u * ((1u << blocks) - 1) + 8u * blocks);
        check(blocks);
        assert(heap_both(n) == sum * 2);
        check(blocks + 1);
        assert(heap_received(n) == sum * 2 + 3);
        check(blocks + 1);
        (void) heap_graph(n, n);
        assert(acquired > 0 && acquired <= blocks);
        check(acquired);
    }
    /* Sample live requests inside every acquisition, before any exit cleanup.
       A million iterations must fit the same envelopes as a short run. */
    for (int n = 1024; n <= 1048576; n *= 1024) {
        (void)node_unique(n, 1);
        printf("unique %d: %d calls, %zu peak bytes\n", n, acquired, peak);
        assert(peak == 26 * 16);
        check(26);
        (void)node_shared(n, 1847);
        printf("shared %d: %d calls, %zu peak bytes\n", n, acquired, peak);
        assert(peak == 16 * 17);
        check(16);
        (void)node_cycles(n, 1847);
        printf("cycles %d: %d calls, %zu peak bytes\n", n, acquired, peak);
        assert(peak == 7 * 32);
        check(7);
        (void)node_repeat(n);
        printf("repeat %d: %d calls, %zu peak bytes\n", n, acquired, peak);
        assert(peak == 7 * 16 + 3 * 8);
        check(17 * (n / 8));
    }
    /* Exceed the idle cache budget. Nodes in use must never be recycled. */
    (void)node_unique(256, 0);
    assert(peak > 512);
    check(acquired);
    /* Intercept only the test copy's terminal trap. The production path never
       returns. The harness owns and disposes the abandoned allocations. */
    int (*cases[])(int,unsigned) = {node_unique, node_shared, node_cycles};
    for (int scenario = 0; scenario < 4; scenario++) {
        for (fail_at = 1; fail_at <= (scenario == 3 ? 7 : 12); fail_at++) {
            if (setjmp(failure) == 0) {
                if (!scenario) (void) heap_both(1024);
                else (void) cases[scenario - 1](1024, 1847);
                abort();
            }
            for (size_t i = 0; i < sizeof(live)/sizeof(*live); i++) {
                if (live[i].data) test_release(live[i].data);
            }
            assert(!requested && released == acquired - 1);
            acquired = released = 0;
        }
    }
    puts("Verified 4096 lengths and 43 allocation failures");
    return 0;
}
