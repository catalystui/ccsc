#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <time.h>

#if defined(REFERENCE_C)
#ifdef CATMM
#include "catmmlib.h"
static void* acquire(size_t bytes)
{
    void* p = NULL;
    catmm_heap_alloc(&p, bytes);
    if (!p) abort();
    return p;
}
static void release(void* p)
{
    if (catmm_heap_free(p).status) abort();
}
#else
static void* acquire(size_t bytes)
{
    void* p = malloc(bytes);
    if (!p) abort();
    return p;
}
#define release free
#endif

#if defined(INTEGRATION)
typedef struct Link
{
    struct Link* next;
    int value;
} Link;

static int many_sites(int n, unsigned seed)
{
    Link *head = NULL, *spare = NULL;
    unsigned sum = 0;
    while (n-- > 0)
    {
        seed = seed * 1664525u + 1013904223u;
        Link* item = spare;
        if (item) spare = item->next;
        else item = acquire(sizeof(Link));
        *item = (Link){head, seed & 8 ? -n : n};
        head = item;
        sum += head->value;
        if (!(n & 15))
        {
            while (head)
            {
                Link* old = head;
                head = head->next;
                old->next = spare;
                spare = old;
            }
        }
    }
    while (spare)
    {
        Link* old = spare;
        spare = old->next;
        release(old);
    }
    return (int)sum;
}
#elif defined(INDEPENDENT)
typedef struct Link
{
    int value;
    struct Link* next;
} Link;

static int node_unique(int n, unsigned seed)
{
    Link* head = NULL;
    unsigned sum = 0;
    while (n-- > 0)
    {
        if (head && !(n & 7))
        {
            sum += head->value;
            Link* old = head;
            head = head->next;
            release(old);
            continue;
        }
        Link* item = acquire(sizeof(Link));
        *item = (Link){n, head};
        head = item;
        if ((seed & 1) && (n & 31) == 1)
        {
            while (head)
            {
                Link* old = head;
                head = head->next;
                release(old);
            }
        }
    }
    if (head) sum += head->value;
    while (head)
    {
        Link* old = head;
        head = head->next;
        release(old);
    }
    return (int)sum;
}
#else
typedef struct Node
{
    int64_t value;
    struct Node *next, *back;
} Node;
typedef struct Block
{
    struct Block* previous;
    Node items[];
} Block;

static unsigned sum(Node* head)
{
    unsigned result = 0;
    for (; head; head = head->next) result += (unsigned)head->value;
    return result;
}

int heap_exact(int n)
{
    if (n <= 0) return 0;
    Node *data = acquire((size_t)n * sizeof(Node)), *head = NULL;
    for (int i = 0; i < n; i++)
    {
        data[i] = (Node){i, head, NULL};
        head = data + i;
    }
    unsigned result = sum(head);
    release(data);
    return (int)result;
}

int heap_stream(int n)
{
    Block* block = NULL;
    Node* head = NULL;
    unsigned used = 0, capacity = 0;
    while (n-- > 0)
    {
        if (used == capacity)
        {
            capacity = capacity ? capacity * 2 : 1;
            Block* fresh = acquire(sizeof(Block) + capacity * sizeof(Node));
            fresh->previous = block;
            block = fresh;
            used = 0;
        }
        Node* next = &block->items[used++];
        *next = (Node){n, head, NULL};
        head = next;
    }
    unsigned result = sum(head);
    while (block)
    {
        Block* old = block;
        block = block->previous;
        release(old);
    }
    return (int)result;
}
#endif
#elif defined(INDEPENDENT)
extern int node_unique(int, unsigned), node_shared(int, unsigned), node_cycles(int, unsigned);
#elif !defined(EXACT_ONLY)
extern int heap_exact(int), heap_stream(int);
#else
extern int heap_exact(int);
#endif

#if defined(GENERATIONS)
extern int node_repeat(int), node_cycles(int, unsigned), heap_batches(int, int);

int main(int argc, char** argv)
{
    if (argc != 3) return 1;
    int n = atoi(argv[1]), width = atoi(argv[2]);
    if (width < 1 || width > n) return 1;
    double scale = 1e9 / CLOCKS_PER_SEC / n;
    for (int i = 0; i < 8; i++)
    {
        clock_t start = clock();
        int chains = node_repeat(n);
        clock_t a = clock();
        int batches = heap_batches(width, n / width);
        clock_t b = clock();
        int cycles = node_cycles(n, 1847);
        clock_t end = clock();
        if (i) printf("%.3f %.3f %.3f %d %d %d\n", (a - start) * scale, (b - a) * scale, (end - b) * scale, chains,
                      batches, cycles);
    }
    return 0;
}
#elif defined(AUTOMATIC)
extern int heap_sequence(int, int), heap_overlap(int), heap_stream_pair(int);

int main(int argc, char** argv)
{
    int n = argc == 2 ? atoi(argv[1]) : 4096;
    if (n < 1 || n > 32768) return 1;
    unsigned sum = (unsigned)n * (n - 1) / 2;
    for (int trial = 0; trial <= 7; trial++)
    {
        unsigned result = 0;
        clock_t start = clock();
        for (int i = 0; i < 256; i++)
        {
            result += (unsigned)heap_sequence(n, i & 1);
        }
        double ns = 1e9 * (clock() - start) / CLOCKS_PER_SEC / (768.0 * n);
        if (result != 768u * sum - 128u * (n - 1)) return 2;
        if (trial) printf("sequence %.3f ns/node %u\n", ns, result);
    }
    return (unsigned)heap_overlap(n) != 2 * sum || (unsigned)heap_stream_pair(n) != 2 * sum;
}
#elif defined(INTEGRATION) || defined(INDEPENDENT)
#if defined(INTEGRATION) && !defined(REFERENCE_C)
extern int many_sites(int, unsigned), many_edges(int, unsigned), many_layouts(int, unsigned),
           many_domains(int, unsigned), frame_root(int, unsigned), replace_owner(int, unsigned),
           many_loops(int, unsigned), nested_owner(int, unsigned), borrow_region(int, unsigned);
#endif
int main(void)
{

#ifdef INTEGRATION
int (*cases[])(int, unsigned) = {many_sites, 
#ifndef REFERENCE_C
many_edges, many_layouts, many_domains, frame_root, replace_owner, many_loops, nested_owner, borrow_region
#endif
};
const char* names[] = {"sites", "edges", "layouts", "domains", "frame", "replace", "loops", "nested", "borrow"};
#else
int (*cases[])(int, unsigned) = {node_unique, 
#ifndef REFERENCE_C
node_shared, node_cycles
#endif
};
const char* names[] = {"unique", "shared", "cycles"};
#endif
for (size_t i =0; i<sizeof(cases) / sizeof(*cases); i++) {
        double times[7];
        unsigned checksum = 0;
        for (int trial = 0; trial < 7; trial++) {
            clock_t start = clock();
            checksum += (unsigned)cases[i](1048576, 1847);
            times[trial] = 1e9 * (clock() - start) / CLOCKS_PER_SEC / 1048576;
            for (int k = trial; k > 0 && times[k] < times[k - 1]; k--) {
                double swap = times[k];
                times[k] = times[k - 1];
                times[k - 1] = swap;
            }
        }
        printf("%s %.3f ns/iteration %u\n", names[i], times[3], checksum);
    }
    return 0;
}
#else
int main(void)
{
    int (*cases[])(int) = {
        heap_exact,
#ifndef EXACT_ONLY
        heap_stream
#endif
    };
    for (int n = 1; n <= 32768; n *= 32768)
    {
        for (size_t i = 0; i < sizeof(cases) / sizeof(*cases); i++)
        {
            double times[7];
            unsigned checksum = 0;
            int repetitions = 1048576 / n;
            for (int trial = 0; trial < 7; trial++)
            {
                clock_t start = clock();
                for (int k = 0; k < repetitions; k++) checksum += (unsigned)cases[i](n);
                times[trial] = 1e9 * (clock() - start) / CLOCKS_PER_SEC / 1048576;
                for (int k = trial; k > 0 && times[k] < times[k - 1]; k--)
                {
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
#endif
