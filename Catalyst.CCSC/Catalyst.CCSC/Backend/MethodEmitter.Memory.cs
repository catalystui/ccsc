using System;
using System.Collections.Generic;
using System.Linq;

using Catalyst.CCSC.Frontend;

using LLVMSharp.Interop;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace Catalyst.CCSC.Backend {
    
    internal sealed partial class MethodEmitter {
        
        private readonly Dictionary<ITypeSymbol, LLVMTypeRef> _layouts = new(SymbolEqualityComparer.Default);
        private readonly Dictionary<IFieldSymbol, int> _fieldIndices = new(SymbolEqualityComparer.Default);
        private readonly Dictionary<IFieldSymbol, LLVMValueRef> _staticObjects = new(SymbolEqualityComparer.Default);
        private readonly Dictionary<IOperation, LLVMValueRef> _objectStorage = [ ];
        private readonly Dictionary<ILocalSymbol, Dictionary<IFieldSymbol, LLVMValueRef>> _scalarFields = new(SymbolEqualityComparer.Default);
        private LLVMValueRef _resultStorage;
        private LLVMValueRef _this;
        private HashSet<ILocalSymbol> _snapshots = new(SymbolEqualityComparer.Default);
        private Dictionary<IObjectCreationOperation, IBlockOperation> _scalarConstructors = [ ];
        private Dictionary<IFieldSymbol, LLVMValueRef>? _scalarReceiver;
        private Compilation _compilation = null!;
        private readonly Dictionary<IFieldSymbol, LLVMValueRef> _fieldDefaults = new(SymbolEqualityComparer.Default);
        
        private LLVMValueRef FieldDefault(IFieldSymbol field) {
            if (!_fieldDefaults.TryGetValue(field, out LLVMValueRef value)) {
                SyntaxNode syntax = SourceCompiler.Declaration(field.AssociatedSymbol ?? field);
                LLVMTypeRef type = TypeOf(field.Type, syntax);
                value = LLVMValueRef.CreateConstNull(type);
                if (field.IsReadOnly && SourceCompiler.IsObjectScalar(field.Type) && syntax is VariableDeclaratorSyntax { Initializer: { } expression } &&
                    _compilation.GetSemanticModel(syntax.SyntaxTree).GetOperation(expression) is IFieldInitializerOperation { Value.ConstantValue.HasValue: true } initializer) {
                    value = Literal(type, field.Type.SpecialType, initializer.Value.ConstantValue.Value);
                }
                _fieldDefaults.Add(field, value);
            }
            return value;
        }
        
        private LLVMValueRef InitialValue(ITypeSymbol type, LLVMTypeRef layout, Dictionary<IFieldSymbol, LLVMValueRef>? constants = null) {
            LLVMValueRef[] values = SourceCompiler.Fields(type)
                .Select(f => constants != null && constants.TryGetValue(f, out LLVMValueRef value) ? value : FieldDefault(f)).ToArray();
            if (dispatch.Slots(type) is { } table) {
                values = [ DispatchValue(type, table), .. values ];
            }
            return values.Length == 0 ? LLVMValueRef.CreateConstNull(layout) : LLVMValueRef.CreateConstNamedStruct(layout, values);
        }
        
        private readonly Dictionary<IConditionalOperation, LLVMValueRef> _conditions = [ ];
        
        // A single live slot can hold its function directly. Larger tables
        // are immutable and shared across identical implementation vectors.
        private readonly Dictionary<string, LLVMValueRef> _tables = [ ];
        
        private LLVMValueRef DispatchValue(ITypeSymbol type, List<IMethodSymbol> table) {
            LLVMValueRef[] entries = new LLVMValueRef[table.Count];
            for (int i = 0; i < entries.Length; i++) {
                IMethodSymbol? implementation = dispatch.TableEntry(type, table[i]);
                entries[i] = implementation == null ? LLVMValueRef.CreateConstNull(Pointer) : functions[implementation];
            }
            if (entries.Length == 1) {
                return entries[0];
            }
            // Trailing absent slots cannot be addressed for this concrete type.
            int used = Array.FindLastIndex(entries, entry => !entry.IsNull) + 1;
            if (used == 0) {
                return LLVMValueRef.CreateConstNull(Pointer);
            }
            if (used < entries.Length) {
                Array.Resize(ref entries, used);
            }
            string key = string.Join(";", entries.Select(entry => entry.Name));
            if (!_tables.TryGetValue(key, out LLVMValueRef global)) {
                LLVMTypeRef layout = context.GetStructType(entries.Select(_ => Pointer).ToArray(), false);
                global = module.AddGlobal(layout, "ccsc.dispatch");
                global.Linkage = LLVMLinkage.LLVMPrivateLinkage;
                global.IsGlobalConstant = true;
                global.Initializer = LLVMValueRef.CreateConstNamedStruct(layout, entries);
                _tables.Add(key, global);
            }
            return global;
        }
        
        private sealed record DynamicStorage(ObjectPlan.Region Plan, LLVMTypeRef Layout, LLVMValueRef Head, LLVMValueRef Used, LLVMValueRef Limit);
        private readonly Dictionary<IOperation, DynamicStorage> _dynamic = [ ];
        private readonly List<(LLVMValueRef Head, ObjectPlan.Backing Storage)> _ownedBlocks = [ ];
        private LLVMValueRef _acquire, _release;
        private readonly Dictionary<IInvocationOperation, LLVMValueRef> _priorOwners = [ ];
        
        private sealed record RegionStorage(ObjectPlan.Region Plan, LLVMTypeRef Layout, LLVMValueRef Data, LLVMValueRef Capacity, LLVMValueRef Counts, LLVMTypeRef CountType);
        private readonly Dictionary<ILoopOperation, List<RegionStorage>> _loopRegions = [ ];
        private readonly Dictionary<IOperation, RegionStorage> _observedSites = [ ];
        private readonly Dictionary<ObjectPlan.RootStep, LLVMValueRef> _rootValues = [ ];
        private readonly Dictionary<IOperation, RegionStorage> _regions = [ ];
        private readonly Dictionary<ObjectPlan.Region, List<LLVMValueRef>> _ownerFields = [ ];
        private readonly Dictionary<ISymbol, List<RegionStorage>> _owningBindings = new(SymbolEqualityComparer.Default);
        
        private static LLVMValueRef Index(LLVMTypeRef type, int index) {
            return LLVMValueRef.CreateConstInt(type, (uint) index);
        }
        
        private LLVMValueRef Element(LLVMTypeRef element, LLVMValueRef address, LLVMValueRef index) {
            return builder.BuildGEP2(element, address, [ index ]);
        }
        
        private void PrepareRegions(ObjectPlan plan) {
            _dynamic.Clear();
            _ownedBlocks.Clear();
            if (_acquire.Handle == 0 && (plan.Domains.Count != 0 || plan.Received.Count != 0 || plan.Regions.Values.Any(r => !r.CallerArray && r.Storage != ObjectPlan.Backing.Frame))) {
                _acquire = module.AddFunction("ccsc.heap.acquire", LLVMTypeRef.CreateFunction(Pointer, [ context.Int64Type ]));
                _release = module.AddFunction("ccsc.heap.release", LLVMTypeRef.CreateFunction(context.VoidType, [ Pointer ]));
            }
            _priorOwners.Clear();
            _domains.Clear();
            foreach (ObjectPlan.IndependentDomain domain in plan.Domains) {
                DomainStorage storage = new();
                _domains.Add(domain, storage);
                if (domain.CacheLimit > 0) {
                    storage.Spare = builder.BuildAlloca(Pointer, "reuse.head");
                    storage.Available = builder.BuildAlloca(context.Int32Type, "reuse.count");
                    Store(LLVMValueRef.CreateConstNull(Pointer), storage.Spare);
                    Store(Index(context.Int32Type, 0), storage.Available);
                    _ownedBlocks.Add((storage.Spare, ObjectPlan.Backing.Growing));
                }
                if (domain.Policy == ObjectPlan.Retirement.Trace) {
                    storage.Nodes = builder.BuildAlloca(Pointer, "trace.nodes");
                    foreach (ITypeSymbol layout in domain.Layouts) {
                        storage.Work.Add(layout, builder.BuildAlloca(Pointer, "trace.work"));
                    }
                    storage.Budget = builder.BuildAlloca(context.Int64Type, "trace.budget");
                    Store(LLVMValueRef.CreateConstNull(Pointer), storage.Nodes);
                    Store(Index(context.Int64Type, 1), storage.Budget);
                    _ownedBlocks.Add((storage.Nodes, ObjectPlan.Backing.Growing));
                } else if (domain.Branching) {
                    storage.Pending = builder.BuildAlloca(Pointer, "node.pending");
                }
            }
            foreach ((IInvocationOperation call, int capacity) in plan.FixedResults) {
                LLVMTypeRef array = LLVMTypeRef.CreateArray(Layout(call.Type!, call.Syntax), (uint) capacity);
                _objectStorage.Add(call, builder.BuildAlloca(array, "result.items"));
            }
            foreach ((IOperation call, ObjectPlan.Backing storage) in plan.Received) {
                LLVMValueRef owner = builder.BuildAlloca(Pointer, "heap.owner");
                Store(LLVMValueRef.CreateConstNull(Pointer), owner);
                if (call is IInvocationOperation invocation && plan.Replacements.Contains(invocation)) {
                    _priorOwners.Add(invocation, owner);
                    _objectStorage.Add(call, builder.BuildAlloca(Pointer, "heap.replacement"));
                } else {
                    _objectStorage.Add(call, owner);
                }
                _ownedBlocks.Add((owner, storage));
            }
            _regions.Clear();
            _observedSites.Clear();
            _rootValues.Clear();
            _ownerFields.Clear();
            _loopRegions.Clear();
            _owningBindings.Clear();
            foreach ((IOperation site, ObjectPlan.Region policy) in plan.Regions) {
                if (!policy.CallerArray && policy.Storage != ObjectPlan.Backing.Frame) {
                    LLVMValueRef head = _resultStorage;
                    if (policy != plan.Transferred) {
                        head = builder.BuildAlloca(Pointer, "heap.head");
                        _ownedBlocks.Add((head, policy.Storage));
                    }
                    if (!policy.PreserveOwner) {
                        Store(LLVMValueRef.CreateConstNull(Pointer), head);
                    }
                    LLVMValueRef used = default, limit = default;
                    if (policy.Storage == ObjectPlan.Backing.Growing) {
                        used = builder.BuildAlloca(context.Int32Type, "heap.used");
                        limit = builder.BuildAlloca(context.Int32Type, "heap.limit");
                        Store(Index(context.Int32Type, 0), used);
                        Store(Index(context.Int32Type, 0), limit);
                    }
                    _dynamic.Add(site, new(policy, SiteLayout(site), head, used, limit));
                    continue;
                }
                if (policy.ExtentLoop != null || policy.GroupLoop != null && policy.Sites[0] != site) {
                    continue;
                }
                RegionStorage region = AcquireRegion(site, policy);
                if (policy.SelectionLoop != null) {
                    _observedSites.Add(site, region);
                    if (!_loopRegions.TryGetValue(policy.SelectionLoop, out List<RegionStorage>? selections)) {
                        selections = [ ];
                        _loopRegions.Add(policy.SelectionLoop, selections);
                    }
                    selections.Add(region);
                } else {
                    _regions.Add(site, region);
                }
                if (!policy.Lifetime.Sequential) {
                    foreach (ISymbol owner in policy.Lifetime.Owners) {
                        if (!_owningBindings.TryGetValue(owner, out List<RegionStorage>? regions)) {
                            regions = [ ];
                            _owningBindings.Add(owner, regions);
                        }
                        regions.Add(region);
                    }
                }
            }
        }
        
        private RegionStorage AcquireRegion(IOperation site, ObjectPlan.Region policy) {
            LLVMTypeRef layout = policy.GroupLoop != null ? context.GetStructType(policy.Sites.Select(SiteLayout).ToArray(), false) : SiteLayout(site);
            LLVMValueRef capacity = Index(context.Int32Type, policy.Capacity);
            LLVMValueRef data;
            if (policy.CallerArray) {
                data = _resultStorage;
            } else if (policy.Extent is { } extent) {
                // The guard may exit before reaching the loop. Never use an
                // unchecked argument for the entry-block allocation.
                LLVMValueRef count = extent is IParameterReferenceOperation limit ? function.GetParam((uint) limit.Parameter.Ordinal) : Expression(extent);
                LLVMValueRef one = Index(context.Int32Type, 1);
                LLVMValueRef valid = builder.BuildICmp(LLVMIntPredicate.LLVMIntULT, builder.BuildSub(count, one), capacity);
                capacity = builder.BuildSelect(valid, count, one);
                data = builder.BuildArrayAlloca(layout, capacity, "region.objects");
            } else {
                LLVMTypeRef array = LLVMTypeRef.CreateArray(layout, (uint) policy.Capacity);
                data = builder.BuildAlloca(array, "region.objects");
            }
            LLVMValueRef counts = default;
            LLVMTypeRef countType = CounterType(policy.CounterBytes);
            if (policy.MetadataBytes != 0) {
                LLVMTypeRef metadata = policy.Lifetime.Sequential ? context.Int32Type : LLVMTypeRef.CreateArray(countType, (uint) policy.Capacity);
                counts = builder.BuildAlloca(metadata, policy.Lifetime.Sequential ? "region.cursor" : "region.counts");
                Store(LLVMValueRef.CreateConstNull(metadata), counts);
            }
            return new(policy, layout, data, capacity, counts, countType);
        }
        
        private LLVMValueRef Destination(IOperation site) {
            if (_plan.NodeSites.TryGetValue(site, out ObjectPlan.IndependentDomain? domain)) {
                return AllocateNode(domain, site);
            }
            if (_dynamic.TryGetValue(site, out DynamicStorage? storage)) {
                return Reserve(storage);
            }
            if (!_regions.TryGetValue(site, out RegionStorage? region)) {
                return _objectStorage[site];
            }
            return SelectStorage(region);
        }
        
        // Allocation is lazy even for a known extent. A skipped construction
        // or a zero-trip loop must not touch the native provider.
        private LLVMValueRef Reserve(DynamicStorage storage) {
            LLVMValueRef zero = Index(context.Int32Type, 0), one = Index(context.Int32Type, 1);
            bool growing = storage.Plan.Storage == ObjectPlan.Backing.Growing;
            LLVMValueRef previous = Load(Pointer, storage.Head);
            LLVMValueRef used = default, limit = default;
            LLVMValueRef need;
            if (growing) {
                used = Load(context.Int32Type, storage.Used);
                limit = Load(context.Int32Type, storage.Limit);
                need = builder.BuildICmp(LLVMIntPredicate.LLVMIntUGE, used, limit);
            } else {
                need = builder.BuildICmp(LLVMIntPredicate.LLVMIntEQ, previous, LLVMValueRef.CreateConstNull(Pointer));
            }
            LLVMBasicBlockRef start = builder.InsertBlock, acquire = Block("heap.acquire"), ready = Block("heap.ready");
            builder.BuildCondBr(need, acquire, ready);
            builder.PositionAtEnd(acquire);
            LLVMValueRef count;
            if (growing) {
                LLVMValueRef maximum = Index(context.Int32Type, storage.Plan.Capacity);
                LLVMValueRef doubled = builder.BuildAdd(limit, limit);
                LLVMValueRef bounded = builder.BuildSelect(builder.BuildICmp(LLVMIntPredicate.LLVMIntUGT, doubled, maximum), maximum, doubled);
                count = builder.BuildSelect(builder.BuildICmp(LLVMIntPredicate.LLVMIntEQ, limit, zero), one, bounded);
            } else {
                count = Expression(storage.Plan.Extent!);
            }
            // Signed int counts and a checked portable stride fit the i64
            // product. A 32-bit consumer must also be able to address it.
            LLVMValueRef bytes = builder.BuildMul(builder.BuildZExt(count, context.Int64Type), storage.Layout.SizeOf);
            if (growing) {
                bytes = builder.BuildAdd(bytes, Index(context.Int64Type, 8));
            } else {
                LLVMValueRef small = builder.BuildICmp(LLVMIntPredicate.LLVMIntEQ, Pointer.SizeOf, Index(context.Int64Type, 4));
                LLVMValueRef large = builder.BuildICmp(LLVMIntPredicate.LLVMIntUGT, bytes, Index(context.Int64Type, int.MaxValue));
                TrapIf(builder.BuildAnd(small, large), "heap.size");
            }
            LLVMValueRef block = AcquireBlock(bytes);
            if (growing) {
                Store(previous, block);
                Store(count, storage.Limit);
            }
            Store(block, storage.Head);
            LLVMBasicBlockRef acquired = builder.InsertBlock;
            builder.BuildBr(ready);
            builder.PositionAtEnd(ready);
            LLVMValueRef data = builder.BuildPhi(Pointer);
            data.AddIncoming([ previous, block ], [ start, acquired ], 2);
            LLVMValueRef index;
            if (growing) {
                index = builder.BuildPhi(context.Int32Type);
                index.AddIncoming([ used, zero ], [ start, acquired ], 2);
                Store(builder.BuildAdd(index, one), storage.Used);
                data = Element(context.Int8Type, data, Index(context.Int32Type, 8));
            } else {
                // The induction proof supplies a unique index in [0, count).
                index = Load(context.Int32Type, slots[storage.Plan.Induction!]);
            }
            return Element(storage.Layout, data, index);
        }
        
        private sealed class DomainStorage {
            
            internal LLVMValueRef Nodes, Budget, Spare, Available, Pending;
            internal readonly Dictionary<ITypeSymbol, LLVMValueRef> Work = new(SymbolEqualityComparer.Default);
            
        }
        
        private readonly Dictionary<ObjectPlan.IndependentDomain, DomainStorage> _domains = [ ];
        
        private LLVMValueRef AcquireBlock(LLVMValueRef bytes) {
            LLVMValueRef block = builder.BuildCall2(_acquire.GlobalValueType, _acquire, [ bytes ]);
            TrapIf(Equal(block, LLVMValueRef.CreateConstNull(Pointer)), "heap.allocation");
            return block;
        }
        
        private LLVMValueRef ReuseNode(DomainStorage storage, LLVMValueRef bytes) {
            LLVMValueRef spare = Load(Pointer, storage.Spare);
            LLVMBasicBlockRef reuse = Block("reuse.take"), acquire = Block("reuse.acquire"), ready = Block("reuse.ready");
            builder.BuildCondBr(Equal(spare, LLVMValueRef.CreateConstNull(Pointer)), acquire, reuse);
            builder.PositionAtEnd(reuse);
            Store(Load(Pointer, spare), storage.Spare);
            Store(builder.BuildSub(Load(context.Int32Type, storage.Available), Index(context.Int32Type, 1)), storage.Available);
            builder.BuildBr(ready);
            builder.PositionAtEnd(acquire);
            LLVMValueRef fresh = AcquireBlock(bytes);
            LLVMBasicBlockRef acquired = builder.InsertBlock;
            builder.BuildBr(ready);
            builder.PositionAtEnd(ready);
            LLVMValueRef result = builder.BuildPhi(Pointer);
            result.AddIncoming([ spare, fresh ], [ reuse, acquired ], 2);
            return result;
        }
        
        private void RetireNode(DomainStorage storage, LLVMValueRef block, int limit) {
            if (limit == 0) {
                builder.BuildCall2(_release.GlobalValueType, _release, [ block ]);
                return;
            }
            LLVMBasicBlockRef release = Block("reuse.full"), cache = Block("reuse.save"), done = Block("reuse.done");
            LLVMValueRef count = Load(context.Int32Type, storage.Available);
            builder.BuildCondBr(Equal(count, Index(context.Int32Type, limit)), release, cache);
            builder.PositionAtEnd(release);
            builder.BuildCall2(_release.GlobalValueType, _release, [ block ]);
            builder.BuildBr(done);
            builder.PositionAtEnd(cache);
            // Only dead storage is overwritten. A reference field guarantees
            // at least one pointer-sized word even for a headerless node.
            Store(Load(Pointer, storage.Spare), block);
            Store(block, storage.Spare);
            Store(builder.BuildAdd(count, Index(context.Int32Type, 1)), storage.Available);
            builder.BuildBr(done);
            builder.PositionAtEnd(done);
        }
        
        private LLVMValueRef Equal(LLVMValueRef left, LLVMValueRef right) {
            return builder.BuildICmp(LLVMIntPredicate.LLVMIntEQ, left, right);
        }
        
        private LLVMValueRef Offset(LLVMValueRef address, int bytes) {
            return Element(context.Int8Type, address, Index(context.Int32Type, bytes));
        }
        
        private LLVMTypeRef CounterType(int bytes) {
            return bytes == 8 ? context.Int64Type : bytes == 1 ? context.Int8Type : bytes == 2 ? context.Int16Type : context.Int32Type;
        }
        
        private LLVMValueRef NodeCount(ObjectPlan.IndependentDomain domain, LLVMValueRef node) {
            return Element(SiteLayout(domain.Sites[0]), node, Index(context.Int32Type, 1));
        }
        
        private LLVMValueRef AllocateNode(ObjectPlan.IndependentDomain domain, IOperation site) {
            DomainStorage storage = _domains[domain];
            int prefix = domain.Policy == ObjectPlan.Retirement.Trace ? 16 : 0;
            LLVMValueRef bytes = SiteLayout(site).SizeOf;
            if (domain.Layouts.Length > 1 && domain.CacheLimit > 0) {
                // A cached block may next host any member of the domain.
                // LLVM folds this maximum once the target layout is known.
                foreach (ITypeSymbol type in domain.Layouts) {
                    LLVMValueRef size = Layout(type, site.Syntax).SizeOf;
                    bytes = builder.BuildSelect(builder.BuildICmp(LLVMIntPredicate.LLVMIntUGT, size, bytes), size, bytes);
                }
            }
            if (domain.Policy == ObjectPlan.Retirement.Counted) {
                bytes = builder.BuildAdd(bytes, Index(context.Int64Type, domain.CounterBytes));
            } else if (prefix != 0) {
                bytes = builder.BuildAdd(bytes, Index(context.Int64Type, prefix));
            }
            LLVMValueRef block = domain.CacheLimit > 0 ? ReuseNode(storage, bytes) : AcquireBlock(bytes);
            if (domain.Policy == ObjectPlan.Retirement.Counted) {
                Store(Index(CounterType(domain.CounterBytes), domain.MovesHead ? 1 : 0), NodeCount(domain, block));
            } else if (domain.Policy == ObjectPlan.Retirement.Trace) {
                Store(Load(Pointer, storage.Nodes), block);
                Store(block, storage.Nodes);
                Store(LLVMValueRef.CreateConstNull(Pointer), Offset(block, 8));
                LLVMValueRef budget = Load(context.Int64Type, storage.Budget);
                LLVMValueRef remaining = builder.BuildSub(budget, Index(context.Int64Type, 1));
                // Several sites may execute before the next safe point.
                if (domain.Sites.Length > 1) {
                    remaining = builder.BuildSelect(Equal(budget, Index(context.Int64Type, 0)), budget, remaining);
                }
                Store(remaining, storage.Budget);
            }
            return prefix == 0 ? block : Offset(block, prefix);
        }
        
        private void DropChain(ObjectPlan.IndependentDomain domain, LLVMValueRef first, bool single = false, bool exiting = false) {
            if (domain.Branching) {
                DropGraph(domain, first, exiting);
                return;
            }
            LLVMBasicBlockRef start = builder.InsertBlock, test = Block("node.test"), release = Block("node.drop"), done = Block("node.end");
            builder.BuildBr(test);
            builder.PositionAtEnd(test);
            LLVMValueRef node = builder.BuildPhi(Pointer);
            node.AddIncoming([ first ], [ start ], 1);
            builder.BuildCondBr(Equal(node, LLVMValueRef.CreateConstNull(Pointer)), done, release);
            builder.PositionAtEnd(release);
            if (domain.Policy == ObjectPlan.Retirement.Counted) {
                LLVMValueRef address = NodeCount(domain, node);
                LLVMTypeRef type = CounterType(domain.CounterBytes);
                LLVMValueRef count = Load(type, address);
                LLVMValueRef zero = Index(type, 0);
                TrapIf(Equal(count, zero), "node.underflow");
                LLVMValueRef remaining = builder.BuildSub(count, Index(type, 1));
                Store(remaining, address);
                LLVMBasicBlockRef last = Block("node.last");
                builder.BuildCondBr(Equal(remaining, zero), last, done);
                builder.PositionAtEnd(last);
            }
            LLVMValueRef next = single ? default : Load(Pointer, MemberAddress(SiteLayout(domain.Sites[0]), node, _fieldIndices[domain.Edges[0]]));
            RetireNode(_domains[domain], node, exiting ? 0 : domain.CacheLimit);
            if (!single) {
                node.AddIncoming([ next ], [ builder.InsertBlock ], 1);
            }
            builder.BuildBr(single ? done : test);
            builder.PositionAtEnd(done);
        }
        
        // Immutable branching graphs can have arbitrarily many paths to a
        // child. A dead node's count word becomes its pending-list link.
        private void DropGraph(ObjectPlan.IndependentDomain domain, LLVMValueRef first, bool exiting) {
            DomainStorage storage = _domains[domain];
            LLVMValueRef empty = LLVMValueRef.CreateConstNull(Pointer);
            Store(empty, storage.Pending);
            Drop(first);
            LLVMBasicBlockRef test = Block("node.pending.test"), release = Block("node.pending.release"), done = Block("node.pending.done");
            builder.BuildBr(test);
            builder.PositionAtEnd(test);
            LLVMValueRef node = Load(Pointer, storage.Pending);
            builder.BuildCondBr(Equal(node, empty), done, release);
            builder.PositionAtEnd(release);
            Store(Load(Pointer, NodeCount(domain, node)), storage.Pending);
            foreach (IFieldSymbol edge in domain.Edges) {
                Drop(Load(Pointer, MemberAddress(SiteLayout(domain.Sites[0]), node, _fieldIndices[edge])));
            }
            RetireNode(storage, node, exiting ? 0 : domain.CacheLimit);
            builder.BuildBr(test);
            builder.PositionAtEnd(done);
            
            void Drop(LLVMValueRef value) {
                LLVMBasicBlockRef decrement = Block("node.decrement"), enqueue = Block("node.enqueue"), next = Block("node.next");
                builder.BuildCondBr(Equal(value, empty), next, decrement);
                builder.PositionAtEnd(decrement);
                LLVMValueRef address = NodeCount(domain, value);
                LLVMValueRef count = Load(context.Int64Type, address);
                LLVMValueRef zero = Index(context.Int64Type, 0);
                TrapIf(Equal(count, zero), "node.underflow");
                LLVMValueRef remaining = builder.BuildSub(count, Index(context.Int64Type, 1));
                Store(remaining, address);
                builder.BuildCondBr(Equal(remaining, zero), enqueue, next);
                builder.PositionAtEnd(enqueue);
                Store(Load(Pointer, storage.Pending), address);
                Store(value, storage.Pending);
                builder.BuildBr(next);
                builder.PositionAtEnd(next);
            }
        }
        
        // At loop entry no expression temporaries survive. The second link
        // doubles as a mark and an intrusive worklist, terminated by the
        // address of the work cell so a marked tail is never null.
        private void CollectNodes(ObjectPlan.IndependentDomain domain) {
            DomainStorage storage = _domains[domain];
            LLVMValueRef empty = LLVMValueRef.CreateConstNull(Pointer);
            LLVMValueRef one = Index(context.Int64Type, 1);
            LLVMBasicBlockRef begin = Block("trace.begin"), done = Block("trace.done");
            builder.BuildCondBr(Equal(Load(context.Int64Type, storage.Budget), Index(context.Int64Type, 0)), begin, done);
            builder.PositionAtEnd(begin);
            foreach (LLVMValueRef work in storage.Work.Values) {
                Store(work, work);
            }
            foreach (ILocalSymbol root in domain.Roots) {
                Mark(root.Type, Load(Pointer, slots[root]));
            }
            foreach ((IOperation holder, IFieldSymbol field) in domain.Incoming) {
                Mark(field.Type, Load(Pointer, MemberAddress(SiteLayout(holder), _objectStorage[holder], _fieldIndices[field])));
            }
            // Typed worklists keep the field layout statically known, even
            // when a cycle passes through several unrelated node types.
            LLVMBasicBlockRef test = Block("trace.test"), sweep = default;
            builder.BuildBr(test);
            builder.PositionAtEnd(test);
            int index = 0;
            foreach ((ITypeSymbol type, LLVMValueRef work) in storage.Work) {
                LLVMBasicBlockRef visit = Block("trace.visit");
                if (++index == storage.Work.Count) {
                    sweep = Block("trace.sweep");
                }
                LLVMBasicBlockRef next = index == storage.Work.Count ? sweep : Block("trace.next.layout");
                LLVMValueRef current = Load(Pointer, work);
                builder.BuildCondBr(Equal(current, work), next, visit);
                builder.PositionAtEnd(visit);
                Store(Load(Pointer, Offset(current, -8)), work);
                foreach (IFieldSymbol edge in domain.Edges) {
                    if (SymbolEqualityComparer.Default.Equals(edge.ContainingType, type)) {
                        Mark(edge.Type, Load(Pointer, MemberAddress(Layout(type, domain.Sites[0].Syntax), current, _fieldIndices[edge])));
                    }
                }
                builder.BuildBr(test);
                if (next != sweep) {
                    builder.PositionAtEnd(next);
                }
            }
            builder.PositionAtEnd(sweep);
            // Allow one more allocation than the live population. Each
            // allocation consumes at least 16 bytes, so this fits in i64.
            Store(one, storage.Budget);
            LLVMBasicBlockRef scan = Block("trace.scan"), inspect = Block("trace.inspect"), keep = Block("trace.keep"), drop = Block("trace.drop");
            builder.BuildBr(scan);
            builder.PositionAtEnd(scan);
            LLVMValueRef link = builder.BuildPhi(Pointer);
            link.AddIncoming([ storage.Nodes ], [ sweep ], 1);
            LLVMValueRef block = Load(Pointer, link);
            builder.BuildCondBr(Equal(block, empty), done, inspect);
            builder.PositionAtEnd(inspect);
            LLVMValueRef mark = Offset(block, 8);
            builder.BuildCondBr(Equal(Load(Pointer, mark), empty), drop, keep);
            builder.PositionAtEnd(keep);
            Store(empty, mark);
            Store(builder.BuildAdd(Load(context.Int64Type, storage.Budget), one), storage.Budget);
            builder.BuildBr(scan);
            builder.PositionAtEnd(drop);
            Store(Load(Pointer, block), link);
            RetireNode(storage, block, domain.CacheLimit);
            builder.BuildBr(scan);
            link.AddIncoming([ block, link ], [ keep, builder.InsertBlock ], 2);
            builder.PositionAtEnd(done);
            
            void Mark(ITypeSymbol type, LLVMValueRef value) {
                LLVMValueRef work = storage.Work[type];
                LLVMBasicBlockRef check = Block("trace.check"), push = Block("trace.push"), next = Block("trace.next");
                builder.BuildCondBr(Equal(value, empty), next, check);
                builder.PositionAtEnd(check);
                LLVMValueRef address = Offset(value, -8);
                builder.BuildCondBr(Equal(Load(Pointer, address), empty), push, next);
                builder.PositionAtEnd(push);
                Store(Load(Pointer, work), address);
                Store(value, work);
                builder.BuildBr(next);
                builder.PositionAtEnd(next);
            }
        }
        
        private void EndRegion(IOperation site) {
            // The site and its uses share a non-repeating block. Earlier returns
            // already emitted cleanup, and later paths cannot revisit this site.
            (LLVMValueRef head, ObjectPlan.Backing storage) = _dynamic.TryGetValue(site, out DynamicStorage? region) ? (region.Head, region.Plan.Storage) : (_objectStorage[site], _plan.Received[site]);
            if (builder.InsertBlock.Terminator.Handle == 0) {
                ReleaseBlocks(head, storage);
            }
            _ownedBlocks.Remove((head, storage));
        }
        
        private void ReleaseRegions() {
            foreach ((LLVMValueRef head, ObjectPlan.Backing storage) in _ownedBlocks) {
                ReleaseBlocks(head, storage);
            }
            foreach (ObjectPlan.IndependentDomain domain in _plan.Domains) {
                if (domain.Policy == ObjectPlan.Retirement.Trace) {
                    continue;
                }
                foreach (ILocalSymbol root in domain.Roots) {
                    DropChain(domain, Load(Pointer, slots[root]), exiting: true);
                }
            }
        }
        
        private void ReleaseBlocks(LLVMValueRef head, ObjectPlan.Backing storage) {
            bool growing = storage == ObjectPlan.Backing.Growing;
            LLVMValueRef empty = LLVMValueRef.CreateConstNull(Pointer);
            LLVMBasicBlockRef test = growing ? Block("heap.test") : builder.InsertBlock;
            LLVMBasicBlockRef release = Block("heap.release"), done = Block("heap.done");
            if (growing) {
                builder.BuildBr(test);
                builder.PositionAtEnd(test);
            }
            LLVMValueRef block = Load(Pointer, head);
            builder.BuildCondBr(builder.BuildICmp(LLVMIntPredicate.LLVMIntEQ, block, empty), done, release);
            builder.PositionAtEnd(release);
            if (growing) {
                Store(Load(Pointer, block), head);
            }
            builder.BuildCall2(_release.GlobalValueType, _release, [ block ]);
            builder.BuildBr(growing ? test : done);
            builder.PositionAtEnd(done);
        }
        
        private LLVMValueRef SelectStorage(RegionStorage region) {
            if (region.Plan.Capacity == 1) {
                return region.Data;
            }
            LLVMValueRef zero = Index(context.Int32Type, 0), one = Index(context.Int32Type, 1);
            LLVMValueRef index;
            if (region.Plan.CallerIndex is { } induction) {
                // The caller proved the range for this particular destination.
                index = Load(context.Int32Type, slots[induction]);
            } else if (region.Plan.PeriodicIndex is { } countdown) {
                int period = region.Plan.SavedSuffix == null ? region.Plan.Capacity : region.Plan.Capacity / 2;
                LLVMValueRef mask = Index(context.Int32Type, period - 1);
                index = builder.BuildAnd(Load(context.Int32Type, slots[countdown]), mask);
                if (region.Plan.SavedSuffix is { } saved) {
                    // Both banks are in the same array. Null permits either.
                    LLVMValueRef half = Index(context.Int32Type, period);
                    LLVMValueRef middle = Element(region.Layout, region.Data, half);
                    LLVMValueRef lower = builder.BuildICmp(LLVMIntPredicate.LLVMIntULT, Load(Pointer, slots[saved]), middle);
                    LLVMValueRef free = builder.BuildSelect(lower, half, zero);
                    LLVMValueRef bank = builder.BuildSelect(Equal(index, mask), free, Load(context.Int32Type, region.Counts));
                    Store(bank, region.Counts);
                    index = builder.BuildAdd(bank, index);
                }
            } else if (region.Plan.Lifetime.Sequential) {
                index = Load(context.Int32Type, region.Counts);
                TrapIf(builder.BuildICmp(LLVMIntPredicate.LLVMIntUGE, index, region.Capacity), "region.capacity");
                LLVMValueRef next = builder.BuildAdd(index, one);
                if (region.Plan.Lifetime.Release == ObjectPlan.Reclamation.SlidingWindow) {
                    next = builder.BuildSelect(builder.BuildICmp(LLVMIntPredicate.LLVMIntEQ, next, region.Capacity), zero, next);
                }
                Store(next, region.Counts);
            } else if (region.Counts.Handle == 0 && region.Plan.Capacity == 2) {
                LLVMValueRef current = ReadRoots(region.Plan).Single();
                LLVMValueRef delta = builder.BuildSub(builder.BuildPtrToInt(current, context.Int64Type), builder.BuildPtrToInt(region.Data, context.Int64Type));
                index = builder.BuildZExt(builder.BuildICmp(LLVMIntPredicate.LLVMIntULT, delta, region.Layout.SizeOf), context.Int32Type);
            } else {
                // Snapshot only this group's external owners before the search.
                // Interior pointers anywhere in a generation protect the unit.
                List<LLVMValueRef> occupied = [ ];
                if (region.Plan.Lifetime.ObserveRoots) {
                    foreach (LLVMValueRef root in ReadRoots(region.Plan)) {
                        occupied.Add(OwnerIndex(region, root));
                    }
                }
                // A single SSA mask avoids comparing every owner at every
                // probe. Wider groups retain the direct comparison fallback.
                LLVMValueRef mask = default;
                if (region.Plan.Lifetime.ObserveRoots && region.Plan.FitsOccupancyMask) {
                    LLVMValueRef none = Index(context.Int64Type, 0), bit = Index(context.Int64Type, 1);
                    mask = none;
                    foreach (LLVMValueRef owner in occupied) {
                        LLVMValueRef inside = builder.BuildICmp(LLVMIntPredicate.LLVMIntULT, owner, Index(context.Int64Type, region.Plan.Capacity));
                        // Null and external addresses need a valid shift too.
                        LLVMValueRef shift = builder.BuildSelect(inside, owner, none);
                        LLVMValueRef mark = builder.BuildShl(builder.BuildSelect(inside, bit, none), shift);
                        mask = builder.BuildOr(mask, mark);
                    }
                }
                LLVMBasicBlockRef start = builder.InsertBlock, search = Block("region.search"), found = Block("region.available");
                builder.BuildBr(search);
                builder.PositionAtEnd(search);
                index = builder.BuildPhi(context.Int32Type);
                TrapIf(builder.BuildICmp(LLVMIntPredicate.LLVMIntUGE, index, region.Capacity), "region.capacity");
                LLVMBasicBlockRef probe = builder.InsertBlock;
                LLVMValueRef next = builder.BuildAdd(index, one);
                LLVMValueRef available;
                if (mask.Handle != 0) {
                    LLVMValueRef bit = builder.BuildShl(Index(context.Int64Type, 1), builder.BuildZExt(index, context.Int64Type));
                    available = builder.BuildICmp(LLVMIntPredicate.LLVMIntEQ, builder.BuildAnd(mask, bit), Index(context.Int64Type, 0));
                } else if (region.Plan.Lifetime.ObserveRoots) {
                    LLVMValueRef candidate = builder.BuildZExt(index, context.Int64Type);
                    available = Index(context.Int1Type, 1);
                    foreach (LLVMValueRef owner in occupied) {
                        available = builder.BuildAnd(available, builder.BuildICmp(LLVMIntPredicate.LLVMIntNE, candidate, owner));
                    }
                } else {
                    LLVMValueRef owners = Load(region.CountType, Element(region.CountType, region.Counts, index));
                    available = builder.BuildICmp(LLVMIntPredicate.LLVMIntEQ, owners, Index(region.CountType, 0));
                }
                builder.BuildCondBr(available, found, search);
                index.AddIncoming([ zero, next ], [ start, probe ], 2);
                builder.PositionAtEnd(found);
            }
            return Element(region.Layout, region.Data, index);
        }
        
        // Enumerate live references independently of the provider's mapping
        // from an address to a generation, slot or ownership counter.
        private IEnumerable<LLVMValueRef> ReadRoots(ObjectPlan.Region plan) {
            foreach ((ILocalSymbol local, IFieldSymbol[] path) in plan.Lifetime.Embedded) {
                LLVMValueRef address = slots[local];
                foreach (IFieldSymbol field in path) {
                    LLVMTypeRef layout = Layout(field.ContainingType, SourceCompiler.Declaration(field.AssociatedSymbol ?? field));
                    address = MemberAddress(layout, address, _fieldIndices[field]);
                }
                yield return Load(Pointer, address);
            }
            foreach (ObjectPlan.RootStep path in plan.Lifetime.Paths) {
                yield return ReadRootPath(path);
            }
            if (_ownerFields.TryGetValue(plan, out List<LLVMValueRef>? fields)) {
                foreach (LLVMValueRef address in fields) {
                    yield return Load(Pointer, address);
                }
            }
            foreach (ISymbol binding in plan.Lifetime.Owners) {
                if (binding is not IFieldSymbol) {
                    yield return Load(Pointer, slots[binding]);
                }
            }
        }
        
        private LLVMValueRef ReadRootPath(ObjectPlan.RootStep path) {
            if (_rootValues.TryGetValue(path, out LLVMValueRef cached)) {
                return cached;
            }
            Stack<ObjectPlan.RootStep> pending = new();
            ObjectPlan.RootStep? step = path;
            while (step != null && !_rootValues.ContainsKey(step)) {
                pending.Push(step);
                step = step.Parent;
            }
            LLVMValueRef value = step == null ? Load(Pointer, slots[path.Root]) : _rootValues[step];
            while (pending.TryPop(out ObjectPlan.RootStep? next)) {
                RegionStorage storage = _observedSites[next.Holder];
                LLVMValueRef empty = LLVMValueRef.CreateConstNull(Pointer);
                // A mixed root or an intermediate edge may point outside this
                // domain. Never follow it through the wrong generation layout.
                LLVMValueRef skip = next.Exclusive ? builder.BuildICmp(LLVMIntPredicate.LLVMIntEQ, value, empty) : builder.BuildICmp(LLVMIntPredicate.LLVMIntUGE, OwnerIndex(storage, value), Index(context.Int64Type, storage.Plan.Capacity));
                LLVMBasicBlockRef start = builder.InsertBlock, read = Block("region.read"), done = Block("region.root");
                builder.BuildCondBr(skip, done, read);
                builder.PositionAtEnd(read);
                LLVMValueRef child = Load(Pointer, MemberAddress(storage.Layout, value, _fieldIndices[next.Field]));
                builder.BuildBr(done);
                builder.PositionAtEnd(done);
                value = builder.BuildPhi(Pointer);
                value.AddIncoming([ empty, child ], [ start, read ], 2);
                _rootValues.Add(next, value);
            }
            return value;
        }
        
        private void EndBindings(IOperation edge) {
            if (_plan.EndBindings.TryGetValue(edge, out List<ILocalSymbol>? locals)) {
                foreach (ILocalSymbol local in locals) {
                    if (_plan.NodeBindings.TryGetValue(local, out ObjectPlan.IndependentDomain? domain) && domain.Policy == ObjectPlan.Retirement.Unique) {
                        DropChain(domain, Load(Pointer, slots[local]));
                    }
                    StoreBinding(local, LLVMValueRef.CreateConstNull(Pointer), slots[local]);
                }
            }
        }
        
        // The source unit survives the move, including when both values alias.
        private bool TryTransfer(ISimpleAssignmentOperation assignment) {
            if (!_plan.LastUseCopies.Contains(assignment.Syntax) ||
                assignment is not { IsRef: false, Target: ILocalReferenceOperation to, Value: ILocalReferenceOperation from } ||
                SymbolEqualityComparer.Default.Equals(to.Local, from.Local) ||
                !_owningBindings.TryGetValue(from.Local, out List<RegionStorage>? sources) || !_owningBindings.TryGetValue(to.Local, out List<RegionStorage>? targets) ||
                !sources.Any(r => r.Plan.Lifetime.Counted) || !sources.All(targets.Contains)) {
                return false;
            }
            LLVMValueRef old = Load(Pointer, slots[to.Local]);
            LLVMValueRef value = Load(Pointer, slots[from.Local]);
            foreach (RegionStorage region in targets) {
                if (!region.Plan.Lifetime.Counted) {
                    continue;
                }
                if (sources.Contains(region)) {
                    Adjust(region, OwnerIndex(region, old), false);
                } else {
                    // A borrowed source can become an owner in a region that
                    // only the destination carries across a backedge.
                    UpdateOwner(region, old, value, default);
                }
            }
            Store(value, slots[to.Local]);
            Store(LLVMValueRef.CreateConstNull(Pointer), slots[from.Local]);
            return true;
        }
        
        private void RetainNode(ObjectPlan.IndependentDomain domain, LLVMValueRef value) {
            if (value.IsNull) {
                return;
            }
            LLVMBasicBlockRef retain = Block("node.retain"), release = Block("node.release");
            builder.BuildCondBr(Equal(value, LLVMValueRef.CreateConstNull(Pointer)), release, retain);
            builder.PositionAtEnd(retain);
            LLVMValueRef address = NodeCount(domain, value);
            LLVMTypeRef type = CounterType(domain.CounterBytes);
            LLVMValueRef count = Load(type, address);
            TrapIf(Equal(count, LLVMValueRef.CreateConstInt(type, ulong.MaxValue)), "node.overflow");
            Store(builder.BuildAdd(count, Index(type, 1)), address);
            builder.BuildBr(release);
            builder.PositionAtEnd(release);
        }
        
        private void StoreBinding(ISymbol? binding, LLVMValueRef value, LLVMValueRef target) {
            if (binding != null && _plan.NodeBindings.TryGetValue(binding, out ObjectPlan.IndependentDomain? domain) &&
                domain.Policy == ObjectPlan.Retirement.Counted) {
                if (binding is IFieldSymbol) {
                    // Counted edges are immutable after initialization. The
                    // implicit constructor left a null field even on reuse.
                    RetainNode(domain, value);
                } else {
                    LLVMValueRef previous = Load(Pointer, target);
                    LLVMBasicBlockRef change = Block("node.change"), done = Block("node.done");
                    builder.BuildCondBr(Equal(value, previous), done, change);
                    builder.PositionAtEnd(change);
                    RetainNode(domain, value);
                    DropChain(domain, previous);
                    builder.BuildBr(done);
                    builder.PositionAtEnd(done);
                }
            }
            if (binding != null && _owningBindings.TryGetValue(binding, out List<RegionStorage>? regions) && regions.Any(r => r.Counts.Handle != 0)) {
                LLVMValueRef old = Load(Pointer, target);
                LLVMBasicBlockRef change = Block("owners.change"), done = Block("owners.done");
                builder.BuildCondBr(builder.BuildICmp(LLVMIntPredicate.LLVMIntEQ, value, old), done, change);
                builder.PositionAtEnd(change);
                foreach (RegionStorage region in regions) {
                    if (region.Counts.Handle == 0) {
                        continue;
                    }
                    UpdateOwner(region, old, value, binding is IFieldSymbol ? target : default);
                }
                builder.BuildBr(done);
                builder.PositionAtEnd(done);
            }
            Store(value, target);
        }
        
        private void UpdateOwner(RegionStorage region, LLVMValueRef old, LLVMValueRef value, LLVMValueRef fieldAddress) {
            LLVMValueRef previous = OwnerIndex(region, old);
            LLVMValueRef next = OwnerIndex(region, value);
            // Different nodes in one generation share a single owner unit.
            LLVMValueRef skip = builder.BuildICmp(LLVMIntPredicate.LLVMIntEQ, previous, next);
            if (fieldAddress.Handle != 0) {
                LLVMValueRef inside = builder.BuildICmp(LLVMIntPredicate.LLVMIntULT, OwnerIndex(region, fieldAddress), Index(context.Int64Type, region.Plan.Capacity));
                skip = builder.BuildOr(skip, inside);
            }
            LLVMBasicBlockRef update = Block("owners.update"), finished = Block("owners.updated");
            builder.BuildCondBr(skip, finished, update);
            builder.PositionAtEnd(update);
            if (!value.IsNull) {
                Adjust(region, next, true);
            }
            Adjust(region, previous, false);
            builder.BuildBr(finished);
            builder.PositionAtEnd(finished);
        }
        
        private LLVMValueRef OwnerIndex(RegionStorage region, LLVMValueRef value) {
            // Unsigned distances outside the array yield indices at or above Capacity.
            LLVMValueRef distance = builder.BuildSub(builder.BuildPtrToInt(value, context.Int64Type), builder.BuildPtrToInt(region.Data, context.Int64Type));
            return builder.BuildUDiv(distance, region.Layout.SizeOf);
        }
        
        private void Adjust(RegionStorage region, LLVMValueRef index, bool retain) {
            LLVMBasicBlockRef update = Block(retain ? "owners.retain" : "owners.release"), done = Block("owners.next");
            builder.BuildCondBr(builder.BuildICmp(LLVMIntPredicate.LLVMIntULT, index, Index(context.Int64Type, region.Plan.Capacity)), update, done);
            builder.PositionAtEnd(update);
            LLVMValueRef address = Element(region.CountType, region.Counts, index);
            LLVMValueRef count = Load(region.CountType, address);
            // Capacity reserves one spare generation beyond the maximum owner count.
            LLVMValueRef invalid = retain ? builder.BuildICmp(LLVMIntPredicate.LLVMIntUGE, count, Index(region.CountType, region.Plan.Capacity - 1)) : builder.BuildICmp(LLVMIntPredicate.LLVMIntEQ, count, Index(region.CountType, 0));
            TrapIf(invalid, retain ? "owners.overflow" : "owners.underflow");
            Store(retain ? builder.BuildAdd(count, Index(region.CountType, 1)) : builder.BuildSub(count, Index(region.CountType, 1)), address);
            builder.BuildBr(done);
            builder.PositionAtEnd(done);
        }
        
        private bool NeedsResultStorage(IMethodSymbol method) {
            return plans.TryGetValue(method, out ObjectPlan? plan) &&
                   (SourceCompiler.IsObject(method.ReturnType) && !plan.ReturnsBorrow || plan.ResultMembers.Count != 0);
        }
        
        private LLVMTypeRef Layout(ITypeSymbol type, SyntaxNode node) {
            if (!_layouts.TryGetValue(type, out LLVMTypeRef layout)) {
                List<LLVMTypeRef> elements = [ ];
                if (dispatch.Slots(type) != null) {
                    elements.Add(Pointer);
                }
                foreach (IFieldSymbol field in SourceCompiler.Fields(type)) {
                    _fieldIndices[field] = elements.Count;
                    elements.Add(TypeOf(field.Type, node));
                }
                // Even an empty materialized object needs a distinct identity.
                layout = context.GetStructType(elements.Count == 0 ? [ context.Int8Type ] : elements.ToArray(), false);
                _layouts.Add(type, layout);
            }
            return layout;
        }
        
        private readonly Dictionary<ObjectPlan, LLVMTypeRef> _resultLayouts = [ ];
        
        private LLVMTypeRef SiteLayout(IOperation site) {
            if (site is ICompoundAssignmentOperation update) {
                LLVMTypeRef[] stages = SourceCompiler.CompoundTargets(update).Where(NeedsResultStorage)
                    .Select(m => ResultLayout(m, plans[m], site.Syntax)).ToArray();
                return context.GetStructType(stages, false);
            }
            if (SourceCompiler.MemberTarget(site) is { } member) {
                return ResultLayout(member, plans[member], site.Syntax);
            }
            if (site is IObjectCreationOperation { Constructor: { } constructor } && SourceCompiler.IsObject(site.Type) && NeedsResultStorage(constructor)) {
                return context.GetStructType([ Layout(site.Type!, site.Syntax), ResultLayout(constructor, plans[constructor], site.Syntax) ], false);
            }
            if (site is IInvocationOperation call) {
                return ResultLayout(call.TargetMethod, plans[call.TargetMethod], site.Syntax);
            }
            if (site is IObjectCreationOperation creation && SourceCompiler.IsStruct(site.Type)) {
                IMethodSymbol ctor = creation.Constructor!;
                return ResultLayout(ctor, plans[ctor], site.Syntax);
            }
            return Layout(site.Type!, site.Syntax);
        }
        
        private LLVMTypeRef ResultLayout(IMethodSymbol symbol, ObjectPlan plan, SyntaxNode syntax) {
            LLVMTypeRef root = plan.UsesRootSlot || plan.ResultMembers.Count == 0 ? Layout(symbol.ReturnType, syntax) : default;
            if (plan.UsesRootSlot && SourceCompiler.IsObject(symbol.ReturnType) && dispatch.HasDerived(symbol.ReturnType)) {
                root = LLVMTypeRef.CreateArray(context.Int64Type, (uint) dispatch.RootUnits(symbol));
            }
            if (plan.ResultMembers.Count == 0) {
                return root;
            }
            if (!_resultLayouts.TryGetValue(plan, out LLVMTypeRef layout)) {
                LLVMTypeRef[] members = plan.ResultMembers.Select(SiteLayout).ToArray();
                layout = context.GetStructType(plan.UsesRootSlot ? [ root, .. members ] : members, false);
                _resultLayouts.Add(plan, layout);
            }
            return layout;
        }
        
        private void PrepareObjects(ObjectPlan plan, IMethodSymbol symbol) {
            _snapshots = plan.Snapshots;
            foreach (ILocalSymbol local in _snapshots) {
                slots.Add(local, builder.BuildAlloca(context.Int1Type, local.Name + ".present"));
            }
            _scalarConstructors = plan.ScalarConstructors;
            _this = symbol.IsStatic ? default : function.GetParam((uint) symbol.Parameters.Length);
            _monitorContext = default;
            if (plan.MonitoredEntry) {
                _monitorContext = _this;
                _this = Load(Pointer, _monitorContext);
            }
            _objectStorage.Clear();
            _scalarFields.Clear();
            _resultStorage = NeedsResultStorage(symbol) ? function.GetParam((uint) (symbol.Parameters.Length + (symbol.IsStatic ? 0 : 1))) : default;
            PrepareRegions(plan);
            foreach (IOperation site in plan.CallerSites) {
                _objectStorage.Add(site, _resultStorage);
            }
            if (plan.ResultMembers.Count != 0) {
                LLVMTypeRef result = ResultLayout(symbol, plan, plan.ResultMembers[0].Syntax);
                for (int i = 0; i < plan.ResultMembers.Count; i++) {
                    if (plan.CallerSites.Contains(plan.ResultMembers[i])) {
                        _objectStorage[plan.ResultMembers[i]] = MemberAddress(result, _resultStorage, i + (plan.UsesRootSlot ? 1 : 0));
                    }
                }
            }
            foreach ((ILocalSymbol local, HashSet<IFieldSymbol> used) in plan.Scalars) {
                Dictionary<IFieldSymbol, LLVMValueRef> slotsByField = new(SymbolEqualityComparer.Default);
                foreach (IFieldSymbol field in used) {
                    slotsByField.Add(field, builder.BuildAlloca(TypeOf(field.Type, SourceCompiler.Declaration(field.AssociatedSymbol ?? field)), local.Name + "." + field.Name));
                }
                _scalarFields.Add(local, slotsByField);
            }
            foreach ((ILocalSymbol alias, ILocalSymbol root) in plan.ScalarAliases) {
                _scalarFields.Add(alias, _scalarFields[root]);
            }
            LLVMTypeRef[] elements = plan.FrameSites.Select(SiteLayout).ToArray();
            if (elements.Length == 1) {
                _objectStorage.Add(plan.FrameSites[0], builder.BuildAlloca(elements[0], "object.frame"));
            } else if (elements.Length > 1) {
                LLVMTypeRef region = context.GetStructType(elements, false);
                LLVMValueRef storage = builder.BuildAlloca(region, "object.region");
                for (int i = 0; i < elements.Length; i++) {
                    _objectStorage.Add(plan.FrameSites[i], MemberAddress(region, storage, i));
                }
            }
            foreach ((IOperation site, IOperation slot) in plan.ReusedSlots) {
                _objectStorage[site] = _objectStorage[slot];
            }
            foreach (ObjectPlan.Region region in plan.Regions.Values.Distinct()) {
                if (region.Lifetime.ScalarHolder == null && !region.Lifetime.ObserveRoots) {
                    continue;
                }
                List<LLVMValueRef> addresses = [ ];
                foreach ((IOperation holder, IFieldSymbol field) in region.Lifetime.Members) {
                    LLVMValueRef address = region.Lifetime.ScalarHolder is { } local ?
                        _scalarFields[local][field] :
                        MemberAddress(SiteLayout(holder), _objectStorage[holder], _fieldIndices[field]);
                    // Selection may precede a conditional declaration of the holder.
                    Store(LLVMValueRef.CreateConstNull(Pointer), address);
                    addresses.Add(address);
                }
                _ownerFields.Add(region, addresses);
            }
        }
        
        private LLVMValueRef MemberAddress(LLVMTypeRef layout, LLVMValueRef storage, int index) {
            return builder.BuildGEP2(layout, storage, [ LLVMValueRef.CreateConstInt(context.Int32Type, 0), LLVMValueRef.CreateConstInt(context.Int32Type, (uint) index) ]);
        }
        
        private LLVMValueRef StaticObject(IFieldReferenceOperation field) {
            if (!SourceCompiler.IsObject(field.Type) || !field.Field.IsReadOnly || field.Field.DeclaringSyntaxReferences.Length == 0) {
                throw CompilationError.At(field.Syntax, "Unsupported static field.");
            }
            return Resolve(field.Field);
            
            LLVMValueRef Resolve(IFieldSymbol symbol) {
                if (!_staticObjects.TryGetValue(symbol, out LLVMValueRef storage)) {
                    SourceCompiler.StaticNode root = SourceCompiler.StaticValues(symbol, _compilation) ?? throw CompilationError.At(field.Syntax, "Expected an immutable static graph.");
                    storage = Emit(root, symbol, [ ]);
                    _staticObjects.Add(symbol, storage);
                }
                return storage;
            }
            
            LLVMValueRef Emit(SourceCompiler.StaticNode node, IFieldSymbol symbol, Dictionary<SourceCompiler.StaticNode, LLVMValueRef> nodes) {
                if (node.Alias != null) {
                    return Resolve(node.Alias);
                }
                if (nodes.TryGetValue(node, out LLVMValueRef existing)) {
                    return existing;
                }
                LLVMTypeRef layout = Layout(node.Type, field.Syntax);
                LLVMValueRef global = module.AddGlobal(layout, "ccsc.static." + symbol.Name);
                nodes.Add(node, global);
                global.Linkage = LLVMLinkage.LLVMPrivateLinkage;
                global.IsGlobalConstant = true;
                Dictionary<IFieldSymbol, LLVMValueRef> constants = new(SymbolEqualityComparer.Default);
                foreach ((IFieldSymbol member, object? value) in node.Fields) {
                    constants.Add(member, value switch {
                        SourceCompiler.StaticNode child => Emit(child, symbol, nodes),
                        null => LLVMValueRef.CreateConstNull(Pointer),
                        _ => Literal(TypeOf(member.Type, field.Syntax), member.Type.SpecialType, value)
                    });
                }
                global.Initializer = InitialValue(node.Type, layout, constants);
                return global;
            }
        }
        
        private void SelectFields(ILocalSymbol local, IConditionalOperation choice, HashSet<IFieldSymbol> fields) {
            LLVMValueRef condition = Expression(choice.Condition);
            Dictionary<IFieldSymbol, LLVMValueRef> selected = new(SymbolEqualityComparer.Default);
            foreach (IFieldSymbol field in fields) {
                LLVMValueRef left = FieldSlot((ILocalReferenceOperation) choice.WhenTrue, field);
                LLVMValueRef right = FieldSlot((ILocalReferenceOperation) choice.WhenFalse!, field);
                selected.Add(field, builder.BuildSelect(condition, left, right));
            }
            _scalarFields.Add(local, selected);
            
            LLVMValueRef FieldSlot(ILocalReferenceOperation operand, IFieldSymbol field) {
                if (_scalarFields.TryGetValue(operand.Local, out Dictionary<IFieldSymbol, LLVMValueRef>? slotsByField)) {
                    return slotsByField[field];
                }
                LLVMTypeRef layout = Layout(operand.Type!, operand.Syntax);
                return MemberAddress(layout, Expression(operand), _fieldIndices[field]);
            }
        }
        
        private LLVMValueRef FieldAddress(IFieldReferenceOperation field) {
            if (field.Instance == null || !(SourceCompiler.IsObject(field.Instance.Type) || SourceCompiler.IsStruct(field.Instance.Type))) {
                throw CompilationError.At(field.Syntax, "Expected an instance field of a source class or structure.");
            }
            if (SourceCompiler.IsStruct(field.Instance.Type)) {
                LLVMValueRef address = StructAddress(field.Instance);
                LLVMTypeRef layout = Layout(field.Instance.Type!, field.Syntax);
                return MemberAddress(layout, address, _fieldIndices[field.Field]);
            }
            if (field.Instance is IInstanceReferenceOperation or IParameterReferenceOperation && _scalarReceiver != null) {
                return _scalarReceiver[field.Field];
            }
            if (field.Instance is ILocalReferenceOperation local && _scalarFields.TryGetValue(local.Local, out Dictionary<IFieldSymbol, LLVMValueRef>? fields)) {
                return fields[field.Field];
            }
            LLVMValueRef instance = Expression(field.Instance);
            LLVMTypeRef classLayout = Layout(field.Instance.Type!, field.Syntax);
            return MemberAddress(classLayout, instance, _fieldIndices[field.Field]);
        }
        
        private bool ReadOnlyReceiver(IOperation op) {
            return op switch {
                ILocalReferenceOperation local => local.Local.RefKind == RefKind.RefReadOnly,
                IParameterReferenceOperation parameter => parameter.Parameter.RefKind is RefKind.In or RefKind.RefReadOnlyParameter,
                IInstanceReferenceOperation => _method.IsReadOnly,
                IFieldReferenceOperation field => field.Field.IsReadOnly && !(_method.MethodKind == MethodKind.Constructor &&
                                                                              field.Instance is IInstanceReferenceOperation && SymbolEqualityComparer.Default.Equals(field.Field.ContainingType, _method.ContainingType)) ||
                                                  SourceCompiler.IsStruct(field.Instance?.Type) && ReadOnlyReceiver(field.Instance!),
                IInvocationOperation call => call.TargetMethod.ReturnsByRefReadonly,
                IPropertyReferenceOperation property => property.Property.ReturnsByRefReadonly,
                IConditionalOperation { IsRef: true } choice => ReadOnlyReceiver(choice.WhenTrue) || ReadOnlyReceiver(choice.WhenFalse!),
                IParenthesizedOperation parentheses => ReadOnlyReceiver(parentheses.Operand),
                _ => false
            };
        }
        
        private LLVMValueRef StructAddress(IOperation instance, bool defensiveCopy = false) {
            if (!defensiveCopy && HasAddress(instance)) {
                return Address(instance);
            }
            LLVMTypeRef layout = TypeOf(instance.Type!, instance.Syntax);
            LLVMValueRef storage = Temporary(layout);
            Store(Expression(instance), storage);
            return storage;
        }
        
        private LLVMValueRef StructCreation(IObjectCreationOperation creation) {
            LLVMTypeRef layout = Layout(creation.Type!, creation.Syntax);
            LLVMValueRef storage = Temporary(layout);
            InitializeObject(creation, storage, null);
            return Load(layout, storage);
        }
        
        private LLVMValueRef Receiver(IOperation? instance, IMethodSymbol? method) {
            if (instance == null) {
                return default;
            }
            return SourceCompiler.IsStruct(instance.Type) ? StructAddress(instance, method is { IsReadOnly: false } && ReadOnlyReceiver(instance)) : Expression(instance);
        }
        
        // A compound update retains the bound receiver and converted indices
        // across the getter, RHS and setter. A ref getter is evaluated once.
        private readonly record struct Target(IOperation Operation, LLVMValueRef Address, LLVMValueRef Receiver = default, LLVMValueRef[]? Indices = null);
        
        private Target PrepareTarget(IOperation operation, LLVMValueRef initialized = default) {
            if (operation is not IPropertyReferenceOperation property) {
                return new(operation, AssignmentAddress(operation));
            }
            IMethodSymbol? getter = SourceCompiler.MemberTarget(property);
            LLVMValueRef receiver = initialized.Handle != 0 ? initialized : Receiver(property.Instance, getter ?? property.Property.SetMethod);
            LLVMValueRef[] indices = new LLVMValueRef[property.Property.Parameters.Length];
            EvaluateArguments(property.Arguments, indices);
            if (property.Property.RefKind != RefKind.None) {
                return new(operation, MemberCall(property, getter!, indices, receiver));
            }
            return new(operation, default, receiver, indices);
        }
        
        private LLVMValueRef MemberCall(IOperation site, IMethodSymbol method, LLVMValueRef[] arguments, LLVMValueRef receiver = default) {
            LLVMValueRef destination = NeedsResultStorage(method) ? Destination(site) : default;
            return InvokeValues(method, arguments, receiver, destination, site.Syntax, site);
        }
        
        private LLVMValueRef Accessor(Target target, bool write, LLVMValueRef value = default) {
            IPropertyReferenceOperation access = (IPropertyReferenceOperation) target.Operation;
            IPropertySymbol property = access.Property;
            IMethodSymbol? method = write ? property.SetMethod : property.GetMethod;
            if (method != null && (method.IsAbstract || functions.ContainsKey(method))) {
                return MemberCall(access, method, write ? [ .. target.Indices!, value ] : target.Indices!, target.Receiver);
            }
            IFieldSymbol field = SourceCompiler.Backing(property) ?? throw CompilationError.At(access.Syntax, $"Unsupported property '{property}'.");
            LLVMTypeRef layout = Layout(property.ContainingType, access.Syntax);
            LLVMValueRef slot = MemberAddress(layout, target.Receiver, _fieldIndices[field]);
            if (write) {
                StoreBinding(field, value, slot);
                return value;
            }
            return Load(TypeOf(field.Type, access.Syntax), slot);
        }
        
        private LLVMValueRef Read(Target target) {
            return target.Address.Handle == 0 ?
                Accessor(target, false) :
                Load(TypeOf(target.Operation.Type!, target.Operation.Syntax), target.Address);
        }
        
        private void Write(Target target, LLVMValueRef value) {
            if (target.Address.Handle == 0) {
                Accessor(target, true, value);
            } else {
                Store(value, target.Address);
            }
        }
        
        private LLVMValueRef AssignmentAddress(IOperation target) {
            return target is IFieldReferenceOperation field ? FieldAddress(field) : Address(target);
        }
        
        private static IOperation? ObjectIdentityOperand(IOperation operand) {
            if (operand is IConversionOperation { IsImplicit: true, Conversion.IsReference: true, Type.SpecialType: SpecialType.System_Object } conversion) {
                operand = conversion.Operand;
            }
            return SourceCompiler.IsObject(operand.Type) || operand.ConstantValue is { HasValue: true, Value: null } ? operand : null;
        }
        
        // When a split constructor only copies arguments, no receiver field
        // can be observed until the last write. Evaluate even unused arguments.
        private bool InitializeFromArguments(IObjectCreationOperation creation, IBlockOperation body, Dictionary<IFieldSymbol, LLVMValueRef> fields) {
            Dictionary<IFieldSymbol, int> sources = new(SymbolEqualityComparer.Default);
            foreach (IOperation operation in body.Operations) {
                if (operation is not IExpressionStatementOperation {
                    Operation: ISimpleAssignmentOperation {
                        Target: IFieldReferenceOperation { Instance: IInstanceReferenceOperation } target, Value: IParameterReferenceOperation { Parameter.RefKind: RefKind.None } source
                    }
                }) {
                    return false;
                }
                sources[target.Field] = source.Parameter.Ordinal;
            }
            LLVMValueRef[] arguments = new LLVMValueRef[creation.Arguments.Length];
            EvaluateArguments(creation.Arguments, arguments);
            foreach ((IFieldSymbol field, LLVMValueRef destination) in fields) {
                Store(sources.TryGetValue(field, out int index) ? arguments[index] : FieldDefault(field), destination);
            }
            return true;
        }
        
        private void InitializeObject(IObjectCreationOperation creation, LLVMValueRef storage, Dictionary<IFieldSymbol, LLVMValueRef>? scalars) {
            LLVMTypeRef layout = default;
            if (storage.Handle != 0) {
                layout = Layout(creation.Type!, creation.Syntax);
                Store(SourceCompiler.IsStruct(creation.Type) ? LLVMValueRef.CreateConstNull(layout) : InitialValue(creation.Type!, layout), storage);
            } else {
                _scalarConstructors.TryGetValue(creation, out IBlockOperation? body);
                Dictionary<IFieldSymbol, LLVMValueRef> fields = scalars ?? new(SymbolEqualityComparer.Default);
                if (body == null || !InitializeFromArguments(creation, body, fields)) {
                    foreach ((IFieldSymbol field, LLVMValueRef member) in fields) {
                        Store(FieldDefault(field), member);
                    }
                    if (body != null) {
                        EmitScalarMember(creation.Constructor!, creation.Arguments, body, fields);
                    }
                }
            }
            if (storage.Handle != 0 && creation.Constructor != null && functions.ContainsKey(creation.Constructor)) {
                LLVMValueRef destination = default;
                if (NeedsResultStorage(creation.Constructor)) {
                    destination = SourceCompiler.IsObject(creation.Type) ? MemberAddress(SiteLayout(creation), storage, 1) : Destination(creation);
                }
                Invoke(creation.Constructor, creation.Arguments, storage, destination, creation.Syntax);
            }
            if (creation.Initializer == null) {
                return;
            }
            foreach (ISimpleAssignmentOperation assignment in creation.Initializer.Initializers.Cast<ISimpleAssignmentOperation>()) {
                if (assignment.Target is IPropertyReferenceOperation property) {
                    Target target = PrepareTarget(property, storage);
                    Write(target, Expression(assignment.Value));
                    continue;
                }
                IFieldSymbol field = ((IFieldReferenceOperation) assignment.Target).Field;
                LLVMValueRef value = Expression(assignment.Value);
                if (storage.Handle != 0) {
                    LLVMValueRef address = MemberAddress(layout, storage, _fieldIndices[field]);
                    if (_plan.NodeSites.TryGetValue(creation, out ObjectPlan.IndependentDomain? domain) && domain.MovesHead) {
                        Store(value, address);
                    } else {
                        StoreBinding(field, value, address);
                    }
                } else if (scalars != null && scalars.TryGetValue(field, out LLVMValueRef slot)) {
                    StoreBinding(field, value, slot);
                }
            }
        }
        
        private void StoreSnapshot(ILocalSymbol local, IOperation value) {
            LLVMValueRef present = Index(context.Int1Type, 0);
            if (value is ILocalReferenceOperation source) {
                if (SymbolEqualityComparer.Default.Equals(local, source.Local)) {
                    return;
                }
                present = _snapshots.Contains(source.Local) ? Load(context.Int1Type, slots[source.Local]) : Index(context.Int1Type, 1);
                foreach ((IFieldSymbol field, LLVMValueRef destination) in _scalarFields[local]) {
                    Store(Load(TypeOf(field.Type, value.Syntax), _scalarFields[source.Local][field]), destination);
                }
            }
            Store(present, slots[local]);
        }
        
        private LLVMValueRef EmitScalarMember(IMethodSymbol method, System.Collections.Immutable.ImmutableArray<IArgumentOperation> arguments, IBlockOperation body, Dictionary<IFieldSymbol, LLVMValueRef> fields) {
            // Finish argument evaluation before binding formals. Nested calls may
            // use the same method and mutate these same fields.
            LLVMValueRef[] values = new LLVMValueRef[arguments.Length];
            EvaluateArguments(arguments, values, method.IsStatic);
            foreach (IParameterSymbol parameter in method.Parameters) {
                if (SourceCompiler.IsObject(parameter.Type)) {
                    continue;
                }
                LLVMValueRef value = values[parameter.Ordinal];
                LLVMValueRef address = Temporary(value.TypeOf);
                Store(value, address);
                slots.Add(parameter, address);
            }
            foreach (IFieldReferenceOperation field in body.Descendants().OfType<IFieldReferenceOperation>()) {
                if (!fields.ContainsKey(field.Field)) {
                    LLVMValueRef initial = FieldDefault(field.Field);
                    fields.Add(field.Field, Temporary(initial.TypeOf));
                    Store(initial, fields[field.Field]);
                }
            }
            LLVMValueRef result = default;
            _scalarReceiver = fields;
            foreach (IOperation operation in body.Operations) {
                if (operation is IReturnOperation { ReturnedValue: { } expression }) {
                    result = Expression(expression);
                } else {
                    Statement(operation);
                }
            }
            _scalarReceiver = null;
            foreach (IParameterSymbol parameter in method.Parameters) {
                slots.Remove(parameter);
            }
            return result;
        }
        
        private LLVMTypeRef StorageType(ITypeSymbol type, RefKind kind, SyntaxNode syntax) {
            LLVMTypeRef value = TypeOf(type, syntax);
            return kind == RefKind.None ? value : Pointer;
        }
        
        // A pointer or reference can denote unaligned storage. These accesses promise only byte alignment.
        private LLVMValueRef Load(LLVMTypeRef type, LLVMValueRef address) {
            LLVMValueRef load = builder.BuildLoad2(type, address);
            load.Alignment = 1;
            return load;
        }
        
        private void Store(LLVMValueRef value, LLVMValueRef address) {
            LLVMValueRef store = builder.BuildStore(value, address);
            store.Alignment = 1;
        }
        
        // Roslyn exposes pointer indexing and indirection as None operations with bound children.
        private static bool IsIndirect(IOperation op) {
            if (op.Kind != OperationKind.None) {
                return false;
            }
            if (op.Syntax.IsKind(SyntaxKind.PointerIndirectionExpression) || op.Syntax is ElementAccessExpressionSyntax && op.ChildOperations.First().Type is IPointerTypeSymbol) {
                return true;
            }
            return op.Type != null && op.ChildOperations.Take(2).Count() == 1 && op.ChildOperations.First().Type is IPointerTypeSymbol pointed &&
                   SymbolEqualityComparer.Default.Equals(pointed.PointedAtType, op.Type);
        }
        
        private static bool HasAddress(IOperation op) {
            return op switch {
                IInstanceReferenceOperation { ReferenceKind: InstanceReferenceKind.ContainingTypeInstance } => true,
                IFieldReferenceOperation field => SourceCompiler.IsStruct(field.Instance?.Type) || SourceCompiler.IsStruct(field.Type),
                ILocalReferenceOperation or IParameterReferenceOperation or IDeclarationExpressionOperation or IDiscardOperation => true,
                IInvocationOperation invocation => invocation.TargetMethod.RefKind != RefKind.None,
                IPropertyReferenceOperation property => property.Property.RefKind != RefKind.None,
                ISimpleAssignmentOperation { IsRef: true } or IConditionalOperation { IsRef: true } => true,
                IParenthesizedOperation parens => HasAddress(parens.Operand),
                _ => IsIndirect(op)
            };
        }
        
        // Address yields the referent. The slot of a ref local/parameter instead holds its current binding.
        private LLVMValueRef Address(IOperation op) {
            switch (op) {
                case IInstanceReferenceOperation { ReferenceKind: InstanceReferenceKind.ContainingTypeInstance } when SourceCompiler.IsStruct(op.Type):
                    return _this;
                case ILocalReferenceOperation local:
                    return local.Local.RefKind == RefKind.None ? slots[local.Local] : Load(Pointer, slots[local.Local]);
                case IParameterReferenceOperation parameter:
                    return parameter.Parameter.RefKind == RefKind.None ? slots[parameter.Parameter] : Load(Pointer, slots[parameter.Parameter]);
                case IDeclarationExpressionOperation declaration:
                    return Address(declaration.Expression);
                case IDiscardOperation discard:
                    return Temporary(TypeOf(discard.Type!, discard.Syntax));
                case IFieldReferenceOperation field when !field.Field.IsStatic &&
                                                         (SourceCompiler.IsStruct(field.Instance?.Type) || SourceCompiler.IsStruct(field.Field.Type) ||
                                                          _method.MethodKind == MethodKind.PropertyGet && field.Instance is IInstanceReferenceOperation && SourceCompiler.IsObjectScalar(field.Type!)):
                    return FieldAddress(field);
                case IParenthesizedOperation parens:
                    return Address(parens.Operand);
                case IPropertyReferenceOperation property when property.Property.RefKind != RefKind.None:
                    return PrepareTarget(property).Address;
                case IInvocationOperation invocation when invocation.TargetMethod.RefKind != RefKind.None:
                    return Call(invocation);
                case IConditionalOperation { IsRef: true } conditional:
                    return ConditionalValue(conditional);
                case ISimpleAssignmentOperation { IsRef: true } rebind:
                    ISymbol binding = rebind.Target switch {
                        ILocalReferenceOperation l => l.Local,
                        IParameterReferenceOperation p => p.Parameter,
                        _ => throw CompilationError.At(op.Syntax, "Unsupported reference assignment target.")
                    };
                    LLVMValueRef address = Address(rebind.Value);
                    Store(address, slots[binding]);
                    return address;
                case { Kind: OperationKind.None } when IsIndirect(op):
                    IOperation operand = op.ChildOperations.First();
                    LLVMValueRef pointer = Expression(operand);
                    if (op.Syntax.IsKind(SyntaxKind.PointerIndirectionExpression) || op.Syntax is not ElementAccessExpressionSyntax) {
                        return pointer;
                    }
                    IOperation index = op.ChildOperations.Last();
                    return Offset((IPointerTypeSymbol) operand.Type!, pointer, WideIndex(Expression(index), index.Type!), false, op.Syntax);
                default:
                    throw CompilationError.At(op.Syntax, $"Unsupported addressable expression '{op.Syntax}'.");
            }
        }
        
        private LLVMValueRef Temporary(LLVMTypeRef type) {
            using LLVMBuilderRef entry = context.CreateBuilder();
            LLVMBasicBlockRef block = function.EntryBasicBlock;
            if (block.FirstInstruction.Handle == 0) {
                entry.PositionAtEnd(block);
            } else {
                entry.PositionBefore(block.FirstInstruction);
            }
            return entry.BuildAlloca(type, "argument.tmp");
        }
        
        private readonly Dictionary<ObjectPlan.Callback, (LLVMValueRef Target, LLVMValueRef State)> _callbacks = [ ];
        private readonly Dictionary<ObjectPlan.Worker, LLVMValueRef> _handles = [ ];
        
        // Native thread binding adapts a direct void function. Keep that
        // contract and load the immutable slot through the captured receiver.
        private readonly Dictionary<IMethodSymbol, LLVMValueRef> _workerEntries = new(SymbolEqualityComparer.Default);
        
        private LLVMValueRef CallbackTarget(ObjectPlan.Callback entry) {
            if (entry.Alternatives == null) {
                return functions[entry.Method];
            }
            IMethodSymbol slot = entry.Slot ?? entry.Method;
            if (!_workerEntries.TryGetValue(slot, out LLVMValueRef thunk)) {
                LLVMBasicBlockRef previous = builder.InsertBlock;
                LLVMTypeRef signature = functions[entry.Method].GlobalValueType;
                thunk = module.AddFunction("ccsc.worker.virtual", signature);
                thunk.Linkage = LLVMLinkage.LLVMInternalLinkage;
                builder.PositionAtEnd(context.AppendBasicBlock(thunk, "entry"));
                LLVMValueRef state = thunk.GetParam(0);
                LLVMValueRef receiver = plans[entry.Method].MonitoredEntry ? Load(Pointer, state) : state;
                builder.BuildCall2(signature, DispatchTarget(receiver, slot), [ state ]);
                builder.BuildRetVoid();
                builder.PositionAtEnd(previous);
                _workerEntries.Add(slot, thunk);
            }
            return thunk;
        }
        
        private LLVMValueRef RunWorker(ObjectPlan.Worker worker, IInvocationOperation call) {
            bool starting = worker.Starts.Contains(call);
            string name = starting ? "ccsc.thread.start" : "ccsc.thread.join";
            LLVMValueRef provider = module.GetNamedFunction(name);
            if (provider.Handle == 0) {
                provider = module.AddFunction(name, starting ?
                    LLVMTypeRef.CreateFunction(Pointer, [ Pointer, Pointer ]) :
                    LLVMTypeRef.CreateFunction(context.VoidType, [ Pointer ]));
            }
            if (!starting) {
                LLVMValueRef joined = _handles[worker];
                return builder.BuildCall2(provider.GlobalValueType, provider, [ worker.Starts.Count == 1 ? joined : Load(Pointer, joined) ]);
            }
            (LLVMValueRef target, LLVMValueRef state) = _callbacks.TryGetValue(worker.Entry, out (LLVMValueRef Target, LLVMValueRef State) captured) ? captured : (functions[worker.Entry.Method], EntryReceiver(worker.Entry));
            LLVMValueRef handle = builder.BuildCall2(provider.GlobalValueType, provider, [ target, state ]);
            if (worker.Starts.Count == 1) {
                _handles.Add(worker, handle);
            } else {
                // Mutually exclusive start sites merge through one promotable
                // slot. The planner proves it is assigned on every join path.
                if (!_handles.TryGetValue(worker, out LLVMValueRef slot)) {
                    slot = Temporary(Pointer);
                    _handles.Add(worker, slot);
                }
                Store(handle, slot);
            }
            return handle;
        }
        
        private LLVMValueRef _monitorContext;
        private LLVMTypeRef MonitorLayout => context.GetStructType([ Pointer, Pointer ], false);
        
        private LLVMValueRef EntryReceiver(ObjectPlan.Callback entry) {
            if (plans[entry.Method].MonitoredEntry) {
                return slots[_plan.ReceiverRoot(((ILocalReferenceOperation) entry.Instance!).Local)];
            }
            return entry.Instance == null ? LLVMValueRef.CreateConstNull(Pointer) : Expression(entry.Instance);
        }
        
        private LLVMValueRef MonitorCall(IOperation receiver, string operation) {
            LLVMValueRef record = receiver is ILocalReferenceOperation local ? slots[_plan.ReceiverRoot(local.Local)] : _monitorContext;
            LLVMValueRef gate = MemberAddress(MonitorLayout, record, 1);
            string name = "ccsc.monitor." + operation;
            LLVMValueRef provider = module.GetNamedFunction(name);
            if (provider.Handle == 0) {
                provider = module.AddFunction(name, LLVMTypeRef.CreateFunction(operation is "TryEnter" or "Wait" ? context.Int1Type : context.VoidType, [ Pointer ]));
            }
            return builder.BuildCall2(provider.GlobalValueType, provider, [ gate ]);
        }
        
        private LLVMValueRef Call(IInvocationOperation invocation) {
            if (_plan.Monitors.TryGetValue(invocation, out IOperation? gate)) {
                if (_plan.ElideNotifications && invocation.TargetMethod.Name is "Pulse" or "PulseAll") {
                    return default;
                }
                return MonitorCall(gate, invocation.TargetMethod.Name);
            }
            if (_plan.DirectCalls.TryGetValue(invocation, out ObjectPlan.Callback? direct)) {
                if (_callbacks.TryGetValue(direct, out (LLVMValueRef Target, LLVMValueRef State) callback)) {
                    LLVMValueRef result = builder.BuildCall2(functions[direct.Method].GlobalValueType, callback.Target, [ callback.State ]);
                    ApplyAbi(result, direct.Method, true);
                    return result;
                }
                return InvokeValues(direct.Method, [ ], EntryReceiver(direct), default, invocation.Syntax);
            }
            if (_plan.ThreadCalls.TryGetValue(invocation, out ObjectPlan.Worker? worker)) {
                return RunWorker(worker, invocation);
            }
            IMethodSymbol callee = invocation.TargetMethod;
            if (callee is { IsStatic: true, Name: "Min" or "Max", Parameters.Length: 2 } &&
                SourceCompiler.IsObjectScalar(callee.ContainingType) && SymbolEqualityComparer.Default.Equals(callee.ContainingType, callee.ReturnType) &&
                callee.Parameters.All(p => SymbolEqualityComparer.Default.Equals(p.Type, callee.ReturnType))) {
                LLVMValueRef[] operands = new LLVMValueRef[2];
                EvaluateArguments(invocation.Arguments, operands);
                LLVMValueRef left = operands[0], right = operands[1];
                bool min = callee.Name == "Min";
                SpecialType kind = callee.ReturnType.SpecialType;
                if (!Floating(kind)) {
                    LLVMIntPredicate predicate = Signed(kind) ? min ? LLVMIntPredicate.LLVMIntSLT : LLVMIntPredicate.LLVMIntSGT
                        : min ? LLVMIntPredicate.LLVMIntULT : LLVMIntPredicate.LLVMIntUGT;
                    return builder.BuildSelect(builder.BuildICmp(predicate, left, right), left, right);
                }
                // Propagate the first NaN and break equal-zero ties by sign.
                LLVMTypeRef bits = kind == SpecialType.System_Single ? context.Int32Type : context.Int64Type;
                LLVMValueRef negative = builder.BuildICmp(LLVMIntPredicate.LLVMIntSLT, builder.BuildBitCast(left, bits), LLVMValueRef.CreateConstNull(bits));
                LLVMValueRef equal = builder.BuildFCmp(LLVMRealPredicate.LLVMRealOEQ, left, right);
                LLVMValueRef ordered = builder.BuildFCmp(min ? LLVMRealPredicate.LLVMRealOLT : LLVMRealPredicate.LLVMRealOGT, left, right);
                LLVMValueRef first = builder.BuildOr(ordered, builder.BuildFCmp(LLVMRealPredicate.LLVMRealUNO, left, left));
                return builder.BuildSelect(builder.BuildSelect(equal, min ? negative : builder.BuildNot(negative), first), left, right);
            }
            if (callee is { IsStatic: true, Name: "Sqrt", Parameters: [ { Type: { } input } ] } &&
                input.SpecialType is SpecialType.System_Single or SpecialType.System_Double &&
                SymbolEqualityComparer.Default.Equals(input, callee.ReturnType) &&
                (SymbolEqualityComparer.Default.Equals(input, callee.ContainingType) ||
                 callee.ContainingType.DeclaringSyntaxReferences.Length == 0 &&
                 SymbolEqualityComparer.Default.Equals(callee.ContainingType, _compilation.GetTypeByMetadataName(input.SpecialType == SpecialType.System_Single ? "System.MathF" : "System.Math")))) {
                LLVMValueRef argument = Expression(invocation.Arguments[0].Value);
                string name = input.SpecialType == SpecialType.System_Single ? "llvm.sqrt.f32" : "llvm.sqrt.f64";
                LLVMValueRef intrinsic = module.GetNamedFunction(name);
                if (intrinsic.Handle == 0) {
                    intrinsic = module.AddFunction(name, LLVMTypeRef.CreateFunction(argument.TypeOf, [ argument.TypeOf ]));
                }
                return builder.BuildCall2(intrinsic.GlobalValueType, intrinsic, [ argument ]);
            }
            if (SourceCompiler.IsThreadingType(callee.ContainingType, "Interlocked", _compilation) ||
                SourceCompiler.IsThreadingType(callee.ContainingType, "Volatile", _compilation) ||
                callee.Name == "MemoryBarrier" && SourceCompiler.IsThreadingType(callee.ContainingType, "Thread", _compilation)) {
                return Atomic(invocation);
            }
            if (_plan.ScalarCalls.TryGetValue(invocation, out IBlockOperation? body)) {
                IOperation? operand = callee.IsStatic ? invocation.Arguments.Single(a => SourceCompiler.IsObject(a.Parameter!.Type)).Value : invocation.Instance;
                if (operand is ILocalReferenceOperation local && _scalarFields.TryGetValue(local.Local, out Dictionary<IFieldSymbol, LLVMValueRef>? fields)) {
                    return EmitScalarMember(callee, invocation.Arguments, body, fields);
                }
            }
            if (callee.MethodKind == MethodKind.Constructor && callee.IsImplicitlyDeclared && !functions.ContainsKey(callee)) {
                return default;
            }
            LLVMValueRef receiver = _plan.MonitorCalls.Contains(invocation) ? slots[_plan.ReceiverRoot(((ILocalReferenceOperation) invocation.Instance!).Local)] : Receiver(invocation.Instance, callee);
            if (_priorOwners.TryGetValue(invocation, out LLVMValueRef previous)) {
                LLVMValueRef destination = _objectStorage[invocation];
                Store(LLVMValueRef.CreateConstNull(Pointer), destination);
                LLVMValueRef result = Invoke(callee, invocation.Arguments, receiver, destination, invocation.Syntax, invocation);
                ReleaseBlocks(previous, _plan.Received[invocation]);
                Store(Load(Pointer, destination), previous);
                return result;
            }
            return Invoke(callee, invocation.Arguments, receiver, NeedsResultStorage(callee) ? Destination(invocation) : default, invocation.Syntax, invocation);
        }
        
        private LLVMValueRef Invoke(IMethodSymbol callee, System.Collections.Immutable.ImmutableArray<IArgumentOperation> arguments, LLVMValueRef receiver, LLVMValueRef destination, SyntaxNode syntax, IOperation? site = null) {
            LLVMValueRef[] values = new LLVMValueRef[callee.Parameters.Length];
            EvaluateArguments(arguments, values);
            if (site is IInvocationOperation call && dispatch.Forwarders.TryGetValue(call, out IInvocationOperation? inner)) {
                LLVMValueRef[] forwarded = new LLVMValueRef[inner.Arguments.Length];
                foreach (IArgumentOperation argument in inner.Arguments) {
                    forwarded[argument.Parameter!.Ordinal] = values[((IParameterReferenceOperation) argument.Value).Parameter.Ordinal];
                }
                return InvokeValues(inner.TargetMethod, forwarded, values[((IParameterReferenceOperation) inner.Instance!).Parameter.Ordinal], default, syntax, site);
            }
            return InvokeValues(callee, values, receiver, destination, syntax, site);
        }
        
        private LLVMValueRef InvokeValues(IMethodSymbol callee, LLVMValueRef[] values, LLVMValueRef receiver, LLVMValueRef destination, SyntaxNode syntax, IOperation? site = null) {
            IMethodSymbol[]? targets = site != null && SourceCompiler.IsSlot(callee) ? dispatch.Targets(site, callee) : null;
            IMethodSymbol selected = targets?[0] ?? callee;
            if (!functions.TryGetValue(selected, out LLVMValueRef target)) {
                throw CompilationError.At(syntax, $"Call to '{callee}' requires a supported definition or native import.");
            }
            bool fresh = NeedsResultStorage(callee);
            bool optional = plans[callee].OptionalDestination;
            LLVMValueRef[] args = new LLVMValueRef[values.Length + (callee.IsStatic ? 0 : 1) + (fresh || optional ? 1 : 0)];
            values.CopyTo(args, 0);
            if (optional) {
                args[^1] = LLVMValueRef.CreateConstNull(Pointer);
            } else if (fresh) {
                if (destination.Handle == 0) {
                    throw CompilationError.At(syntax, "Missing storage for a nested constructor result.", "CCSC1002");
                }
                args[^1] = destination;
            }
            if (!callee.IsStatic) {
                args[values.Length] = receiver;
            }
            LLVMTypeRef signature = target.GlobalValueType;
            if (targets is { Length: > 1 }) {
                LLVMValueRef condition = default;
                if (site != null && dispatch.Choices.TryGetValue(site, out IConditionalOperation? choice)) {
                    condition = _conditions[choice];
                } else {
                    target = DispatchTarget(site is IInvocationOperation monitored && _plan.MonitorCalls.Contains(monitored) ? Load(Pointer, receiver) : receiver, callee);
                    // Inlining a factory can expose the stored function pointer
                    // as a select. Give LLVM direct callees on both arms.
                    if (targets.Length == 2 && site is IInvocationOperation or IPropertyReferenceOperation && !callee.ReturnsVoid) {
                        condition = Equal(target, functions[targets[0]]);
                    }
                }
                if (condition.Handle != 0) {
                    LLVMBasicBlockRef yes = Block("dispatch.true"), no = Block("dispatch.false"), end = Block("dispatch.end");
                    builder.BuildCondBr(condition, yes, no);
                    builder.PositionAtEnd(yes);
                    LLVMValueRef first = InvokeValues(targets[0], values, receiver, destination, syntax);
                    builder.BuildBr(end);
                    builder.PositionAtEnd(no);
                    LLVMValueRef second = InvokeValues(targets[1], values, receiver, destination, syntax);
                    builder.BuildBr(end);
                    builder.PositionAtEnd(end);
                    if (callee.ReturnsVoid || fresh && !plans[callee].Mixed) {
                        return first;
                    }
                    LLVMValueRef result = builder.BuildPhi(first.TypeOf);
                    result.AddIncoming([ first, second ], [ yes, no ], 2);
                    return result;
                }
            }
            LLVMValueRef call = builder.BuildCall2(signature, target, args);
            ApplyAbi(call, callee, true);
            return fresh && !plans[callee].Mixed ? args[^1] : call;
        }
        
        private LLVMValueRef DispatchTarget(LLVMValueRef receiver, IMethodSymbol callee) {
            List<IMethodSymbol> table = dispatch.Slots(callee.ContainingType)!;
            LLVMValueRef target = Load(Pointer, receiver);
            if (table.Count > 1) {
                int index = dispatch.SlotIndex(table, callee);
                target = Load(Pointer, Element(Pointer, target, Index(context.Int32Type, index)));
            }
            return target;
        }
        
        private void EvaluateArguments(System.Collections.Immutable.ImmutableArray<IArgumentOperation> arguments, LLVMValueRef[] args, bool scalarProjection = false) {
            foreach (IArgumentOperation argument in arguments) {
                IParameterSymbol parameter = argument.Parameter!;
                if (scalarProjection && SourceCompiler.IsObject(parameter.Type)) {
                    // The sole object operand is a stable local. Its fields are
                    // read by the body only after all other arguments execute.
                    continue;
                }
                IOperation operand = argument.Value;
                LLVMValueRef value;
                if (parameter.RefKind == RefKind.None) {
                    value = Expression(operand);
                } else if (HasAddress(operand)) {
                    value = Address(operand);
                } else if (parameter.RefKind is RefKind.In or RefKind.RefReadOnlyParameter) {
                    value = Temporary(TypeOf(parameter.Type, operand.Syntax));
                    Store(Expression(operand), value);
                } else {
                    throw CompilationError.At(operand.Syntax, "Expected addressable storage for a reference argument.");
                }
                args[parameter.Ordinal] = value;
            }
        }
        
        private LLVMValueRef WideIndex(LLVMValueRef value, ITypeSymbol type) {
            return builder.BuildIntCast2(value, context.Int64Type, Signed(type.SpecialType));
        }
        
        private LLVMValueRef Offset(IPointerTypeSymbol pointer, LLVMValueRef address, LLVMValueRef index, bool subtract, SyntaxNode syntax) {
            return builder.BuildGEP2(TypeOf(pointer.PointedAtType, syntax), address, [ subtract ? builder.BuildNeg(index) : index ]);
        }
        
        private LLVMValueRef PointerArithmetic(IBinaryOperation op, LLVMValueRef left, LLVMValueRef right) {
            bool subtract = op.OperatorKind == BinaryOperatorKind.Subtract;
            if (op.LeftOperand.Type is IPointerTypeSymbol pointer) {
                if (op.RightOperand.Type is IPointerTypeSymbol) {
                    LLVMValueRef bytes = builder.BuildSub(builder.BuildPtrToInt(left, context.Int64Type), builder.BuildPtrToInt(right, context.Int64Type));
                    return builder.BuildSDiv(bytes, TypeOf(pointer.PointedAtType, op.Syntax).SizeOf);
                }
                return Offset(pointer, left, WideIndex(right, op.RightOperand.Type!), subtract, op.Syntax);
            }
            return Offset((IPointerTypeSymbol) op.RightOperand.Type!, right, WideIndex(left, op.LeftOperand.Type!), false, op.Syntax);
        }
        
        private LLVMValueRef StackAlloc(IOperation op) {
            if (op.Type is not IPointerTypeSymbol pointer) {
                throw CompilationError.At(op.Syntax, "Only pointer-valued stackalloc is supported.");
            }
            if (SourceCompiler.IsStruct(pointer.PointedAtType)) {
                throw CompilationError.At(op.Syntax, "stackalloc of structures is unsupported.");
            }
            LLVMTypeRef element = TypeOf(pointer.PointedAtType, op.Syntax);
            // The bound children are the int count followed by the converted initializers in source order.
            IOperation.OperationList.Enumerator children = op.ChildOperations.GetEnumerator();
            children.MoveNext();
            LLVMValueRef count = builder.BuildZExt(Expression(children.Current), context.Int64Type);
            // All supported scalar elements occupy at most eight bytes on supported targets.
            // A proven-small constant needs no guard block before its allocation.
            if (children.Current.ConstantValue is not { HasValue: true, Value: int known } || known < 0 || known > uint.MaxValue / 8) {
                // Allocation size must fit the destination address space on both 32- and 64-bit targets.
                LLVMValueRef bytes = builder.BuildMul(count, element.SizeOf);
                LLVMValueRef lastAddress = builder.BuildGEP2(context.Int8Type, LLVMValueRef.CreateConstNull(Pointer),
                    [ LLVMValueRef.CreateConstInt(context.Int64Type, ulong.MaxValue) ]);
                LLVMValueRef tooLarge = builder.BuildICmp(LLVMIntPredicate.LLVMIntUGT, bytes, builder.BuildPtrToInt(lastAddress, context.Int64Type));
                TrapIf(builder.BuildOr(tooLarge, builder.BuildICmp(LLVMIntPredicate.LLVMIntUGT, count,
                    LLVMValueRef.CreateConstInt(context.Int64Type, int.MaxValue))), "stackalloc");
            }
            LLVMValueRef storage = builder.BuildArrayAlloca(element, count, "stack.buffer");
            ulong i = 0;
            while (children.MoveNext()) {
                LLVMValueRef item = Expression(children.Current);
                Store(item, builder.BuildGEP2(element, storage, [ LLVMValueRef.CreateConstInt(context.Int64Type, i++) ]));
            }
            return storage;
        }
        
    }
    
}
