/* Instrumentation for copies of portable IR only. */
#include <assert.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <setjmp.h>
#include <time.h>

extern int replace_variable(int, unsigned);
extern int heap_nested(int, int), heap_varying(int, int), node_dynamic(int, unsigned);
extern int heap_local_pair(int), heap_sequence(int, int), heap_overlap(int), heap_stream_pair(int),
           heap_batches(int, int);
extern int heap_exact(int), heap_stream(int), heap_both(int), heap_shared(int);
extern int heap_recursive(int, int), heap_graph(int, unsigned), heap_received(int);

extern int node_unbounded(int, unsigned);
extern int node_unique(int, unsigned), node_shared(int, unsigned), node_cycles(int, unsigned), node_repeat(int);

extern int many_sites(int, unsigned), many_edges(int, unsigned), many_layouts(int, unsigned),
           many_domains(int, unsigned), frame_root(int, unsigned), replace_owner(int, unsigned),
           many_loops(int, unsigned), nested_owner(int, unsigned), borrow_region(int, unsigned);

typedef struct
{
    unsigned char* data;
    size_t bytes;
} Block;

static Block live[256];
static int acquired, released, fail_at, counter_fault;
static size_t requested, peak, total;
static int peak_blocks;
static jmp_buf failure;
static unsigned events[7], visited, kept, dropped, expected[4096][2];
static int model, sweeping;
static clock_t sample, elapsed;
static unsigned samples;

void test_event(int kind)
{
    events[kind]++;
    if (kind == 0)
    {
        sweeping = 1;
        if (!(events[0] & 1023)) sample = clock();
    }
    else if (kind == 1) visited++;
    else if (kind == 2) kept++;
    else if (kind == 3) dropped++;
    else if (kind == 4 && sweeping)
    {
        if (!(events[0] & 1023))
        {
            elapsed += clock() - sample;
            samples++;
        }
        if (model)
        {
            assert(events[0] <= 4096);
            assert(visited == kept && kept == expected[events[0] - 1][0]);
            assert(dropped == expected[events[0] - 1][1]);
        }
        visited = kept = dropped = sweeping = 0;
    }
}

/* A hub and its spoke always survive together. An interior root can
   preserve a prefix of one older chain across a head reset. */
static void check_graph(unsigned seed)
{
    unsigned state = seed, current = 0, selected = 0, older = 0;
    unsigned budget = 1, allocated = 0, count = 0;
    for (int n = 4095; n >= -1; n--)
    {
        if (!budget)
        {
            unsigned live = 2 * (current + older);
            expected[count][0] = live;
            expected[count++][1] = allocated - live;
            budget = live + 1;
            allocated = live;
        }
        if (n < 0) break;
        budget = budget > 2 ? budget - 2 : 0;
        allocated += 2;
        current++;
        state = state * 1664525u + 1013904223u;
        if (state & 32)
        {
            selected = current;
            older = 0;
        }
        if (!(n & 7))
        {
            if (selected) older = selected;
            selected = current = 0;
        }
    }
    memset(events, 0, sizeof(events));
    model = 1;
    (void)many_layouts(4096, seed);
    assert(events[0] == count);
    model = 0;
}

void* test_acquire(uint64_t bytes)
{
    assert(bytes && bytes <= SIZE_MAX - 32);
    if (++acquired == fail_at) return NULL;
    /* The instrumented 64-bit layout has a trailing byte count on Link
       and an eight-byte pending link/count on Fork. Corrupt the first
       node only after initialization, before its next ownership change. */
    if (acquired == 2 && counter_fault)
    {
        assert(live[0].data && live[0].bytes == (counter_fault == 1 ? 17 : 32));
        if (counter_fault == 1) live[0].data[16] = 0;
        else memset(live[0].data + 24, 0xff, 8);
    }
    unsigned char* base = malloc((size_t)bytes + 32);
    assert(base && ((uintptr_t)base & 7) == 0);
    memset(base, 0xa5, (size_t)bytes + 32);
    for (size_t i = 0; i < sizeof(live) / sizeof(*live); i++)
    {
        if (live[i].data) continue;
        live[i].data = base + 16;
        live[i].bytes = (size_t)bytes;
        requested += (size_t)bytes;
        total += (size_t)bytes;
        if (acquired - released > peak_blocks) peak_blocks = acquired - released;
        if (requested > peak) peak = requested;
        return live[i].data;
    }
    abort();
}

void test_release(void* address)
{
    assert(address);
    for (size_t i = 0; i < sizeof(live) / sizeof(*live); i++)
    {
        if (live[i].data != address) continue;
        unsigned char* base = live[i].data - 16;
        for (size_t j = 0; j < 16; j++)
        {
            assert(base[j] == 0xa5 && base[16 + live[i].bytes + j] == 0xa5);
        }
        requested -= live[i].bytes;
        volatile unsigned char* retired = live[i].data;
        for (size_t j = 0; j < live[i].bytes; j++) retired[j] = 0xdd;
        live[i].data = NULL;
        released++;
        free(base);
        return;
    }
    abort();
}

void test_failure(void)
{
    assert(counter_fault ? acquired == 2 : fail_at && acquired == fail_at);
    longjmp(failure, 1);
}

static void check(int count)
{
    assert(!requested && acquired == released && acquired == count);
    acquired = released = 0;
    peak = total = 0;
    peak_blocks = 0;
}

extern int Stress(int, int), HistorySum(int);

int main(void)
{
    for (int n = 4096; n <= 1048576; n *= 16)
    {
        unsigned current = 817, saved = 817, cell = 7, alias = 7;
        for (int i = 0; i < n; ++i)
        {
            if (!(i & 7)) saved = current;
            if (!(i & 3)) alias = cell;
            current = (current + (unsigned)i) ^ 7;
            cell = 7 + 817 + (unsigned)i;
        }
        assert((unsigned)Stress(n, 817) == (saved ^ current) + (alias ^ cell));
        check(0);
    }
    assert(!heap_exact(0) && !heap_stream(-1) && !heap_received(0));
    check(0);
    assert(heap_exact(1) == 0 && peak == 24);
    check(1);
    assert(heap_recursive(100, 3) == 19800 && peak == 9600);
    check(4);
    for (int n = 1; n <= 4096; n++)
    {
        int blocks = 0, sum = n * (n - 1) / 2;
        for (int i = n; i; i >>= 1) blocks++;
        assert(HistorySum(n) == sum);
        check(1);
        assert(heap_exact(n) == sum && peak == 24u * n);
        check(1);
        assert(heap_local_pair(n) == 2 * sum && peak == 24u * n && total == 48u * n);
        check(2);
        assert(heap_sequence(n, -1) == sum && peak == 24u * n);
        check(1);
        assert(heap_sequence(n, 1) == 3 * sum - (n - 1));
        assert(peak == 24u * n && total == 72u * n && peak_blocks == 1);
        check(3);
        assert(heap_overlap(n) == 2 * sum && peak == 48u * n && peak_blocks == 2);
        check(2);
        assert(heap_stream_pair(n) == 2 * sum && peak == 24u * ((1u << blocks) - 1) + 8u * blocks);
        assert(total == 2 * peak && peak_blocks == blocks);
        check(2 * blocks);
        assert(heap_shared(n) == sum + 7);
        check(1);
        assert(heap_stream(n) == sum);
        assert(peak == 24u * ((1u << blocks) - 1) + 8u * blocks);
        check(blocks);
        assert(heap_both(n) == sum * 2);
        check(blocks + 1);
        assert(heap_received(n) == sum * 2 + 3);
        check(blocks + 1);
        (void)heap_graph(n, n);
        assert(acquired > 0 && acquired <= blocks);
        check(acquired);
    }
    assert(heap_batches(0, 16) == 0 && heap_batches(-1, 16) == 0 && heap_nested(16, -1) == -1);
    check(0);
    assert(heap_batches(16, 0) == 120 && heap_nested(16, 0) == 120);
    check(2);
    assert(heap_nested(16, 1) == 240 && peak == 384);
    check(2);
    assert(heap_varying(1, 4) == 10 && peak == 96 && total == 240);
    check(4);
    for (int rounds = 16; rounds <= 65536; rounds *= 16)
    {
        int consumed = 1;
        for (int i = rounds - 1; i > 2; i--)
        {
            if ((i & 3) != 1) consumed++;
        }
        assert(heap_batches(16, rounds) == 120 * consumed);
        printf("batches %d: %d calls, %d releases, %zu allocated, %zu peak bytes\n", rounds, acquired, released, total,
               peak);
        assert(peak_blocks == 2 && peak == 768 && total == 768);
        check(2);
    }
    /* Sample live requests inside every acquisition, before any exit cleanup.
       A million iterations must fit the same envelopes as a short run. */
    for (int n = 1024; n <= 1048576; n *= 1024)
    {
        (void)node_unique(n, 1);
        printf("unique %d: %d calls, %zu peak bytes\n", n, acquired, peak);
        assert(peak == 26 * 16);
        check(26);
        (void)node_shared(n, 1847);
        printf("shared %d: %d calls, %zu peak bytes\n", n, acquired, peak);
        assert(!peak && !total);
        check(0);
        (void)node_cycles(n, 1847);
        printf("cycles %d: %d calls, %zu peak bytes\n", n, acquired, peak);
        assert(!peak && !total);
        check(0);
        (void)node_dynamic(n, 1847);
        assert(peak == 7 * 32);
        check(7);
        (void)node_repeat(n);
        printf("repeat %d: %d calls, %zu peak bytes\n", n, acquired, peak);
        assert(!peak && !total);
        check(0);
    }
    for (unsigned seed = 0; seed < 64; seed++)
    {
        check_graph(seed);
        check(acquired);
    }
    int (*integrated[])(int, unsigned) = {
        many_sites, many_edges, many_layouts, many_domains, frame_root, replace_owner, many_loops, nested_owner,
        borrow_region
    };
    for (size_t i = 0; i < sizeof(integrated) / sizeof(*integrated); i++)
    {
        size_t envelope = 0;
        for (int n = 4096; n <= 1048576; n *= 256)
        {
            memset(events, 0, sizeof(events));
            elapsed = samples = 0;
            (void)integrated[i](n, 1847);
            if (n == 1048576)
            {
                printf("sweeps %u visits %u drops %u retains %u decrements %u", events[0], events[1], events[3],
                       events[5], events[6]);
                if (samples) printf(" sampled %.1f ns/sweep", 1e9 * elapsed / CLOCKS_PER_SEC / samples);
                puts("");
            }
            printf("integrated %zu %d: %d calls, %zu peak bytes\n", i, n, acquired, peak);
            if (integrated[i] == replace_owner)
            {
                assert(!peak && !total);
                check(0);
                assert(replace_owner(n, 1847) == replace_variable(n, 1847));
                assert(peak == 336);
                check(21 * (n / 8));
                continue;
            }
            assert(acquired && peak);
            if (!envelope) envelope = peak;
            assert(peak <= envelope);
            check(acquired);
        }
    }
    /* Exceed the idle cache budget. Nodes in use must never be recycled. */
    (void)node_unique(256, 0);
    assert(peak > 512);
    check(acquired);
    /* Intercept only the test copy's terminal trap. The production path never
       returns. The harness owns and disposes the abandoned allocations. */
    for (counter_fault = 1; counter_fault <= 2; counter_fault++)
    {
        if (setjmp(failure) == 0)
        {
            if (counter_fault == 1) (void)node_unbounded(2, 0);
            else (void)many_edges(2, 0);
            abort();
        }
        for (size_t i = 0; i < sizeof(live) / sizeof(*live); i++)
        {
            if (live[i].data) test_release(live[i].data);
        }
        check(2);
    }
    counter_fault = 0;
    int (*cases[])(int, unsigned) = {
        node_unique, node_unbounded, node_dynamic, many_sites, many_edges, many_layouts, many_domains, frame_root,
        replace_variable, many_loops, nested_owner, borrow_region
    };
    fail_at = 1;
    if (setjmp(failure) == 0)
    {
        (void)HistorySum(4096);
        abort();
    }
    assert(acquired == 1 && !released && !requested);
    acquired = 0;
    int failures = 1;
    for (fail_at = 1; fail_at <= 3; fail_at++)
    {
        if (setjmp(failure) == 0)
        {
            (void)heap_sequence(32, 1);
            abort();
        }
        assert(!requested && released == acquired - 1);
        acquired = released = 0;
        failures++;
    }
    for (fail_at = 1; fail_at <= 2; fail_at++)
    {
        if (setjmp(failure) == 0)
        {
            (void)heap_batches(16, 32);
            abort();
        }
        for (size_t i = 0; i < sizeof(live) / sizeof(*live); i++)
        {
            if (live[i].data) test_release(live[i].data);
        }
        assert(!requested && released == acquired - 1);
        acquired = released = 0;
        failures++;
    }
    for (size_t scenario = 0; scenario <= sizeof(cases) / sizeof(*cases); scenario++)
    {
        for (fail_at = 1; fail_at <= (scenario == 3 ? 7 : 12); fail_at++)
        {
            if (setjmp(failure) == 0)
            {
                if (!scenario) (void)heap_both(1024);
                else (void)cases[scenario - 1](1024, 1847);
                abort();
            }
            for (size_t i = 0; i < sizeof(live) / sizeof(*live); i++)
            {
                if (live[i].data) test_release(live[i].data);
            }
            assert(!requested && released == acquired - 1);
            acquired = released = 0;
            failures++;
        }
    }
    printf("Verified 4096 lengths, two counter faults and %d allocation failures\n", failures);
    return 0;
}
