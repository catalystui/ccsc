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

A compile-time maximum makes a runtime extent useful even when the platform provides no stack-space query. It can reduce actual usage while preserving the previous worst-case frame budget. Using the stack without a proven maximum would still require a checked platform budget and exhaustion policy. A retained graph can instead qualify for a dynamic region. A stream whose size emerges incrementally may also need growth or a replay strategy. A raw pointer alone proves none of these properties.

Ending a binding removes one owner. A borrowed alias has no count to decrement. The last outside owner of a closed group makes its storage reusable, including any cycles within it. There is no user cleanup or finalizer contract. Dynamic regions use the same scope-exit proof and acquire their backing separately. The current address-based counter lookup is specific to bounded arrays.

When a helper can write several known owning fields, the caller can read those roots at a reuse point. The search considers only the affected region. It protects the entire generation of an interior reference. It cannot discover an unaccounted external owner, so the compiler must establish the root set first. Local tracing or trial deletion could reclaim more unreachable cycles within known storage, but neither can supply space for arbitrarily many reachable objects.

For changing graphs the compiler builds directed edges between construction sites from field assignments and call summaries. It checks whether the child of any potentially cross-iteration edge can reach the holder again. If so, this analysis cannot bound the number of generations and falls back to another proof. Otherwise, every repeated site on a path denotes the same identity. The proof depends on each site executing at most once per iteration and on every edge around the cycle joining current constructions.

An iterative compiler walk enumerates simple paths from outside owners. One slot per potential survivor plus one for construction suffices at each site. The planner retains the holder and field for each step, independently of physical addresses. Observed holders must stay materialized. Before the body runs, lowering reads each shared prefix once, skips null or foreign holders and maps the resulting references to occupied slots. Aliases can mark the same slot. The generated program has no traversal stack. A two-slot site needs one address comparison. Wider sites can use masks or direct comparisons. Only the bounded region backend needs the contiguous-array membership calculation.

Selection occurs when reserving the iteration's destinations. Deferring it until a later construction could miss a temporary borrow after a root was cleared. Deferring across iterations would require additional state to identify unused slots. The current policy trades those costs for a bounded root check even if a branch skips construction. Dense branching can yield many simple paths and increase compiler memory, code size and conservative capacity. There is no general runtime graph walker. A changing cycle that spans generations needs a tighter live-set bound and complete root discovery before a worklist or trial deletion can be safe.

### Execution, publication and retirement

A procedure describes work. A call performs it, a thread supplies an execution context and a dispatcher can admit and order work for another context. The compiler specializes a fixed synchronous call directly. A requested thread remains observable even when the caller joins immediately. The native callback receives a statically selected adapter and at most one context pointer.

The planner combines the bound operation tree with object provenance and call summaries. The planner unions fresh, running and joined states at branch merges. A join requires a running handle on every incoming path. Exiting branches contribute no handle to the merge. Multiple mutually exclusive starts use one promotable slot. A single start uses its native result directly. The compiler resolves a pure join forwarder at the caller without passing a thread through the native ABI. Every possible join and deferred direct invocation extends the last use of its receiver. Frame packing propagates that endpoint along graph edges, including cycles. Distinct fresh roots can run independent receiver-only methods. The parent may also access a scalar field on a separately proven fresh allocation during such a worker. A different local name alone cannot establish this. Simple scalar-only locks on a stable worker root can disappear before start or after completion when no worker overlaps. Otherwise field effects are conservative across aliases, recursion, constructors, nested starts and delegate calls. Unknown native effects, interior access and unsupported replacement are rejected. Independent retirement and reusable dynamic regions stay thread-confined. A worker may build and retire its own local graph.

Start publishes prior initialization. Join waits for actual completion and orders subsequent reads. Exclusive access can move to the worker and back without changing the storage owner. Concurrent readers need no reference-count traffic. Atomic field updates synchronize contents. An atomic count alone cannot protect acquisition against a concurrent final release or address reuse. Concurrent graph replacement and independently retiring shared cycles still need a separate reclamation contract.

NetCoreOLD’s ThreadDelegateDispatcher separated captured-thread execution from creating a worker. Its analyzer checked synchronous waits. DelegateQueue and the static pool and ring distinguished filling a slot from admitting it. CCSC retains fixed caller execution and explicit thread creation. A method group with a stable target needs no invocation cache, pooled delegate or queue. There is no ambient dispatcher to service arbitrary affinity requests.

Catalyst Core's CATTRLIB distinguishes pending, selected, running, cancelled, completed and reusable records. A timed-out observer cannot free running arguments. CCSC uses a narrower version for monitor waits. Under the gate a waiter joins a circular FIFO. A pulse unlinks and marks a waiter before waking it. The waiter owns its stack record until it reacquires the gate, so even an immediate wake cannot race a late signal on a reused address. Nested lexical acquisitions collapse to one native lock, which a wait releases completely. Neither fairness of reacquisition nor freedom from application deadlock follows from FIFO selection.

The gate serializes enrollment, selection and retirement. The tail points to the newest waiter and its link to the oldest. A pulse removes the head before marking it selected. An empty pulse stores nothing. Broadcasting drains exactly the current set because arrivals cannot enroll until the gate is released. A selected waiter cannot exit the call until the notifier releases that same gate. In particular the notifier cannot still be using a retired stack address.

Darwin ARM64 uses three states in the existing flag. The waiter observes zero with relaxed loads after unlocking. It can change zero to two (parking) with a strong compare-exchange. Selection exchanges the flag for one with release ordering. If selection wins, the compare-exchange cannot overwrite it. If parking wins, the notifier performs a native wake. A signal before the kernel call leaves a value that fails its atomic comparison with two. An already sleeping thread is eligible for wake. A failed or spurious native return always goes through reacquisition. Only one means selected. The waiter can reset an unselected flag under the gate before retrying. Lock reacquisition orders application data independently of the observation loop.

Linux uses the separate futex lock states free, owned and possibly contended. Release wakes a successor for the contended state. A woken contender preserves that state on acquisition. Waiter notification uses a separate flag. Windows releases and reacquires the exclusive SRW lock through the condition operation. Neither native success nor a timeout proves selection. Compare-and-park suffices for ordinary pre-wait races. The bounded Darwin and Linux wait remains a recovery opportunity if the wake operation itself fails. Expected mismatch, interruption, timeout and permanent argument or provider errors all require a predicate recheck. The generated code does not inspect errno or impose a new failure contract. A permanently failing provider can cause repeated retries.

A program can express persistent workers, bounded submission, completion, draining and cancellation of pending work through ordinary fields, monitor predicates and mandatory joins. Queue capacity, admission and shutdown are program decisions. A separate scheduler, pool or background service would add behavior without a language contract. A thread's start and join bound the complete borrow, including any work left pending. No timeout or cancellation transfers ownership or establishes quiescence.

### Future asynchronous execution

For a future awaitable, first prove whether the awaiter can complete synchronously. A direct or fused continuation can avoid a state machine only when identity, ordering, reentrancy, execution context and failure semantics permit. Genuine suspension needs live values and owners across the suspension point, with shared slots only for disjoint intervals. Caller storage requires a proven enclosing lifetime. Multiple awaiters or observable task identity may require a separate completion record. Event-driven I/O can resume a continuation without a dedicated worker. Affinity, cancellation, exception delivery and cross-thread resumption need explicit contracts before implementation.

Native platform support routines may still be necessary. For example, Windows stack probing protects stack growth and must not be removed merely to eliminate a linker dependency. Explicitly selected native libraries and operating system APIs remain available.

### Additional backing storage

The planner examines cross-generation edges in both directions. If a path can lead back to the holder, the same construction site may represent an older identity. Closed-group and sliding-window proofs still run first. When the graph is consumed after construction and the compiler proves a common release scope, additional storage can preserve the entire history. Incomplete alias or escape proofs remain errors.

`ObjectPlan.Region` distinguishes frame, exact dynamic and growing backing. Both dynamic forms use the existing scope-exit lifetime. Exact storage keeps a base pointer and reuses the source induction variable. Growing storage keeps the newest block pointer and two 32-bit cursor values per site. Blocks start with one slot and grow geometrically. Each block has an eight-byte prefix for the previous base and alignment. A per-block maximum derived from the conservative layout prevents arithmetic overflow. Further blocks may use the same maximum. No live object is relocated. Only slots that execute construction are initialized.

For dynamic internal results the existing hidden destination carries the owner cell. The returned pointer separately identifies the chosen node. Receiving cells are assigned before frame packing. Direct forwarding propagates the backing policy to a fixed point. Repeated calls require proof that aliases cannot survive the iteration. For varying extents, continue flows through iteration cleanup, break through loop exit and return through method cleanup. Clearing the owner makes skipped calls and converging exits safe. An unexecuted call leaves an empty cell. Normal exit releases the chain iteratively without consulting mutable source fields. The compiler does not trace cyclic edges or count references in a region whose whole lifetime it already controls. Bounded groups in the same program retain their own specialized policies.

For a repeated exact result with an unchanged count, the owner can survive until loop exit. The proof requires a constant or unmodified by-value input and a stable callee extent. Allocation remains lazy. A changing count retains iteration cleanup.

For bounded transfers the planner follows unchanged count parameters backwards through direct calls, including recursive forwarding. Every incoming path must agree on the factory and parameter mapping and end at an isolated receiving site with a constant or nonnegative mask bound. An unknown caller disables the array choice for the family. The additional caller arrays share a 512-byte conservative frame budget per receiving method. The limit selects an optimization and never truncates a count.

A separate proof uses the low bits of an unaliased unit countdown for a single construction per step. It walks the loop suffix backwards on the zero residue, requiring unconditional null writes to all local graph roots along that path. Nested masks must describe power-of-two periods. A branch around the cut, holder, external root or unknown period prevents this optimization. The closed graph can then use at most one period of slots, limited to 512 estimated bytes, without tracing, counts or a cursor. This can increase stack usage even if a particular input rarely keeps nodes live.

A replaceable factory result can use a caller array when the only live root is replaced after all observable reads of the old value. One proof recognizes the last prepend of an uninterrupted countdown. The remaining count is zero there, so an unchanged field initialized from that count plus a constant can bound the next request. The planner also checks all other receiving contexts and their separate capacity budgets. An unknown value, intervening mutation or surviving alias defeats this proof.

### Independent reclamation

Bounded reuse runs first. The planner separates construction sites, ownership-bearing bindings and reclamation domains. Connected sites whose links can retain prior generations can share a domain. Independent chains of the same layout in a loop can share idle slots without sharing ownership. Disjoint layouts can use unrelated policies in one method. A domain owns a closed set of node types in the invocation. It records the sites, the construction loop, the roots, incoming fields, outgoing borrows and policy. The emitter specializes each domain and only allocates state needed by that policy.

- A unique push transfers the old head into its successor field. Pop transfers the link back. A repeated scope retires a local chain before the declaration executes again, including control-flow exits.
- In a shared single-successor chain, each distinct incoming owner corresponds to a distinct rooted path. The counter allows a transient retain. Branching invalidates this bound. Each immutable edge then owns a contribution, even for duplicate children. On zero the old count becomes a pending-list link. The emitter drains this list iteratively and retires every outgoing edge before a slot is reusable.
- Mutable links require a complete root set at a safe point. Construction loop entry has no unfinished expression temporaries. The domain traces local roots and established incoming frame fields, including direct writes summarized through helpers. Frame packing preserves the addresses of observed holders and borrowed frame objects. Each typed worklist uses its own non-null sentinel. A node's second link also serves as its mark. All lists drain before a common sweep. Several allocations can precede the next safe point, so the remaining budget saturates at zero. A sweep grants one allocation plus one per survivor. A sudden reduction in live demand can leave garbage until the next sweep or exit.
- Repeated clear operations can select a private free list. Each slot is initialized again before use. Only retired storage holds a free-list link. Compatible mixed layouts use the largest target stride. The [compiler reference](../compiler-reference/index.md#dynamic-storage-linkage) records the measured tuning choices.
- A single replaceable factory receiver uses two owner cells. The old graph remains live until the new result is evaluated. The compiler then releases the previous blocks and transfers the new owner. Unresolved carried aliases prevent replacement. Repeated results with iteration-local aliases retain their existing cleanup edges.

The individual proof is deliberately conservative. Sites of the same node type outside a selected group can prevent closure. Arbitrary incoming heap references, mixed-layout immutable branching, mutation of counted links through unknown callees and unrestricted cross-call ownership are outside this proof. A valid collective scope may still retain history. Additional storage alone cannot establish the missing roots.

The provider uses the platform allocator's synchronization. No allocator locks, global pools, type tags, implicit startup or mandatory object headers are generated. The [portable provider boundary](../compiler-reference/index.md#dynamic-storage-linkage) is independent of the internal object ABI.

| Responsibility | Contract |
| --- | --- |
| Compiler | Preserve identity, field and argument evaluation, determine which borrows can escape, establish roots and determine when the last live owner or reachable path disappears. Reuse static proofs, counts or local reachability where their preconditions hold. |
| Storage provider | Supply a suitably aligned, nonoverlapping extent for the requested layout and lifetime, with checked size arithmetic. Preserve addresses while exposed through the current pointer representation. Supply any required way to associate a reference with its allocation, including interior references. Recycle or physically release storage only after eligibility is established. |
| Integration | A reference stored in longer-lived storage must have sufficient backing. A transfer of ownership cannot extend a frame. Keep borrowed and static objects outside the provider's release set. Preserve the private object ABI. Exposing objects to native code would require explicit borrowing and retention rules. |
| Owner decisions | The interim trap terminates execution. A permanent fail-fast policy requires approval. Recovery would require a failure signal, cleanup of partially constructed graphs, a policy for already executed effects and an unwinding or propagation contract. |

A known size may fit an existing caller destination if its full lifetime and extent are established. General caller buffers would need explicit alignment, capacity, aliasing and failure rules. A preliminary pass is safe only if the relevant inputs can be replayed without changing observable effects. A stream of independently retained values can require additional backing even when each individual node is small. No particular allocator, header, collector or operating system interface follows from that requirement.

### Implications for Phase 7 and later language work

A structure assignment evaluates its target once and loads the complete right-hand value before writing the destination. This preserves self-assignment and overlapping copies. Reference fields carry identity. The storage owner must survive every live copy, even when the source binding has been overwritten.

For a closed loop of local values holding leaf objects, the planner enumerates nested reference fields and ordinary local roots. Before each construction it finds a free generation in the existing region using those addresses. An old slot becomes reusable only when no observed copy still points into it. These regions need at most one more slot than the number of roots. Other retained graphs can use a proven trip bound or the existing growing region with collective release at invocation exit.

When precise last use is unavailable, the compiler keeps distinct sites for the activation. A result that can carry a fresh reference reserves caller storage conservatively, which can retain unrelated sites and reject repeated or recursive factories. The compiler does not independently retire nodes hidden behind untracked value copies. Interior aliases, publication and mutation through borrowed storage need separate proofs. Composite native layout, cross-thread aggregate access and broader reclamation remain open decisions.

Implicit member calls participate in storage and worker analysis. A getter may return a fresh graph, and a setter can expose an existing one. Conservative storage retention protects copied references where the analysis cannot shorten their lifetimes. Arrays require checked element strides, lengths and enumeration of reference elements. Closed generic layouts can specialize those decisions. Inheritance and dispatch require conservative summaries for all possible callees and the actual layout's reference fields. Delegate captures introduce additional owning roots whose lifetimes may exceed the creating invocation. These are design requirements for later phases. No new source feature or runtime representation is implied.

### Class lifetime boundaries

Logical lifetime follows the last possible observer, including reachable children and execution on joined workers. Physical storage may be absent, shared by nonoverlapping generations, or retained longer as part of a region. Reclamation never invalidates another live C# reference. A closed cycle can retire as a unit without traversing its edges to destroy individual objects.

The early region proof deliberately stops at uncertain publication, address exposure, embedded holders, independent node domains and worker participation. Fallbacks include an invocation owner, a caller destination, bounded reuse or a diagnostic. A raw pointer is no evidence that a referent can be released. A final join ends worker observation but other aliases can outlive the join.

Constructor ordering, private layouts, shallow reference identity, call-site borrowing, caller storage, region transfer and joined-worker analysis can support further class design. The existing reclamation policies handle closed graphs, including selected shared subgraphs and cycles. They do not prove that arbitrary graph mutation, publication to another thread or an escaping interior is safe.

A stable worker root and its proven local aliases share one caller slot throughout the worker interval. This proof excludes aliases reached through arbitrary fields, replacement and independently retiring storage. Recovering a monitor from an arbitrary object address would require a separate design. Object storage and external resources have distinct lifetimes. A surviving alias may need memory after the last use of an external resource. The compiler infers ordinary storage reclamation. A future C# resource cleanup contract would separately define responsibility for disposing shared resources, aliases after disposal and failure handling. Virtual calls include possible overrides in capture, null-input and worker-effect analysis. Interface calls include possible implementations in the same analysis. An interface view preserves the original object address and ownership. Dynamic dispatch relies on the closed set of source constructions. External implementations, boxing and runtime discovery are unsupported. Generic specialization resolves concrete types before layout, dispatch, capture and ownership analysis. A closed type has no runtime generic dictionary. Object identity and reachability are determined before physical storage selection. A join bounds execution today. A future suspension point would require separate proof of surviving storage and completion, even for a value with no escape to its caller. None of these contracts follows from private member lowering.

### Polymorphic lifetime boundaries

The compilation is closed to external class instances. A base alias keeps the complete derived instance alive. The compiler propagates possible stores through overrides and forwarding calls until the summaries stabilize. A non-retaining implementation cannot justify early reuse when another possible target stores the argument. Mixed borrowed and fresh results use a private destination and return the selected pointer. A transferred region requires compatible release policies. Covariant results and incompatible nested layouts remain restricted. Virtual automatic properties can retain class references. Multiple worker targets require a captured, non-null receiver that stays live through completion. Synchronized entries must agree on a stable monitor context. The compiler checks the effects of every selected target.

The compiler may reserve a larger result buffer than one concrete invocation needs. A slot used by one indirect consumer can also keep dispatch storage in other members of the same family. Neither optimization assumes a particular target pointer width.

## Portability and Interoperability

Portable IR is emitted before a target triple, data layout, or native optimization is applied. Pointer strides and sizes depend on the consuming target's layout. Current pointer support is limited to integral 32- and 64-bit pointers. Backend availability is not proof of correct execution on every target.

Native calls use the supported target's C calling convention without marshaling. Signatures must match the actual native ABI; exact numeric widths, alignment, calling conventions, and ownership remain important.

See the [Language Reference](../language-reference/index.md) and [Compiler Reference](../compiler-reference/index.md) for current behavior and limitations.
