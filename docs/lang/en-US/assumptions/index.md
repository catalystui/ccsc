# Assumptions

## Design Philosophy

CCSC is founded on the principle that the expressiveness of a programming language and the execution model of its compiled programs are separate concerns.

High-level language constructs do not inherently require high-level execution overhead. Where a construct can be resolved at compile time, CCSC aims to resolve it at compile time. Where an abstraction can be represented through native operations, CCSC aims to represent it through native operations.

The compiler draws inspiration from the foundational concepts established by the [Foundational Definitions Specification (FDEFSPEC)](https://catalystui.org/specifications/languages/fdefspec/) and [Foundational Relations Specification (FRELSPEC)](https://catalystui.org/specifications/languages/frelspec/).

Its primary design objectives are:

- **Expressiveness** — Preserve modern C# syntax and applicable language semantics.
- **Performance** — Generate efficient native machine code through LLVM.
- **Minimalism** — Avoid mandatory runtime dependencies and unnecessary execution overhead.
- **Interoperability** — Provide direct compatibility with native C ABI libraries and operating system services.
- **Portability** — Preserve an independently consumable intermediate representation without tying source code to a particular instruction set.
- **Explicitness** — Provide developers with direct control over memory, resource ownership, and execution.


## Compilation Model

CCSC separates source semantics, portable intermediate representation, and target-specific machine code generation.

<div style="box-sizing:border-box;padding:1rem;border:1px solid color-mix(in srgb, currentColor 19%, transparent);border-radius:12px;background:color-mix(in srgb, currentColor 3%, transparent);margin:1rem 0;text-align:center;">
<div style="max-width:30rem;margin:auto;">
<div style="padding:0.65rem;border:1px solid color-mix(in srgb, currentColor 22%, transparent);border-radius:6px;"><strong>C# source</strong><br/><small>One or more source files</small></div>
<div style="padding:0.3rem 0;opacity:0.75;" aria-hidden="true">↓</div>
<div style="padding:0.65rem;border:1px solid color-mix(in srgb, currentColor 22%, transparent);border-radius:6px;"><strong>Roslyn</strong><br/><small>Parsing, binding, and semantic validation</small></div>
<div style="padding:0.3rem 0;opacity:0.75;" aria-hidden="true">↓</div>
<div style="padding:0.65rem;border:1px solid color-mix(in srgb, currentColor 22%, transparent);border-radius:6px;"><strong>Verified portable LLVM IR</strong><br/><small>Independent output contract</small></div>
<div style="padding:0.3rem 0;opacity:0.75;" aria-hidden="true">↓</div>
<div style="padding:0.65rem;border:1px solid color-mix(in srgb, currentColor 22%, transparent);border-radius:6px;"><strong>LLVM target and optimization</strong><br/><small>Target triple, layout, and native object emission</small></div>
<div style="padding:0.3rem 0;opacity:0.75;" aria-hidden="true">↓</div>
<div style="padding:0.65rem;border:1px solid color-mix(in srgb, currentColor 22%, transparent);border-radius:6px;"><strong>Native linker</strong><br/><small>Executable or application integration</small></div>
</div>
</div>

The compiler is itself written in ordinary .NET C#. Its dependencies do not imply corresponding dependencies in the programs it generates.

## Execution and Memory

Unsafe contexts are implicit in CCSC source. Raw pointers do not carry automatic lifetime or bounds checks. The application establishes valid storage, extents, ownership, and resource lifetimes.

Generated programs run without a managed runtime or garbage collector. CCSC emits thread-confined reference counts for bounded regions when shared ownership requires them. CCSC can prove storage and lifetimes for a [subset of source classes](../language-reference/index.md#compiler-directed-object-storage). Its object layout and borrowing convention are private to compiled C# methods. Runtime reflection, runtime type identification, and implicit boxing remain outside the execution model.

Object analysis keeps reference provenance and field relationships on Roslyn operations. Forward provenance and backward liveness share an ordered sequence of binding accesses from each Roslyn control-flow block. Reaching definitions follow predecessor edges until the most recent assignment on each path. The right-hand sides remain bound operations so their origins can change as call summaries converge. The compiler falls back to all known origins when the mapping is incomplete. Call summaries reach a fixed point before result destinations are sized. Backward control-flow analysis identifies the bindings that survive a loop and the copies that can transfer ownership. A separate plan records which bindings end at scope exits and jumps. Returning retires the invocation's private storage. Caller destinations and immutable globals outlive that frame.

Frame reuse propagates last uses from a holder to the objects it can reach. A cycle therefore stays live through its latest outside use. An unknown holder, a caller destination or a retained region can extend that interval to the end of the invocation. Slot sharing requires compatible layouts and either disjoint intervals or mutually exclusive construction paths. Caller storage uses the stricter path proof because a result can remain observable after the method returns. A recursive call can overwrite that destination only when no path from an argument or receiver can reach it. A separate frame object may remain borrowed across the call, which can still require another stack frame.

Loop analysis separates the number of constructions from the number of retained generations. Strongly connected components identify which writes can reach another evaluation of a site. A bound on loop trips gives a fallback capacity when a tighter lifetime proof fails. A circular region additionally requires proof that no surviving root can reach a generation about to be overwritten. A missed reset on a repeating path invalidates the proof.

The lifetime plan records who can keep a generation alive and when it can be reused. Its policies cover the last outside owner, observation of all roots, scope exit and a proven sliding window. The region plan assigns sites, maximum capacity, optional runtime extent and metadata width. LLVM lowering acquires the storage, maps addresses to slots and emits only the selected checks. Reuse eligibility can precede physical release of the frame. Any additional storage source would need stable identity, alignment, lookup, acquisition and failure rules, and a way to release or recycle eligible storage. No runtime provider interface is required.

A compile-time maximum makes a runtime extent useful even when the platform provides no stack-space query. It can reduce actual usage while preserving the previous worst-case frame budget. A count known only at entry without a safe maximum would require a caller buffer with a lifetime, alignment and size contract or a checked platform budget and exhaustion policy. A stream whose size emerges incrementally may also need growth or a replay strategy. A raw pointer alone proves none of these properties.

Ending a binding removes one owner. A borrowed alias has no count to decrement. The last outside owner of a closed group makes its storage reusable, including any cycles within it. There is no user cleanup or finalizer contract. A future storage provider would still need a capacity, failure and release contract. The current address-based counter lookup is specific to bounded arrays.

When a helper can write several known owning fields, the caller can read those roots at a reuse point. The search considers only the affected region. It protects the entire generation of an interior reference. It cannot discover an unaccounted external owner, so the compiler must establish the root set first. Local tracing or trial deletion could reclaim more unreachable cycles within known storage, but neither can supply space for arbitrarily many reachable objects.

For a restricted changing graph, direct local roots and one field per holder path form a complete enumeration of reachable generations. The compiler checks each nullable holder before reading its field. It selects slots before body mutations, while all previous roots are intact. Each site constructs at most once per iteration. Duplicate paths only reserve extra capacity. A self-edge within a generation adds no outside owner. Unrestricted changing cycles would need a proven bound on simultaneous reachability, complete root and edge discovery and enough scratch space for any traversal. Trial deletion would also need reliable counts for internal edges. Neither mechanism can safely infer missing roots.

Concurrent calls can use separate frames and read immutable static objects. No supported native signature publishes a source-class reference to another thread. Mutable sharing would require a publication and reclamation contract, including how to acquire a live reference before updating a count. Publication must order initialization before access. Transfers and graph traversal must protect against concurrent mutation, release and slot reuse. An atomic increment alone cannot protect a reference that another thread has already retired.

Native platform support routines may still be necessary. For example, Windows stack probing protects stack growth and must not be removed merely to eliminate a linker dependency. Explicitly selected native libraries and operating system APIs remain available.

## Portability and Interoperability

Portable IR is emitted before a target triple, data layout, or native optimization is applied. Pointer strides and sizes depend on the consuming target's layout. Current pointer support is limited to integral 32- and 64-bit pointers. Backend availability is not proof of correct execution on every target.

Native calls use the supported target's C calling convention without marshaling. Signatures must match the actual native ABI; exact numeric widths, alignment, calling conventions, and ownership remain important.

See the [Language Reference](../language-reference/index.md) and [Compiler Reference](../compiler-reference/index.md) for current behavior and limitations.
