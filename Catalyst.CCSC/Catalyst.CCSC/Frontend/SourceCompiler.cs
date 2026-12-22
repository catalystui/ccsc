using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;
using Microsoft.CodeAnalysis.FlowAnalysis;

namespace Catalyst.CCSC.Frontend {
    
    internal sealed class CompilationError(string message) : Exception(message) {
        
        internal static CompilationError At(SyntaxNode node, string message, string code = "CCSC1001") {
            FileLinePositionSpan span = node.GetLocation().GetMappedLineSpan();
            string? original = node.AncestorsAndSelf().SelectMany(n => n.GetAnnotations("ccsc.location")).FirstOrDefault()?.Data;
            string position = original ?? $"{span.Path}({span.StartLinePosition.Line + 1},{span.StartLinePosition.Character + 1})";
            return new($"{position}: error {code}: {message}");
        }
        
    }
    
    internal sealed record SourceMethod(IMethodSymbol Symbol, IBlockOperation? Body, string? NativeName) {
        
        internal readonly List<(IFieldSymbol Field, IOperation Value)> Initializers = [ ];
        internal IOperation? Delegation;
        internal IMethodSymbol? ImplicitBase;
        internal IFieldSymbol? Automatic;
        internal bool Specialized => Symbol.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax().AncestorsAndSelf().Any(n => n.HasAnnotations("ccsc.closed")) == true;
        internal bool Defined => Body != null || Initializers.Count != 0 || ImplicitBase != null || Automatic != null;
        
        internal IEnumerable<IOperation> Operations => Initializers.SelectMany(i => i.Value.DescendantsAndSelf())
            .Concat(Delegation?.DescendantsAndSelf() ?? [ ]).Concat(Body?.Descendants() ?? [ ]);
        
    }
    
    // A slot is the original Roslyn declaration. Hiding starts a new
    // chain, even when the two signatures happen to be identical.
    internal sealed class DispatchPlan {
        
        internal readonly HashSet<IMethodSymbol> InterfaceTargets = new(SymbolEqualityComparer.Default);
        private readonly HashSet<IMethodSymbol> _indirect = new(SymbolEqualityComparer.Default);
        private readonly Dictionary<ITypeSymbol, List<IMethodSymbol>> _slots = new(SymbolEqualityComparer.Default);
        private readonly Dictionary<IOperation, Dictionary<IMethodSymbol, IMethodSymbol[]>> _calls = [ ];
        internal readonly Dictionary<IInvocationOperation, IInvocationOperation> Forwarders = [ ];
        internal readonly Dictionary<IOperation, IConditionalOperation> Choices = [ ];
        private readonly HashSet<INamedTypeSymbol> _types = new(SymbolEqualityComparer.Default);
        
        private readonly Dictionary<ITypeSymbol, Dictionary<IMethodSymbol, IMethodSymbol[]>> _candidates = new(SymbolEqualityComparer.Default);
        private readonly Dictionary<ITypeSymbol, Dictionary<IMethodSymbol, IMethodSymbol>> _implementations = new(SymbolEqualityComparer.Default);
        private readonly HashSet<ITypeSymbol> _bases = new(SymbolEqualityComparer.Default);
        private readonly Dictionary<ITypeSymbol, long> _bounds = new(SymbolEqualityComparer.Default);
        
        internal bool HasDerived(ITypeSymbol type) {
            return type.TypeKind == TypeKind.Interface || _bases.Contains(type);
        }
        
        private static bool Implements(INamedTypeSymbol type, ITypeSymbol view) {
            return (view.TypeKind == TypeKind.Interface ? type.AllInterfaces.AsEnumerable() : SourceCompiler.Lineage(type)).Contains(view, SymbolEqualityComparer.Default);
        }
        
        // Families sharing a dynamic interface call must agree on its slot
        // offset. Merge only connected families and keep one object address.
        private List<IMethodSymbol> Connect(ITypeSymbol family, List<IMethodSymbol>? table = null) {
            if (!_slots.TryGetValue(family, out List<IMethodSymbol>? prior)) {
                _slots.Add(family, table ??= [ ]);
                return table;
            }
            if (table == null || prior == table) {
                return prior;
            }
            foreach (IMethodSymbol slot in prior) {
                if (!table.Contains(slot, SymbolEqualityComparer.Default)) {
                    table.Add(slot);
                }
            }
            foreach (ITypeSymbol key in _slots.Keys.Where(key => _slots[key] == prior).ToArray()) {
                _slots[key] = table;
            }
            return table;
        }
        
        // Propagate concrete constructions along by-value copies. Unknown
        // producers poison every dependent set, including recursive cycles.
        // Symbol keys deliberately join all assignments and call contexts.
        private readonly Dictionary<ISymbol, HashSet<INamedTypeSymbol>> _origins = new(SymbolEqualityComparer.Default);
        private readonly HashSet<ISymbol> _unknown = new(SymbolEqualityComparer.Default);
        
        private void InferOrigins(List<SourceMethod> methods) {
            Dictionary<ISymbol, HashSet<ISymbol>> uses = new(SymbolEqualityComparer.Default);
            Queue<ISymbol> pending = new();
            foreach (SourceMethod method in methods) {
                IMethodSymbol symbol = method.Symbol;
                foreach ((IFieldSymbol field, IOperation value) in method.Initializers) {
                    if (SourceCompiler.IsObject(field.Type)) {
                        Add(field, value);
                    }
                }
                foreach (IOperation op in method.Operations) {
                    switch (op) {
                        case ICompoundAssignmentOperation compound when SourceCompiler.IsObject(compound.Target.Type) && Binding(compound.Target) is { } updated:
                            if (_unknown.Add(updated)) {
                                pending.Enqueue(updated);
                            }
                            break;
                        case IIncrementOrDecrementOperation increment when SourceCompiler.IsObject(increment.Target.Type) && Binding(increment.Target) is { } changed:
                            if (_unknown.Add(changed)) {
                                pending.Enqueue(changed);
                            }
                            break;
                        case IVariableDeclaratorOperation local when SourceCompiler.IsObject(local.Symbol.Type) && local.GetVariableInitializer() is { } init:
                            Add(local.Symbol, init.Value);
                            break;
                        case ISimpleAssignmentOperation write when SourceCompiler.IsObject(write.Target.Type) && Binding(write.Target) is { } target:
                            Add(target, write.Value);
                            break;
                        case IReturnOperation { ReturnedValue: { } value } when SourceCompiler.IsObject(symbol.ReturnType):
                            Add(symbol, value);
                            break;
                        case IObjectCreationOperation creation:
                            foreach (IArgumentOperation argument in creation.Arguments) {
                                if (argument.Parameter is { RefKind: RefKind.None } parameter && SourceCompiler.IsObject(parameter.Type)) {
                                    Add(parameter, argument.Value);
                                }
                            }
                            break;
                        case IInvocationOperation call when call.TargetMethod.MethodKind is MethodKind.Ordinary or MethodKind.Constructor && !SourceCompiler.IsSlot(call.TargetMethod):
                            foreach (IArgumentOperation argument in call.Arguments) {
                                if (argument.Parameter is { RefKind: RefKind.None } parameter && SourceCompiler.IsObject(parameter.Type)) {
                                    Add(parameter, argument.Value);
                                }
                            }
                            break;
                    }
                }
            }
            while (pending.TryDequeue(out ISymbol? source)) {
                if (!uses.TryGetValue(source, out HashSet<ISymbol>? consumers)) {
                    continue;
                }
                foreach (ISymbol consumer in consumers) {
                    if (_unknown.Contains(source)) {
                        if (_unknown.Add(consumer)) {
                            pending.Enqueue(consumer);
                        }
                    } else if (_origins.TryGetValue(source, out HashSet<INamedTypeSymbol>? types)) {
                        HashSet<INamedTypeSymbol> output = Set(consumer);
                        int count = output.Count;
                        output.UnionWith(types);
                        if (output.Count != count) {
                            pending.Enqueue(consumer);
                        }
                    }
                }
            }
            
            HashSet<INamedTypeSymbol> Set(ISymbol key) {
                if (!_origins.TryGetValue(key, out HashSet<INamedTypeSymbol>? set)) {
                    _origins.Add(key, set = new(SymbolEqualityComparer.Default));
                }
                return set;
            }
            
            void Add(ISymbol key, IOperation value) {
                switch (value) {
                    case IConversionOperation { OperatorMethod: null } conversion:
                        Add(key, conversion.Operand);
                        return;
                    case IConditionalOperation { WhenFalse: { } other } choice:
                        Add(key, choice.WhenTrue);
                        Add(key, other);
                        return;
                    case IObjectCreationOperation { Type: INamedTypeSymbol type }:
                        if (Set(key).Add(type)) {
                            pending.Enqueue(key);
                        }
                        return;
                    case { ConstantValue: { HasValue: true, Value: null } }:
                        return;
                }
                if (Binding(value) is { } source) {
                    if (!uses.TryGetValue(source, out HashSet<ISymbol>? consumers)) {
                        uses.Add(source, consumers = new(SymbolEqualityComparer.Default));
                    }
                    consumers.Add(key);
                } else if (_unknown.Add(key)) {
                    pending.Enqueue(key);
                }
            }
        }
        
        private static ISymbol? Binding(IOperation value) {
            return value switch {
                IFieldReferenceOperation { Field: { IsStatic: false, AssociatedSymbol: null } field } => field,
                IPropertyReferenceOperation { Property.GetMethod: { RefKind: RefKind.None } getter } access when !SourceCompiler.IsSlot(getter) &&
                                                                                                                 access.Parent is not IAssignmentOperation { Target: IPropertyReferenceOperation } && SourceCompiler.Backing(access.Property) == null => getter,
                ILocalReferenceOperation { Local.RefKind: RefKind.None } local => local.Local,
                IParameterReferenceOperation { Parameter: { RefKind: RefKind.None, ContainingSymbol: IMethodSymbol { MethodKind: MethodKind.Ordinary or MethodKind.Constructor } method } } parameter when !SourceCompiler.IsSlot(method) => parameter.Parameter,
                IInvocationOperation { TargetMethod: { MethodKind: MethodKind.Ordinary, IsExtern: false } method } when !SourceCompiler.IsSlot(method) => method,
                _ => null
            };
        }
        
        private HashSet<INamedTypeSymbol>? Known(ISymbol? key) {
            return key != null && !_unknown.Contains(key) && _origins.TryGetValue(key, out HashSet<INamedTypeSymbol>? set) && set.Count != 0 ? set : null;
        }
        
        internal DispatchPlan(List<SourceMethod> methods) {
            if (!methods.Any(m => SourceCompiler.IsSlot(m.Symbol) || SourceCompiler.IsObject(m.Symbol.ContainingType.BaseType))) {
                return;
            }
            
            Dictionary<IMethodSymbol, IInvocationOperation> forwarders = new(SymbolEqualityComparer.Default);
            foreach (SourceMethod method in methods) {
                // A single forwarding return has no independent effects. Keep the
                // caller's evaluated arguments and specialize only the invocation.
                if (method.Symbol is { IsStatic: true, RefKind: RefKind.None } && SourceCompiler.IsObjectScalar(method.Symbol.ReturnType) &&
                    method.Body?.Operations is [ IReturnOperation { ReturnedValue: IInvocationOperation { IsVirtual: true, Instance: IParameterReferenceOperation } inner } ] &&
                    inner.Arguments.All(a => a.Value is IParameterReferenceOperation && a.Parameter!.RefKind == RefKind.None) &&
                    method.Symbol.Parameters.All(p => p.RefKind == RefKind.None)) {
                    forwarders.Add(method.Symbol, inner);
                }
            }
            foreach (SourceMethod method in methods) {
                if (SourceCompiler.IsObject(method.Symbol.ContainingType.BaseType)) {
                    _bases.Add(method.Symbol.ContainingType.BaseType!);
                }
                foreach (IOperation op in method.Operations) {
                    if (SourceCompiler.IsObject(op.Type) && op is IObjectCreationOperation or IFieldReferenceOperation { Field.IsStatic: true }) {
                        _types.Add((INamedTypeSymbol) op.Type!);
                    }
                }
            }
            // Interface calls can reach ordinary methods, even on a base
            // that never declares the interface. Direct argument edges alone
            // cannot establish a closed set of origins for their parameters.
            foreach (INamedTypeSymbol type in _types) {
                foreach (INamedTypeSymbol contract in type.AllInterfaces) {
                    foreach (IMethodSymbol slot in contract.GetMembers().OfType<IMethodSymbol>()) {
                        if (Implementation(type, slot) is { } target && InterfaceTargets.Add(target)) {
                            foreach (IParameterSymbol parameter in target.Parameters) {
                                _unknown.Add(parameter);
                            }
                        }
                    }
                }
            }
            InferOrigins(methods);
            foreach (SourceMethod method in methods) {
                Dictionary<ILocalSymbol, IOperation> inputs = new(SymbolEqualityComparer.Default);
                HashSet<ILocalSymbol> changed = new(SymbolEqualityComparer.Default);
                foreach (IOperation op in method.Operations) {
                    if (op is IVariableDeclaratorOperation { Symbol.RefKind: RefKind.None } local && local.GetVariableInitializer() is { } init) {
                        inputs[local.Symbol] = init.Value;
                    }
                    if (op is ILocalReferenceOperation reference && (reference.Parent is IAssignmentOperation write && (write.Target == op || write is ISimpleAssignmentOperation { IsRef: true }) ||
                                                                     reference.Parent is IConditionalOperation { IsRef: true } or IIncrementOrDecrementOperation ||
                                                                     reference.Parent is IArgumentOperation { Parameter.RefKind: not RefKind.None } or IAddressOfOperation or IVariableInitializerOperation { Parent: IVariableDeclaratorOperation { Symbol.RefKind: not RefKind.None } })) {
                        changed.Add(reference.Local);
                    }
                }
                foreach (IOperation op in method.Operations) {
                    if (op is IInvocationOperation outer && forwarders.TryGetValue(outer.TargetMethod, out IInvocationOperation? inner)) {
                        IOperation receiver = SourceCompiler.Actual(outer, ((IParameterReferenceOperation) inner.Instance!).Parameter.Ordinal);
                        Register(outer, inner.TargetMethod, receiver);
                        if (_calls.TryGetValue(outer, out Dictionary<IMethodSymbol, IMethodSymbol[]>? calls) && calls[inner.TargetMethod].Length <= 2) {
                            Forwarders.Add(outer, inner);
                        }
                    } else if (op is IInvocationOperation { IsVirtual: true } call) {
                        Register(call, call.TargetMethod, call.Instance);
                    } else if (op is IPropertyReferenceOperation access && access.Instance?.Syntax is not BaseExpressionSyntax) {
                        Register(access, SourceCompiler.MemberTarget(access), access.Instance);
                        if (access.Parent is IAssignmentOperation assignment && assignment.Target == access || access.Parent is IIncrementOrDecrementOperation) {
                            Register(access, access.Property.SetMethod, access.Instance);
                        }
                    } else if (op is IMethodReferenceOperation reference && SourceCompiler.IsSlot(reference.Method)) {
                        Register(reference, reference.Method, reference.Instance);
                    }
                }
                
                void Register(IOperation site, IMethodSymbol? slot, IOperation? receiver) {
                    if (slot == null || !SourceCompiler.IsSlot(slot) || !SourceCompiler.IsObject(slot.ContainingType) || receiver == null) {
                        return;
                    }
                    ITypeSymbol view = receiver.Type ?? slot.ContainingType;
                    HashSet<ILocalSymbol> visited = new(SymbolEqualityComparer.Default);
                    while (true) {
                        if (receiver is IConversionOperation { IsImplicit: true, OperatorMethod: null } cast) {
                            receiver = cast.Operand;
                        } else if (receiver is ILocalReferenceOperation alias && !changed.Contains(alias.Local) && visited.Add(alias.Local) && inputs.TryGetValue(alias.Local, out IOperation? value)) {
                            receiver = value;
                        } else {
                            break;
                        }
                    }
                    // Reuse the branch that chose the object. Arguments still
                    // execute once at the call, after receiver evaluation.
                    IMethodSymbol root = Root(slot);
                    IMethodSymbol[] targets;
                    bool split = false;
                    if (site is IInvocationOperation or IPropertyReferenceOperation && receiver is IConditionalOperation { IsRef: false, WhenFalse: { } other } choice &&
                        Fresh(choice.WhenTrue) is { } yes && Fresh(other) is { } no) {
                        Choices[site] = choice;
                        split = true;
                        targets = Resolve([ yes, no ], root);
                    } else if (receiver is IObjectCreationOperation creation) {
                        targets = Resolve([ (INamedTypeSymbol) creation.Type! ], root);
                    } else if (Known(Binding(receiver)) is { } possible) {
                        targets = Resolve(possible, root);
                    } else {
                        if (!_candidates.TryGetValue(view, out Dictionary<IMethodSymbol, IMethodSymbol[]>? known)) {
                            _candidates.Add(view, known = new(SymbolEqualityComparer.Default));
                        }
                        if (!known.TryGetValue(root, out targets!)) {
                            targets = Resolve(_types.Where(t => Implements(t, view)), root);
                            known.Add(root, targets);
                        }
                    }
                    if (targets.Length == 0) {
                        return;
                    }
                    if (!_calls.TryGetValue(site, out Dictionary<IMethodSymbol, IMethodSymbol[]>? calls)) {
                        _calls.Add(site, calls = new(SymbolEqualityComparer.Default));
                    }
                    calls[slot] = targets;
                    if (targets.Length > 1 && !split) {
                        _indirect.UnionWith(targets);
                        List<IMethodSymbol> table = Connect(SourceCompiler.Lineage(root.ContainingType).Last());
                        if (root.ContainingType.TypeKind == TypeKind.Interface) {
                            foreach (INamedTypeSymbol type in _types) {
                                if (Implementation(type, root) is { } implementation && targets.Contains(implementation, SymbolEqualityComparer.Default)) {
                                    Connect(SourceCompiler.Lineage(type).Last(), table);
                                }
                            }
                        }
                        if (!table.Contains(root, SymbolEqualityComparer.Default)) {
                            table.Add(root);
                        }
                    }
                }
            }
            CompactSlots();
        }
        
        private readonly Dictionary<IMethodSymbol, IMethodSymbol> _representatives = new(SymbolEqualityComparer.Default);
        
        internal int SlotIndex(List<IMethodSymbol> table, IMethodSymbol callee) {
            IMethodSymbol root = Root(callee);
            IMethodSymbol representative = _representatives.GetValueOrDefault(root, root);
            return table.FindIndex(slot => SymbolEqualityComparer.Default.Equals(slot, representative));
        }
        
        // Two distinct declarations can use a single offset only when the
        // entire concrete column agrees, including absent implementations.
        private void CompactSlots() {
            foreach (List<IMethodSymbol> table in _slots.Values.Distinct()) {
                if (table.Count < 2 || !table.Any(slot => slot.ContainingType.TypeKind == TypeKind.Interface)) {
                    continue;
                }
                INamedTypeSymbol[] family = _types.Where(type => Slots(type) == table).ToArray();
                List<IMethodSymbol> retained = [ ];
                foreach (IMethodSymbol slot in table) {
                    IMethodSymbol? match = retained.FirstOrDefault(prior => family.All(type =>
                        SymbolEqualityComparer.Default.Equals(TableEntry(type, prior), TableEntry(type, slot))));
                    if (match == null) {
                        retained.Add(slot);
                    } else {
                        _representatives.Add(slot, match);
                    }
                }
                table.Clear();
                table.AddRange(retained);
            }
        }
        
        private static INamedTypeSymbol? Fresh(IOperation value) {
            while (value is IConversionOperation { IsImplicit: true, OperatorMethod: null } conversion) {
                value = conversion.Operand;
            }
            return value is IObjectCreationOperation creation ? creation.Type as INamedTypeSymbol : null;
        }
        
        internal IEnumerable<(IOperation Site, IMethodSymbol Slot, IMethodSymbol[] Targets)> Calls {
            get {
                foreach ((IOperation site, Dictionary<IMethodSymbol, IMethodSymbol[]> calls) in _calls) {
                    foreach ((IMethodSymbol slot, IMethodSymbol[] targets) in calls) {
                        yield return (site, slot, targets);
                    }
                }
            }
        }
        
        internal IMethodSymbol[] Targets(IOperation site, IMethodSymbol method) {
            return _calls.TryGetValue(site, out Dictionary<IMethodSymbol, IMethodSymbol[]>? calls) && calls.TryGetValue(method, out IMethodSymbol[]? targets) ? targets : [ method ];
        }
        
        internal List<IMethodSymbol>? Slots(ITypeSymbol type) {
            return _slots.Count == 0 || !SourceCompiler.IsObject(type) ? null : _slots.GetValueOrDefault(SourceCompiler.Lineage(type).Last());
        }
        
        // A slot introduced below the base still adds a pointer to the
        // family's common prefix, including siblings that never invoke it.
        internal long StorageUnits(ITypeSymbol type) {
            return ObjectPlan.Units(type, Slots(type) != null);
        }
        
        internal long RootUnits(IMethodSymbol method) {
            ITypeSymbol type = method.ReturnType;
            if (HasDerived(type) && Known(method) is { } possible && !SourceCompiler.IsSlot(method)) {
                return possible.Max(StorageUnits);
            }
            if (_bounds.TryGetValue(type, out long cached)) {
                return cached;
            }
            long maximum = StorageUnits(type);
            if (!HasDerived(type)) {
                return maximum;
            }
            foreach (INamedTypeSymbol candidate in _types) {
                if (Implements(candidate, type)) {
                    maximum = Math.Max(maximum, StorageUnits(candidate));
                }
            }
            _bounds.Add(type, maximum);
            return maximum;
        }
        
        internal static IMethodSymbol Root(IMethodSymbol method) {
            while (method.OverriddenMethod is { } parent) {
                method = parent;
            }
            return method;
        }
        
        private IMethodSymbol[] Resolve(IEnumerable<INamedTypeSymbol> types, IMethodSymbol root) {
            return types.Select(t => Implementation(t, root)).OfType<IMethodSymbol>().Distinct<IMethodSymbol>(SymbolEqualityComparer.Default).ToArray();
        }
        
        internal IMethodSymbol? TableEntry(ITypeSymbol type, IMethodSymbol root) {
            return Implementation(type, root) is { } method && _indirect.Contains(method) ? method : null;
        }
        
        private IMethodSymbol? Implementation(ITypeSymbol type, IMethodSymbol root) {
            if (!_implementations.TryGetValue(type, out Dictionary<IMethodSymbol, IMethodSymbol>? overrides)) {
                _implementations.Add(type, overrides = new(SymbolEqualityComparer.Default));
                foreach (INamedTypeSymbol current in SourceCompiler.Lineage(type)) {
                    foreach (IMethodSymbol member in current.GetMembers().OfType<IMethodSymbol>().Where(SourceCompiler.IsSlot)) {
                        overrides.TryAdd(Root(member), member);
                    }
                }
            }
            if (root.ContainingType.TypeKind == TypeKind.Interface && !overrides.ContainsKey(root)) {
                if (type.FindImplementationForInterfaceMember(root) is not IMethodSymbol mapped) {
                    return null;
                }
                overrides[root] = overrides.GetValueOrDefault(Root(mapped), mapped);
            }
            return overrides.TryGetValue(root, out IMethodSymbol? resolved) && !resolved.IsAbstract ? resolved : null;
        }
        
    }
    
    // A fixed site can use frame storage only if successive evaluations cannot both remain live.
    // Internal object parameters borrow for the call. A fresh result belongs to the caller.
    internal sealed class ObjectPlan {
        
        internal required DispatchPlan Dispatch { get; init; }
        internal readonly List<IOperation> FrameSites = [ ];
        internal readonly Dictionary<IOperation, IOperation> ReusedSlots = [ ];
        internal readonly HashSet<ISimpleAssignmentOperation> DeadLinks = [ ];
        internal readonly Dictionary<IBinaryOperation, bool> IdentityResults = [ ];
        internal readonly Dictionary<IInvocationOperation, IBlockOperation> ScalarCalls = [ ];
        internal readonly Dictionary<IObjectCreationOperation, IBlockOperation> ScalarConstructors = [ ];
        internal readonly HashSet<IOperation> CallerSites = [ ];
        internal readonly List<IOperation> ResultMembers = [ ];
        internal bool UsesRootSlot;
        internal long ResultUnits;
        internal int ResultRank;
        internal readonly Dictionary<ILocalSymbol, HashSet<IFieldSymbol>> Scalars = new(SymbolEqualityComparer.Default);
        
        // Logical owners and release points are independent of the address
        // used to store a generation. Only the emitter needs a membership test.
        internal enum Reclamation { LastOwner, ObservedRoots, ScopeExit, SlidingWindow }
        
        // Each step is a reference path prefix shared by its descendants.
        // Keep identity by instance so long paths need no recursive hashing.
        internal sealed class RootStep(ILocalSymbol root, RootStep? parent, IOperation holder, IFieldSymbol field, bool exclusive) {
            
            internal readonly ILocalSymbol Root = root;
            internal readonly RootStep? Parent = parent;
            internal readonly IOperation Holder = holder;
            internal readonly IFieldSymbol Field = field;
            internal readonly bool Exclusive = exclusive;
            
        }
        
        internal sealed class Lifetime {
            
            internal readonly HashSet<ISymbol> Owners = new(SymbolEqualityComparer.Default);
            internal readonly HashSet<(IOperation, IFieldSymbol)> Members = [ ];
            internal readonly List<RootStep> Paths = [ ];
            internal readonly List<(ILocalSymbol Local, IFieldSymbol[] Path)> Embedded = [ ];
            internal readonly HashSet<(IOperation, IFieldSymbol)> ObservedEdges = [ ];
            internal Reclamation Release;
            internal ILocalSymbol? ScalarHolder;
            internal ILoopOperation? ResetLoop;
            internal bool Sequential => Release is Reclamation.ScopeExit or Reclamation.SlidingWindow;
            internal bool ObserveRoots => Release == Reclamation.ObservedRoots;
            internal int RootCount => checked(Members.Count + Paths.Count + Embedded.Count + Owners.Count(s => s is not IFieldSymbol));
            internal bool Counted => Release == Reclamation.LastOwner && (RootCount > 1 || Members.Count != 0 && ScalarHolder == null);
            
        }
        
        internal enum Backing { Frame, Exact, Growing }
        
        internal sealed class Region {
            
            internal Backing Storage;
            internal IParameterSymbol? PeriodicIndex;
            internal ILocalSymbol? SavedSuffix;
            internal ISymbol? CallerIndex;
            internal bool CallerArray => CallerIndex != null;
            internal bool PreserveOwner;
            internal ILocalSymbol? Induction;
            internal readonly Lifetime Lifetime = new();
            internal int Capacity;
            internal IOperation? Extent;
            internal ILoopOperation? ExtentLoop;
            internal bool FitsOccupancyMask => Capacity <= 64;
            internal int CounterBytes => Capacity <= 256 ? 1 : Capacity <= 65536 ? 2 : 4;
            internal long MetadataBytes => SavedSuffix != null ? sizeof(int) : CallerArray || PeriodicIndex != null ? 0 : Lifetime.Counted ? (long) Capacity * CounterBytes : Lifetime.Sequential && Capacity > 1 ? sizeof(int) : 0;
            internal ILoopOperation? GroupLoop;
            internal ILoopOperation? SelectionLoop;
            internal readonly List<IOperation> Sites = [ ];
            
        }
        
        internal readonly Dictionary<IOperation, Region> Regions = [ ];
        internal readonly HashSet<ILocalSymbol> InitiallyEmpty = new(SymbolEqualityComparer.Default);
        internal readonly HashSet<SyntaxNode> LastUseCopies = [ ];
        internal readonly Dictionary<IOperation, List<ILocalSymbol>> EndBindings = [ ];
        internal readonly Dictionary<ILocalSymbol, HashSet<IFieldSymbol>> ScalarChoices = new(SymbolEqualityComparer.Default);
        internal readonly HashSet<ILocalSymbol> Snapshots = new(SymbolEqualityComparer.Default);
        
        internal readonly Dictionary<ILocalSymbol, ILocalSymbol> ScalarAliases = new(SymbolEqualityComparer.Default);
        
        // A transferred region uses the existing private destination argument
        // for its owner cell. The normal result is the selected object pointer.
        internal Region? Transferred;
        internal readonly Dictionary<IInvocationOperation, int> FixedResults = [ ];
        internal readonly HashSet<IInvocationOperation> ReusableResults = [ ];
        internal readonly HashSet<IInvocationOperation> Replacements = [ ];
        internal readonly Dictionary<IOperation, List<IOperation>> ReleaseAfter = [ ];
        internal readonly Dictionary<ILoopOperation, List<IInvocationOperation>> RepeatedReceivers = [ ];
        
        internal enum Retirement { Unique, Counted, Trace }
        
        internal sealed record IndependentDomain(IObjectCreationOperation[] Sites, ILoopOperation Loop, ITypeSymbol[] Layouts, IFieldSymbol[] Edges, HashSet<ILocalSymbol> Roots, Retirement Policy, bool MovesHead, int CacheLimit) {
            
            // Single-successor chains need one unit per root plus a transient
            // retain. Branching breaks that bound and uses a checked i64.
            internal readonly HashSet<(IOperation Holder, IFieldSymbol Field)> Incoming = [ ];
            internal readonly HashSet<IOperation> Borrows = [ ];
            internal bool Branching => Policy == Retirement.Counted && Edges.Length > 1;
            internal int CounterBytes => Branching ? 8 : Roots.Count < byte.MaxValue ? 1 : Roots.Count < ushort.MaxValue ? 2 : 4;
            
        }
        
        internal readonly List<IndependentDomain> Domains = [ ];
        internal readonly Dictionary<IOperation, IndependentDomain> NodeSites = [ ];
        internal readonly Dictionary<ISymbol, IndependentDomain> NodeBindings = new(SymbolEqualityComparer.Default);
        internal readonly Dictionary<IOperation, Backing> Received = [ ];
        internal bool ReturnsBorrow;
        internal bool Mixed;
        internal bool OptionalDestination;
        
        // A summary names the incoming arguments a result may borrow, and the allocations
        // whose destination must be supplied by a caller. At a call, substitute actuals for formals.
        // A field path is rooted in a formal parameter or this. A repeated read
        // operation widens the path so recursive summaries converge.
        private sealed record ReadPath(int? Receiver, IOperation Read, IFieldSymbol Field, ReadPath? Parent = null, IOperation? Via = null) {
            
            internal ReadPath Append(IOperation read, IFieldSymbol field, IOperation? via) {
                for (ReadPath? current = this; current != null; current = current.Parent) {
                    if (current.Read == read && current.Via == via) {
                        return new(null, read, field);
                    }
                }
                return new(Receiver, read, field, this, via);
            }
            
        }
        
        private sealed class Origins {
            
            internal readonly HashSet<int> Arguments = [ ];
            internal readonly HashSet<IOperation> Sites = [ ];
            internal readonly HashSet<ReadPath> Reads = [ ];
            internal readonly HashSet<(IFieldSymbol Field, int Argument, ReadPath? Path)> BorrowedFields = [ ];
            internal readonly HashSet<IFieldSymbol> GraphFields = new(SymbolEqualityComparer.Default);
            internal bool Static, Null, Interior, Unknown, HasResultMembers, EmbeddedStorage;
            internal bool SeparateRoots => Interior || Sites.Count > 1 && Sites.Any(site => !IsDirectReturn(site));
            
            internal bool Merge(Origins other) {
                int before = Arguments.Count + Sites.Count + Reads.Count;
                Reads.UnionWith(other.Reads);
                Arguments.UnionWith(other.Arguments);
                Sites.UnionWith(other.Sites);
                bool changed = before != Arguments.Count + Sites.Count + Reads.Count || !Static && other.Static || !Null && other.Null || !Interior && other.Interior || !Unknown && other.Unknown;
                Static |= other.Static;
                Null |= other.Null;
                Interior |= other.Interior;
                Unknown |= other.Unknown;
                return changed;
            }
            
        }
        
        private sealed record Capture(IOperation Call, IOperation Receiver, IFieldSymbol Field, IOperation? Source, ReadPath? Path = null);
        
        private sealed class Flow(SourceMethod method, Dictionary<IMethodSymbol, Origins> summaries) {
            
            internal readonly List<IOperation> Operations = method.Operations.ToList();
            private readonly Dictionary<ISymbol, Origins> _bindings = new(SymbolEqualityComparer.Default);
            private readonly Dictionary<IOperation, Dictionary<IFieldSymbol, Origins>> _members = [ ];
            internal readonly Origins Result = summaries[method.Symbol];
            internal readonly List<Capture> Captures = [ ];
            internal readonly HashSet<IOperation> Owned = [ ];
            
            internal ControlFlowGraph? Graph;
            internal Dictionary<CaptureId, List<IOperation>> Definitions = [ ];
            internal List<(ISymbol Binding, IOperation Access)>[] Events = [ ];
            private readonly Dictionary<SyntaxNode, Origins> _reads = [ ];
            private readonly List<(Origins Read, IOperation Source)> _reaching = [ ];
            private readonly List<(Origins Read, ISymbol Binding)> _fallbacks = [ ];
            
            // A closed set of value locals can be inspected at each construction.
            // Restrict this proof to leaf objects. A reference in another heap
            // node, a caller slot or an interior alias would be an invisible root.
            internal bool ObserveValues(IOperation site, Region region) {
                if (!method.Symbol.IsStatic || !SourceCompiler.IsObject(site.Type) && !SourceCompiler.HasReferences(site.Type) ||
                    method.Symbol.Parameters.Any(p => SourceCompiler.HasReferences(p.Type) || SourceCompiler.IsObject(p.Type)) ||
                    Operations.Any(op => op is IAddressOfOperation or IVariableDeclaratorOperation { Symbol.RefKind: not RefKind.None } or
                                             IArgumentOperation { Parameter.RefKind: not RefKind.None } or ILocalReferenceOperation { IsDeclaration: true } ||
                                         op.Type is IPointerTypeSymbol || SourceCompiler.IsObject(op.Type) && !Leaf(op.Type!))) {
                    return false;
                }
                // Any interior reference into a compound result protects its
                // complete generation, including earlier conversion stages.
                static bool Leaf(ITypeSymbol type) {
                    return !SourceCompiler.Fields(type).Any(f =>
                        !f.IsStatic && (SourceCompiler.IsObject(f.Type) || SourceCompiler.HasReferences(f.Type)));
                }
                
                foreach (IVariableDeclaratorOperation variable in Operations.OfType<IVariableDeclaratorOperation>()) {
                    if (!Visit(variable.Symbol, variable.Symbol.Type, [ ])) {
                        region.Lifetime.Embedded.Clear();
                        return false;
                    }
                }
                if (region.Lifetime.Embedded.Count == 0) {
                    return false;
                }
                region.Lifetime.Release = Reclamation.ObservedRoots;
                region.Capacity = checked(region.Lifetime.RootCount + 1);
                return true;
                
                bool Visit(ILocalSymbol local, ITypeSymbol type, IFieldSymbol[] path) {
                    if (SourceCompiler.IsObject(type)) {
                        if (!Leaf(type)) {
                            return false;
                        }
                        region.Lifetime.Embedded.Add((local, path));
                    } else if (SourceCompiler.HasReferences(type)) {
                        foreach (IFieldSymbol field in SourceCompiler.Fields(type)) {
                            if (!Visit(local, field.Type, [ .. path, field ])) {
                                return false;
                            }
                        }
                    }
                    return true;
                }
            }
            
            // Struct fields are inline until the first reference boundary.
            // A local copy of a reference does not make its target local.
            internal bool LocalHolder(IOperation target) {
                if (target is IInvocationOperation { TargetMethod.RefKind: RefKind.None } && SourceCompiler.IsStruct(target.Type)) {
                    return true;
                }
                while (target is IFieldReferenceOperation { Field.IsStatic: false } or IPropertyReferenceOperation { Instance: not null, Property.RefKind: RefKind.None }) {
                    target = target is IFieldReferenceOperation field ? Receiver(field)! : ((IPropertyReferenceOperation) target).Instance!;
                    if (target is IInstanceReferenceOperation { ReferenceKind: InstanceReferenceKind.ImplicitReceiver }) {
                        return true;
                    }
                    if (SourceCompiler.IsObject(target.Type)) {
                        Origins origin = Value(target);
                        return !origin.Unknown && !origin.Interior && !origin.Static && origin.Arguments.Count == 0 && origin.Sites.Count != 0;
                    }
                }
                if (target is ILocalReferenceOperation { Local.RefKind: RefKind.Ref } alias &&
                    !Operations.OfType<ISimpleAssignmentOperation>().Any(a => a.IsRef && SymbolEqualityComparer.Default.Equals(BindingSymbol(a.Target), alias.Local))) {
                    IVariableDeclaratorOperation? declaration = Operations.OfType<IVariableDeclaratorOperation>().FirstOrDefault(v => SymbolEqualityComparer.Default.Equals(v.Symbol, alias.Local));
                    return declaration?.GetVariableInitializer()?.Value is ILocalReferenceOperation { Local.RefKind: RefKind.None };
                }
                return target is ILocalReferenceOperation { Local.RefKind: RefKind.None } or IObjectCreationOperation or
                           IParameterReferenceOperation { Parameter.RefKind: RefKind.None } ||
                       target is IInstanceReferenceOperation && IsStructConstructor;
            }
            
            internal IMethodSymbol? ImplicitBase => method.ImplicitBase;
            internal IFieldSymbol? Automatic => method.Automatic;
            internal bool IsStructConstructor => method.Symbol.MethodKind == MethodKind.Constructor && SourceCompiler.IsStruct(method.Symbol.ContainingType);
            internal bool ClassConstructor => method.Symbol.MethodKind == MethodKind.Constructor && SourceCompiler.IsObject(method.Symbol.ContainingType);
            internal bool HasHolders;
            
            private readonly Dictionary<IOperation, HashSet<IFieldSymbol>> _automaticReads = [ ];
            
            internal void PrepareBindings() {
                if (Automatic is { } field && SourceCompiler.IsObject(field.Type) && method.Symbol.MethodKind == MethodKind.PropertySet) {
                    _writes.Add((-1, field, 0));
                }
                HasHolders = method.Initializers.Count != 0 || method.Delegation != null ||
                             Operations.Any(op => SourceCompiler.HasReferences(op.Type) ||
                                                  op is IPropertyReferenceOperation property && property.Property.DeclaringSyntaxReferences.Length != 0 ||
                                                  SourceCompiler.MemberTarget(op)?.DeclaringSyntaxReferences.Length > 0 ||
                                                  op is IFieldReferenceOperation field && SourceCompiler.IsStruct(field.Type) && SourceCompiler.IsObject(field.Instance?.Type)) ||
                             SourceCompiler.HasReferences(method.Symbol.ReturnType) || SourceCompiler.HasReferences(method.Symbol.ContainingType);
                if (!Operations.Any(op => SourceCompiler.IsObject(op.Type) || SourceCompiler.HasReferences(op.Type))) {
                    return;
                }
                Graph = method.Body?.Parent switch {
                    IMethodBodyOperation body => ControlFlowGraph.Create(body),
                    IConstructorBodyOperation ctor => ControlFlowGraph.Create(ctor),
                    _ => null
                };
                if (Graph == null) {
                    return;
                }
                Definitions = CaptureDefinitions(Graph);
                Events = ReferenceEvents(Graph, Definitions);
                Dictionary<SyntaxNode, IOperation> sources = [ ];
                Dictionary<SyntaxNode, ISymbol> mapped = [ ];
                foreach (List<(ISymbol Binding, IOperation Access)> block in Events) {
                    foreach ((ISymbol symbol, IOperation access) in block) {
                        if (access is ISimpleAssignmentOperation write) {
                            mapped[write.Syntax] = symbol;
                        }
                    }
                }
                HashSet<ISymbol> uncertain = new(SymbolEqualityComparer.Default);
                HashSet<ISymbol> reassigned = new(SymbolEqualityComparer.Default);
                foreach (IOperation op in Operations) {
                    if (op is IVariableDeclaratorOperation variable && SourceCompiler.IsObject(variable.Symbol.Type) && variable.GetVariableInitializer() is { } init) {
                        sources[variable.Syntax] = init.Value;
                    } else if (op is ISimpleAssignmentOperation assignment && SourceCompiler.IsObject(assignment.Type) && BindingSymbol(assignment.Target) is { } target) {
                        sources[assignment.Syntax] = assignment.Value;
                        reassigned.Add(target);
                        if (!SymbolEqualityComparer.Default.Equals(mapped.GetValueOrDefault(assignment.Syntax), target)) {
                            uncertain.Add(target);
                        }
                    }
                }
                reassigned.ExceptWith(uncertain);
                if (reassigned.Count == 0) {
                    return;
                }
                
                // Search backwards to the nearest definition on each incoming
                // path. The RHS remains an original bound operation so nested
                // calls and fields participate in the same summary fixed point.
                Dictionary<ISymbol, ISimpleAssignmentOperation>[] exits = Graph.Blocks.Select(_ =>
                    new Dictionary<ISymbol, ISimpleAssignmentOperation>(SymbolEqualityComparer.Default)).ToArray();
                List<(int Block, ISymbol Symbol, Origins Read)> entries = [ ];
                foreach (BasicBlock block in Graph.Blocks) {
                    Dictionary<ISymbol, ISimpleAssignmentOperation> writes = exits[block.Ordinal];
                    foreach ((ISymbol symbol, IOperation access) in Events[block.Ordinal]) {
                        if (!reassigned.Contains(symbol)) {
                            continue;
                        }
                        if (access is ISimpleAssignmentOperation write) {
                            writes[symbol] = write;
                            continue;
                        }
                        if (!_reads.TryGetValue(access.Syntax, out Origins? read)) {
                            _reads.Add(access.Syntax, read = new());
                        }
                        if (writes.TryGetValue(symbol, out ISimpleAssignmentOperation? previous)) {
                            Add(read, symbol, previous);
                        } else {
                            entries.Add((block.Ordinal, symbol, read));
                        }
                    }
                }
                foreach ((int id, ISymbol symbol, Origins read) in entries) {
                    if (!Graph.Blocks[id].IsReachable) {
                        _fallbacks.Add((read, symbol));
                        continue;
                    }
                    HashSet<int> seen = [ ];
                    Stack<int> work = new();
                    work.Push(id);
                    while (work.TryPop(out int current)) {
                        if (!seen.Add(current)) {
                            continue;
                        }
                        BasicBlock block = Graph.Blocks[current];
                        if (block.Predecessors.Length == 0) {
                            if (symbol is IParameterSymbol parameter) {
                                read.Arguments.Add(parameter.Ordinal);
                            } else {
                                _fallbacks.Add((read, symbol));
                            }
                        }
                        foreach (ControlFlowBranch edge in block.Predecessors) {
                            int predecessor = edge.Source.Ordinal;
                            if (exits[predecessor].TryGetValue(symbol, out ISimpleAssignmentOperation? definition)) {
                                Add(read, symbol, definition);
                            } else {
                                work.Push(predecessor);
                            }
                        }
                    }
                }
                
                void Add(Origins read, ISymbol symbol, ISimpleAssignmentOperation write) {
                    if (sources.TryGetValue(write.Syntax, out IOperation? source)) {
                        _reaching.Add((read, source));
                    } else {
                        _fallbacks.Add((read, symbol));
                    }
                }
            }
            
            internal bool NeedsStorage(IOperation site) {
                if (site is IObjectCreationOperation creation) {
                    return SourceCompiler.IsObject(site.Type) || SourceCompiler.IsStruct(site.Type) &&
                        creation.Constructor != null && summaries.TryGetValue(creation.Constructor, out Origins? ctor) && ctor.EmbeddedStorage;
                }
                if (site is ICompoundAssignmentOperation update) {
                    return SourceCompiler.CompoundTargets(update).Any(Fresh);
                }
                return Fresh(site is IInvocationOperation call ? call.TargetMethod : SourceCompiler.MemberTarget(site));
                
                bool Fresh(IMethodSymbol? target) {
                    return target != null && summaries.TryGetValue(target, out Origins? result) &&
                           (result.Sites.Count != 0 || result.EmbeddedStorage);
                }
            }
            
            // A scratch receiver used solely for direct scalar storage cannot
            // be carried out by a different, reference-bearing return value.
            internal bool ScalarScratch(IOperation site) {
                if (site is not IObjectCreationOperation { Constructor.IsImplicitlyDeclared: true, Initializer: null } creation ||
                    summaries.ContainsKey(creation.Constructor!) || !SourceCompiler.IsObject(site.Type)) {
                    return false;
                }
                IOperation value = site.Parent is IConversionOperation { OperatorMethod: null, IsImplicit: true } conversion ? conversion : site;
                if (value.Parent is not IVariableInitializerOperation { Parent: IVariableDeclaratorOperation variable }) {
                    return false;
                }
                foreach (ILocalReferenceOperation use in Operations.OfType<ILocalReferenceOperation>()) {
                    if (!SymbolEqualityComparer.Default.Equals(use.Local, variable.Symbol)) {
                        continue;
                    }
                    if (use.Parent is IFieldReferenceOperation field && field.Instance == use && SourceCompiler.IsObjectScalar(field.Field.Type) &&
                        field.Parent is not (IAddressOfOperation or IArgumentOperation { Parameter.RefKind: not RefKind.None })) {
                        continue;
                    }
                    if (use.Parent is IPropertyReferenceOperation access && access.Instance == use && DirectScalar(access.Property)) {
                        continue;
                    }
                    return false;
                }
                return true;
            }
            
            internal bool DirectScalar(IPropertySymbol property) {
                return SourceCompiler.IsObjectScalar(property.Type) &&
                       SourceCompiler.Backing(property) != null && (property.GetMethod == null || !summaries.ContainsKey(property.GetMethod)) &&
                       (property.SetMethod == null || !summaries.ContainsKey(property.SetMethod));
            }
            
            // At a call boundary every internal field aliases the same
            // allocation unit as its factory call.
            private bool PropagateGraph() {
                int before = Owned.Count + Result.GraphFields.Count;
                Owned.UnionWith(Result.Sites);
                // Copies can preserve a reference after its original binding dies.
                // Keep the full reachable allocation unit in caller storage when
                // a value or a containing object can carry it out of this call.
                if (HasHolders && (SourceCompiler.HasReferences(method.Symbol.ReturnType) || SourceCompiler.IsObject(method.Symbol.ReturnType) ||
                                   IsStructConstructor || ClassConstructor)) {
                    foreach (IOperation site in Operations.Where(NeedsStorage)) {
                        if (!ScalarScratch(site)) {
                            Owned.Add(site);
                        }
                    }
                    // A scalar property initializer can trigger holder analysis
                    // without introducing a second allocation or an embedded alias.
                    bool singleRoot = Owned.Count == 1 && Owned.First() is IObjectCreationOperation { Constructor.IsImplicitlyDeclared: true } root &&
                                      Result.Sites.Contains(root) && IsDirectReturn(root) && SourceCompiler.IsObject(root.Type) &&
                                      SourceCompiler.Fields(root.Type!).All(field => SourceCompiler.IsObjectScalar(field.Type));
                    Result.EmbeddedStorage = Owned.Count != 0 && !singleRoot;
                }
                bool changed = false;
                foreach (IOperation op in Operations) {
                    IMethodSymbol? target = op is IInvocationOperation call ? call.TargetMethod : SourceCompiler.MemberTarget(op);
                    if (target != null && summaries.TryGetValue(target, out Origins? callee)) {
                        foreach (IFieldSymbol field in callee.GraphFields) {
                            changed |= Member(op, field).Sites.Add(op);
                            changed |= Binding(field).Sites.Add(op);
                        }
                        if (Owned.Contains(op)) {
                            Result.GraphFields.UnionWith(callee.GraphFields);
                        }
                    }
                    if (op is ISimpleAssignmentOperation { Target: IFieldReferenceOperation fieldRef } write && SourceCompiler.IsObject(fieldRef.Type)) {
                        Follow(Receiver(fieldRef), fieldRef.Field, Value(write.Value));
                    } else if (op is ISimpleAssignmentOperation setter && AutoStore(setter) is { } backing) {
                        Follow(SourceCompiler.Actual(setter, -1), backing, Value(setter.Value));
                    }
                }
                foreach (Capture capture in Captures) {
                    Follow(capture.Receiver, capture.Field, Source(capture));
                }
                return changed || before != Owned.Count + Result.GraphFields.Count;
                
                void Follow(IOperation? receiver, IFieldSymbol field, Origins value) {
                    if (!Value(receiver).Sites.Overlaps(Owned)) {
                        return;
                    }
                    foreach (int argument in value.Arguments) {
                        changed |= Result.BorrowedFields.Add((field, argument, null));
                    }
                    foreach (ReadPath path in value.Reads) {
                        if (path.Receiver is int root) {
                            changed |= Result.BorrowedFields.Add((field, root, path));
                        }
                    }
                    if (value.Sites.Count != 0) {
                        Result.GraphFields.Add(field);
                        Owned.UnionWith(value.Sites);
                    }
                }
            }
            
            private readonly HashSet<(int Receiver, IFieldSymbol Field, int? Source)> _writes = [ ];
            
            internal IFieldSymbol? AutoStore(ISimpleAssignmentOperation write) {
                return write.Target is IPropertyReferenceOperation property && SourceCompiler.IsObject(property.Type) &&
                       (property.Property.SetMethod == null || !summaries.ContainsKey(property.Property.SetMethod)) ?
                    SourceCompiler.Backing(property.Property) :
                    null;
            }
            
            // Summarize writes in terms of incoming identities (-1 denotes this).
            // Substitution at each call preserves identity through forwarding.
            internal bool SummarizeWrites() {
                int before = _writes.Count;
                foreach (ISimpleAssignmentOperation write in Operations.OfType<ISimpleAssignmentOperation>()) {
                    if (write.Target is IFieldReferenceOperation field && SourceCompiler.IsObject(field.Type)) {
                        Publish(Receiver(field), field.Field, write.Value);
                    } else if (AutoStore(write) is { } backing) {
                        Publish(SourceCompiler.Actual(write, -1), backing, write.Value);
                    }
                }
                foreach (Capture capture in Captures) {
                    if (capture.Path == null) {
                        Publish(capture.Receiver, capture.Field, capture.Source);
                    }
                }
                return before != _writes.Count;
            }
            
            internal bool Publish(IOperation? receiver, IFieldSymbol field, IOperation? source) {
                Origins targets = Value(receiver);
                Origins inputs = Value(source);
                if (targets.Arguments.Count == 0 || !Incoming(targets) || !Incoming(inputs) || inputs.Arguments.Count == 0 && !inputs.Null) {
                    return false;
                }
                // A conditional alias can denote several incoming objects. Keep
                // every possible edge, even if that loses branch correlation.
                foreach (int destination in targets.Arguments) {
                    if (inputs.Null) {
                        _writes.Add((destination, field, null));
                    }
                    foreach (int input in inputs.Arguments) {
                        _writes.Add((destination, field, input));
                    }
                }
                return true;
                
                static bool Incoming(Origins value) {
                    return !value.Unknown && !value.Interior && !value.Static && value.Sites.Count == 0 && value.Reads.Count == 0;
                }
            }
            
            internal void BindCaptures(Dictionary<IMethodSymbol, Flow> flows, DispatchPlan dispatch) {
                Captures.Clear();
                foreach (IOperation op in Operations) {
                    IMethodSymbol? callee = op switch {
                        IInvocationOperation call => call.TargetMethod,
                        IObjectCreationOperation creation => creation.Constructor,
                        ISimpleAssignmentOperation { Target: IPropertyReferenceOperation property } when property.Property.RefKind == RefKind.None => property.Property.SetMethod,
                        ICompoundAssignmentOperation or IIncrementOrDecrementOperation => null,
                        _ => SourceCompiler.MemberTarget(op)
                    };
                    if (callee == null) {
                        continue;
                    }
                    IOperation site = op is ISimpleAssignmentOperation assignment ? assignment.Target : op;
                    foreach (IMethodSymbol implementation in dispatch.Targets(site, callee)) {
                        if (!flows.TryGetValue(implementation, out Flow? target)) {
                            continue;
                        }
                        if (implementation.MethodKind == MethodKind.PropertyGet && target.Automatic is { } fieldRead && SourceCompiler.IsObject(fieldRead.Type)) {
                            if (!_automaticReads.TryGetValue(op, out HashSet<IFieldSymbol>? fields)) {
                                _automaticReads.Add(op, fields = new(SymbolEqualityComparer.Default));
                            }
                            fields.Add(fieldRead);
                        }
                        if (op is IObjectCreationOperation && target.HasHolders) {
                            HasHolders = true;
                        }
                        foreach ((int receiver, IFieldSymbol field, int? source) in target._writes) {
                            Captures.Add(new(op, Actual(receiver), field, source.HasValue ? Actual(source.Value) : null));
                        }
                        
                        // References embedded in the result have to remain live at the
                        // caller, even when it only retains the parent or forwards it.
                        foreach ((IFieldSymbol field, int argument, ReadPath? path) in target.Result.BorrowedFields) {
                            Captures.Add(new(op, op, field, Actual(argument), path));
                        }
                    }
                    IOperation Actual(int ordinal) {
                        return SourceCompiler.Actual(op, ordinal);
                    }
                }
            }
            
            private Origins Member(IOperation site, IFieldSymbol field) {
                if (!_members.TryGetValue(site, out Dictionary<IFieldSymbol, Origins>? fields)) {
                    _members.Add(site, fields = new(SymbolEqualityComparer.Default));
                }
                if (!fields.TryGetValue(field, out Origins? value)) {
                    fields.Add(field, value = new());
                }
                return value;
            }
            
            // A frame object stays live throughout the call. Forwarding the
            // result slot is safe only if the entire borrowed graph is disjoint
            // from that slot, including fields filled through other calls.
            internal bool CanBorrowAcrossForward(IOperation value) {
                Origins root = Value(value);
                if (root.Unknown || root.Reads.Any(path => path.Receiver == null)) {
                    return false;
                }
                if (root.Sites.Count == 0) {
                    return root.Reads.Count != 0 || !root.Interior && (root.Static || root.Null || root.Arguments.Count != 0);
                }
                HashSet<IOperation> visited = [ ];
                Stack<IOperation> pending = new(root.Sites);
                while (pending.TryPop(out IOperation? site)) {
                    if (!visited.Add(site)) {
                        continue;
                    }
                    if (Owned.Contains(site)) {
                        return false;
                    }
                    // A nested factory represents all interior nodes by its
                    // call site, including fields declared on different classes.
                    if (!_members.TryGetValue(site, out Dictionary<IFieldSymbol, Origins>? fields)) {
                        continue;
                    }
                    foreach (Origins child in fields.Values) {
                        if (child.Unknown || child.Reads.Any(path => path.Receiver == null)) {
                            return false;
                        }
                        foreach (IOperation next in child.Sites) {
                            pending.Push(next);
                        }
                    }
                }
                return true;
            }
            
            internal bool OnlyLocalSite(ILocalSymbol root, IOperation site) {
                Origins value = Binding(root);
                return !value.Unknown && !value.Static && !value.Interior && value.Arguments.Count == 0 &&
                       value.Reads.Count == 0 && value.Sites.SetEquals([ site ]);
            }
            
            internal Origins Source(Capture capture) {
                return Resolve(Value(capture.Source), capture.Path, capture.Call);
            }
            
            private Origins Resolve(Origins root, ReadPath? path, IOperation call) {
                // Bind the first step to this call, retaining the distinct
                // inner call sites for subsequent steps. The set of pairs
                // (read, call) is finite even across recursive summaries.
                return path == null ? root : ReadMember(Resolve(root, path.Parent, call), path.Read, path.Parent == null ? call : path.Via, path.Field);
            }
            
            private bool WriteMember(IOperation? receiver, IFieldSymbol field, Origins value) {
                bool changed = Binding(field).Merge(value);
                foreach (IOperation site in Value(receiver).Sites) {
                    changed |= Member(site, field).Merge(value);
                }
                return changed;
            }
            
            // A formal may alias another formal but cannot alias an unrelated
            // allocation in this invocation. Only published writes can affect it.
            private Origins ReadMember(Origins receiver, IOperation read, IOperation? via = null, IFieldSymbol? backing = null) {
                IFieldSymbol field = backing ?? (read is IFieldReferenceOperation member ?
                    member.Field :
                    SourceCompiler.Backing(((IPropertyReferenceOperation) read).Property)!);
                Origins value = new() {
                    Interior = true, Null = true
                };
                foreach (IOperation site in receiver.Sites) {
                    value.Merge(Member(site, field));
                }
                foreach (int argument in receiver.Arguments) {
                    value.Reads.Add(new(argument, read, field, Via: via));
                }
                foreach (ReadPath path in receiver.Reads) {
                    value.Reads.Add(path.Append(read, field, via));
                }
                if (receiver.Unknown) {
                    value.Reads.Add(new(null, read, field));
                }
                if (value.Reads.Any(path => path.Receiver == null)) {
                    value.Merge(Binding(field));
                } else if (value.Reads.Count != 0) {
                    foreach ((_, IFieldSymbol written, int? input) in _writes) {
                        if (input.HasValue && SymbolEqualityComparer.Default.Equals(written, field)) {
                            value.Arguments.Add(input.Value);
                        }
                    }
                }
                return value;
            }
            
            internal Origins Value(IOperation? op) {
                if (op == null || op.ConstantValue is { HasValue: true, Value: null }) {
                    return new() {
                        Null = true
                    };
                }
                switch (op) {
                    case IObjectCreationOperation:
                        return new() {
                            Sites = {
                                op
                            }
                        };
                    case IInstanceReferenceOperation:
                        return new() {
                            Arguments = {
                                -1
                            }
                        };
                    case IFieldReferenceOperation field:
                        if (field.Field.IsStatic) {
                            return new() {
                                Static = true
                            };
                        }
                        // An exclusively initialized field can name a fresh child
                        // directly. Preserve the child's origin across factory calls.
                        if (SourceCompiler.IsObject(field.Instance?.Type) && SourceCompiler.IsObject(field.Type) &&
                            InitialSource(field) is { } source && ConstructionValue(source) is IObjectCreationOperation child) {
                            return new() {
                                Sites = {
                                    child
                                }
                            };
                        }
                        return ReadMember(Value(Receiver(field)), field);
                    case ILocalReferenceOperation l:
                        return _reads.TryGetValue(l.Syntax, out Origins? local) ? local : Binding(l.Local);
                    case IParameterReferenceOperation p:
                        return _reads.TryGetValue(p.Syntax, out Origins? parameter) ? parameter : Binding(p.Parameter);
                    case IConditionalOperation c:
                        Origins choice = new();
                        choice.Merge(Value(c.WhenTrue));
                        choice.Merge(Value(c.WhenFalse));
                        return choice;
                    case ISimpleAssignmentOperation a:
                        return Value(a.Value);
                    case IParenthesizedOperation p:
                        return Value(p.Operand);
                    case IConversionOperation c when c.Conversion.IsIdentity || c.Conversion is { IsImplicit: true, IsReference: true } || c.IsImplicit && (c.Operand is IConditionalOperation && c.OperatorMethod == null || c.Operand is IObjectCreationOperation && SymbolEqualityComparer.Default.Equals(c.Operand.Type, c.Type)):
                        return Value(c.Operand);
                    case not null when op is not (ICompoundAssignmentOperation or IIncrementOrDecrementOperation) &&
                                       SourceCompiler.MemberTarget(op) is { } member && summaries.TryGetValue(member, out Origins? returned):
                        return CallResult(op, returned);
                    case IPropertyReferenceOperation property when SourceCompiler.Backing(property.Property) != null:
                        return ReadMember(Value(property.Instance), property);
                    case IPropertyReferenceOperation:
                        return new() {
                            Interior = true, Null = true
                        };
                    case IInvocationOperation call when SourceCompiler.IsStruct(call.Type):
                        return new() {
                            Sites = {
                                call
                            }
                        };
                    case IDefaultValueOperation when SourceCompiler.IsStruct(op.Type):
                        return new() {
                            Null = true
                        };
                    case IInvocationOperation call when summaries.TryGetValue(call.TargetMethod, out Origins? result):
                        return CallResult(call, result);
                    default:
                        return new() {
                            Interior = true, Null = true, Unknown = true
                        };
                }
            }
            
            private Origins CallResult(IOperation site, Origins result) {
                Origins Actual(int ordinal) {
                    return Value(SourceCompiler.Actual(site, ordinal));
                }
                Origins actual = new() {
                    Static = result.Static, Null = result.Null, Interior = result.Interior, Unknown = result.Unknown
                };
                if (_automaticReads.TryGetValue(site, out HashSet<IFieldSymbol>? fields)) {
                    foreach (IFieldSymbol field in fields) {
                        actual.Merge(ReadMember(Actual(-1), site, backing: field));
                    }
                }
                foreach (ReadPath path in result.Reads) {
                    actual.Merge(Resolve(path.Receiver.HasValue ?
                        Actual(path.Receiver.Value) :
                        new() {
                            Unknown = true
                        }, path, site));
                }
                if (result.Sites.Count != 0 || result.EmbeddedStorage) {
                    actual.Sites.Add(site);
                }
                foreach (int index in result.Arguments) {
                    actual.Merge(Actual(index));
                }
                return actual;
            }
            
            private Origins Binding(ISymbol symbol) {
                if (!_bindings.TryGetValue(symbol, out Origins? value)) {
                    value = new();
                    if (symbol is IParameterSymbol p) {
                        value.Arguments.Add(p.Ordinal);
                    }
                    _bindings.Add(symbol, value);
                }
                return value;
            }
            
            internal bool Propagate() {
                bool changed = false;
                foreach ((Origins read, ISymbol symbol) in _fallbacks) {
                    changed |= read.Merge(Binding(symbol));
                }
                foreach ((Origins read, IOperation source) in _reaching) {
                    changed |= read.Merge(Value(source));
                }
                foreach (Capture edge in Captures) {
                    changed |= WriteMember(edge.Receiver, edge.Field, Source(edge));
                }
                foreach (IOperation op in Operations) {
                    if (op is IVariableDeclaratorOperation v && (SourceCompiler.IsObject(v.Symbol.Type) || SourceCompiler.HasReferences(v.Symbol.Type)) && v.GetVariableInitializer() is { } init) {
                        changed |= Binding(v.Symbol).Merge(Value(init.Value));
                    } else if (op is ISimpleAssignmentOperation a && (SourceCompiler.IsObject(a.Type) || SourceCompiler.HasReferences(a.Type)) && BindingSymbol(a.Target) is { } target) {
                        changed |= Binding(target).Merge(Value(a.Value));
                    } else if (op is ISimpleAssignmentOperation { Target: IFieldReferenceOperation member } store && (SourceCompiler.IsObject(member.Type) || SourceCompiler.HasReferences(member.Type))) {
                        changed |= WriteMember(Receiver(member), member.Field, Value(store.Value));
                    } else if (op is ISimpleAssignmentOperation setter && AutoStore(setter) is { } backing) {
                        changed |= WriteMember(SourceCompiler.Actual(setter, -1), backing, Value(setter.Value));
                    } else if (op is IReturnOperation ret && SourceCompiler.IsObject(method.Symbol.ReturnType)) {
                        changed |= Result.Merge(Value(ret.ReturnedValue));
                    }
                }
                return PropagateGraph() | changed;
            }
            
            // A complete value copy preserves a definitely initialized field.
            // Walk back through value copies to the write that initialized this
            // field. A class holder also requires exclusive access to its fields.
            private IOperation? InitialSource(IFieldReferenceOperation read) {
                IOperation? value = read.Instance;
                bool reference = SourceCompiler.IsObject(value?.Type);
                HashSet<ILocalSymbol> visited = new(SymbolEqualityComparer.Default);
                while (value is ILocalReferenceOperation local && local.Local.RefKind == RefKind.None && visited.Add(local.Local)) {
                    IOperation? source = null;
                    ISimpleAssignmentOperation? initialization = null;
                    foreach (IOperation op in Operations) {
                        if (op is IVariableDeclaratorOperation declaration && SymbolEqualityComparer.Default.Equals(declaration.Symbol, local.Local)) {
                            source = declaration.GetVariableInitializer()?.Value;
                        }
                        if (op is not ILocalReferenceOperation use || !SymbolEqualityComparer.Default.Equals(use.Local, local.Local)) {
                            continue;
                        }
                        if (!reference && use.Parent is IVariableInitializerOperation { Parent: IVariableDeclaratorOperation { Symbol.RefKind: RefKind.None } } or IReturnOperation or IArgumentOperation { Parameter.RefKind: RefKind.None }) {
                            continue;
                        }
                        if (!reference && use.Parent is IFieldReferenceOperation member && SymbolEqualityComparer.Default.Equals(member.Field, read.Field) &&
                            member.Parent is ISimpleAssignmentOperation { Parent: IExpressionStatementOperation { Parent: IBlockOperation block } statement } store &&
                            store.Target == member && initialization == null && block.Syntax.Span.Contains(local.Syntax.Span) && statement.Syntax.Span.End <= local.Syntax.SpanStart) {
                            initialization = store;
                            continue;
                        }
                        if (use.Parent is not IFieldReferenceOperation field ||
                            field.Parent is IAssignmentOperation assignment && assignment.Target == field ||
                            field.Parent is IIncrementOrDecrementOperation ||
                            field.Parent is IArgumentOperation { Parameter.RefKind: not RefKind.None } or IAddressOfOperation or IVariableInitializerOperation { Parent: IVariableDeclaratorOperation { Symbol.RefKind: not RefKind.None } }) {
                            return null;
                        }
                    }
                    if (initialization != null) {
                        return initialization.Value;
                    }
                    value = source;
                }
                if (value == null || ConstructionValue(value) is not IObjectCreationOperation { Initializer: { } initializer } creation ||
                    reference && (creation.Constructor == null || summaries.ContainsKey(creation.Constructor) ||
                                  initializer.Initializers.Any(op => op is not ISimpleAssignmentOperation { Target: IFieldReferenceOperation }))) {
                    return null;
                }
                foreach (ISimpleAssignmentOperation write in initializer.Initializers.OfType<ISimpleAssignmentOperation>()) {
                    if (write.Target is IFieldReferenceOperation target && SymbolEqualityComparer.Default.Equals(target.Field, read.Field)) {
                        return write.Value;
                    }
                }
                return null;
            }
            
            private HashSet<SyntaxNode>? _guarded;
            private readonly HashSet<int> _nullableInputs = [ ];
            
            internal bool Unproven(IOperation value) {
                if (value is IConditionalOperation { IsRef: false, WhenFalse: { } other } choice) {
                    return Unproven(choice.WhenTrue) || Unproven(other);
                }
                return MayBeNull(value) && !(_guarded ??= NonNullUses(Graph, Definitions, summaries)).Contains(value.Syntax);
            }
            
            // Internal class parameters have no native entry points. Propagate
            // possible nulls from actual arguments, including recursive calls.
            internal bool PropagateNullInputs(Dictionary<IMethodSymbol, Flow> flows, DispatchPlan dispatch) {
                bool changed = false;
                foreach (IArgumentOperation argument in Operations.OfType<IArgumentOperation>()) {
                    if (argument.Parameter is { ContainingSymbol: IMethodSymbol target } parameter && SourceCompiler.IsObject(parameter.Type) &&
                        Unproven(argument.Value)) {
                        foreach (IMethodSymbol implementation in dispatch.Targets(argument.Parent!, target)) {
                            if (flows.TryGetValue(implementation, out Flow? callee)) {
                                changed |= callee._nullableInputs.Add(parameter.Ordinal);
                            }
                        }
                    }
                }
                return changed;
            }
            
            internal bool MayBeNull(IOperation op) {
                if (op is IFieldReferenceOperation field && field.Instance != null && InitialSource(field) is { } expression) {
                    Origins input = Value(expression);
                    if (!input.Unknown && !input.Null && !input.Interior && input.Arguments.Count == 0 &&
                        (input.Static || input.Sites.Count != 0 && input.Sites.All(site => site is IObjectCreationOperation))) {
                        return false;
                    }
                }
                Origins v = Value(op);
                return v.Null || v.Interior || v.Unknown || v.Arguments.Any(i => i >= 0 && (_nullableInputs.Contains(i) || method.Symbol.Parameters[i].NullableAnnotation == NullableAnnotation.Annotated));
            }
            
        }
        
        private static IOperation? Receiver(IFieldReferenceOperation field) {
            return field.Instance is IInstanceReferenceOperation { ReferenceKind: InstanceReferenceKind.ImplicitReceiver } ? field.Parent?.Parent?.Parent : field.Instance;
        }
        
        internal static ISymbol? BindingSymbol(IOperation op) {
            return Unwrap(op) switch {
                ILocalReferenceOperation l => l.Local,
                IParameterReferenceOperation p => p.Parameter,
                _ => null
            };
        }
        
        internal sealed record Callback(IMethodSymbol Method, IOperation? Instance, IMethodSymbol[]? Alternatives = null, IMethodSymbol? Slot = null) {
            
            internal IEnumerable<IMethodSymbol> Targets => Alternatives ?? [ Method ];
            internal bool Rebound;
            
        }
        
        internal readonly Dictionary<ILocalSymbol, Callback> CallbackBindings = new(SymbolEqualityComparer.Default);
        internal sealed record Worker(Callback Entry, HashSet<IInvocationOperation> Starts, List<IOperation> Concurrent);
        internal readonly List<Worker> Workers = [ ];
        internal readonly Dictionary<IInvocationOperation, Worker> ThreadCalls = [ ];
        internal readonly HashSet<ILocalSymbol> Elided = new(SymbolEqualityComparer.Default);
        internal readonly Dictionary<IInvocationOperation, Callback> DirectCalls = [ ];
        internal readonly Dictionary<IPropertyReferenceOperation, bool> Liveness = [ ];
        internal readonly HashSet<ILockOperation> PrivateLocks = [ ];
        private readonly Dictionary<ILocalSymbol, ILocalSymbol> _receiverRoots = new(SymbolEqualityComparer.Default);
        
        internal ILocalSymbol ReceiverRoot(ILocalSymbol local) {
            return _receiverRoots.GetValueOrDefault(local, local);
        }
        
        internal readonly HashSet<IInvocationOperation> MonitorCalls = [ ];
        internal readonly HashSet<ILocalSymbol> MonitorRoots = new(SymbolEqualityComparer.Default);
        internal readonly Dictionary<IOperation, IOperation> Monitors = [ ];
        internal bool MonitoredEntry, WaitingEntry, ElideNotifications, JoinForwarder;
        internal readonly HashSet<ILocalSymbol> WaitRoots = new(SymbolEqualityComparer.Default);
        
        // Effects are keyed by field identity. Different aliases of the same graph
        // may reach the same field. Plain reads can overlap only other reads.
        private sealed class Effects {
            
            internal readonly HashSet<IFieldSymbol> Reads = new(SymbolEqualityComparer.Default);
            internal readonly HashSet<IFieldSymbol> Writes = new(SymbolEqualityComparer.Default);
            internal readonly HashSet<IFieldSymbol> Protected = new(SymbolEqualityComparer.Default);
            internal readonly HashSet<IFieldSymbol> Atomic = new(SymbolEqualityComparer.Default);
            
            private bool OutsideMonitor(Effects other) {
                return Protected.Overlaps(other.Reads) || Protected.Overlaps(other.Writes) || Protected.Overlaps(other.Atomic);
            }
            
            internal bool Conflicts(Effects other) {
                return OutsideMonitor(other) || other.OutsideMonitor(this) || Writes.Overlaps(other.Writes) || Writes.Overlaps(other.Reads) || Reads.Overlaps(other.Writes) ||
                       Atomic.Overlaps(other.Reads) || Atomic.Overlaps(other.Writes) || other.Atomic.Overlaps(Reads) || other.Atomic.Overlaps(Writes);
            }
            
        }
        
        // A lambda that only forwards to a static source method has no
        // environment, argument evaluation or separate callable identity.
        private static Callback? ResolveCallback(IOperation? target, DispatchPlan dispatch) {
            if (target is IMethodReferenceOperation method) {
                IMethodSymbol[] targets = dispatch.Targets(method, method.Method);
                if (targets.Any(t => t.IsAbstract) || targets.Length > 1 && !method.Method.ReturnsVoid) {
                    throw CompilationError.At(method.Syntax, "A fixed worker requires a unique concrete callback.", "CCSC1004");
                }
                return new(targets[0], method.Instance, targets.Length > 1 ? targets : null, method.Method);
            }
            if (target is IAnonymousFunctionOperation {
                    Symbol: { IsAsync: false, Parameters.Length: 0, ReturnsVoid: true },
                    Body.Operations: [ IExpressionStatementOperation { Operation: IInvocationOperation { Instance: null, Arguments.Length: 0 } call }, IReturnOperation { IsImplicit: true } ]
                } &&
                call.TargetMethod is { IsStatic: true, IsExtern: false, ReturnsVoid: true, Parameters.Length: 0, MethodKind: MethodKind.Ordinary } &&
                call.TargetMethod.DeclaringSyntaxReferences.Length != 0) {
                return new(call.TargetMethod, null);
            }
            return null;
        }
        
        private static bool LeavesScope(IBranchOperation branch, IOperation scope) {
            for (IOperation? part = branch; part != null && part != scope.Parent; part = part.Parent) {
                if (part is ILoopOperation loop && (SymbolEqualityComparer.Default.Equals(loop.ExitLabel, branch.Target) ||
                                                    SymbolEqualityComparer.Default.Equals(loop.ContinueLabel, branch.Target))) {
                    return false;
                }
            }
            return true;
        }
        
        private static bool InfiniteJoin(IInvocationOperation call) {
            return call.TargetMethod.Name == "Join" && (call.Arguments.Length == 0 || call.Arguments is [ { Value.ConstantValue.Value: -1 } ]) &&
                   SourceCompiler.IsThreadingType(call.TargetMethod.ContainingType, "Thread", call.SemanticModel!.Compilation);
        }
        
        private static void PlanExecution(SourceMethod method, Flow flow, ObjectPlan plan, HashSet<IMethodSymbol> joinForwarders, DispatchPlan dispatch) {
            if (method.Body == null) {
                return;
            }
            Compilation compilation = method.Body.SemanticModel!.Compilation;
            // Follow only immutable, by-value copies. The declaring slot must
            // remain the same through publication, Wait and the final Join.
            HashSet<ISymbol> rebound = new(SymbolEqualityComparer.Default);
            foreach (IOperation operation in flow.Operations) {
                if (operation is IAssignmentOperation write && BindingSymbol(write.Target) is { } target) {
                    rebound.Add(target);
                } else if (operation is IIncrementOrDecrementOperation update && BindingSymbol(update.Target) is { } updated) {
                    rebound.Add(updated);
                }
            }
            foreach (IVariableDeclaratorOperation variable in flow.Operations.OfType<IVariableDeclaratorOperation>()) {
                if (variable.Symbol.RefKind == RefKind.None && SourceCompiler.IsObject(variable.Symbol.Type) &&
                    variable.GetVariableInitializer()?.Value is { } input && Operand(input) is ILocalReferenceOperation { Local.RefKind: RefKind.None } source &&
                    !rebound.Contains(variable.Symbol) && !rebound.Contains(source.Local)) {
                    plan._receiverRoots[variable.Symbol] = plan.ReceiverRoot(source.Local);
                }
            }
            HashSet<ILocalReferenceOperation> identities = [ ];
            foreach (IBinaryOperation binary in flow.Operations.OfType<IBinaryOperation>()) {
                if (binary.OperatorMethod != null || binary.OperatorKind is not (BinaryOperatorKind.Equals or BinaryOperatorKind.NotEquals)) {
                    continue;
                }
                IOperation left = Operand(binary.LeftOperand), right = Operand(binary.RightOperand);
                if (left is ILocalReferenceOperation a && right is ILocalReferenceOperation b &&
                    SourceCompiler.IsThreadingType(a.Type, "Thread", compilation) && SourceCompiler.IsThreadingType(b.Type, "Thread", compilation)) {
                    identities.Add(a);
                    identities.Add(b);
                    plan.IdentityResults[binary] = SymbolEqualityComparer.Default.Equals(a.Local, b.Local) == (binary.OperatorKind == BinaryOperatorKind.Equals);
                } else if (Current(left) && Current(right)) {
                    plan.IdentityResults[binary] = binary.OperatorKind == BinaryOperatorKind.Equals;
                } else if ((Current(left) ? right : Current(right) ? left : null) is ILocalReferenceOperation local &&
                           SourceCompiler.IsThreadingType(local.Type, "Thread", compilation)) {
                    // Only freshly constructed workers are admitted below. The
                    // creating thread is distinct even before Start or after Join.
                    identities.Add(local);
                    plan.IdentityResults[binary] = binary.OperatorKind == BinaryOperatorKind.NotEquals;
                }
            }
            
            static IOperation Operand(IOperation op) {
                return op is IConversionOperation { IsImplicit: true, Conversion.IsReference: true } cast ? cast.Operand : op;
            }
            
            bool Current(IOperation op) {
                return op is IPropertyReferenceOperation { Property: { Name: "CurrentThread", IsStatic: true } } property &&
                       SourceCompiler.IsThreadingType(property.Property.ContainingType, "Thread", compilation);
            }
            
            foreach (IPropertyReferenceOperation property in flow.Operations.OfType<IPropertyReferenceOperation>()) {
                if (property.Property.Name == "IsAlive" && CurrentThreadReceiver(property) && Current(property.Instance!)) {
                    plan.Liveness.Add(property, true);
                }
            }
            
            bool CurrentThreadReceiver(IPropertyReferenceOperation property) {
                return SourceCompiler.IsThreadingType(property.Property.ContainingType, "Thread", compilation);
            }
            
            Dictionary<ILocalSymbol, Callback> delegates = new(SymbolEqualityComparer.Default);
            foreach (IVariableDeclaratorOperation variable in flow.Operations.OfType<IVariableDeclaratorOperation>()) {
                ITypeSymbol type = variable.Symbol.Type;
                if (type.TypeKind == TypeKind.Delegate && (SourceCompiler.IsThreadingType(type, "ThreadStart", compilation) ||
                                                           type.DeclaringSyntaxReferences.Length == 0 && (SymbolEqualityComparer.Default.Equals(type, compilation.GetTypeByMetadataName("System.Action")) ||
                                                                                                          SymbolEqualityComparer.Default.Equals(type.OriginalDefinition, compilation.GetTypeByMetadataName("System.Func`1")))) &&
                    variable.GetVariableInitializer()?.Value is IDelegateCreationOperation creation && ResolveCallback(creation.Target, dispatch) is { } direct &&
                    direct.Method is { IsExtern: false, Parameters.Length: 0, RefKind: RefKind.None, MethodKind: MethodKind.Ordinary } &&
                    (direct.Method.ReturnsVoid || SourceCompiler.IsObjectScalar(direct.Method.ReturnType)) &&
                    direct.Method.DeclaringSyntaxReferences.Length != 0) {
                    ValidateReceiver(direct, variable.Symbol);
                    delegates.Add(variable.Symbol, direct);
                    foreach (ILocalReferenceOperation use in flow.Operations.OfType<ILocalReferenceOperation>()) {
                        if (!SymbolEqualityComparer.Default.Equals(use.Local, variable.Symbol) ||
                            use.Parent is IArgumentOperation { Parent: IObjectCreationOperation construction } &&
                            SourceCompiler.IsThreadingType(construction.Type, "Thread", compilation)) {
                            continue;
                        }
                        if (use.Parent is not IInvocationOperation { TargetMethod.MethodKind: MethodKind.DelegateInvoke } invoke || invoke.Instance != use) {
                            throw CompilationError.At(use.Syntax, "A fixed callback may only be called directly or supplied to a compatible worker.", "CCSC1004");
                        }
                        plan.DirectCalls.Add(invoke, direct);
                    }
                    plan.Elided.Add(variable.Symbol);
                    continue;
                }
                if (!SourceCompiler.IsThreadingType(variable.Symbol.Type, "Thread", compilation)) {
                    continue;
                }
                IOperation? initializer = variable.GetVariableInitializer()?.Value;
                if (initializer is IConversionOperation { IsImplicit: true, OperatorMethod: null, Operand: IObjectCreationOperation constructed } &&
                    SymbolEqualityComparer.Default.Equals(constructed.Type, variable.Symbol.Type)) {
                    initializer = constructed;
                }
                Callback? entry = initializer is IObjectCreationOperation { Initializer: null, Arguments: [ { } argument ] } &&
                                  SourceCompiler.IsThreadingType(argument.Parameter?.Type, "ThreadStart", compilation) ?
                    argument.Value switch {
                        IDelegateCreationOperation callback => ResolveCallback(callback.Target, dispatch),
                        ILocalReferenceOperation local => delegates.GetValueOrDefault(local.Local),
                        _ => null
                    } :
                    null;
                if (variable.Symbol.RefKind != RefKind.None || entry == null ||
                    entry.Method is not { ReturnsVoid: true, Parameters.Length: 0, MethodKind: MethodKind.Ordinary or MethodKind.ExplicitInterfaceImplementation, IsExtern: false } ||
                    entry.Method.DeclaringSyntaxReferences.Length == 0 || variable.Parent?.Parent?.Parent is not IBlockOperation block) {
                    throw CompilationError.At(variable.Syntax, "Thread requires a local declaration and a source ThreadStart method group.", "CCSC1004");
                }
                ValidateReceiver(entry, variable.Symbol);
                HashSet<IInvocationOperation> starts = [ ];
                HashSet<IInvocationOperation> joins = [ ];
                foreach (ILocalReferenceOperation use in flow.Operations.OfType<ILocalReferenceOperation>()) {
                    if (!SymbolEqualityComparer.Default.Equals(use.Local, variable.Symbol) || identities.Contains(use)) {
                        continue;
                    }
                    if (use.Parent is IPropertyReferenceOperation { Property.Name: "IsAlive" } property && CurrentThreadReceiver(property)) {
                        plan.Liveness.Add(property, false);
                        continue;
                    }
                    bool forwarded = use.Parent is IArgumentOperation { Parent: IInvocationOperation helper } && joinForwarders.Contains(helper.TargetMethod);
                    if ((forwarded ? use.Parent!.Parent : use.Parent) is not IInvocationOperation { Parent: IExpressionStatementOperation statement } call ||
                        !forwarded && (call.Instance != use || !(InfiniteJoin(call) || call.TargetMethod.Name == "Start" &&
                            call.Arguments.Length == 0 && SourceCompiler.IsThreadingType(call.TargetMethod.ContainingType, "Thread", compilation)))) {
                        throw CompilationError.At(use.Syntax, "A thread cannot escape. Expected a direct Start or infinite Join.", "CCSC1004");
                    }
                    for (IOperation? path = statement; path != block; path = path.Parent) {
                        if (path == null || path != statement && path is not (IBlockOperation or IConditionalOperation { Type: null })) {
                            throw CompilationError.At(call.Syntax, "Start and Join cannot cross a loop or an unsupported control boundary.", "CCSC1004");
                        }
                    }
                    if (forwarded || InfiniteJoin(call)) {
                        joins.Add(call);
                    } else {
                        starts.Add(call);
                    }
                }
                if (starts.Count == 0 || joins.Count == 0) {
                    throw CompilationError.At(variable.Syntax, "A worker must start and join before leaving its block.", "CCSC1004");
                }
                
                // Each bit denotes a possible state on entry to the next statement.
                // A handle may only be consumed where Start dominates on every path.
                const int FRESH = 1, RUNNING = 2, JOINED = 4;
                List<IOperation> concurrent = [ ];
                if ((Visit(block, FRESH) & RUNNING) != 0) {
                    throw CompilationError.At(variable.Syntax, "A running worker may leave its scope without Join.", "CCSC1004");
                }
                Worker worker = new(entry, starts, concurrent);
                plan.Workers.Add(worker);
                plan.Elided.Add(variable.Symbol);
                foreach (IInvocationOperation operation in starts.Concat(joins)) {
                    plan.ThreadCalls.Add(operation, worker);
                }
                
                int Visit(IOperation? op, int states) {
                    if (op == null) {
                        return states;
                    }
                    if (op is IExpressionStatementOperation { Operation: IInvocationOperation start } && starts.Contains(start)) {
                        if (states != FRESH) {
                            throw CompilationError.At(op.Syntax, "Start requires a fresh thread.", "CCSC1004");
                        }
                        return RUNNING;
                    }
                    if (op is IExpressionStatementOperation { Operation: IInvocationOperation call } && joins.Contains(call)) {
                        if (states != RUNNING) {
                            throw CompilationError.At(op.Syntax, "Join requires exactly one preceding Start on every path.", "CCSC1004");
                        }
                        return JOINED;
                    }
                    // Even a branch without a thread call can terminate a fresh
                    // path. It must not contribute a phantom handle at a merge.
                    if (op is IBlockOperation or IConditionalOperation { Type: null }) {
                        if (op is IConditionalOperation branch) {
                            Visit(branch.Condition, states);
                            return Visit(branch.WhenTrue, states) | Visit(branch.WhenFalse, states);
                        }
                        foreach (IOperation child in op.ChildOperations) {
                            states = Visit(child, states);
                        }
                    } else if ((states & RUNNING) != 0) {
                        foreach (IOperation part in op.DescendantsAndSelf()) {
                            if (part is IReturnOperation || part is IBranchOperation jump && LeavesScope(jump, op)) {
                                throw CompilationError.At(part.Syntax, "Control may leave a running worker without Join.", "CCSC1004");
                            }
                            if (part is IPropertyReferenceOperation { Property.Name: "IsAlive", Instance: ILocalReferenceOperation subject } && SymbolEqualityComparer.Default.Equals(subject.Local, variable.Symbol)) {
                                throw CompilationError.At(part.Syntax, "Cannot infer thread liveness between Start and Join.", "CCSC1004");
                            }
                            concurrent.Add(part);
                        }
                    }
                    return op is IReturnOperation or IBranchOperation ? 0 : states;
                }
            }
            
            void ValidateReceiver(Callback entry, ILocalSymbol binding) {
                if (entry.Instance != null) {
                    Origins origin = flow.Value(entry.Instance);
                    if (entry.Instance is ILocalReferenceOperation local && SourceCompiler.IsObject(local.Type) &&
                        !origin.Unknown && !origin.Null && !origin.Interior && !origin.Static && origin.Reads.Count == 0 && origin.Arguments.Count == 0 &&
                        origin.Sites.Count > 0 && origin.Sites.All(s => s is IObjectCreationOperation && plan.FrameSites.Contains(s) && EnclosingLoop(s) == null) &&
                        plan.Regions.Count == 0 && plan.Domains.Count == 0 && plan.Received.Count == 0 && plan.FixedResults.Count == 0 &&
                        (entry.Alternatives != null || rebound.Contains(local.Local))) {
                        entry.Rebound = rebound.Contains(local.Local);
                        if (!plan.CallbackBindings.ContainsValue(entry)) {
                            plan.CallbackBindings.Add(binding, entry);
                        }
                        return;
                    }
                    if (entry.Instance is not ILocalReferenceOperation receiver || !SourceCompiler.IsObject(receiver.Type) || origin.Unknown || origin.Null || origin.Interior || origin.Static ||
                        origin.Reads.Count != 0 || origin.Arguments.Count != 0 || origin.Sites.Count != 1 ||
                        origin.Sites.First() is not IObjectCreationOperation site ||
                        (site.Parent is IConversionOperation { IsImplicit: true, Conversion.IsReference: true } upcast ? upcast.Parent : ConstructionParent(site))
                        is not IVariableInitializerOperation { Parent: IVariableDeclaratorOperation root } ||
                        !SymbolEqualityComparer.Default.Equals(root.Symbol, plan.ReceiverRoot(receiver.Local)) || rebound.Contains(root.Symbol) ||
                        !plan.FrameSites.Contains(site) || plan.Regions.Count != 0 || plan.Domains.Count != 0 || plan.Received.Count != 0 || plan.FixedResults.Count != 0) {
                        throw CompilationError.At(entry.Instance.Syntax, "A worker receiver requires a stable, non-null frame root with no independently retiring storage.", "CCSC1002");
                    }
                }
            }
        }
        
        // A synchronized worker receives the address of the caller's stable
        // receiver slot. Only that slot has an adjacent native lock word.
        private static HashSet<IOperation> PlanMonitors(Dictionary<IMethodSymbol, ObjectPlan> plans, Dictionary<IMethodSymbol, Flow> flows, DispatchPlan dispatch) {
            HashSet<IOperation> guarded = [ ];
            foreach ((IMethodSymbol method, Flow flow) in flows) {
                ObjectPlan plan = plans[method];
                // Process acquisitions in source order. An explicit Enter
                // can enclose lexical locks just as another lock can.
                foreach (IOperation acquisition in flow.Operations) {
                    if (acquisition is ILockOperation gate) {
                        if (plan.PrivateLocks.Contains(gate)) {
                            continue;
                        }
                        IOperation identity = gate.LockedValue;
                        if (identity is ILocalReferenceOperation local && SourceCompiler.IsObject(local.Type) &&
                            !flow.MayBeNull(local) && flow.Value(local).Sites.Count == 1 && flow.Value(local).Sites.First() is IObjectCreationOperation fresh &&
                            ConstructionParent(fresh)
                                is IVariableInitializerOperation { Parent: IVariableDeclaratorOperation owner } &&
                            SymbolEqualityComparer.Default.Equals(owner.Symbol, local.Local) &&
                            flow.Operations.OfType<ILocalReferenceOperation>().All(use => !SymbolEqualityComparer.Default.Equals(use.Local, local.Local) ||
                                                                                          use.Parent is ILockOperation || use.Parent is IFieldReferenceOperation field && field.Instance == use && SourceCompiler.IsObjectScalar(field.Field.Type))) {
                            plan.PrivateLocks.Add(gate);
                            continue;
                        }
                        // A fresh root can be shared later or have been joined
                        // already. Only erase isolated scalar work outside every
                        // active interval. Calls and nonlocal effects stay ordered.
                        if (identity is ILocalReferenceOperation root && plan.Workers.Any(w => Same(w.Entry.Instance, root)) &&
                            !plan.Workers.Any(w => w.Concurrent.Contains(gate)) && gate.Body.DescendantsAndSelf().All(part => IsLocalWork(part, root))) {
                            plan.PrivateLocks.Add(gate);
                            continue;
                        }
                        Register(gate, identity, gate.Body.DescendantsAndSelf());
                        continue;
                    }
                    if (acquisition is not IInvocationOperation enter || !Monitor(enter) || plan.Monitors.ContainsKey(enter)) {
                        continue;
                    }
                    if (enter.Arguments.Length != 1 || enter.TargetMethod.Name is not ("Enter" or "TryEnter")) {
                        throw CompilationError.At(enter.Syntax, "Expected a balanced Monitor.Enter/Exit or conditional TryEnter.", "CCSC1004");
                    }
                    IOperation value = Argument(enter);
                    bool attempt = enter.TargetMethod.Name == "TryEnter";
                    if (attempt && enter.Parent is not IConditionalOperation { Type: null, WhenTrue: IBlockOperation }) {
                        throw CompilationError.At(enter.Syntax, "TryEnter requires a conditional block ending in Exit.", "CCSC1004");
                    }
                    IBlockOperation? block = attempt ? (IBlockOperation) ((IConditionalOperation) enter.Parent!).WhenTrue :
                        enter.Parent is IExpressionStatementOperation { Parent: IBlockOperation parent } ? parent : null;
                    if (block == null) {
                        throw CompilationError.At(enter.Syntax, "Monitor.Enter requires a matching Exit in its block.", "CCSC1004");
                    }
                    int first = attempt ? 0 : block.Operations.IndexOf(enter.Parent!) + 1;
                    int end = first;
                    while (end < block.Operations.Length && block.Operations[end] is not IExpressionStatementOperation { Operation: IInvocationOperation { TargetMethod.Name: "Exit" } }) {
                        end++;
                    }
                    if (end == block.Operations.Length || attempt && end + 1 != block.Operations.Length ||
                        block.Operations[end] is not IExpressionStatementOperation { Operation: IInvocationOperation exit } ||
                        !Monitor(exit) || exit.Arguments.Length != 1 || !Same(Argument(exit), value)) {
                        throw CompilationError.At(enter.Syntax, "Cannot establish a balanced Exit on the same receiver.", "CCSC1004");
                    }
                    Register(enter, value, block.Operations[first..end].SelectMany(op => op.DescendantsAndSelf()));
                    plan.Monitors.Add(exit, value);
                }
                
                void Register(IOperation operation, IOperation value, IEnumerable<IOperation> body) {
                    if (value is IInstanceReferenceOperation && SourceCompiler.IsObject(method.ContainingType) &&
                        method is { IsStatic: false, Parameters.Length: 0, ReturnsVoid: true, MethodKind: MethodKind.Ordinary }) {
                        plan.MonitoredEntry = true;
                    } else if (value is ILocalReferenceOperation local && plan.Workers.Any(w => Same(w.Entry.Instance, local))) {
                        plan.MonitorRoots.Add(plan.ReceiverRoot(local.Local));
                    } else {
                        throw CompilationError.At(operation.Syntax, "Unsupported statement: expected a private lock or a stable worker receiver.");
                    }
                    plan.Monitors.Add(operation, value);
                    foreach (IOperation part in body) {
                        if (part is ILockOperation inner && Same(inner.LockedValue, value)) {
                            // The outermost acquisition owns the physical lock,
                            // including release and reacquisition during Wait.
                            plan.PrivateLocks.Add(inner);
                            continue;
                        }
                        if (part is IInvocationOperation notification && Monitor(notification) && notification.TargetMethod.Name is "Wait" or "Pulse" or "PulseAll" &&
                            notification.Arguments.Length == 1 && Same(Argument(notification), value)) {
                            plan.Monitors.Add(notification, value);
                            if (value is ILocalReferenceOperation root) {
                                plan.WaitRoots.Add(plan.ReceiverRoot(root.Local));
                            } else {
                                plan.WaitingEntry = true;
                            }
                            continue;
                        }
                        // Only a direct access through the identity being locked
                        // proves that two accesses to the same cell share a gate.
                        if (part is IFieldReferenceOperation field && ProtectedPath(field.Instance, value) ||
                            part is IPropertyReferenceOperation property && Same(property.Instance, value) && flow.DirectScalar(property.Property)) {
                            guarded.Add(part);
                        }
                        if (part is IReturnOperation or IBranchOperation && operation is ILockOperation) {
                            if (part is not IBranchOperation jump || LeavesScope(jump, operation)) {
                                plan.Monitors.Add(part, value);
                            }
                            continue;
                        }
                        if (part is IReturnOperation or IBranchOperation or IObjectCreationOperation or IInvocationOperation or IAddressOfOperation ||
                            part is ILockOperation ||
                            part is IPropertyReferenceOperation access && !flow.DirectScalar(access.Property) ||
                            part is ICompoundAssignmentOperation update && SourceCompiler.CompoundTargets(update).Any(flows.ContainsKey) ||
                            SourceCompiler.MemberTarget(part) is { } target && flows.ContainsKey(target)) {
                            throw CompilationError.At(part.Syntax, "Cannot prove balanced release and non-reentrant calls in this shared monitor.", "CCSC1004");
                        }
                    }
                }
            }
            // No waiting code means no queue and no observable notification.
            bool waiting = plans.Values.Any(p => p.Monitors.Keys.Any(op => op is IInvocationOperation { TargetMethod.Name: "Wait" }));
            foreach ((IMethodSymbol method, Flow flow) in flows) {
                ObjectPlan plan = plans[method];
                plan.ElideNotifications = !waiting;
                if (!waiting) {
                    plan.WaitRoots.Clear();
                }
                foreach (Callback entry in plan.Workers.Select(w => w.Entry).Concat(plan.DirectCalls.Values)) {
                    if (entry.Targets.Any(t => plans[t].MonitoredEntry) && entry.Instance is ILocalReferenceOperation local) {
                        if (entry.Rebound || entry.Targets.Any(t => !plans[t].MonitoredEntry) ||
                            !flow.Value(local).Sites.All(site => plan.ReceiverRoot(local.Local).DeclaringSyntaxReferences.Any(r => r.Span.Contains(site.Syntax.Span)))) {
                            throw CompilationError.At(local.Syntax, "A synchronized callback requires a single stable monitor context.", "CCSC1004");
                        }
                        plan.MonitorRoots.Add(plan.ReceiverRoot(local.Local));
                        if (waiting && entry.Targets.Any(t => plans[t].WaitingEntry)) {
                            plan.WaitRoots.Add(plan.ReceiverRoot(local.Local));
                        }
                    }
                }
                foreach (IInvocationOperation call in flow.Operations.OfType<IInvocationOperation>()) {
                    IMethodSymbol[] targets = dispatch.Targets(call, call.TargetMethod);
                    if (targets.Any(t => plans.TryGetValue(t, out ObjectPlan? target) && target.MonitoredEntry)) {
                        if (targets.Any(t => !plans[t].MonitoredEntry) || call.Instance is not ILocalReferenceOperation root || !plan.Workers.Any(worker => Same(worker.Entry.Instance, root))) {
                            throw CompilationError.At(call.Syntax, "A monitor-bound entry requires a stable worker or ThreadStart context.", "CCSC1004");
                        }
                        plan.MonitorRoots.Add(plan.ReceiverRoot(root.Local));
                        plan.MonitorCalls.Add(call);
                        if (waiting && targets.Any(t => plans[t].WaitingEntry)) {
                            plan.WaitRoots.Add(plan.ReceiverRoot(root.Local));
                        }
                    }
                }
            }
            return guarded;
            
            bool IsLocalWork(IOperation part, IOperation root) {
                return part switch {
                    IFieldReferenceOperation field => Same(field.Instance, root) && SourceCompiler.IsObjectScalar(field.Field.Type),
                    ILocalReferenceOperation local => Same(local, root) || local.Local.RefKind == RefKind.None && SourceCompiler.IsObjectScalar(local.Local.Type),
                    IParameterReferenceOperation parameter => parameter.Parameter.RefKind == RefKind.None && SourceCompiler.IsObjectScalar(parameter.Parameter.Type),
                    IBlockOperation or IExpressionStatementOperation or ILiteralOperation => true,
                    ISimpleAssignmentOperation assignment => !assignment.IsRef,
                    IIncrementOrDecrementOperation or IBinaryOperation or IUnaryOperation or IConversionOperation => SourceCompiler.MemberTarget(part) == null,
                    _ => false
                };
            }
            
            bool ProtectedPath(IOperation? instance, IOperation value) {
                while (instance is IFieldReferenceOperation field && SourceCompiler.IsStruct(field.Type)) {
                    instance = field.Instance;
                }
                return Same(instance, value);
            }
            
            static bool Monitor(IInvocationOperation call) {
                return SourceCompiler.IsThreadingType(call.TargetMethod.ContainingType, "Monitor", call.SemanticModel!.Compilation);
            }
            static IOperation Argument(IInvocationOperation call) {
                return call.Arguments[0].Value is IConversionOperation { IsImplicit: true, OperatorMethod: null } cast ? cast.Operand : call.Arguments[0].Value;
            }
            bool Same(IOperation? left, IOperation right) {
                return left is IInstanceReferenceOperation && right is IInstanceReferenceOperation ||
                       left is ILocalReferenceOperation a && right is ILocalReferenceOperation b && plans.TryGetValue((IMethodSymbol) a.Local.ContainingSymbol, out ObjectPlan? owner) &&
                       SymbolEqualityComparer.Default.Equals(owner.ReceiverRoot(a.Local), owner.ReceiverRoot(b.Local));
            }
        }
        
        private static void CheckExecution(Dictionary<IMethodSymbol, ObjectPlan> plans, Dictionary<IMethodSymbol, Flow> flows, DispatchPlan dispatch) {
            HashSet<IOperation> guarded = PlanMonitors(plans, flows, dispatch);
            if (!plans.Values.Any(plan => plan.Workers.Count != 0)) {
                return;
            }
            Dictionary<Callback, Effects> summaries = [ ];
            Dictionary<IInvocationOperation, Callback> entries = [ ];
            foreach (ObjectPlan plan in plans.Values) {
                foreach (Worker worker in plan.Workers) {
                    foreach (IInvocationOperation start in worker.Starts) {
                        entries.Add(start, worker.Entry);
                    }
                }
                foreach ((IInvocationOperation call, Callback direct) in plan.DirectCalls) {
                    entries.Add(call, direct);
                }
            }
            foreach ((IMethodSymbol owner, ObjectPlan plan) in plans) {
                foreach (Worker worker in plan.Workers) {
                    if (!summaries.TryGetValue(worker.Entry, out Effects? child)) {
                        child = Collect([ ], worker.Entry);
                        summaries.Add(worker.Entry, child);
                    }
                    bool leaf = worker.Entry.Instance != null && ReceiverOnly(worker);
                    bool Independent(IOperation operation) {
                        if (!leaf || worker.Entry.Instance is not ILocalReferenceOperation receiver) {
                            return false;
                        }
                        if (operation is IInvocationOperation start && plan.ThreadCalls.TryGetValue(start, out Worker? other)) {
                            return other.Starts.Contains(start) && other.Entry.Instance is ILocalReferenceOperation b &&
                                   !flows[owner].Value(receiver).Sites.Overlaps(flows[owner].Value(b).Sites) && ReceiverOnly(other);
                        }
                        // Distinct bindings alone do not imply distinct storage.
                        // Ignore only a direct scalar cell of another fresh site.
                        if (operation is not IFieldReferenceOperation { Instance: ILocalReferenceOperation local } field ||
                            !SourceCompiler.IsObjectScalar(field.Field.Type) || !SourceCompiler.IsObject(local.Type)) {
                            return false;
                        }
                        Origins origin = flows[owner].Value(local);
                        return !origin.Unknown && !origin.Interior && !origin.Static && !origin.Null && origin.Arguments.Count == 0 &&
                               origin.Reads.Count == 0 && origin.Sites.Count == 1 && origin.Sites.First() is IObjectCreationOperation site &&
                               !flows[owner].Value(receiver).Sites.Contains(site);
                    }
                    
                    if (child.Conflicts(Collect(worker.Concurrent.Where(op => !Independent(op)), null))) {
                        throw CompilationError.At(worker.Starts.First().Syntax, "Possible unsynchronized access to a worker field before Join.", "CCSC1004");
                    }
                }
            }
            
            bool ReceiverOnly(Worker worker) {
                if (worker.Entry.Alternatives != null) {
                    return false;
                }
                foreach (IOperation op in flows[worker.Entry.Method].Operations) {
                    if (op is IPropertyReferenceOperation { Instance: IInstanceReferenceOperation } property &&
                        flows[worker.Entry.Method].DirectScalar(property.Property)) {
                        continue;
                    }
                    if (op is IInvocationOperation or IObjectCreationOperation or IPropertyReferenceOperation || SourceCompiler.MemberTarget(op) != null ||
                        op is IFieldReferenceOperation { Instance: not IInstanceReferenceOperation }) {
                        return false;
                    }
                }
                return true;
            }
            
            // Union effects over the reachable call graph, including recursive
            // components, without recursively expanding method bodies.
            Effects Collect(IEnumerable<IOperation> operations, Callback? entry) {
                Effects result = new();
                HashSet<IMethodSymbol> seen = new(SymbolEqualityComparer.Default);
                Queue<IMethodSymbol> work = new();
                if (entry != null) {
                    foreach (IMethodSymbol target in entry.Targets) {
                        work.Enqueue(target);
                    }
                }
                Visit(operations);
                while (work.TryDequeue(out IMethodSymbol? next)) {
                    if (seen.Add(next)) {
                        Visit(flows[next].Operations);
                    }
                }
                return result;
                
                void Visit(IEnumerable<IOperation> body) {
                    foreach (IOperation op in body) {
                        if (op is IFieldReferenceOperation aggregate && SourceCompiler.IsStruct(aggregate.Type) && SourceCompiler.IsObject(aggregate.Instance?.Type) &&
                            (!guarded.Contains(aggregate) || SourceCompiler.HasReferences(aggregate.Type))) {
                            throw CompilationError.At(op.Syntax, "Cannot prove concurrent access to a structure inside a shared object.", "CCSC1004");
                        }
                        if (op is IAddressOfOperation or IArgumentOperation { Parameter.RefKind: not RefKind.None, Parent: not IInvocationOperation } ||
                            op.Type is IPointerTypeSymbol || op is ILocalReferenceOperation { Local.RefKind: not RefKind.None } ||
                            op is ISimpleAssignmentOperation { Target: IFieldReferenceOperation or IPropertyReferenceOperation, Parent: not IObjectOrCollectionInitializerOperation } write && SourceCompiler.IsObject(write.Type)) {
                            throw CompilationError.At(op.Syntax, "Cannot prove concurrent interior access or graph replacement safe.", "CCSC1002");
                        }
                        // Initializer targets belong to a fresh object. Its RHS
                        // still contributes all reads, calls and other effects.
                        if (op is IFieldReferenceOperation field && !field.Field.IsStatic &&
                            field.Instance is not IInstanceReferenceOperation { ReferenceKind: InstanceReferenceKind.ImplicitReceiver }) {
                            if (guarded.Contains(field)) {
                                result.Protected.Add(field.Field);
                            } else if (field.Parent is IArgumentOperation { Parameter.RefKind: not RefKind.None }) {
                                result.Atomic.Add(field.Field);
                            } else if (field.Parent is IAssignmentOperation assignment && assignment.Target == field || field.Parent is IIncrementOrDecrementOperation) {
                                result.Writes.Add(field.Field);
                            } else {
                                result.Reads.Add(field.Field);
                            }
                        }
                        if (op is not ICompoundAssignmentOperation && SourceCompiler.MemberTarget(op) is { } member && flows.ContainsKey(member)) {
                            foreach (IMethodSymbol accessor in dispatch.Targets(op, member)) {
                                work.Enqueue(accessor);
                            }
                        }
                        if (op is IBinaryOperation { OperatorMethod: not null, OperatorKind: BinaryOperatorKind.ConditionalAnd or BinaryOperatorKind.ConditionalOr } binary) {
                            work.Enqueue(SourceCompiler.TruthOperator(binary));
                        }
                        if (op is ICompoundAssignmentOperation compound) {
                            foreach (IMethodSymbol targetMethod in SourceCompiler.CompoundTargets(compound)) {
                                if (flows.ContainsKey(targetMethod)) {
                                    work.Enqueue(targetMethod);
                                }
                            }
                        }
                        if (op is IPropertyReferenceOperation access) {
                            if (access.Property.RefKind != RefKind.None) {
                                throw CompilationError.At(op.Syntax, "Cannot prove concurrent interior access through a ref property safe.", "CCSC1004");
                            }
                            bool isWrite = access.Parent is IAssignmentOperation assignmentOp && assignmentOp.Target == access || access.Parent is IIncrementOrDecrementOperation;
                            if (isWrite && access.Property.SetMethod is { } setter && flows.ContainsKey(setter)) {
                                foreach (IMethodSymbol accessor in dispatch.Targets(access, setter)) {
                                    work.Enqueue(accessor);
                                }
                            }
                            foreach (IMethodSymbol? method in new[] {
                                access.Property.GetMethod, access.Property.SetMethod
                            }) {
                                if (method == null) {
                                    continue;
                                }
                                foreach (IMethodSymbol implementation in dispatch.Targets(access, method)) {
                                    if (flows.TryGetValue(implementation, out Flow? implementationFlow) && implementationFlow.Automatic is { } automatic) {
                                        (guarded.Contains(access) ? result.Protected : isWrite ? result.Writes : result.Reads).Add(automatic);
                                    }
                                }
                            }
                            if (SourceCompiler.Backing(access.Property) is { } backing && access.Instance is not IInstanceReferenceOperation { ReferenceKind: InstanceReferenceKind.ImplicitReceiver }) {
                                (guarded.Contains(access) ? result.Protected : isWrite ? result.Writes : result.Reads).Add(backing);
                            }
                        }
                        if (op is IObjectCreationOperation { Constructor: { } ctor } && plans.ContainsKey(ctor)) {
                            work.Enqueue(ctor);
                            while (flows[ctor].ImplicitBase is { } parent && flows.ContainsKey(parent)) {
                                work.Enqueue(parent);
                                ctor = parent;
                            }
                        }
                        if (op is not IInvocationOperation call) {
                            continue;
                        }
                        Compilation compilation = call.SemanticModel!.Compilation;
                        IMethodSymbol target = call.TargetMethod;
                        if (SourceCompiler.IsThreadingType(target.ContainingType, "Monitor", compilation) ||
                            SourceCompiler.IsThreadingType(target.ContainingType, "Interlocked", compilation) ||
                            SourceCompiler.IsThreadingType(target.ContainingType, "Volatile", compilation)) {
                            continue;
                        }
                        if (entries.TryGetValue(call, out Callback? entryPoint)) {
                            foreach (IMethodSymbol implementation in entryPoint.Targets) {
                                work.Enqueue(implementation);
                            }
                            continue;
                        }
                        if (SourceCompiler.IsThreadingType(target.ContainingType, "Thread", compilation) && target.Name is "Join" or "MemoryBarrier") {
                            continue;
                        }
                        if (!plans.ContainsKey(target) || target.IsExtern || target.RefKind != RefKind.None || target.Parameters.Any(p => p.RefKind != RefKind.None)) {
                            throw CompilationError.At(call.Syntax, "Unknown native, reference or publication effects during concurrent execution.", "CCSC1004");
                        }
                        foreach (IMethodSymbol implementation in dispatch.Targets(call, target)) {
                            work.Enqueue(implementation);
                        }
                    }
                }
            }
        }
        
        internal static Dictionary<IMethodSymbol, ObjectPlan> Analyze(List<SourceMethod> methods, DispatchPlan dispatch) {
            Dictionary<IMethodSymbol, Origins> summaries = new(SymbolEqualityComparer.Default);
            foreach (SourceMethod method in methods) {
                summaries.Add(method.Symbol, new());
            }
            Dictionary<IMethodSymbol, IBlockOperation> scalarBodies = new(SymbolEqualityComparer.Default);
            foreach (SourceMethod method in methods) {
                if (method.Body != null && method.Delegation == null && method.Initializers.Count == 0 && !SourceCompiler.IsSlot(method.Symbol) && !SourceCompiler.IsObject(method.Symbol.ContainingType.BaseType) && CanSplitReceiver(method)) {
                    scalarBodies.Add(method.Symbol, method.Body);
                }
            }
            Flow[] flows = methods.Select(m => new Flow(m, summaries)).ToArray();
            Dictionary<IMethodSymbol, Flow> bySymbol = new(SymbolEqualityComparer.Default);
            for (int i = 0; i < methods.Count; i++) {
                bySymbol.Add(methods[i].Symbol, flows[i]);
            }
            foreach (Flow flow in flows) {
                HashSet<IOperation>? deferred = null;
                foreach (IOperation op in flow.Operations) {
                    if (op is IAnonymousFunctionOperation lambda && ResolveCallback(lambda, dispatch) != null) {
                        deferred ??= [ ];
                        deferred.UnionWith(lambda.DescendantsAndSelf());
                    } else if (op is IAnonymousFunctionOperation or ILocalFunctionOperation) {
                        throw CompilationError.At(op.Syntax, "Nested executable bodies and closure capture are unsupported.");
                    }
                }
                if (deferred != null) {
                    flow.Operations.RemoveAll(deferred.Contains);
                }
                flow.PrepareBindings();
            }
            bool changed;
            do {
                changed = false;
                foreach ((IOperation _, IMethodSymbol slot, IMethodSymbol[] targets) in dispatch.Calls) {
                    if (slot.IsAbstract && SourceCompiler.IsObject(slot.ReturnType)) {
                        foreach (IMethodSymbol target in targets) {
                            changed |= summaries[slot].Merge(summaries[target]);
                        }
                    }
                }
                foreach (Flow flow in flows) {
                    flow.BindCaptures(bySymbol, dispatch);
                    changed |= flow.SummarizeWrites();
                    changed |= flow.Propagate();
                }
            } while (changed);
            do {
                changed = false;
                foreach (Flow flow in flows) {
                    changed |= flow.PropagateNullInputs(bySymbol, dispatch);
                }
            } while (changed);
            // A call can forward a single root directly. Nested destinations must instead
            // reserve the complete callee layout, even through a chain of forwarding calls.
            do {
                changed = false;
                foreach (Flow flow in flows) {
                    Origins result = flow.Result;
                    if (!result.HasResultMembers && (flow.Owned.Count > result.Sites.Count ||
                                                     result.Sites.Count != 0 && result.SeparateRoots ||
                                                     result.Sites.OfType<IInvocationOperation>().Any(call => summaries[call.TargetMethod].HasResultMembers))) {
                        result.HasResultMembers = true;
                        changed = true;
                    }
                }
            } while (changed);
            Dictionary<IMethodSymbol, ObjectPlan> plans = new(SymbolEqualityComparer.Default);
            List<Action> packFrames = [ ];
            for (int i = 0; i < methods.Count; i++) {
                plans.Add(methods[i].Symbol, Analyze(methods[i], flows[i], summaries, scalarBodies, packFrames, dispatch));
            }
            foreach (SourceMethod method in methods) {
                if (method.ImplicitBase is { } parent && plans.TryGetValue(parent, out ObjectPlan? constructor) && constructor.ResultMembers.Count != 0) {
                    throw CompilationError.At(SourceCompiler.Declaration(method.Symbol), "A base constructor cannot publish a separate result graph.", "CCSC1002");
                }
                if (method.Symbol.IsAbstract && SourceCompiler.IsObject(method.Symbol.ReturnType)) {
                    ObjectPlan plan = plans[method.Symbol];
                    plan.ReturnsBorrow = summaries[method.Symbol].Sites.Count == 0;
                    plan.UsesRootSlot = !plan.ReturnsBorrow;
                }
            }
            // Propagate the private owner destination through direct return
            // chains, including recursive forwarding with a concrete base case.
            do {
                changed = false;
                foreach ((IOperation _, IMethodSymbol slot, IMethodSymbol[] targets) in dispatch.Calls) {
                    if (slot.IsAbstract && SourceCompiler.IsObject(slot.ReturnType) && plans[slot].Transferred == null &&
                        targets.Select(t => plans[t].Transferred).FirstOrDefault(r => r != null) is { } region) {
                        plans[slot].Transferred = region;
                        plans[slot].Mixed = true;
                        changed = true;
                    }
                }
                foreach (ObjectPlan plan in plans.Values) {
                    if (plan.Transferred != null || !plan.UsesRootSlot || plan.ResultMembers.Count != 0 ||
                        !plan.CallerSites.All(site => site is IInvocationOperation call && IsDirectReturn(call))) {
                        continue;
                    }
                    foreach (IInvocationOperation call in plan.CallerSites.Cast<IInvocationOperation>()) {
                        if (plans[call.TargetMethod].Transferred is { } forwarded) {
                            plan.Transferred = forwarded;
                            plan.Mixed = true;
                            changed = true;
                            break;
                        }
                    }
                }
            } while (changed);
            
            // A slot with both borrowing and constructing implementations returns
            // the actual pointer. A borrower ignores the extra destination.
            HashSet<IMethodSymbol> mixedSlots = new(SymbolEqualityComparer.Default);
            foreach ((IOperation _, IMethodSymbol slot, IMethodSymbol[] targets) in dispatch.Calls) {
                if (SourceCompiler.IsObject(slot.ReturnType) && (plans[slot].Mixed ||
                                                                 targets.Any(t => plans[t].Mixed || plans[t].ReturnsBorrow != plans[slot].ReturnsBorrow))) {
                    mixedSlots.Add(DispatchPlan.Root(slot));
                }
            }
            // One implementation can satisfy several unrelated contracts.
            // Close the private calling convention over all of those slots.
            do {
                changed = false;
                foreach ((IOperation _, IMethodSymbol slot, IMethodSymbol[] targets) in dispatch.Calls) {
                    if (mixedSlots.Contains(DispatchPlan.Root(slot)) || targets.Any(t => mixedSlots.Contains(DispatchPlan.Root(t)))) {
                        changed |= mixedSlots.Add(DispatchPlan.Root(slot));
                        foreach (IMethodSymbol target in targets) {
                            changed |= mixedSlots.Add(DispatchPlan.Root(target));
                        }
                    }
                }
            } while (changed);
            foreach ((IMethodSymbol symbol, ObjectPlan plan) in plans) {
                if (mixedSlots.Contains(DispatchPlan.Root(symbol))) {
                    plan.OptionalDestination = plan.ReturnsBorrow;
                    plan.Mixed = true;
                }
            }
            foreach ((IOperation site, IMethodSymbol slot, IMethodSymbol[] targets) in dispatch.Calls) {
                if (!SourceCompiler.IsObject(slot.ReturnType) && !SourceCompiler.HasReferences(slot.ReturnType)) {
                    continue;
                }
                foreach (IMethodSymbol target in targets) {
                    Origins actual = summaries[target], expected = summaries[slot];
                    if (SourceCompiler.HasReferences(slot.ReturnType) || plans[slot].ResultMembers.Count != 0 || plans[target].ResultMembers.Count != 0 ||
                        !plans[target].ReturnsBorrow && plans[target].Transferred?.Storage != plans[slot].Transferred?.Storage ||
                        plans[slot].ReturnsBorrow && !plans[target].ReturnsBorrow ||
                        !SymbolEqualityComparer.Default.Equals(target.ReturnType, slot.ReturnType) || actual.Interior || actual.Unknown ||
                        !actual.Arguments.IsSubsetOf(expected.Arguments) || !actual.Reads.IsSubsetOf(expected.Reads) ||
                        actual.Null && !expected.Null || actual.Static && !expected.Static) {
                        throw CompilationError.At(site.Syntax, "Cannot prove a common virtual result lifetime and storage convention.", "CCSC1002");
                    }
                }
            }
            // The owner survives root reassignment until its receiving
            // scope ends, even if an interior alias is the only survivor.
            foreach (SourceMethod method in methods) {
                ObjectPlan plan = plans[method.Symbol];
                if (plan.Transferred != null && plan.CallerSites.OfType<IInvocationOperation>().Any(call =>
                    plans[call.TargetMethod].Transferred?.Storage != plan.Transferred.Storage)) {
                    throw CompilationError.At(method.Body!.Syntax, "Cannot mix incompatible dynamic result destinations.", "CCSC1002");
                }
                foreach (IOperation site in bySymbol[method.Symbol].Operations) {
                    if (site is ICompoundAssignmentOperation compound && SourceCompiler.CompoundTargets(compound).Any(m =>
                        plans.TryGetValue(m, out ObjectPlan? stage) && stage.Transferred != null)) {
                        throw CompilationError.At(site.Syntax, "A dynamic compound transfer needs an independent region owner per stage.", "CCSC1002");
                    }
                    IMethodSymbol? target = site is IInvocationOperation invocation ? invocation.TargetMethod : SourceCompiler.MemberTarget(site);
                    if (target != null && plans.TryGetValue(target, out ObjectPlan? callee) && callee.Transferred is { } result) {
                        if (site is not IInvocationOperation call) {
                            if (EnclosingLoop(site) != null || plan.CallerSites.Contains(site) || !plan.FrameSites.Remove(site)) {
                                throw CompilationError.At(site.Syntax, "Cannot establish a single receiving lifetime for this dynamic member result.", "CCSC1002");
                            }
                            plan.Received.Add(site, result.Storage);
                            continue;
                        }
                        if (plan.CallerSites.Contains(call) && plan.Transferred?.Storage == result.Storage && IsDirectReturn(call)) {
                            continue;
                        }
                        if (EnclosingLoop(call) is { } loop) {
                            Flow receiver = bySymbol[method.Symbol];
                            if (receiver.HasHolders) {
                                throw CompilationError.At(call.Syntax, "Cannot retire a repeated factory result while embedded references may survive.", "CCSC1002");
                            }
                            if (CanReplace(call, loop, receiver, plan)) {
                                plan.Regions.Remove(call);
                                plan.FrameSites.Remove(call);
                                plan.Received.Add(call, result.Storage);
                                plan.Replacements.Add(call);
                                continue;
                            }
                            // A previous result may be retired before re-entry only
                            // when no local, parameter or field can carry it around.
                            bool isolated = loop.Body.Syntax.Span.Contains(call.Syntax.Span) && receiver.Captures.Count == 0 &&
                                            !receiver.Operations.Any(op => op is IAddressOfOperation or IVariableDeclaratorOperation { Symbol.RefKind: not RefKind.None } ||
                                                                           op is ISimpleAssignmentOperation { Target: IFieldReferenceOperation or IParameterReferenceOperation } write && SourceCompiler.IsObject(write.Target.Type) ||
                                                                           op is ILocalReferenceOperation local && SourceCompiler.IsObject(local.Type) &&
                                                                           !loop.Body.Syntax.Span.Contains(local.Local.DeclaringSyntaxReferences[0].Span));
                            if (!isolated && RegionEnd(call, loop.Body, receiver, plan) == null) {
                                throw CompilationError.At(call.Syntax, "Cannot prove a single receiving lifetime for the dynamic factory result.", "CCSC1002");
                            }
                            if (!plan.RepeatedReceivers.TryGetValue(loop, out List<IInvocationOperation>? results)) {
                                plan.RepeatedReceivers.Add(loop, results = [ ]);
                            }
                            results.Add(call);
                        }
                        if (plan.CallerSites.Contains(call) || !plan.FrameSites.Remove(call)) {
                            throw CompilationError.At(call.Syntax, "Cannot prove a single receiving lifetime for the dynamic factory result.", "CCSC1002");
                        }
                        plan.Received.Add(call, result.Storage);
                    }
                }
            }
            PlanFactoryStorage(plans, bySymbol);
            // Fold a pure forwarding procedure at its call sites. A thread
            // handle never becomes a source argument in the native ABI.
            HashSet<IMethodSymbol> forwarders = new(SymbolEqualityComparer.Default);
            foreach (SourceMethod method in methods) {
                if (method.NativeName == null && method.Symbol is {
                        MethodKind: MethodKind.Ordinary, IsStatic: true, ReturnsVoid: true,
                        DeclaredAccessibility: Accessibility.Private or Accessibility.Internal, Parameters: [ { RefKind: RefKind.None } parameter ]
                    } &&
                    method.Body?.Operations is [ IExpressionStatementOperation { Operation: IInvocationOperation { Instance: IParameterReferenceOperation receiver } join } ] &&
                    SymbolEqualityComparer.Default.Equals(parameter, receiver.Parameter) && InfiniteJoin(join)) {
                    plans[method.Symbol].JoinForwarder = true;
                    forwarders.Add(method.Symbol);
                }
            }
            for (int i = 0; i < methods.Count; i++) {
                ObjectPlan plan = plans[methods[i].Symbol];
                PlanExecution(methods[i], flows[i], plan, forwarders, dispatch);
                if (methods[i].Body is { } body && plan.Workers.Count == 0 && (plan.Received.Count != 0 || plan.Regions.Count != 0)) {
                    PlanRegionEnds(body, flows[i], plan);
                }
                if (forwarders.Count != 0) {
                    foreach (IInvocationOperation call in flows[i].Operations.OfType<IInvocationOperation>()) {
                        if (forwarders.Contains(call.TargetMethod) && !plan.ThreadCalls.ContainsKey(call)) {
                            throw CompilationError.At(call.Syntax, "A join helper requires a proven local worker.", "CCSC1004");
                        }
                    }
                }
            }
            CheckExecution(plans, bySymbol, dispatch);
            foreach (Action pack in packFrames) {
                pack();
            }
            ShareRecursiveDestinations(plans, bySymbol);
            Dictionary<ITypeSymbol, int> ranks = new(SymbolEqualityComparer.Default);
            HashSet<ObjectPlan> visiting = [ ];
            foreach (SourceMethod method in methods) {
                if (plans[method.Symbol].CallerSites.Count != 0) {
                    SizeResult(method.Symbol);
                }
            }
            foreach (ObjectPlan plan in plans.Values) {
                Pack(plan.FrameSites);
                Pack(plan.ResultMembers);
                long frameUnits = plan.FrameSites.Sum(SiteUnits) + plan.FixedResults.Sum(pair => Units(pair.Key.Type!) * pair.Value) + plan.Received.Count + plan.Replacements.Count + plan.MonitorRoots.Count + plan.WaitRoots.Count;
                foreach (IndependentDomain domain in plan.Domains) {
                    frameUnits += domain.Policy == Retirement.Trace ? 2 + domain.Layouts.Length : domain.Branching ? 1 : 0;
                    frameUnits += domain.CacheLimit > 0 ? 2 : 0;
                    if (domain.Sites.Any(site => plan.Regions.ContainsKey(site) || plan.CallerSites.Contains(site) || plan.NodeSites[site] != domain) ||
                        domain.Layouts.Length > 1 && domain.Policy != Retirement.Trace ||
                        domain.Edges.Length == 0 ||
                        domain.Policy == Retirement.Unique && (!domain.MovesHead || domain.Roots.Count == 0)) {
                        throw CompilationError.At(domain.Sites[0].Syntax, "Inconsistent independent object lifetime.", "CCSC1002");
                    }
                }
                if (frameUnits > int.MaxValue / 8) {
                    throw CompilationError.At((plan.FrameSites.FirstOrDefault() ?? plan.Received.Keys.First()).Syntax, "Object frame exceeds the portable object size range.", "CCSC1002");
                }
                HashSet<Region> accounted = [ ];
                foreach ((IOperation site, Region region) in plan.Regions) {
                    if (!accounted.Add(region)) {
                        continue;
                    }
                    Lifetime lifetime = region.Lifetime;
                    if (region.CallerArray) {
                        // Data is accounted for at the receiving call.
                        continue;
                    }
                    if (region.Storage != Backing.Frame) {
                        // One cursor and owner per site. A growing block also
                        // stores its predecessor before the aligned payload.
                        if (lifetime.Release != Reclamation.ScopeExit || region.SelectionLoop != null ||
                            region.GroupLoop != null || region.Storage == Backing.Exact != (region.Extent != null && region.Induction != null)) {
                            throw CompilationError.At(site.Syntax, "Inconsistent dynamic region lifetime.", "CCSC1002");
                        }
                        long stride = SiteUnits(site) * 8;
                        if (stride > int.MaxValue - 8) {
                            throw CompilationError.At(site.Syntax, "Object exceeds the portable region stride.", "CCSC1002");
                        }
                        // Limit each individual block, never the number of blocks.
                        region.Capacity = (int) ((int.MaxValue - 8) / stride);
                        if (region != plan.Transferred) {
                            frameUnits++;
                        }
                        if (region.Storage == Backing.Growing) {
                            frameUnits++;
                        }
                        if (frameUnits > int.MaxValue / 8) {
                            throw CompilationError.At(site.Syntax, "Dynamic region bookkeeping exceeds the portable frame size.", "CCSC1002");
                        }
                        continue;
                    }
                    if (region.Capacity < 1 || !lifetime.Sequential && region.Capacity != 1 + lifetime.RootCount ||
                        lifetime.Paths.Count != 0 && (!lifetime.ObserveRoots || region.SelectionLoop == null) ||
                        region.Extent != null && lifetime.Release != Reclamation.ScopeExit ||
                        lifetime.Release == Reclamation.SlidingWindow && region.Capacity != 3) {
                        throw CompilationError.At(site.Syntax, "Inconsistent object lifetime and storage plan.", "CCSC1002");
                    }
                    Pack(region.Sites);
                    long units = region.GroupLoop == null ? SiteUnits(site) : region.Sites.Sum(SiteUnits);
                    if (units > int.MaxValue / 8 / region.Capacity) {
                        throw CompilationError.At(site.Syntax, "Cannot prove that this region fits the portable 32-bit object size range.", "CCSC1002");
                    }
                    // Data and bookkeeping are distinct allocas. Round each
                    // upper bound to the same units before summing the frame.
                    frameUnits += units * region.Capacity + (region.MetadataBytes + 7) / 8;
                    if (frameUnits > int.MaxValue / 8) {
                        throw CompilationError.At(site.Syntax, "Cannot prove that the combined object frame and region metadata fit the portable 32-bit object size range.", "CCSC1002");
                    }
                }
            }
            return plans;
            
            // Keep source order for ties. Wide members first tend to reduce
            // padding, but no target size or alignment is assumed by the IR.
            void Pack(List<IOperation> sites) {
                if (sites.Count > 1) {
                    IOperation[] ordered = sites.OrderByDescending(Rank).ToArray();
                    sites.Clear();
                    sites.AddRange(ordered);
                }
            }
            
            int Rank(IOperation site) {
                return site is IInvocationOperation call ? plans[call.TargetMethod].ResultRank : ObjectRank(site.Type!);
            }
            
            int ObjectRank(ITypeSymbol type) {
                if (ranks.TryGetValue(type, out int rank)) {
                    return rank;
                }
                rank = 1;
                foreach (IFieldSymbol field in SourceCompiler.Fields(type)) {
                    int fieldRank = SourceCompiler.IsStruct(field.Type) ?
                        ObjectRank(field.Type) :
                        field.Type.SpecialType switch {
                            SpecialType.System_Boolean or SpecialType.System_Byte or SpecialType.System_SByte => 1,
                            SpecialType.System_Char or SpecialType.System_Int16 or SpecialType.System_UInt16 => 2,
                            SpecialType.System_Int32 or SpecialType.System_UInt32 or SpecialType.System_Single => 3,
                            SpecialType.System_Int64 or SpecialType.System_UInt64 or SpecialType.System_Double => 5,
                            _ => 4 // Pointer width depends on the consuming target.
                        };
                    rank = Math.Max(rank, fieldRank);
                }
                ranks.Add(type, rank);
                return rank;
            }
            
            long SiteUnits(IOperation site) {
                return site switch {
                    IInvocationOperation call => SizeResult(call.TargetMethod),
                    ICompoundAssignmentOperation update => SourceCompiler.CompoundTargets(update).Where(m => plans.TryGetValue(m, out ObjectPlan? p) && (p.ResultMembers.Count != 0 || p.UsesRootSlot)).Sum(SizeResult),
                    _ when SourceCompiler.MemberTarget(site) is { } target => SizeResult(target),
                    IObjectCreationOperation { Constructor: { } ctor } when SourceCompiler.IsObject(site.Type) && plans.TryGetValue(ctor, out ObjectPlan? constructor) && constructor.ResultMembers.Count != 0 => dispatch.StorageUnits(site.Type!) + SizeResult(ctor),
                    IObjectCreationOperation creation when SourceCompiler.IsStruct(site.Type) => SizeResult(creation.Constructor!),
                    _ => dispatch.StorageUnits(site.Type!)
                };
            }
            
            long SizeResult(IMethodSymbol symbol) {
                ObjectPlan plan = plans[symbol];
                if (plan.ResultUnits != 0) {
                    return plan.ResultUnits;
                }
                if (!visiting.Add(plan)) {
                    throw CompilationError.At(symbol.DeclaringSyntaxReferences[0].GetSyntax(), "Cannot bound recursive caller-owned graph storage.", "CCSC1002");
                }
                long units = plan.UsesRootSlot ? dispatch.RootUnits(symbol) : 0;
                plan.ResultRank = plan.UsesRootSlot ? ObjectRank(symbol.ReturnType) : 1;
                foreach (IOperation member in plan.ResultMembers) {
                    units += SiteUnits(member);
                    plan.ResultRank = Math.Max(plan.ResultRank, Rank(member));
                    if (units > int.MaxValue / 8) {
                        throw CompilationError.At(member.Syntax, "Caller-owned graph exceeds the portable object size range.", "CCSC1002");
                    }
                }
                visiting.Remove(plan);
                plan.ResultUnits = units;
                return units;
            }
        }
        
        // A forwarded call may overwrite the current destination. No argument
        // or receiver may expose its contents to the next activation.
        private static void ShareRecursiveDestinations(Dictionary<IMethodSymbol, ObjectPlan> plans, Dictionary<IMethodSymbol, Flow> flows) {
            Dictionary<ObjectPlan, HashSet<ObjectPlan>> edges = [ ];
            HashSet<IInvocationOperation> forwardable = [ ];
            foreach ((IMethodSymbol symbol, ObjectPlan plan) in plans) {
                foreach (IInvocationOperation call in plan.ResultMembers.OfType<IInvocationOperation>()) {
                    if (!flows[symbol].HasHolders && CanForward(call, flows[symbol])) {
                        forwardable.Add(call);
                        if (!edges.TryGetValue(plan, out HashSet<ObjectPlan>? targets)) {
                            edges.Add(plan, targets = [ ]);
                        }
                        targets.Add(plans[call.TargetMethod]);
                    }
                }
            }
            if (edges.Count == 0) {
                return;
            }
            Dictionary<ObjectPlan, int> components = Components(plans.Values, p => edges.TryGetValue(p, out HashSet<ObjectPlan>? targets) ? targets : [ ]);
            foreach (IGrouping<int, ObjectPlan> component in plans.Values.GroupBy(p => components[p])) {
                ObjectPlan first = component.First();
                if (component.Count() == 1 && (!edges.TryGetValue(first, out HashSet<ObjectPlan>? targets) || !targets.Contains(first))) {
                    continue;
                }
                bool root = component.Any(p => p.UsesRootSlot);
                List<IOperation> members = [ ];
                foreach (ObjectPlan plan in component) {
                    foreach (IOperation member in plan.ResultMembers) {
                        if (member is not IInvocationOperation call || !forwardable.Contains(call) || components[plans[call.TargetMethod]] != component.Key) {
                            members.Add(member);
                        }
                    }
                }
                foreach (ObjectPlan plan in component) {
                    plan.UsesRootSlot = root;
                    plan.ResultMembers.Clear();
                    plan.ResultMembers.AddRange(members);
                }
            }
            
            static bool CanForward(IInvocationOperation call, Flow flow) {
                if (!IsDirectReturn(call) || call.Instance != null && !flow.CanBorrowAcrossForward(call.Instance)) {
                    return false;
                }
                foreach (IArgumentOperation argument in call.Arguments) {
                    if (argument.Parameter is not { RefKind: RefKind.None } parameter ||
                        !(SourceCompiler.IsObjectScalar(parameter.Type) || SourceCompiler.IsObject(parameter.Type) && flow.CanBorrowAcrossForward(argument.Value))) {
                        return false;
                    }
                }
                return true;
            }
        }
        
        // Iterative Kosaraju traversal for both the forwarding graph and the
        // Roslyn CFG. Deep call chains need no recursive compiler stack here.
        private static Dictionary<T, int> Components<T>(IEnumerable<T> vertices, Func<T, IEnumerable<T>> successors) where T : notnull {
            Dictionary<T, List<T>> incoming = vertices.ToDictionary(v => v, _ => new List<T>());
            HashSet<T> seen = [ ];
            Stack<T> order = new();
            Stack<(T Node, bool Exit)> work = new();
            foreach (T start in incoming.Keys) {
                work.Push((start, false));
                while (work.TryPop(out (T Node, bool Exit) item)) {
                    if (item.Exit) {
                        order.Push(item.Node);
                    } else if (seen.Add(item.Node)) {
                        work.Push((item.Node, true));
                        foreach (T next in successors(item.Node)) {
                            incoming[next].Add(item.Node);
                            work.Push((next, false));
                        }
                    }
                }
            }
            Dictionary<T, int> components = [ ];
            Stack<T> pending = new();
            foreach (T start in order) {
                int id = components.Count;
                pending.Push(start);
                while (pending.TryPop(out T? node)) {
                    if (components.TryAdd(node, id)) {
                        foreach (T previous in incoming[node]) {
                            pending.Push(previous);
                        }
                    }
                }
            }
            return components;
        }
        
        // Reuse ordinary statement lowering only when the receiver is never observed
        // except through its primitive fields and no callee-local lifetime can escape.
        private static bool CanSplitReceiver(SourceMethod method) {
            bool projection = method.Symbol.IsStatic;
            IOperation? terminal = method.Body!.Operations.LastOrDefault();
            if (projection && (method.Symbol.Parameters.Count(p => SourceCompiler.IsObject(p.Type)) != 1 ||
                               method.Symbol.Parameters.Any(p => p.RefKind != RefKind.None) || method.Body.Operations.Length != 1 || method.Symbol.ReturnsVoid)) {
                return false;
            }
            if (method.Symbol.RefKind != RefKind.None || !method.Symbol.ReturnsVoid &&
                (!SourceCompiler.IsObjectScalar(method.Symbol.ReturnType) || terminal is not IReturnOperation { ReturnedValue: not null })) {
                return false;
            }
            if (method.Symbol.Parameters.Any(p => !SourceCompiler.IsObjectScalar(p.Type) && !(projection && SourceCompiler.IsObject(p.Type)))) {
                return false;
            }
            foreach (IOperation op in method.Body.Descendants()) {
                if (projection && op is IParameterReferenceOperation parameter && SourceCompiler.IsObject(parameter.Type)) {
                    if (parameter.Parent is not IFieldReferenceOperation member || member.Instance != parameter) {
                        return false;
                    }
                    continue;
                }
                if (projection && op is IAssignmentOperation or IIncrementOrDecrementOperation or IInvocationOperation) {
                    return false;
                }
                if (op is IInstanceReferenceOperation instance) {
                    if (instance.Parent is not IFieldReferenceOperation field || field.Instance != instance) {
                        return false;
                    }
                } else if (op is IReturnOperation && (method.Symbol.ReturnsVoid || op != terminal) ||
                           op is IBranchOperation or ILoopOperation or IVariableDeclaratorOperation or ILocalReferenceOperation or IAddressOfOperation ||
                           op is IInvocationOperation { TargetMethod.RefKind: not RefKind.None } || op.Type is IPointerTypeSymbol || SourceCompiler.IsObject(op.Type)) {
                    return false;
                }
            }
            return true;
        }
        
        private static ObjectPlan Analyze(SourceMethod method, Flow flow, Dictionary<IMethodSymbol, Origins> summaries, Dictionary<IMethodSymbol, IBlockOperation> scalarBodies, List<Action> packFrames, DispatchPlan dispatch) {
            ObjectPlan plan = new() {
                Dispatch = dispatch
            };
            if (!method.Defined) {
                return plan;
            }
            List<IOperation> operations = flow.Operations;
            ControlFlowGraph? cfg = flow.Graph;
            // CFG captures and the original operations share source syntax. Missing mappings
            // are conservative. Writes outside the site's strongly connected component
            // cannot feed an object back to another evaluation of that site.
            Dictionary<SyntaxNode, HashSet<int>> blocks = [ ];
            Dictionary<int, HashSet<int>> reach = [ ];
            if (cfg != null) {
                foreach (BasicBlock block in cfg.Blocks) {
                    foreach (IOperation top in block.Operations.Concat(block.BranchValue == null ?
                        [ ] :
                        new[] {
                            block.BranchValue
                        })) {
                        foreach (IOperation mapped in top.DescendantsAndSelf()) {
                            if (!blocks.TryGetValue(mapped.Syntax, out HashSet<int>? set)) {
                                blocks.Add(mapped.Syntax, set = [ ]);
                            }
                            set.Add(block.Ordinal);
                        }
                    }
                }
            }
            HashSet<int> Reach(int from) {
                if (reach.TryGetValue(from, out HashSet<int>? cached)) {
                    return cached;
                }
                HashSet<int> visited = [ from ];
                Stack<int> work = new();
                work.Push(from);
                while (work.TryPop(out int i)) {
                    BasicBlock block = cfg!.Blocks[i];
                    if (block.ConditionalSuccessor?.Destination is { } yes && visited.Add(yes.Ordinal)) {
                        work.Push(yes.Ordinal);
                    }
                    if (block.FallThroughSuccessor?.Destination is { } next && visited.Add(next.Ordinal)) {
                        work.Push(next.Ordinal);
                    }
                }
                reach.Add(from, visited);
                return visited;
            }
            IEnumerable<int> Successors(int id) {
                BasicBlock block = cfg!.Blocks[id];
                if (block.ConditionalSuccessor?.Destination is { } yes) {
                    yield return yes.Ordinal;
                }
                if (block.FallThroughSuccessor?.Destination is { } next) {
                    yield return next.Ordinal;
                }
            }
            
            Dictionary<int, int> components = cfg == null || !operations.Any(op => op is ILoopOperation) ?
                [ ] :
                Components(cfg.Blocks.Select(b => b.Ordinal), Successors);
            
            bool Repeats(IOperation site) {
                return EnclosingLoop(site) != null &&
                       (!blocks.TryGetValue(site.Syntax, out HashSet<int>? locations) ||
                        locations.Any(id => Successors(id).Any(next => components[next] == components[id])));
            }
            
            PlanResults(method, flow, plan, summaries, Repeats);
            if (!flow.HasHolders) {
                FindScalars(flow, plan, scalarBodies);
            }
            List<(IOperation Site, ILoopOperation Loop)> repeated = ValidateAndCollectSites(flow, plan, summaries);
            repeated.RemoveAll(entry => !Repeats(entry.Site));
            if (repeated.Count != 0) {
                Dictionary<int, HashSet<ISymbol>>? live = cfg == null ? null : LoopCarriedBindings(cfg, components, flow.Events, plan.LastUseCopies);
                PlanRegions(flow, plan, summaries, repeated, Carried, CanCarry);
                
                bool CanCarry(IOperation site, IOperation write) {
                    return !blocks.TryGetValue(site.Syntax, out HashSet<int>? a) ||
                           !blocks.TryGetValue(write.Syntax, out HashSet<int>? b) || a.Any(i => b.Any(j => components[i] == components[j]));
                }
                
                bool Carried(IOperation site, ISymbol binding) {
                    return live == null || !blocks.TryGetValue(site.Syntax, out HashSet<int>? locations) ||
                           locations.Any(id => live.TryGetValue(components[id], out HashSet<ISymbol>? bindings) && bindings.Contains(binding));
                }
            }
            foreach (Region region in plan.Regions.Values.Distinct()) {
                if (region.Lifetime.Sequential || region.Lifetime.Members.Count == 0) {
                    continue;
                }
                if (region.Capacity == 2 && region.Lifetime.Members.Single().Item1 is IObjectCreationOperation site && EnclosingLoop(site) == null &&
                    ConstructionParent(site) is IVariableInitializerOperation { Parent: IVariableDeclaratorOperation holder } && plan.Scalars.ContainsKey(holder.Symbol)) {
                    region.Lifetime.ScalarHolder = holder.Symbol;
                    continue;
                }
                // A helper cannot update the caller's private counters. Inspect
                // the actual roots at selection instead when all are addressable.
                if (region.SelectionLoop != null && region.Lifetime.Members.All(edge => edge.Item1 is IObjectCreationOperation &&
                                                                                        EnclosingLoop(edge.Item1) == null && plan.FrameSites.Contains(edge.Item1))) {
                    if (region.Capacity == 2 || flow.Captures.Any(edge =>
                        flow.Value(edge.Receiver).Sites.Any(receiver => region.Lifetime.Members.Contains((receiver, edge.Field))))) {
                        region.Lifetime.Release = Reclamation.ObservedRoots;
                    }
                }
            }
            ValidateCaptures(flow, plan, Repeats);
            SplitReadOnlyOwners(flow, plan);
            if (method.Body == null) {
                return plan;
            }
            PlanBindingEnds(method.Body, flow, plan);
            bool Exclusive(IOperation first, IOperation second) {
                return blocks.TryGetValue(first.Syntax, out HashSet<int>? a) && blocks.TryGetValue(second.Syntax, out HashSet<int>? b) &&
                       !a.Any(i => b.Any(j => Reach(i).Contains(j) || Reach(j).Contains(i)));
            }
            
            // Returned references may be observed after this method exits. Only
            // mutually exclusive constructions can share their destination.
            if (flow.HasHolders) {
                // A copied holder or an interior alias can outlive its last
                // syntactic use. Reserve distinct slots through scope exit.
                return plan;
            }
            ReuseSlots(plan.ResultMembers, plan, summaries, Exclusive, true);
            packFrames.Add(() => ReuseFrameSlots(method.Body, flow, plan, summaries, Exclusive));
            return plan;
        }
        
        private static void PlanResults(SourceMethod method, Flow flow, ObjectPlan plan, Dictionary<IMethodSymbol, Origins> summaries, Func<IOperation, bool> repeats) {
            List<IOperation> operations = flow.Operations;
            Origins result = flow.Result;
            plan.ReturnsBorrow = SourceCompiler.IsObject(method.Symbol.ReturnType) && result.Sites.Count == 0 && !result.EmbeddedStorage;
            plan.Mixed = result.EmbeddedStorage || result.Sites.Count != 0 && (result.Arguments.Count != 0 || result.Static || result.Null);
            plan.CallerSites.UnionWith(flow.Owned);
            bool separateRoots = result.SeparateRoots;
            foreach (IOperation site in operations.Where(flow.Owned.Contains)) {
                bool root = result.Sites.Contains(site);
                if (result.EmbeddedStorage || !root || separateRoots || site is IInvocationOperation call && summaries[call.TargetMethod].HasResultMembers) {
                    if (repeats(site)) {
                        throw CompilationError.At(site.Syntax, "Cannot bound a repeated caller-owned graph member.", "CCSC1002");
                    }
                    plan.ResultMembers.Add(site);
                    // A nested factory has its own destination. Return its actual root pointer.
                    plan.Mixed |= root;
                }
            }
            plan.UsesRootSlot = plan.CallerSites.Count > plan.ResultMembers.Count;
            if (result.Unknown) {
                throw CompilationError.At(method.Body!.Syntax, "Cannot establish the lifetime of this interior object result.", "CCSC1002");
            }
        }
        
        internal static IOperation ConstructionValue(IOperation value) {
            return value is IConversionOperation { IsImplicit: true, OperatorMethod: null, Operand: IObjectCreationOperation creation } &&
                   SymbolEqualityComparer.Default.Equals(creation.Type, value.Type) ?
                creation :
                value;
        }
        
        private static IOperation? ConstructionParent(IOperation site) {
            return site.Parent is IConversionOperation conversion && ConstructionValue(conversion) == site ? conversion.Parent : site.Parent;
        }
        
        private static void FindScalars(Flow flow, ObjectPlan plan, Dictionary<IMethodSymbol, IBlockOperation> scalarBodies) {
            List<IOperation> operations = flow.Operations;
            foreach (IObjectCreationOperation construction in operations.OfType<IObjectCreationOperation>()) {
                if (construction.Constructor != null && scalarBodies.TryGetValue(construction.Constructor, out IBlockOperation? body)) {
                    plan.ScalarConstructors.Add(construction, body);
                }
            }
            HashSet<ISymbol> rebound = new(SymbolEqualityComparer.Default);
            foreach (ISimpleAssignmentOperation write in operations.OfType<ISimpleAssignmentOperation>()) {
                if (BindingSymbol(write.Target) is { } target) {
                    rebound.Add(target);
                }
            }
            Dictionary<ILocalSymbol, IObjectCreationOperation> candidates = new(SymbolEqualityComparer.Default);
            foreach (IOperation op in operations) {
                if (op is IVariableDeclaratorOperation { Symbol.RefKind: RefKind.None } variable &&
                    variable.GetVariableInitializer() is { } initializer && ConstructionValue(initializer.Value) is IObjectCreationOperation creation && SourceCompiler.IsObject(variable.Symbol.Type) && !rebound.Contains(variable.Symbol) &&
                    !SourceCompiler.IsObject(creation.Type!.BaseType) && (creation.Constructor!.IsImplicitlyDeclared || plan.ScalarConstructors.ContainsKey(creation))) {
                    candidates.Add(variable.Symbol, creation);
                    plan.Scalars.Add(variable.Symbol, new(SymbolEqualityComparer.Default));
                }
            }
            // Fold only side-effect-free operands. A site in a loop may
            // represent several simultaneous identities, even through aliases.
            HashSet<IOperation> folded = [ ];
            foreach (IBinaryOperation comparison in operations.OfType<IBinaryOperation>()) {
                if (comparison.OperatorMethod != null || comparison.OperatorKind is not (BinaryOperatorKind.Equals or BinaryOperatorKind.NotEquals)) {
                    continue;
                }
                IOperation left = Operand(comparison.LeftOperand);
                IOperation right = Operand(comparison.RightOperand);
                if (!FreshOrNull(left, out IOperation? a) || !FreshOrNull(right, out IOperation? b) ||
                    a == null && b == null || a != null && a == b && EnclosingLoop(a) != null) {
                    continue;
                }
                plan.IdentityResults.Add(comparison, a == b == (comparison.OperatorKind == BinaryOperatorKind.Equals));
                folded.Add(left);
                folded.Add(right);
            }
            
            static IOperation Operand(IOperation value) {
                return value is IConversionOperation { IsImplicit: true, Conversion.IsReference: true, OperatorMethod: null } conversion ? Unwrap(conversion.Operand) : Unwrap(value);
            }
            
            bool FreshOrNull(IOperation value, out IOperation? site) {
                site = null;
                if (value.ConstantValue is { HasValue: true, Value: null }) {
                    return true;
                }
                if (value is not ILocalReferenceOperation { Local.RefKind: RefKind.None } || !SourceCompiler.IsObject(value.Type)) {
                    return false;
                }
                Origins origins = flow.Value(value);
                if (origins.Null || origins.Static || origins.Unknown || origins.Interior || origins.Arguments.Count != 0 ||
                    origins.Reads.Count != 0 || origins.Sites.Count != 1 || origins.Sites.Single() is not IObjectCreationOperation creation) {
                    return false;
                }
                site = creation;
                return true;
            }
            
            if (candidates.Count == 0) {
                return;
            }
            // Reference-only cycles with no observable links need no stores.
            // Walk from observed holders to their potential children. Primitive
            // field reads and constructor effects remain in ordinary lowering.
            Dictionary<ILocalSymbol, List<ISimpleAssignmentOperation>> links = new(SymbolEqualityComparer.Default);
            HashSet<ILocalSymbol> observed = new(SymbolEqualityComparer.Default);
            foreach (ILocalReferenceOperation use in operations.OfType<ILocalReferenceOperation>()) {
                if (folded.Contains(use) || !candidates.ContainsKey(use.Local)) {
                    continue;
                }
                if (use.Parent is IFieldReferenceOperation field && field.Instance == use) {
                    if (SourceCompiler.IsObjectScalar(field.Type!)) {
                        continue;
                    }
                    if (field.Parent is ISimpleAssignmentOperation { IsRef: false, Parent: IExpressionStatementOperation } write && write.Target == field &&
                        (write.Value is ILocalReferenceOperation { Local.RefKind: RefKind.None } || write.Value.ConstantValue is { HasValue: true, Value: null })) {
                        if (!links.TryGetValue(use.Local, out List<ISimpleAssignmentOperation>? stores)) {
                            links.Add(use.Local, stores = [ ]);
                        }
                        stores.Add(write);
                        continue;
                    }
                }
                if (use.Parent is ISimpleAssignmentOperation {
                        IsRef: false, Parent: IExpressionStatementOperation,
                        Target: IFieldReferenceOperation { Instance: ILocalReferenceOperation holder }
                    } assignment &&
                    assignment.Value == use && candidates.ContainsKey(holder.Local)) {
                    continue;
                }
                observed.Add(use.Local);
            }
            Stack<ILocalSymbol> pending = new(observed);
            while (pending.TryPop(out ILocalSymbol? holder)) {
                if (links.TryGetValue(holder, out List<ISimpleAssignmentOperation>? stores)) {
                    foreach (ISimpleAssignmentOperation store in stores) {
                        if (store.Value is ILocalReferenceOperation child && observed.Add(child.Local)) {
                            pending.Push(child.Local);
                        }
                    }
                }
            }
            foreach ((ILocalSymbol holder, List<ISimpleAssignmentOperation> stores) in links) {
                if (!observed.Contains(holder)) {
                    foreach (ISimpleAssignmentOperation store in stores) {
                        plan.DeadLinks.Add(store);
                        folded.Add(((IFieldReferenceOperation) store.Target).Instance!);
                        folded.Add(store.Value);
                    }
                }
            }
            
            // A conditional reference can select addresses instead of copying
            // values when its only observations are through primitive fields.
            Dictionary<IConditionalOperation, ILocalSymbol> choices = [ ];
            foreach (IVariableDeclaratorOperation variable in operations.OfType<IVariableDeclaratorOperation>()) {
                if (variable.Symbol.RefKind != RefKind.None || variable.GetVariableInitializer()?.Value is not IConditionalOperation {
                        IsRef: false, WhenTrue: ILocalReferenceOperation left, WhenFalse: ILocalReferenceOperation right
                    } choice ||
                    !candidates.ContainsKey(left.Local) || !candidates.ContainsKey(right.Local)) {
                    continue;
                }
                HashSet<IFieldSymbol> fields = new(SymbolEqualityComparer.Default);
                bool eligible = true;
                foreach (ILocalReferenceOperation use in operations.OfType<ILocalReferenceOperation>()) {
                    if (folded.Contains(use) || !SymbolEqualityComparer.Default.Equals(use.Local, variable.Symbol)) {
                        continue;
                    }
                    if (IncludeCall(use, fields)) {
                        continue;
                    }
                    if (use.Parent is not IFieldReferenceOperation field || field.Instance != use || !SourceCompiler.IsObjectScalar(field.Field.Type)) {
                        eligible = false;
                        break;
                    }
                    fields.Add(field.Field);
                }
                if (eligible) {
                    choices.Add(choice, variable.Symbol);
                    plan.ScalarChoices.Add(variable.Symbol, fields);
                }
            }
            foreach (IOperation op in operations) {
                if (op is ILocalReferenceOperation local && !folded.Contains(op) && flow.Value(local).Sites.Count == 1 && flow.Value(local).Sites.First() is IObjectCreationOperation origin) {
                    if (ConstructionParent(origin) is not IVariableInitializerOperation { Parent: IVariableDeclaratorOperation root } || !plan.Scalars.TryGetValue(root.Symbol, out HashSet<IFieldSymbol>? fields)) {
                        continue;
                    }
                    if (op.Parent is IFieldReferenceOperation field && field.Instance == op) {
                        fields.Add(field.Field);
                    } else if (op.Parent is IConditionalOperation choice && choices.TryGetValue(choice, out ILocalSymbol? selected) && choice.Condition != op) {
                        fields.UnionWith(plan.ScalarChoices[selected]);
                    } else if (IncludeCall(local, fields)) {
                        continue;
                    } else if (op.Parent is IVariableInitializerOperation { Parent: IVariableDeclaratorOperation alias } && alias.Symbol.RefKind == RefKind.None &&
                               !rebound.Contains(alias.Symbol)) {
                        plan.ScalarAliases[alias.Symbol] = root.Symbol;
                    } else {
                        plan.Scalars.Remove(root.Symbol);
                    }
                }
            }
            bool IncludeCall(ILocalReferenceOperation use, HashSet<IFieldSymbol> fields) {
                IInvocationOperation? call = use.Parent switch {
                    IInvocationOperation instance when instance.Instance == use => instance,
                    IArgumentOperation { Parent: IInvocationOperation { TargetMethod.IsStatic: true } helper } => helper,
                    _ => null
                };
                if (call == null || !scalarBodies.TryGetValue(call.TargetMethod, out IBlockOperation? body)) {
                    return false;
                }
                foreach (IFieldReferenceOperation access in body.Descendants().OfType<IFieldReferenceOperation>()) {
                    fields.Add(access.Field);
                }
                plan.ScalarCalls[call] = body;
                return true;
            }
            
            foreach ((ILocalSymbol root, IObjectCreationOperation site) in candidates) {
                if (plan.CallerSites.Contains(site) || EnclosingLoop(site) != null && plan.Scalars.TryGetValue(root, out HashSet<IFieldSymbol>? used) &&
                    used.Any(f => SourceCompiler.IsObject(f.Type))) {
                    plan.Scalars.Remove(root);
                }
            }
            foreach ((IConditionalOperation choice, ILocalSymbol selected) in choices) {
                if (!plan.Scalars.ContainsKey(((ILocalReferenceOperation) choice.WhenTrue).Local) &&
                    !plan.Scalars.ContainsKey(((ILocalReferenceOperation) choice.WhenFalse!).Local)) {
                    plan.ScalarChoices.Remove(selected);
                }
            }
            foreach ((ILocalSymbol alias, ILocalSymbol root) in plan.ScalarAliases.ToArray()) {
                if (!plan.Scalars.ContainsKey(root)) {
                    plan.ScalarAliases.Remove(alias);
                }
            }
        }
        
        private static List<(IOperation Site, ILoopOperation Loop)> ValidateAndCollectSites(Flow flow, ObjectPlan plan, Dictionary<IMethodSymbol, Origins> summaries) {
            List<IOperation> operations = flow.Operations;
            bool mayAllocate = flow.HasHolders && operations.Any(flow.NeedsStorage);
            
            void RequireNonNull(IOperation? operand) {
                if (operand != null && SourceCompiler.IsObject(operand.Type) && flow.Unproven(operand)) {
                    throw CompilationError.At(operand.Syntax, "Cannot prove this object reference is non-null. Guard a local copy before using it.", "CCSC1002");
                }
            }
            
            List<(IOperation Site, ILoopOperation Loop)> repeated = [ ];
            foreach (IOperation operation in operations) {
                IOperation? receiver = operation switch {
                    IFieldReferenceOperation field => field.Instance,
                    IInvocationOperation invocation => invocation.Instance,
                    IPropertyReferenceOperation property => property.Instance,
                    IArgumentOperation { Parameter: { } p } arg when SourceCompiler.IsObject(p.Type) && p.NullableAnnotation != NullableAnnotation.Annotated && (p.ContainingSymbol is not IMethodSymbol target || !summaries.ContainsKey(target)) => arg.Value,
                    _ => null
                };
                RequireNonNull(receiver);
                if (operation is IBinaryOperation or IUnaryOperation or IConversionOperation && SourceCompiler.MemberTarget(operation) is { } memberMethod) {
                    foreach (IParameterSymbol parameter in memberMethod.Parameters) {
                        if (SourceCompiler.IsObject(parameter.Type) && parameter.NullableAnnotation != NullableAnnotation.Annotated) {
                            RequireNonNull(SourceCompiler.Actual(operation, parameter.Ordinal));
                        }
                    }
                }
                if (operation is ISimpleAssignmentOperation { Target: IPropertyReferenceOperation access } write &&
                    access.Property.SetMethod is { } setter && summaries.ContainsKey(setter) &&
                    SourceCompiler.IsObject(access.Type) && setter.Parameters[^1].NullableAnnotation != NullableAnnotation.Annotated) {
                    RequireNonNull(write.Value);
                }
                if (operation is ICompoundAssignmentOperation compound && flow.NeedsStorage(compound) && !flow.LocalHolder(compound.Target)) {
                    throw CompilationError.At(compound.Syntax, "Cannot publish a fresh compound result through a borrowed target.", "CCSC1002");
                }
                if (operation is ISimpleAssignmentOperation { Target: IPropertyReferenceOperation { Instance: { } instance } } assignmentOp &&
                    (SourceCompiler.IsObject(assignmentOp.Type) || SourceCompiler.HasReferences(assignmentOp.Type)) &&
                    instance is not IInstanceReferenceOperation { ReferenceKind: InstanceReferenceKind.ImplicitReceiver } &&
                    !(instance is IInstanceReferenceOperation && SourceCompiler.IsStruct(instance.Type) && !mayAllocate && assignmentOp.Value is IParameterReferenceOperation) &&
                    !(instance is IInstanceReferenceOperation && (flow.ClassConstructor || flow.IsStructConstructor)) &&
                    !(flow.AutoStore(assignmentOp) is { } backing && flow.Publish(instance, backing, assignmentOp.Value)) &&
                    (SourceCompiler.IsObject(instance.Type) ? flow.Value(instance).Arguments.Count != 0 || flow.Value(instance).Interior || flow.Value(instance).Static : !flow.LocalHolder(instance))) {
                    throw CompilationError.At(operation.Syntax, "Cannot establish the lifetime of a reference published through a borrowed property.", "CCSC1002");
                }
                if (mayAllocate && operation is IInvocationOperation call &&
                    (call.Instance != null && SourceCompiler.HasReferences(call.Instance.Type) && !call.TargetMethod.IsReadOnly && !flow.LocalHolder(call.Instance) ||
                     call.Arguments.Any(a => a.Parameter?.RefKind is RefKind.Ref or RefKind.Out && SourceCompiler.HasReferences(a.Value.Type) && !flow.LocalHolder(a.Value)))) {
                    throw CompilationError.At(call.Syntax, "Cannot prove a borrowed structure will not retain a local reference through this call.", "CCSC1002");
                }
                if (operation is ISimpleAssignmentOperation { IsRef: false } assignment && (SourceCompiler.HasReferences(assignment.Type) ||
                                                                                            assignment.Target is IFieldReferenceOperation part && SourceCompiler.IsStruct(part.Instance?.Type) && SourceCompiler.IsObject(part.Type))) {
                    if (assignment.Target is IFieldReferenceOperation destination && SourceCompiler.IsObject(destination.Instance?.Type) &&
                        !flow.LocalHolder(destination) && !(flow.ClassConstructor && destination.Instance is IInstanceReferenceOperation) &&
                        assignment.Value is not IDefaultValueOperation) {
                        throw CompilationError.At(assignment.Syntax, "Cannot publish a structure through a borrowed class receiver.", "CCSC1002");
                    }
                    if (!flow.LocalHolder(assignment.Target) && mayAllocate && assignment.Value is not IDefaultValueOperation) {
                        throw CompilationError.At(assignment.Syntax, "Cannot establish the lifetime of a fresh reference written through a borrowed structure.", "CCSC1002");
                    }
                    continue;
                }
                if (operation is ISimpleAssignmentOperation { Target: IFieldReferenceOperation member } store && SourceCompiler.IsObject(member.Type)) {
                    IOperation? owner = Receiver(member);
                    Origins target = flow.Value(owner);
                    Origins value = flow.Value(store.Value);
                    if (target.Interior || target.Arguments.Count != 0 || target.Static ||
                        target.Sites.Overlaps(plan.CallerSites) && (value.Unknown || value.Reads.Any(path => path.Receiver == null) || !value.Sites.IsSubsetOf(plan.CallerSites))) {
                        if (!flow.Publish(owner, member.Field, store.Value)) {
                            throw CompilationError.At(member.Syntax, "Cannot establish the lifetime of a reference stored through a borrowed or caller-owned receiver.", "CCSC1002");
                        }
                    }
                }
            }
            foreach (IOperation op in operations) {
                if (op is IVariableDeclaratorOperation variable && SourceCompiler.IsObject(variable.Symbol.Type) && variable.Symbol.RefKind != RefKind.None) {
                    throw CompilationError.At(op.Syntax, "By-reference object bindings are unsupported.");
                }
                if ((op is ICompoundAssignmentOperation || SourceCompiler.IsStruct(op.Type) || SourceCompiler.MemberTarget(op) != null) && flow.NeedsStorage(op)) {
                    if (!plan.CallerSites.Contains(op)) {
                        plan.FrameSites.Add(op);
                    }
                    if (EnclosingLoop(op) is { } loop) {
                        repeated.Add((op, loop));
                    }
                    continue;
                }
                if (!SourceCompiler.IsObject(op.Type) || SourceCompiler.MemberTarget(op) != null) {
                    continue;
                }
                switch (op) {
                    case IObjectCreationOperation { Constructor: not null } creation:
                        if (creation.Initializer != null && creation.Initializer.Initializers.Any(i => i is not ISimpleAssignmentOperation { Target: IFieldReferenceOperation { Field.IsStatic: false, Instance: IInstanceReferenceOperation } or IPropertyReferenceOperation { Instance: IInstanceReferenceOperation } })) {
                            throw CompilationError.At(op.Syntax, "Only direct field and property assignments are supported in object initializers.");
                        }
                        if ((creation.Constructor.IsImplicitlyDeclared && !summaries.ContainsKey(creation.Constructor) || plan.ScalarConstructors.ContainsKey(creation)) && op.Parent is IExpressionStatementOperation || ConstructionParent(op) is IVariableInitializerOperation { Parent: IVariableDeclaratorOperation v } && plan.Scalars.ContainsKey(v.Symbol)) {
                            continue;
                        }
                        break;
                    case IPropertyReferenceOperation:
                        continue;
                    case IInvocationOperation borrow when summaries.TryGetValue(borrow.TargetMethod, out Origins? summary) && summary.Sites.Count == 0 && !summary.EmbeddedStorage:
                        continue;
                    case IInvocationOperation:
                        break;
                    case ILocalReferenceOperation or IParameterReferenceOperation or IInstanceReferenceOperation or IFieldReferenceOperation { Field.IsStatic: true, Field.IsReadOnly: true }:
                    case IFieldReferenceOperation { Field.IsStatic: false }:
                    case { ConstantValue: { HasValue: true, Value: null } }:
                    case IConversionOperation { IsImplicit: true, OperatorMethod: null, Operand: IConditionalOperation }:
                    case IConversionOperation { Conversion.IsImplicit: true, Conversion.IsReference: true } upcast when SourceCompiler.IsObject(upcast.Operand.Type):
                    case IConversionOperation { Conversion.IsIdentity: true }:
                    case IConversionOperation { IsImplicit: true, OperatorMethod: null, Operand: IObjectCreationOperation constructed } conversion
                        when SymbolEqualityComparer.Default.Equals(constructed.Type, conversion.Type):
                    case IParenthesizedOperation or IConditionalOperation { IsRef: false } or ISimpleAssignmentOperation { IsRef: false }:
                    case IObjectOrCollectionInitializerOperation:
                        continue;
                    default:
                        throw CompilationError.At(op.Syntax, "Unsupported object reference, construction, or conversion.");
                }
                if (!plan.CallerSites.Contains(op)) {
                    plan.FrameSites.Add(op);
                }
                for (IOperation? parent = op.Parent; parent != null; parent = parent.Parent) {
                    if (parent is ILoopOperation loop) {
                        repeated.Add((op, loop));
                        break;
                    }
                }
            }
            return repeated;
        }
        
        // A normal scope exit and a jump leaving the same scopes retire the same
        // ownership units. A return retires the whole frame, including its metadata.
        private static void PlanBindingEnds(IBlockOperation body, Flow flow, ObjectPlan plan) {
            HashSet<ISymbol> counted = new(plan.Regions.Values.Where(r => r.Lifetime.Counted).SelectMany(r => r.Lifetime.Owners), SymbolEqualityComparer.Default);
            foreach (IndependentDomain domain in plan.Domains) {
                if (domain.Policy != Retirement.Unique) {
                    counted.UnionWith(domain.Roots);
                } else {
                    // A local declared inside a repeating outer scope is
                    // reinitialized on re-entry. Retire the previous suffix.
                    foreach (IVariableDeclaratorOperation variable in flow.Operations.OfType<IVariableDeclaratorOperation>()) {
                        if (domain.Roots.Contains(variable.Symbol) && EnclosingLoop(variable) != null) {
                            counted.Add(variable.Symbol);
                        }
                    }
                }
            }
            if (counted.Count == 0) {
                return;
            }
            foreach (IOperation operation in flow.Operations) {
                if (operation is IVariableDeclaratorOperation declaration && counted.Contains(declaration.Symbol) &&
                    declaration.GetVariableInitializer()?.Value.ConstantValue is { HasValue: true, Value: null } && EnclosingLoop(declaration) == null) {
                    plan.InitiallyEmpty.Add(declaration.Symbol);
                } else if (operation is IBlockOperation block) {
                    End(operation, block.Locals);
                } else if (operation is ILoopOperation iteration) {
                    End(operation, iteration.Locals);
                } else if (operation is IBranchOperation branch) {
                    for (IOperation? scope = branch.Parent; scope != null && scope != body; scope = scope.Parent) {
                        if (scope is ILoopOperation loop && (SymbolEqualityComparer.Default.Equals(branch.Target, loop.ContinueLabel) ||
                                                             SymbolEqualityComparer.Default.Equals(branch.Target, loop.ExitLabel))) {
                            break;
                        }
                        if (scope is IBlockOperation exited) {
                            End(operation, exited.Locals);
                        }
                    }
                }
            }
            
            void End(IOperation edge, IEnumerable<ILocalSymbol> bindings) {
                foreach (ILocalSymbol local in bindings) {
                    if (!counted.Contains(local)) {
                        continue;
                    }
                    if (!plan.EndBindings.TryGetValue(edge, out List<ILocalSymbol>? locals)) {
                        plan.EndBindings.Add(edge, locals = [ ]);
                    }
                    locals.Add(local);
                }
            }
        }
        
        // Limit the extra entry-frame storage chosen by this optimization.
        // Larger or unknown bounds retain the existing dynamic strategy.
        private const int REUSE_BYTES = 512;
        
        private static IParameterSymbol? Countdown(ILoopOperation loop, Flow flow) {
            if (loop is not IWhileLoopOperation {
                    ConditionIsTop: true, ConditionIsUntil: false, Condition:
                    IBinaryOperation {
                        OperatorKind: BinaryOperatorKind.GreaterThan, OperatorMethod: null,
                        LeftOperand: IIncrementOrDecrementOperation {
                            Kind: OperationKind.Decrement, IsPostfix: true,
                            Target: IParameterReferenceOperation count
                        },
                        RightOperand.ConstantValue: { HasValue: true, Value: 0 }
                    }
                } ||
                count.Parameter is not { RefKind: RefKind.None, Type.SpecialType: SpecialType.System_Int32 } ||
                EnclosingLoop(loop) != null || !Unchanged(flow, count.Parameter, count)) {
                return null;
            }
            return count.Parameter;
        }
        
        private static bool Unchanged(Flow flow, IParameterSymbol parameter, IOperation? except = null) {
            return parameter.RefKind == RefKind.None && flow.Operations.OfType<IParameterReferenceOperation>().All(read =>
                read == except || !SymbolEqualityComparer.Default.Equals(read.Parameter, parameter) || ReadOnlyUse(read));
        }
        
        private static int? MaskBound(IBinaryOperation binary) {
            if (binary is { OperatorKind: BinaryOperatorKind.And, OperatorMethod: null, Type.SpecialType: SpecialType.System_Int32 }) {
                if (binary.RightOperand.ConstantValue is { HasValue: true, Value: int mask } && mask >= 0) {
                    return mask;
                }
                if (binary.LeftOperand.ConstantValue is { HasValue: true, Value: int reverse } && reverse >= 0) {
                    return reverse;
                }
            }
            return null;
        }
        
        // Only add nonnegative ranges whose sum cannot wrap. A narrowing
        // conversion is harmless when the masked range fits the destination.
        private static int? Upper(IOperation value, IInvocationOperation? replacement, Flow flow, IObjectCreationOperation site, IParameterSymbol count) {
            int? Bound(IOperation operand) {
                return Upper(operand, replacement, flow, site, count);
            }
            if (value.ConstantValue is { HasValue: true, Value: int constant }) {
                return constant;
            }
            if (value is IBinaryOperation binary && MaskBound(binary) is int mask) {
                return mask;
            }
            if (value is IConversionOperation {
                OperatorMethod: null, Type.SpecialType: SpecialType.System_Int32,
                Operand: IBinaryOperation {
                    OperatorKind: BinaryOperatorKind.And, OperatorMethod: null, Type.SpecialType: SpecialType.System_UInt32,
                    RightOperand.ConstantValue: { HasValue: true, Value: uint unsigned }
                }
            } && unsigned <= int.MaxValue) {
                return (int) unsigned;
            }
            if (value is IBinaryOperation { OperatorKind: BinaryOperatorKind.Add, OperatorMethod: null, Type.SpecialType: SpecialType.System_Int32 } sum &&
                Bound(sum.LeftOperand) is int left && Bound(sum.RightOperand) is int right && left >= 0 && right >= 0 && left <= int.MaxValue - right) {
                return left + right;
            }
            if (value is IConditionalOperation { WhenFalse: { } other } choice && Bound(choice.WhenTrue) is int a && Bound(other) is int b && a >= 0 && b >= 0) {
                return Math.Max(a, b);
            }
            // The last prepend of a completed countdown observes zero.
            // CanReplace has already excluded surviving aliases. Require
            // an initially empty root, no intervening mutation and a direct
            // return of that same head with no early exit from construction.
            if (value is not IFieldReferenceOperation { Instance: ILocalReferenceOperation previous } read ||
                replacement?.Parent is not ISimpleAssignmentOperation { Target: ILocalReferenceOperation receiver } ||
                !SymbolEqualityComparer.Default.Equals(previous.Local, receiver.Local) ||
                !flow.Operations.OfType<IVariableDeclaratorOperation>().Any(v => SymbolEqualityComparer.Default.Equals(v.Symbol, receiver.Local) &&
                                                                                 v.GetVariableInitializer()?.Value.ConstantValue is { HasValue: true, Value: null }) ||
                flow.Operations.OfType<ILocalReferenceOperation>().Any(use => SymbolEqualityComparer.Default.Equals(use.Local, receiver.Local) &&
                                                                              use != receiver && use.Parent is not (IBinaryOperation { OperatorMethod: null } or IFieldReferenceOperation or
                                                                                  IConversionOperation { Conversion.IsReference: true, Parent: IBinaryOperation { OperatorMethod: null } })) ||
                flow.Operations.OfType<IFieldReferenceOperation>().Any(use => SymbolEqualityComparer.Default.Equals(use.Field, read.Field) &&
                                                                              use.Parent is not (IBinaryOperation { OperatorMethod: null } or IConditionalOperation) &&
                                                                              !(use.Parent is ICompoundAssignmentOperation { OperatorMethod: null } update && update.Value == use)) ||
                site.Parent is not ISimpleAssignmentOperation { Target: ILocalReferenceOperation head } ||
                EnclosingLoop(site) is not { Body: IBlockOperation { Operations.Length: 1 } body, Parent: IBlockOperation scope } loop ||
                site.Parent.Parent?.Parent != body || scope.Operations is not [
                    IVariableDeclarationGroupOperation declaration, IWhileLoopOperation test,
                    IReturnOperation { ReturnedValue: ILocalReferenceOperation result }
                ] || test != loop ||
                !SymbolEqualityComparer.Default.Equals(head.Local, result.Local) ||
                !declaration.Descendants().OfType<IVariableDeclaratorOperation>().Any(v => SymbolEqualityComparer.Default.Equals(v.Symbol, head.Local) &&
                                                                                           v.GetVariableInitializer()?.Value.ConstantValue is { HasValue: true, Value: null }) ||
                site.Initializer == null || site.Initializer.Descendants().Any(op => op is IInvocationOperation or IPropertyReferenceOperation or IArgumentOperation)) {
                return null;
            }
            foreach (IOperation initializer in site.Initializer.Initializers) {
                if (initializer is ISimpleAssignmentOperation {
                        Target: IFieldReferenceOperation field, Value: IBinaryOperation {
                            OperatorKind: BinaryOperatorKind.Add, OperatorMethod: null, LeftOperand: IParameterReferenceOperation parameter,
                            RightOperand.ConstantValue: { HasValue: true, Value: int offset }
                        }
                    } &&
                    SymbolEqualityComparer.Default.Equals(field.Field, read.Field) && SymbolEqualityComparer.Default.Equals(parameter.Parameter, count)) {
                    return offset;
                }
            }
            return null;
        }
        
        private static void PlanFactoryStorage(Dictionary<IMethodSymbol, ObjectPlan> plans, Dictionary<IMethodSymbol, Flow> flows) {
            if (!plans.Values.Any(p => p.RepeatedReceivers.Count != 0 || p.Replacements.Count != 0)) {
                return;
            }
            Dictionary<IMethodSymbol, List<(IMethodSymbol Caller, IInvocationOperation Call)>> incoming = new(SymbolEqualityComparer.Default);
            HashSet<Region> incompatible = [ ];
            // A virtual caller must use a common owner cell even when one
            // implementation also has bounded nonvirtual callers.
            foreach ((IMethodSymbol symbol, ObjectPlan plan) in plans) {
                if ((SourceCompiler.IsSlot(symbol) || plan.Dispatch.InterfaceTargets.Contains(symbol)) && plan.Transferred is { } shared) {
                    incompatible.Add(shared);
                }
            }
            foreach ((IMethodSymbol caller, Flow flow) in flows) {
                ObjectPlan owner = plans[caller];
                foreach (IInvocationOperation call in flow.Operations.OfType<IInvocationOperation>()) {
                    if (!plans.TryGetValue(call.TargetMethod, out ObjectPlan? target) || target.Transferred is not { } region) {
                        continue;
                    }
                    if (!incoming.TryGetValue(call.TargetMethod, out List<(IMethodSymbol, IInvocationOperation)>? edges)) {
                        incoming.Add(call.TargetMethod, edges = [ ]);
                    }
                    edges.Add((caller, call));
                    if (owner.CallerSites.Contains(call) && owner.Transferred is { } other && other != region) {
                        incompatible.Add(region);
                        incompatible.Add(other);
                    }
                }
            }
            foreach ((IMethodSymbol method, ObjectPlan factory) in plans) {
                if (method.MethodKind != MethodKind.Ordinary || !incoming.ContainsKey(method) || factory.Transferred is not { } region || incompatible.Contains(region) ||
                    factory.Regions.FirstOrDefault(pair => pair.Value == region).Key is not IObjectCreationOperation site ||
                    EnclosingLoop(site) is not { } loop) {
                    continue;
                }
                if (region.Storage == Backing.Exact && region.Extent is IParameterReferenceOperation extent && Unchanged(flows[method], extent.Parameter)) {
                    // Keep the lazy owner only across iterations with exactly
                    // the same extent. A skipped or zero-trip call stays empty.
                    foreach ((IMethodSymbol caller, IInvocationOperation call) in incoming[method]) {
                        ObjectPlan owner = plans[caller];
                        if (EnclosingLoop(call) is { } iteration && owner.RepeatedReceivers.TryGetValue(iteration, out List<IInvocationOperation>? calls) &&
                            calls.Contains(call) && SourceCompiler.Actual(call, extent.Parameter.Ordinal) is { } argument &&
                            (argument.ConstantValue.HasValue || argument is IParameterReferenceOperation input && Unchanged(flows[caller], input.Parameter))) {
                            owner.ReusableResults.Add(call);
                            region.PreserveOwner = true;
                        }
                    }
                }
                if (site.Constructor is not { IsImplicitlyDeclared: true } || EnclosingLoop(loop) != null ||
                    (region.Storage == Backing.Exact ? (region.Extent as IParameterReferenceOperation)?.Parameter : Countdown(loop, flows[method])) is not { } count ||
                    region.Storage == Backing.Exact && !Unchanged(flows[method], count)) {
                    continue;
                }
                TryCallerArray(region, count, site);
            }
            
            bool CanDiscardPredecessors(IMethodSymbol producer, IObjectCreationOperation site) {
                if (!producer.IsStatic || plans.ContainsKey(site.Constructor!) || site.Initializer == null ||
                    site.Parent is not ISimpleAssignmentOperation { Target: ILocalReferenceOperation head } ||
                    EnclosingLoop(site) is not { Body: IBlockOperation { Operations.Length: 1 } body, Parent: IBlockOperation scope } loop ||
                    Countdown(loop, flows[producer]) == null || site.Parent.Parent?.Parent != body ||
                    scope.Operations is not [ IVariableDeclarationGroupOperation declaration, IWhileLoopOperation, IReturnOperation { ReturnedValue: ILocalReferenceOperation result } ] ||
                    !SymbolEqualityComparer.Default.Equals(head.Local, result.Local) ||
                    !declaration.Descendants().OfType<IVariableDeclaratorOperation>().Any(v => SymbolEqualityComparer.Default.Equals(v.Symbol, head.Local) &&
                                                                                               v.GetVariableInitializer()?.Value.ConstantValue is { HasValue: true, Value: null })) {
                    return false;
                }
                IFieldSymbol? link = null;
                foreach (IOperation initializer in site.Initializer.Initializers) {
                    if (initializer is not ISimpleAssignmentOperation { Target: IFieldReferenceOperation field } write) {
                        return false;
                    }
                    if (write.Value is ILocalReferenceOperation previous && SymbolEqualityComparer.Default.Equals(previous.Local, head.Local)) {
                        if (link != null) {
                            return false;
                        }
                        link = field.Field;
                    } else if (!SourceCompiler.IsObjectScalar(field.Type!) || write.Value.DescendantsAndSelf().Any(op =>
                        op is ILocalReferenceOperation or IInvocationOperation or IFieldReferenceOperation or IArgumentOperation || SourceCompiler.MemberTarget(op) != null)) {
                        return false;
                    }
                }
                if (link == null) {
                    return false;
                }
                foreach ((IMethodSymbol caller, _) in incoming[producer]) {
                    if (!caller.IsStatic || !SourceCompiler.IsObjectScalar(caller.ReturnType) || caller.Parameters.Any(p => !SourceCompiler.IsObjectScalar(p.Type)) ||
                        flows[caller].Operations.Any(op => op is IFieldReferenceOperation read && SymbolEqualityComparer.Default.Equals(read.Field, link) ||
                                                           op is IInvocationOperation call && !SymbolEqualityComparer.Default.Equals(call.TargetMethod, producer) ||
                                                           op is IObjectCreationOperation creation && (creation.Constructor == null || !creation.Constructor.IsImplicitlyDeclared || plans.ContainsKey(creation.Constructor)) ||
                                                           op is IPropertyReferenceOperation or IAddressOfOperation or IVariableDeclaratorOperation { Symbol.RefKind: not RefKind.None } ||
                                                           op.Type is IPointerTypeSymbol || SourceCompiler.MemberTarget(op) != null)) {
                        return false;
                    }
                }
                return true;
            }
            
            // Trace the count backwards through a closed family of direct
            // forwarders. A cycle contributes no new input when it only copies
            // the same parameter. Every external edge needs a finite proof.
            void TryCallerArray(Region region, IParameterSymbol count, IObjectCreationOperation site) {
                HashSet<IParameterSymbol> seen = new(SymbolEqualityComparer.Default);
                HashSet<IMethodSymbol> methods = new(SymbolEqualityComparer.Default);
                Stack<IParameterSymbol> work = new();
                work.Push(count);
                int capacity = 1;
                List<(ObjectPlan Owner, IInvocationOperation Call, ILoopOperation? Loop, int Slots)> receivers = [ ];
                while (work.TryPop(out IParameterSymbol? current)) {
                    if (!seen.Add(current)) {
                        continue;
                    }
                    IMethodSymbol symbol = (IMethodSymbol) current.ContainingSymbol;
                    if (!methods.Add(symbol) || !incoming.TryGetValue(symbol, out List<(IMethodSymbol Caller, IInvocationOperation Call)>? edges)) {
                        return;
                    }
                    foreach ((IMethodSymbol caller, IInvocationOperation call) in edges) {
                        ObjectPlan owner = plans[caller];
                        IOperation? actual = SourceCompiler.Actual(call, current.Ordinal);
                        if (owner.CallerSites.Contains(call)) {
                            if (caller.MethodKind != MethodKind.Ordinary || owner.Transferred != region ||
                                actual is not IParameterReferenceOperation input || !Unchanged(flows[caller], input.Parameter)) {
                                return;
                            }
                            work.Push(input.Parameter);
                            continue;
                        }
                        ILoopOperation? iteration = EnclosingLoop(call);
                        bool replaces = owner.Replacements.Contains(call);
                        if (actual == null || !SymbolEqualityComparer.Default.Equals(site.Type, call.Type) || !owner.Received.ContainsKey(call) || iteration != null && !replaces &&
                            (!owner.RepeatedReceivers.TryGetValue(iteration, out List<IInvocationOperation>? calls) || !calls.Contains(call))) {
                            return;
                        }
                        int? bound = Upper(actual, replaces && SymbolEqualityComparer.Default.Equals(current, count) ? call : null, flows[caller], site, count);
                        if (bound == null) {
                            return;
                        }
                        capacity = Math.Max(capacity, bound.Value);
                        receivers.Add((owner, call, iteration, Math.Max(1, bound.Value)));
                    }
                }
                // A bounded chain whose consumers cannot inspect the link
                // needs just its last head. Do not fold a list that escapes to
                // another method, an initializer or an addressable reference.
                if (methods.Count == 1 && count.ContainingSymbol is IMethodSymbol producer &&
                    CanDiscardPredecessors(producer, site)) {
                    capacity = 1;
                    for (int i = 0; i < receivers.Count; i++) {
                        receivers[i] = receivers[i] with {
                            Slots = 1
                        };
                    }
                }
                long units = Units(site.Type!);
                if (!receivers.Any(r => r.Loop != null) || capacity > REUSE_BYTES / 8 / units ||
                    receivers.GroupBy(r => r.Owner).Any(group => group.Sum(r => units * r.Slots) +
                        group.Key.FixedResults.Sum(pair => Units(pair.Key.Type!) * pair.Value) > REUSE_BYTES / 8)) {
                    return;
                }
                region.CallerIndex = region.Storage == Backing.Exact ? region.Induction! : count;
                region.Capacity = capacity;
                foreach ((ObjectPlan owner, IInvocationOperation call, ILoopOperation? iteration, int slots) in receivers) {
                    owner.Received.Remove(call);
                    owner.ReusableResults.Remove(call);
                    owner.FixedResults.Add(call, slots);
                    if (iteration == null || owner.Replacements.Remove(call)) {
                        continue;
                    }
                    List<IInvocationOperation> calls = owner.RepeatedReceivers[iteration];
                    calls.Remove(call);
                    if (calls.Count == 0) {
                        owner.RepeatedReceivers.Remove(iteration);
                    }
                }
            }
        }
        
        private static void PlanRegionEnds(IBlockOperation body, Flow flow, ObjectPlan plan) {
            foreach (IInvocationOperation call in plan.Received.Keys.OfType<IInvocationOperation>()) {
                if (EnclosingLoop(call) == null) {
                    Schedule(call);
                }
            }
            foreach ((IOperation site, Region region) in plan.Regions) {
                if (region.Storage != Backing.Frame && region != plan.Transferred) {
                    Schedule(site);
                }
            }
            
            void Schedule(IOperation site) {
                // Restrict cleanup to a branch only when the construction
                // and every use are confined to that non-repeating block.
                IOperation? last = null;
                for (IOperation? scope = site.Parent; scope != null; scope = scope.Parent) {
                    if (scope is IBlockOperation && EnclosingLoop(scope) == null) {
                        last = RegionEnd(site, scope, flow, plan);
                        if (last != null || scope == body) {
                            break;
                        }
                    }
                }
                if (last == null ||
                    !flow.Operations.Any(op => op.Syntax.SpanStart >= last.Syntax.Span.End && op is IInvocationOperation or ILoopOperation)) {
                    return;
                }
                if (!plan.ReleaseAfter.TryGetValue(last, out List<IOperation>? ends)) {
                    plan.ReleaseAfter.Add(last, ends = [ ]);
                }
                ends.Add(site);
            }
        }
        
        // Bound an allocation group by the last complete statement that
        // can observe it. Follow local copies and interior borrows, including
        // calls returning references. A possible publication defeats the proof.
        private static IOperation? RegionEnd(IOperation site, IOperation scope, Flow flow, ObjectPlan plan) {
            if (scope is not IBlockOperation block || flow.HasHolders || flow.Captures.Count != 0 || plan.Domains.Count != 0 ||
                plan.CallerSites.Contains(site) || flow.Operations.Any(op => op is IAddressOfOperation or IVariableDeclaratorOperation { Symbol.RefKind: not RefKind.None } ||
                                                                             op is IArgumentOperation { Parameter.RefKind: not RefKind.None } || op.Type is IPointerTypeSymbol)) {
                return null;
            }
            HashSet<ILocalSymbol> aliases = new(SymbolEqualityComparer.Default);
            Queue<IOperation> pending = new();
            pending.Enqueue(site);
            IOperation? last = null;
            while (pending.TryDequeue(out IOperation? use)) {
                IOperation statement = use;
                while (statement.Parent != block) {
                    if (statement.Parent == null) {
                        return null;
                    }
                    statement = statement.Parent;
                }
                if (last == null || statement.Syntax.SpanStart > last.Syntax.SpanStart) {
                    last = statement;
                }
                for (IOperation? parent = use.Parent; parent != null; parent = parent.Parent) {
                    if (parent is IVariableInitializerOperation { Parent: IVariableDeclaratorOperation variable }) {
                        if (!Follow(variable.Symbol)) {
                            return null;
                        }
                        break;
                    }
                    if (parent is ISimpleAssignmentOperation assignment) {
                        // Links within the same construction group need no
                        // independent lifetime, even across loop iterations.
                        if (assignment.Parent is IObjectOrCollectionInitializerOperation initializer && initializer.Parent == site) {
                            break;
                        }
                        if (assignment.Target is not ILocalReferenceOperation target || !Follow(target.Local)) {
                            return null;
                        }
                        continue;
                    }
                    if (parent is IExpressionStatementOperation or IIsPatternOperation ||
                        parent is IBinaryOperation { OperatorMethod: null, OperatorKind: BinaryOperatorKind.Equals or BinaryOperatorKind.NotEquals }) {
                        break;
                    }
                    if (parent is IArgumentOperation { Parent: IInvocationOperation } or IConditionalOperation or IParenthesizedOperation or
                        IConversionOperation { OperatorMethod: null }) {
                        continue;
                    }
                    if (parent is not (IFieldReferenceOperation or IInvocationOperation) ||
                        parent is IInvocationOperation { TargetMethod.RefKind: not RefKind.None }) {
                        return null;
                    }
                    if (SourceCompiler.IsObjectScalar(parent.Type!) || parent.Type?.SpecialType == SpecialType.System_Void) {
                        break;
                    }
                    if (!SourceCompiler.IsObject(parent.Type)) {
                        return null;
                    }
                }
            }
            return last;
            
            bool Follow(ILocalSymbol local) {
                if (!block.Syntax.Span.Contains(local.DeclaringSyntaxReferences[0].Span) ||
                    plan.Regions.Any(pair => pair.Key != site && pair.Value.Lifetime.Owners.Contains(local))) {
                    return false;
                }
                if (aliases.Add(local)) {
                    foreach (ILocalReferenceOperation read in flow.Operations.OfType<ILocalReferenceOperation>()) {
                        if (SymbolEqualityComparer.Default.Equals(read.Local, local) &&
                            !(read.Parent is ISimpleAssignmentOperation write && write.Target == read)) {
                            pending.Enqueue(read);
                        }
                    }
                }
                return true;
            }
        }
        
        // The only persistent alias is the assignment target. Scalar arguments
        // may still inspect the old graph while evaluating its replacement.
        private static bool CanReplace(IInvocationOperation call, ILoopOperation loop, Flow flow, ObjectPlan plan) {
            if (call.Instance != null || call.Arguments.Any(a => !SourceCompiler.IsObjectScalar(a.Parameter!.Type)) ||
                call.Parent is not ISimpleAssignmentOperation { Parent: IExpressionStatementOperation, Target: ILocalReferenceOperation target } ||
                !loop.Body.Syntax.Span.Contains(call.Syntax.Span) || loop.Body.Syntax.Span.Contains(target.Local.DeclaringSyntaxReferences[0].Span) ||
                plan.CallerSites.Contains(call) || flow.Captures.Count != 0 ||
                plan.Regions.TryGetValue(call, out Region? region) && (region.Capacity != 2 || region.Lifetime.RootCount != 1 ||
                                                                       !region.Lifetime.Owners.Contains(target.Local) || region.GroupLoop != null)) {
                return false;
            }
            foreach (IOperation op in flow.Operations) {
                if (op is IAddressOfOperation or IVariableDeclaratorOperation { Symbol.RefKind: not RefKind.None } ||
                    op is IArgumentOperation { Parameter.RefKind: not RefKind.None } ||
                    op is IVariableDeclaratorOperation local && SymbolEqualityComparer.Default.Equals(local.Symbol.Type, call.Type) &&
                    !SymbolEqualityComparer.Default.Equals(local.Symbol, target.Local) ||
                    op is ISimpleAssignmentOperation write && SymbolEqualityComparer.Default.Equals(write.Target.Type, call.Type) &&
                    (write.Target is not ILocalReferenceOperation || write.Value != call && write.Value.ConstantValue is not { HasValue: true, Value: null })) {
                    return false;
                }
            }
            return true;
        }
        
        private static void ValidateCaptures(Flow flow, ObjectPlan plan, Func<IOperation, bool> repeats) {
            foreach (Capture edge in flow.Captures) {
                Origins receiver = flow.Value(edge.Receiver);
                Origins source = flow.Source(edge);
                // A base initializer can retain a child in the complete
                // construction's caller-owned result area.
                if (flow.ClassConstructor && edge.Call is IInvocationOperation { TargetMethod.MethodKind: MethodKind.Constructor } &&
                    edge.Receiver is IInstanceReferenceOperation && !source.Unknown && !source.Interior && source.Arguments.Count == 0 &&
                    source.Sites.Count != 0 && source.Sites.IsSubsetOf(plan.CallerSites)) {
                    continue;
                }
                if (edge.Path == null && flow.Publish(edge.Receiver, edge.Field, edge.Source)) {
                    continue;
                }
                if (edge.Path == null && !receiver.Unknown && !source.Unknown && receiver.Sites.Count != 0 &&
                    plan.Domains.Any(domain => domain.Policy == Retirement.Trace && source.Sites.IsSubsetOf(domain.Sites) &&
                                               (domain.Edges.Contains(edge.Field, SymbolEqualityComparer.Default) && receiver.Sites.IsSubsetOf(domain.Sites) ||
                                                receiver.Sites.All(holder => domain.Incoming.Contains((holder, edge.Field)))))) {
                    continue;
                }
                // A directly observed field needs no count updates inside the
                // callee. Every possible receiver must be covered.
                bool InternalWrite(Region region) {
                    return region.GroupLoop != null && receiver.Sites.IsSubsetOf(region.Sites) ||
                           region.Lifetime.ObserveRoots && receiver.Sites.Count != 0 && receiver.Sites.All(site =>
                               region.Lifetime.Members.Contains((site, edge.Field)) || region.Lifetime.ObservedEdges.Contains((site, edge.Field)) ||
                               region.Lifetime.Embedded.Count != 0 && SourceCompiler.IsStruct(site.Type));
                }
                
                if (receiver.Arguments.Count != 0 || receiver.Interior || receiver.Static ||
                    receiver.Sites.Overlaps(plan.CallerSites) && !source.Sites.IsSubsetOf(plan.CallerSites) ||
                    source.Unknown || source.Reads.Any(path => path.Receiver == null) || source.Sites.Any(s => repeats(s) &&
                                                                                                               (!plan.Regions.TryGetValue(s, out Region? policy) || !policy.Lifetime.Sequential && !InternalWrite(policy))) ||
                    plan.Regions.Values.Any(r => !r.Lifetime.Sequential && r.Lifetime.Owners.Contains(edge.Field) && !InternalWrite(r))) {
                    throw CompilationError.At(edge.Call.Syntax, "Cannot establish the lifetime or account for a pooled member write through this call.", "CCSC1002");
                }
            }
        }
        
        private static void SplitReadOnlyOwners(Flow flow, ObjectPlan plan) {
            HashSet<IOperation> holders = plan.Regions.Values.SelectMany(r => r.Lifetime.Paths).Select(path => path.Holder).ToHashSet();
            foreach ((IOperation site, Region region) in plan.Regions.ToArray()) {
                if (!holders.Contains(site) && region.GroupLoop == null && !region.Lifetime.Sequential && region.Lifetime.Paths.Count == 0 && region.Lifetime.Members.Count == 0 && site is IObjectCreationOperation creation &&
                    !SourceCompiler.IsObject(creation.Type!.BaseType) && (creation.Constructor!.IsImplicitlyDeclared || plan.ScalarConstructors.ContainsKey(creation)) &&
                    TrySplitOwners(creation, region, flow, plan)) {
                    plan.Regions.Remove(site);
                }
            }
        }
        
        // Eight bytes bound each padded primitive or pointer on the supported layouts.
        // Count nested fields without expanding repeated layouts exponentially.
        internal static long Units(ITypeSymbol type) {
            return Units(type, false);
        }
        
        internal static long Units(ITypeSymbol type, bool dispatchPrefix) {
            Dictionary<ITypeSymbol, long>? sizes = null;
            return Count(type);
            
            long Count(ITypeSymbol current) {
                if (sizes != null && sizes.TryGetValue(current, out long cached)) {
                    return cached;
                }
                long units = SourceCompiler.IsObject(current) && (dispatchPrefix || SourceCompiler.Lineage(current).Any(t => t.GetMembers().OfType<IMethodSymbol>().Any(SourceCompiler.IsSlot))) ? 1 : 0;
                foreach (IFieldSymbol field in SourceCompiler.Fields(current)) {
                    if (SourceCompiler.IsStruct(field.Type)) {
                        sizes ??= new(SymbolEqualityComparer.Default);
                        units += Count(field.Type);
                    } else {
                        units++;
                    }
                    if (sizes != null && units > int.MaxValue / 8) {
                        throw CompilationError.At(SourceCompiler.Declaration(field), "Nested structure exceeds the portable storage bound.", "CCSC1002");
                    }
                }
                long result = Math.Max(1, units);
                if (sizes != null) {
                    sizes[current] = result;
                }
                return result;
            }
        }
        
        // A closed local domain admits direct node release. An immutable
        // successor always points to an older node. Mutable edges instead
        // require a complete root set at a statement-free loop boundary.
        // A unit countdown visits each residue exactly once between cuts.
        // Prove the entire graph unreachable on the zero residue by walking
        // the executed suffix backwards. Reject any path around the cut.
        private static int? ResetPeriod(ILoopOperation loop, IParameterSymbol index, HashSet<ILocalSymbol> roots, bool allowUnrelated = false) {
            if (loop.Body.DescendantsAndSelf().Any(op => op is IBranchOperation)) {
                return null;
            }
            HashSet<ILocalSymbol> pending = new(roots, SymbolEqualityComparer.Default);
            int period = 1;
            return Clears(loop.Body) && pending.Count == 0 ? period : null;
            
            bool Clears(IOperation statement) {
                if (statement is IBlockOperation block) {
                    for (int i = block.Operations.Length - 1; i >= 0 && pending.Count != 0; i--) {
                        if (!Clears(block.Operations[i])) {
                            return false;
                        }
                    }
                    return true;
                }
                if (allowUnrelated && !statement.DescendantsAndSelf().OfType<IAssignmentOperation>().Any(a =>
                    a.Target is ILocalReferenceOperation local && pending.Contains(local.Local))) {
                    return true;
                }
                if (statement is IConditionalOperation {
                        Condition: IBinaryOperation {
                            OperatorKind: BinaryOperatorKind.Equals, OperatorMethod: null,
                            LeftOperand: IBinaryOperation bits, RightOperand.ConstantValue: { HasValue: true, Value: 0 }
                        }
                    } branch &&
                    MaskBound(bits) is int mask && mask < int.MaxValue && (mask & mask + 1) == 0 &&
                    (bits.LeftOperand is IParameterReferenceOperation left && SymbolEqualityComparer.Default.Equals(left.Parameter, index) ||
                     bits.RightOperand is IParameterReferenceOperation right && SymbolEqualityComparer.Default.Equals(right.Parameter, index))) {
                    period = Math.Max(period, mask + 1);
                    return Clears(branch.WhenTrue);
                }
                if (statement is IExpressionStatementOperation {
                    Operation: ISimpleAssignmentOperation {
                        Target: ILocalReferenceOperation target, Value.ConstantValue: { HasValue: true, Value: null }
                    }
                }) {
                    pending.Remove(target.Local);
                    return true;
                }
                return false;
            }
        }
        
        private static bool TryPlanIndependent(Flow flow, ObjectPlan plan, HashSet<IOperation> group, ILoopOperation loop) {
            // A domain owns every construction of its node types in this
            // invocation. Foreign references may leave it only as borrows.
            IObjectCreationOperation[] sites = flow.Operations.OfType<IObjectCreationOperation>().Where(group.Contains).ToArray();
            if (sites.Length != group.Count || sites.Any(site => !site.Constructor!.IsImplicitlyDeclared ||
                                                                 site.Parent is not ISimpleAssignmentOperation { Target: ILocalReferenceOperation, Parent: IExpressionStatementOperation } ||
                                                                 !plan.Regions.TryGetValue(site, out Region? region) || region.Capacity != 0 ||
                                                                 Units(site.Type!) > (int.MaxValue - 16) / 8 || flow.Owned.Contains(site))) {
                return false;
            }
            ITypeSymbol[] layouts = sites.Select(s => s.Type!).Distinct<ITypeSymbol>(SymbolEqualityComparer.Default).ToArray();
            bool Inside(ITypeSymbol? type) {
                return type != null && layouts.Contains(type, SymbolEqualityComparer.Default);
            }
            IFieldSymbol[] edges = layouts.Cast<INamedTypeSymbol>().SelectMany(t => SourceCompiler.Fields(t))
                .Where(f => !f.IsStatic && Inside(f.Type)).ToArray();
            if (edges.Length == 0 || plan.DeadLinks.Any(link => Inside(link.Target.Type))) {
                return false;
            }
            HashSet<ILocalSymbol> heads = new(SymbolEqualityComparer.Default);
            foreach (IObjectCreationOperation site in sites) {
                heads.Add(((ILocalReferenceOperation) ((ISimpleAssignmentOperation) site.Parent!).Target).Local);
            }
            HashSet<ILocalSymbol> roots = new(SymbolEqualityComparer.Default);
            bool retires = false, clears = false, mutable = false, unique = edges.Length == 1;
            HashSet<IOperation> borrows = [ ];
            HashSet<(IOperation Holder, IFieldSymbol Field)> incoming = [ ];
            bool ObserveHolder(IOperation? instance, IFieldSymbol field) {
                Origins value = flow.Value(instance);
                if (value.Unknown || value.Static || value.Interior || value.Reads.Count != 0 || value.Arguments.Count != 0 || value.Sites.Count != 1 ||
                    value.Sites.Single() is not IObjectCreationOperation { Constructor.IsImplicitlyDeclared: true, Initializer: null } holder ||
                    !plan.FrameSites.Contains(holder) || holder.Parent is not IVariableInitializerOperation { Parent: IVariableDeclaratorOperation variable } ||
                    variable.Parent?.Parent?.Parent != loop.Parent || holder.Syntax.Span.End > loop.Syntax.SpanStart) {
                    return false;
                }
                incoming.Add((holder, field));
                return true;
            }
            
            foreach (Capture capture in flow.Captures) {
                if (Inside(capture.Field.Type)) {
                    if (capture.Path != null || !Inside(capture.Field.ContainingType) && !ObserveHolder(capture.Receiver, capture.Field)) {
                        return false;
                    }
                    mutable |= Inside(capture.Field.ContainingType);
                } else if (Inside(capture.Field.ContainingType)) {
                    return false;
                }
            }
            foreach (IOperation op in flow.Operations) {
                if (op is IVariableDeclaratorOperation local && Inside(local.Symbol.Type)) {
                    if (plan.Scalars.ContainsKey(local.Symbol) || plan.Snapshots.Contains(local.Symbol)) {
                        return false;
                    }
                    roots.Add(local.Symbol);
                    unique &= local.GetVariableInitializer()?.Value.ConstantValue is { HasValue: true, Value: null };
                }
                if (op is IVariableDeclaratorOperation { Symbol.RefKind: not RefKind.None } or IAddressOfOperation ||
                    op is IArgumentOperation { Parameter.RefKind: not RefKind.None } ||
                    op is IInvocationOperation { TargetMethod.RefKind: not RefKind.None } || op.Type is IPointerTypeSymbol) {
                    return false;
                }
                if (op is IConversionOperation { Conversion.IsReference: true } converted && Inside(converted.Operand.Type) &&
                    SourceCompiler.IsObject(converted.Type) && !Inside(converted.Type)) {
                    return false;
                }
                if (Inside(op.Type) && (op is IParameterReferenceOperation or IInvocationOperation or
                                            IInstanceReferenceOperation { ReferenceKind: InstanceReferenceKind.ContainingTypeInstance } ||
                                        op is IFieldReferenceOperation read && (read.Field.IsStatic || !Inside(read.Field.ContainingType) && !ObserveHolder(read.Instance, read.Field)) ||
                                        op is IObjectCreationOperation && !group.Contains(op))) {
                    return false;
                }
                if (op is not ISimpleAssignmentOperation write || !SourceCompiler.IsObject(write.Target.Type)) {
                    continue;
                }
                if (!Inside(write.Target.Type)) {
                    // An outgoing borrow must outlive every use of the node.
                    if (write.Target is IFieldReferenceOperation foreign && Inside(foreign.Field.ContainingType)) {
                        Origins source = flow.Value(write.Value);
                        if (source.Unknown || source.Interior || source.Reads.Count != 0 ||
                            source.Sites.Any(site => EnclosingLoop(site) != null || !plan.FrameSites.Contains(site))) {
                            return false;
                        }
                        borrows.UnionWith(source.Sites);
                    }
                    continue;
                }
                if (write.Target is IFieldReferenceOperation field) {
                    mutable |= Inside(field.Field.ContainingType) && write.Parent is not IObjectOrCollectionInitializerOperation;
                    continue;
                }
                if (write.Parent is not IExpressionStatementOperation || write.Target is not ILocalReferenceOperation target || write.IsRef) {
                    return false;
                }
                if (group.Contains(write.Value) || SymbolEqualityComparer.Default.Equals(BindingSymbol(write.Value), target.Local)) {
                    continue;
                }
                if (loop.Body.Syntax.Span.Contains(write.Syntax.Span) && heads.Contains(target.Local)) {
                    retires = true;
                    clears |= write.Value.ConstantValue is { HasValue: true, Value: null };
                }
                unique &= write.Value.ConstantValue is { HasValue: true, Value: null } ||
                          write.Value is IFieldReferenceOperation { Instance: ILocalReferenceOperation owner } && SymbolEqualityComparer.Default.Equals(owner.Local, target.Local);
            }
            if (!retires || !heads.IsSubsetOf(roots) || (layouts.Length > 1 || incoming.Count > 0) && !mutable) {
                return false;
            }
            if (sites.Length == 1 && incoming.Count == 0 && borrows.Count == 0 && !flow.HasHolders &&
                sites[0].Parent?.Parent?.Parent == loop.Body && plan.Regions.Count == 1 &&
                Countdown(loop, flow) is { } index && ResetPeriod(loop, index, roots) is int period &&
                Units(sites[0].Type!) <= REUSE_BYTES / 8 / period) {
                Region bounded = new() {
                    Capacity = period, PeriodicIndex = index
                };
                bounded.Lifetime.Release = Reclamation.ScopeExit;
                bounded.Sites.Add(sites[0]);
                plan.Regions[sites[0]] = bounded;
                return true;
            }
            bool movesHead = !mutable && edges.Length == 1 && sites.All(site =>
                site.Initializer?.Initializers.OfType<ISimpleAssignmentOperation>().Any(a =>
                    a.Target is IFieldReferenceOperation field && SymbolEqualityComparer.Default.Equals(field.Field, edges[0]) &&
                    SymbolEqualityComparer.Default.Equals(BindingSymbol(a.Value), BindingSymbol(((ISimpleAssignmentOperation) site.Parent!).Target))) == true);
            // The head never links back into a previous period. A second
            // cursor may keep an arbitrary suffix, but can only advance in
            // that suffix or switch to the current chain. At a cut the other
            // bank is therefore free, regardless of the cursor's age.
            if (movesHead && sites.Length == 1 && roots.Count == 2 && incoming.Count == 0 && borrows.Count == 0 &&
                !flow.HasHolders && plan.Regions.Count == 1 && sites[0].Parent?.Parent?.Parent == loop.Body &&
                Countdown(loop, flow) is { } counter && ResetPeriod(loop, counter, heads, true) is int length &&
                Units(sites[0].Type!) <= REUSE_BYTES / 16 / length) {
                ILocalSymbol saved = roots.Single(local => !heads.Contains(local));
                bool closed = flow.Operations.OfType<IVariableDeclaratorOperation>().Where(v => roots.Contains(v.Symbol)).All(v =>
                    v.GetVariableInitializer()?.Value.ConstantValue is { HasValue: true, Value: null } && EnclosingLoop(v) == null);
                foreach (ISimpleAssignmentOperation write in flow.Operations.OfType<ISimpleAssignmentOperation>()) {
                    if (write.Target is not ILocalReferenceOperation local || !roots.Contains(local.Local) ||
                        write.Value == sites[0] || write.Value.ConstantValue is { HasValue: true, Value: null }) {
                        continue;
                    }
                    closed &= !heads.Contains(local.Local) && (write.Value is ILocalReferenceOperation head && heads.Contains(head.Local) ||
                                                               write.Value is IFieldReferenceOperation { Instance: ILocalReferenceOperation cursor } read &&
                                                               SymbolEqualityComparer.Default.Equals(read.Field, edges[0]) && SymbolEqualityComparer.Default.Equals(cursor.Local, saved));
                }
                if (closed) {
                    Region banks = new() {
                        Capacity = 2 * length, PeriodicIndex = counter, SavedSuffix = saved
                    };
                    banks.Lifetime.Release = Reclamation.ScopeExit;
                    banks.Sites.Add(sites[0]);
                    plan.Regions[sites[0]] = banks;
                    return true;
                }
            }
            unique &= roots.SetEquals(heads) && movesHead;
            Retirement policy = mutable ? Retirement.Trace : unique ? Retirement.Unique : Retirement.Counted;
            // Branching graphs and coupled layouts retire several edges or
            // sites per operation. Allow a larger burst in those domains.
            int idle = layouts.Length > 1 || policy == Retirement.Counted && edges.Length > 1 ? 2 * REUSE_BYTES : REUSE_BYTES;
            long largest = layouts.Max(Units);
            long stride = largest * 8 + (mutable ? 16 : unique ? 0 : edges.Length > 1 ? 8 : 4);
            // Avoid padding widely different layouts into a single cache.
            int limit = clears && largest - layouts.Min(Units) <= 1 ? (int) (idle / stride) : 0;
            IndependentDomain domain = new(sites, loop, layouts, edges, roots, policy, movesHead, limit);
            domain.Borrows.UnionWith(borrows);
            domain.Incoming.UnionWith(incoming);
            plan.Domains.Add(domain);
            foreach (IObjectCreationOperation site in sites) {
                plan.NodeSites.Add(site, domain);
                plan.Regions.Remove(site);
            }
            foreach (ISymbol binding in roots.Cast<ISymbol>().Concat(edges)) {
                plan.NodeBindings.Add(binding, domain);
            }
            return true;
        }
        
        private static void PlanRegions(Flow flow, ObjectPlan plan, Dictionary<IMethodSymbol, Origins> summaries, List<(IOperation Site, ILoopOperation Loop)> repeated, Func<IOperation, ISymbol, bool> carried, Func<IOperation, IOperation, bool> canCarry) {
            List<IOperation> operations = flow.Operations;
            Dictionary<ISymbol, Dictionary<SyntaxNode, (long Min, long Max)>> guards = new(SymbolEqualityComparer.Default);
            Dictionary<ILocalSymbol, (long Min, long Max)?> ranges = new(SymbolEqualityComparer.Default);
            Dictionary<ILocalSymbol, IOperation> initializers = new(SymbolEqualityComparer.Default);
            if (flow.HasHolders) {
                // Interior aliases and copied values need stable generations.
                // Use the same scope-owned region as a retained object chain.
                foreach ((IOperation site, ILoopOperation loop) in repeated) {
                    if (flow.ScalarScratch(site)) {
                        continue;
                    }
                    if (plan.CallerSites.Contains(site)) {
                        throw CompilationError.At(site.Syntax, "Cannot bound repeated embedded caller storage.", "CCSC1002");
                    }
                    Region region = new();
                    region.Lifetime.Release = Reclamation.ScopeExit;
                    plan.FrameSites.Remove(site);
                    plan.Regions.Add(site, region);
                    if (flow.ObserveValues(site, region)) {
                        continue;
                    }
                    long capacity = 1;
                    for (ILoopOperation? outer = loop; outer != null; outer = EnclosingLoop(outer)) {
                        int bound = TripBound(outer, site, IntegerRange);
                        if (bound < 0 || capacity * bound > int.MaxValue / 8 / Units(site.Type!)) {
                            region.Storage = Backing.Growing;
                            break;
                        }
                        capacity *= Math.Max(1, bound);
                    }
                    region.Capacity = (int) capacity;
                }
                return;
            }
            HashSet<(IOperation Holder, IOperation Child)> crossing = [ ];
            foreach ((IOperation site, ILoopOperation loop) in repeated) {
                Region region = new();
                HashSet<(IOperation, IFieldSymbol)> members = region.Lifetime.Members;
                bool repeatedMember = false;
                foreach (ISimpleAssignmentOperation assignment in operations.OfType<ISimpleAssignmentOperation>()) {
                    if (plan.DeadLinks.Contains(assignment) || !canCarry(site, assignment) || !SourceCompiler.IsObject(assignment.Target.Type) || !flow.Value(assignment.Value).Sites.Contains(site)) {
                        continue;
                    }
                    if (BindingSymbol(assignment.Target) is { } target) {
                        if (carried(site, target) && (target is IParameterSymbol || !loop.Body.Syntax.Span.Contains(target.DeclaringSyntaxReferences[0].Span))) {
                            region.Lifetime.Owners.Add(target);
                        }
                    } else if (assignment.Target is IFieldReferenceOperation field) {
                        IOperation? owner = Receiver(field);
                        foreach (IOperation holder in flow.Value(owner).Sites) {
                            if (holder is IObjectCreationOperation { Constructor.IsImplicitlyDeclared: true } &&
                                (holder.Parent is IExpressionStatementOperation || holder.Parent is IVariableInitializerOperation { Parent: IVariableDeclaratorOperation variable } &&
                                plan.Scalars.TryGetValue(variable.Symbol, out HashSet<IFieldSymbol>? usedFields) && !usedFields.Contains(field.Field))) {
                                continue;
                            }
                            region.Lifetime.Owners.Add(field.Field);
                            members.Add((holder, field.Field));
                            if (EnclosingLoop(holder) != null) {
                                repeatedMember = true;
                                if (EnclosingLoop(holder) != loop || !Current(owner, loop) || !Current(assignment.Value, loop)) {
                                    crossing.Add((holder, site));
                                }
                            }
                        }
                    }
                }
                foreach (Capture edge in flow.Captures) {
                    if (!flow.Source(edge).Sites.Contains(site) || !canCarry(site, edge.Call)) {
                        continue;
                    }
                    foreach (IOperation holder in flow.Value(edge.Receiver).Sites) {
                        if (EnclosingLoop(holder) == null && holder is IObjectCreationOperation && plan.FrameSites.Contains(holder)) {
                            region.Lifetime.Owners.Add(edge.Field);
                            members.Add((holder, edge.Field));
                            continue;
                        }
                        if (EnclosingLoop(holder) != loop) {
                            continue;
                        }
                        region.Lifetime.Owners.Add(edge.Field);
                        members.Add((holder, edge.Field));
                        repeatedMember = true;
                        if (edge.Path != null || !Current(edge.Receiver, loop) || !Current(edge.Source, loop)) {
                            crossing.Add((holder, site));
                        }
                    }
                }
                foreach (IVariableDeclaratorOperation local in operations.OfType<IVariableDeclaratorOperation>()) {
                    if (carried(site, local.Symbol) && !loop.Body.Syntax.Span.Contains(local.Syntax.Span) && local.GetVariableInitializer() is { } init && canCarry(site, init.Value) && flow.Value(init.Value).Sites.Contains(site)) {
                        region.Lifetime.Owners.Add(local.Symbol);
                    }
                }
                if (region.Lifetime.Owners.Count == 0) {
                    continue;
                }
                if (plan.CallerSites.Contains(site) && !TransferCandidate(site, loop)) {
                    throw CompilationError.At(site.Syntax, "Cannot prove that reusing the caller destination preserves a previous loop-carried identity.", "CCSC1002");
                }
                if (!repeatedMember) {
                    if (loop.Body.Syntax.Span.Contains(site.Syntax.Span)) {
                        region.SelectionLoop = loop;
                        region.Sites.Add(site);
                    }
                    // Each binding or stable field can retain at most one earlier generation.
                    // One more slot suffices for the evaluation currently in progress.
                    region.Capacity = checked(1 + region.Lifetime.RootCount);
                }
                plan.Regions.Add(site, region);
                plan.FrameSites.Remove(site);
            }
            if (plan.CallerSites.Any(site => plan.Regions.TryGetValue(site, out Region? region) && region.Capacity != 0)) {
                throw CompilationError.At(plan.CallerSites.First().Syntax, "Cannot safely reuse the caller destination.", "CCSC1002");
            }
            if (crossing.Count != 0) {
                foreach (IVariableDeclaratorOperation declaration in operations.OfType<IVariableDeclaratorOperation>()) {
                    if (declaration.Symbol is { RefKind: RefKind.None, Type.SpecialType: SpecialType.System_Int32 } && declaration.GetVariableInitializer() is { } init) {
                        initializers.Add(declaration.Symbol, init.Value);
                    }
                }
                foreach (ILocalReferenceOperation reference in operations.OfType<ILocalReferenceOperation>()) {
                    if (!ReadOnlyUse(reference)) {
                        initializers.Remove(reference.Local);
                    }
                }
            }
            
            // Only connected allocations need to share a lifetime. A retained chain
            // must not force an unrelated cycle in the same loop into a growing arena.
            List<(ILoopOperation Loop, HashSet<IOperation> Sites)> components = RegionComponents(repeated, plan).ToList();
            foreach ((ILoopOperation loop, HashSet<IOperation> group) in components) {
                if (group.All(plan.NodeSites.ContainsKey)) {
                    continue;
                }
                if (group.Overlaps(plan.CallerSites)) {
                    if (group.Count != 1) {
                        throw CompilationError.At(group.First().Syntax, "Cannot transfer multiple dynamic sites through one caller destination.", "CCSC1002");
                    }
                    IOperation member = group.Single();
                    Region result = plan.Regions[member];
                    if (!TransferCandidate(member, loop) || !NeedsBacking(loop, member, TripBound(loop, member, IntegerRange)) ||
                        !crossing.Contains((member, member)) || result.Lifetime.Members.Any(edge => edge.Item1 != member)) {
                        throw CompilationError.At(member.Syntax, "Cannot establish a transferable dynamic caller destination.", "CCSC1002");
                    }
                    SelectDynamic(result, loop, member);
                    plan.Transferred = result;
                    plan.Mixed = true;
                    continue;
                }
                bool local = group.All(s => loop.Body.Syntax.Span.Contains(s.Syntax.Span) && !plan.CallerSites.Contains(s));
                bool history = RetainsHistory(group);
                bool closed = local && (!crossing.Any(edge => group.Contains(edge.Child)) || CutsPreviousGeneration(loop, group, false));
                if (closed) {
                    Region graph = new() {
                        GroupLoop = loop, SelectionLoop = loop
                    };
                    graph.Sites.AddRange(operations.Where(group.Contains));
                    foreach (IOperation site in group) {
                        if (plan.Regions.TryGetValue(site, out Region? individual)) {
                            graph.Lifetime.Owners.UnionWith(individual.Lifetime.Owners.Where(o => o is not IFieldSymbol));
                            graph.Lifetime.Members.UnionWith(individual.Lifetime.Members.Where(edge => !group.Contains(edge.Item1)));
                        }
                        plan.FrameSites.Remove(site);
                        plan.Regions[site] = graph;
                    }
                    graph.Capacity = checked(1 + graph.Lifetime.RootCount);
                    graph.Lifetime.Owners.UnionWith(graph.Lifetime.Members.Select(edge => edge.Item2));
                } else if (local && group.Count == 1 && CutsPreviousGeneration(loop, group, true)) {
                    // At entry only the last root and its predecessor can be
                    // reachable. Construction needs one more distinct identity.
                    Region window = plan.Regions[group.Single()];
                    window.Lifetime.Release = Reclamation.SlidingWindow;
                    window.Capacity = 3;
                } else if (local && !history && TryObserveGraph(loop, group, plan, flow)) {
                    continue;
                } else {
                    if (local && history && group.All(site => NeedsBacking(loop, site, TripBound(loop, site, IntegerRange)))) {
                        // Disconnected chains of the same layout may share idle
                        // slots. Keep every bounded component on its cheaper path.
                        HashSet<IOperation> candidates = new(group);
                        ITypeSymbol? layout = group.First().Type;
                        if (group.All(s => SymbolEqualityComparer.Default.Equals(s.Type, layout))) {
                            foreach ((ILoopOperation other, HashSet<IOperation> peers) in components) {
                                if (other == loop && peers != group && peers.All(s => SymbolEqualityComparer.Default.Equals(s.Type, layout) &&
                                                                                      !plan.CallerSites.Contains(s) && loop.Body.Syntax.Span.Contains(s.Syntax.Span) &&
                                                                                      plan.Regions.TryGetValue(s, out Region? r) && r.Capacity == 0 && r.Storage == Backing.Frame &&
                                                                                      NeedsBacking(loop, s, TripBound(loop, s, IntegerRange))) &&
                                    RetainsHistory(peers) && !CutsPreviousGeneration(loop, peers, false) &&
                                    (peers.Count > 1 || !CutsPreviousGeneration(loop, peers, true))) {
                                    candidates.UnionWith(peers);
                                }
                            }
                        }
                        if (TryPlanIndependent(flow, plan, candidates, loop)) {
                            continue;
                        }
                    }
                    foreach (IOperation site in group) {
                        if (!plan.Regions.TryGetValue(site, out Region? policy) || policy.Capacity != 0) {
                            continue;
                        }
                        long capacity = 1;
                        for (ILoopOperation? outer = loop; outer != null; outer = EnclosingLoop(outer)) {
                            if (outer != loop && ConfinedToIteration(outer, true)) {
                                policy.Lifetime.ResetLoop = outer;
                                break;
                            }
                            int bound = TripBound(outer, site, IntegerRange);
                            if (local && history && outer == loop && EnclosingLoop(loop) == null &&
                                NeedsBacking(loop, site, bound)) {
                                if (ConsumedAfterLoop(loop, group)) {
                                    SelectDynamic(policy, loop, site);
                                    break;
                                }
                            }
                            if (bound < 0) {
                                if (outer is IWhileLoopOperation && site is IObjectCreationOperation { Initializer: { } init, Parent: ISimpleAssignmentOperation link } &&
                                    BindingSymbol(link.Target) is { } head && init.Initializers.OfType<ISimpleAssignmentOperation>().Any(a => SymbolEqualityComparer.Default.Equals(BindingSymbol(a.Value), head))) {
                                    throw CompilationError.At(site.Syntax, "This chain can retain earlier generations. No finite capacity was established for the selected storage policy.", "CCSC1003");
                                }
                                throw CompilationError.At(site.Syntax, "Cannot bound the live reference graph or prove that earlier generations can be reused.", "CCSC1002");
                            }
                            if (capacity * bound > int.MaxValue) {
                                throw CompilationError.At(site.Syntax, "The required region exceeds the portable index range.", "CCSC1002");
                            }
                            capacity *= bound;
                        }
                        if (policy.Storage != Backing.Frame) {
                            continue;
                        }
                        policy.Lifetime.Release = Reclamation.ScopeExit;
                        policy.Capacity = (int) Math.Max(capacity, 1);
                        if (policy.Capacity > 1 && EnclosingLoop(loop) == null) {
                            policy.Extent = RuntimeExtent(loop);
                            if (policy.Extent is not (null or IParameterReferenceOperation)) {
                                policy.ExtentLoop = loop;
                            }
                        }
                    }
                }
            }
            
            bool TransferCandidate(IOperation site, ILoopOperation loop) {
                return plan.CallerSites.Count == 1 && plan.UsesRootSlot && EnclosingLoop(loop) == null &&
                       loop.Body.Syntax.Span.Contains(site.Syntax.Span) &&
                       site is IObjectCreationOperation { Initializer: { } init, Parent: ISimpleAssignmentOperation { Target: ILocalReferenceOperation head } } &&
                       init.Initializers.OfType<ISimpleAssignmentOperation>().Any(write =>
                           SymbolEqualityComparer.Default.Equals(BindingSymbol(write.Value), head.Local));
            }
            
            void SelectDynamic(Region policy, ILoopOperation loop, IOperation site) {
                policy.Lifetime.Release = Reclamation.ScopeExit;
                policy.Extent = ExactExtent(loop, site);
                policy.Storage = policy.Extent == null ? Backing.Growing : Backing.Exact;
                if (policy.Extent != null) {
                    policy.Induction = ((IForLoopOperation) loop).Before[0].DescendantsAndSelf().OfType<IVariableDeclaratorOperation>().Single().Symbol;
                }
            }
            
            // Require positive evidence of a retained graph consumed beyond
            // the construction loop. A failed trip proof alone is insufficient.
            bool ConsumedAfterLoop(ILoopOperation loop, HashSet<IOperation> group) {
                return group.All(site => site is IObjectCreationOperation && !flow.Owned.Contains(site)) &&
                       operations.OfType<ILocalReferenceOperation>().Any(read =>
                           read.Syntax.SpanStart >= loop.Syntax.Span.End &&
                           (read.Parent is not ISimpleAssignmentOperation write || write.Target != read) &&
                           flow.Value(read).Sites.Overlaps(group));
            }
            
            // A lower-bound guard can leave the full positive int range.
            // A count representable as int need not fit a portable frame.
            bool NeedsBacking(ILoopOperation loop, IOperation site, int bound) {
                return bound < 0 || site is IObjectCreationOperation && bound > int.MaxValue / 8 / Units(site.Type!) &&
                    ExactExtent(loop, site) != null;
            }
            
            // Walk incoming links backwards. If a cross-generation edge
            // closes a cycle, revisiting a site can mean an older identity.
            bool RetainsHistory(HashSet<IOperation> group) {
                foreach ((IOperation holder, IOperation child) in crossing) {
                    if (!group.Contains(child) || !group.Contains(holder)) {
                        continue;
                    }
                    Stack<IOperation> pending = new();
                    HashSet<IOperation> visited = [ ];
                    pending.Push(holder);
                    while (pending.TryPop(out IOperation? current)) {
                        if (current == child) {
                            return true;
                        }
                        if (visited.Add(current) && plan.Regions.TryGetValue(current, out Region? region)) {
                            foreach ((IOperation parent, _) in region.Lifetime.Members) {
                                if (group.Contains(parent)) {
                                    pending.Push(parent);
                                }
                            }
                        }
                    }
                }
                return false;
            }
            
            IOperation? ExactExtent(ILoopOperation loop, IOperation site) {
                // Reuse the induction proof with the entire int range for
                // the otherwise unknown input. Do not assume an invariant
                // limit, unit step or non-wrapping progression from syntax.
                if (loop is not IForLoopOperation { Condition: IBinaryOperation test } ||
                    test.OperatorKind is not (BinaryOperatorKind.LessThan or BinaryOperatorKind.GreaterThan)) {
                    return null;
                }
                IOperation limit = Unwrap(test.OperatorKind == BinaryOperatorKind.LessThan ? test.RightOperand : test.LeftOperand);
                if (limit.Type?.SpecialType != SpecialType.System_Int32 ||
                    TripBound(loop, site, value => Unwrap(value) == limit ? (int.MinValue, int.MaxValue) : IntegerRange(value)) != int.MaxValue) {
                    return null;
                }
                return RuntimeExtent(loop, true);
            }
            
            // TripBound has already proved non-wrapping progression and a
            // portable maximum. Use the incoming count only when it is the
            // exact trip limit and there is one extent per invocation.
            IOperation? RuntimeExtent(ILoopOperation loop, bool readAtConstruction = false) {
                if (loop is not IForLoopOperation {
                    Condition: IBinaryOperation { OperatorKind: BinaryOperatorKind.LessThan or BinaryOperatorKind.GreaterThan } test,
                    AtLoopBottom: [ IExpressionStatementOperation { Operation.Kind: OperationKind.Increment } ]
                } counted || counted.Before[0].DescendantsAndSelf().OfType<IVariableDeclaratorOperation>().Single().GetVariableInitializer()?.Value.ConstantValue is not { HasValue: true, Value: 0 }) {
                    return null;
                }
                IOperation bound = Unwrap(test.OperatorKind == BinaryOperatorKind.LessThan ? test.RightOperand : test.LeftOperand);
                if (bound is ILocalReferenceOperation local && initializers.TryGetValue(local.Local, out IOperation? initializer) &&
                    !initializer.ConstantValue.HasValue && EnclosingLoop(initializer) == null) {
                    return bound;
                }
                // An implicit integer promotion is safe to read again. Never
                // replay a call, update or arbitrary conversion for sizing.
                IOperation operand = bound is IConversionOperation { IsImplicit: true, OperatorMethod: null, Type.SpecialType: SpecialType.System_Int32 } promotion ? Unwrap(promotion.Operand) : bound;
                if (operand is IParameterReferenceOperation limit && limit.Parameter.RefKind == RefKind.None &&
                    operations.OfType<IParameterReferenceOperation>().All(r => !SymbolEqualityComparer.Default.Equals(r.Parameter, limit.Parameter) || ReadOnlyUse(r) ||
                                                                               readAtConstruction && !loop.Syntax.Span.Contains(r.Syntax.Span) && DirectWrite(r))) {
                    return bound;
                }
                return null;
            }
            
            // Direct writes outside the construction loop do not invalidate
            // a limit read there. Taking an address or alias anywhere still can.
            static bool DirectWrite(IOperation op) {
                return op.Parent is IIncrementOrDecrementOperation update && update.Target == op ||
                       op.Parent is ISimpleAssignmentOperation { IsRef: false } write && write.Target == op ||
                       op.Parent is ICompoundAssignmentOperation compound && compound.Target == op;
            }
            
            // Values are mathematical bounds on successful evaluations. Only carry
            // arithmetic ranges through an operation when no int result can wrap.
            (long Min, long Max)? IntegerRange(IOperation expression) {
                IOperation value = Unwrap(expression);
                if (value.Type?.SpecialType != SpecialType.System_Int32) {
                    return null;
                }
                if (value.ConstantValue is { HasValue: true, Value: int constant }) {
                    return (constant, constant);
                }
                if (value is IConversionOperation { OperatorMethod: null } conversion) {
                    return conversion.Operand.Type?.SpecialType switch {
                        SpecialType.System_Byte => (byte.MinValue, byte.MaxValue),
                        SpecialType.System_SByte => (sbyte.MinValue, sbyte.MaxValue),
                        SpecialType.System_Char or SpecialType.System_UInt16 => (ushort.MinValue, ushort.MaxValue),
                        SpecialType.System_Int16 => (short.MinValue, short.MaxValue),
                        SpecialType.System_Int32 => IntegerRange(conversion.Operand),
                        _ => null
                    };
                }
                if (value is ILocalReferenceOperation local) {
                    if (!ranges.TryGetValue(local.Local, out (long Min, long Max)? range)) {
                        ranges[local.Local] = null;
                        if (initializers.TryGetValue(local.Local, out IOperation? initializer)) {
                            range = IntegerRange(initializer);
                            ranges[local.Local] = range;
                        }
                    }
                    if (initializers.TryGetValue(local.Local, out IOperation? origin) && EnclosingLoop(origin) == null) {
                        return Refine(local.Local, value.Syntax, range);
                    }
                    return range;
                }
                if (value is IParameterReferenceOperation { Parameter.RefKind: RefKind.None } parameter) {
                    return Refine(parameter.Parameter, value.Syntax, null);
                }
                if (value is IConditionalOperation { WhenFalse: { } other } choice &&
                    IntegerRange(choice.WhenTrue) is { } left && IntegerRange(other) is { } right) {
                    return (Math.Min(left.Min, right.Min), Math.Max(left.Max, right.Max));
                }
                if (value is not IBinaryOperation binary) {
                    return null;
                }
                if (MaskBound(binary) is int mask) {
                    return (0, mask);
                }
                if (binary.OperatorKind == BinaryOperatorKind.Remainder && binary.RightOperand.ConstantValue is { HasValue: true, Value: int divisor } && divisor != 0) {
                    long magnitude = Math.Abs((long) divisor) - 1;
                    return (-magnitude, magnitude);
                }
                if (binary.OperatorKind is not (BinaryOperatorKind.Add or BinaryOperatorKind.Subtract) ||
                    IntegerRange(binary.LeftOperand) is not { } a || IntegerRange(binary.RightOperand) is not { } b) {
                    return null;
                }
                (long min, long max) = binary.OperatorKind == BinaryOperatorKind.Add ? (a.Min + b.Min, a.Max + b.Max) : (a.Min - b.Max, a.Max - b.Min);
                return min >= int.MinValue && max <= int.MaxValue ? (min, max) : null;
            }
            
            (long Min, long Max)? Refine(ISymbol symbol, SyntaxNode use, (long Min, long Max)? original) {
                if (flow.Graph == null) {
                    return original;
                }
                if (!guards.TryGetValue(symbol, out Dictionary<SyntaxNode, (long Min, long Max)>? facts)) {
                    bool mutable = symbol is IParameterSymbol && operations.OfType<IParameterReferenceOperation>().Any(r =>
                        SymbolEqualityComparer.Default.Equals(symbol, r.Parameter) && !ReadOnlyUse(r));
                    facts = mutable ? [ ] : GuardedRanges(flow.Graph, symbol);
                    guards.Add(symbol, facts);
                }
                if (!facts.TryGetValue(use, out (long Min, long Max) fact) || fact == (int.MinValue, int.MaxValue)) {
                    return original;
                }
                if (original is not { } known) {
                    return fact;
                }
                long min = Math.Max(known.Min, fact.Min), max = Math.Min(known.Max, fact.Max);
                return min <= max ? (min, max) : original;
            }
            
            // On every backedge the surviving roots must be fresh or null. A field
            // that may point backwards must be reset on every fresh receiver after
            // the last possible backward store. Break and return do not repeat.
            bool CutsPreviousGeneration(ILoopOperation loop, HashSet<IOperation> group, bool keepPrevious) {
                if (EnclosingLoop(loop) is { } enclosing && !ConfinedToIteration(enclosing) || loop.Body is not IBlockOperation body) {
                    return false;
                }
                HashSet<ISymbol> owners = new(SymbolEqualityComparer.Default);
                foreach (IOperation site in group) {
                    if (site is not IObjectCreationOperation || EnclosingLoop(site) != loop) {
                        return false;
                    }
                    if (plan.Regions.TryGetValue(site, out Region? policy)) {
                        if (policy.Lifetime.Members.Any(edge => !group.Contains(edge.Item1))) {
                            return false;
                        }
                        owners.UnionWith(policy.Lifetime.Owners.Where(o => o is not IFieldSymbol));
                    }
                }
                // For a two-generation window prove inductively that the old
                // root loses every edge to its own predecessor before rebinding.
                // Only the old root itself may flow back into the fresh node.
                ILocalSymbol? oldRoot = null;
                HashSet<IFieldSymbol> links = new(SymbolEqualityComparer.Default);
                if (keepPrevious) {
                    if (owners.Count != 1 || owners.Single() is not ILocalSymbol root ||
                        !plan.Regions.TryGetValue(group.Single(), out Region? window) || window.Lifetime.Members.Count == 0 ||
                        EnclosingLoop(loop) != null) {
                        return false;
                    }
                    oldRoot = root;
                    links.UnionWith(window.Lifetime.Members.Select(edge => edge.Item2));
                }
                foreach (Capture edge in flow.Captures) {
                    if (flow.Source(edge).Sites.Overlaps(group) && (edge.Path != null || !Current(edge.Source, loop))) {
                        return false;
                    }
                }
                // Test and step run outside the body. They must not reinstall
                // an old edge after the body has established its invariant.
                foreach (IOperation part in loop.ChildOperations) {
                    if (part != body && part.DescendantsAndSelf().OfType<ISimpleAssignmentOperation>().Any(w => SourceCompiler.IsObject(w.Type))) {
                        return false;
                    }
                }
                
                // An outstanding obligation is a surviving root or a particular
                // fresh node's field that may still reach an older generation.
                HashSet<(ISymbol Binding, IOperation? Site)> pending = [ ];
                foreach (ISymbol owner in owners) {
                    pending.Add((owner, null));
                }
                foreach (IFieldSymbol link in links) {
                    pending.Add((link, null));
                }
                bool safe = true;
                bool repeats = Visit(body, pending);
                return safe && (!repeats || pending.Count == 0);
                
                bool Visit(IOperation statement, HashSet<(ISymbol Binding, IOperation? Site)> state) {
                    switch (statement) {
                        case IBlockOperation block:
                            foreach (IOperation child in block.Operations) {
                                if (!Visit(child, state)) {
                                    return false;
                                }
                            }
                            return true;
                        case IConditionalOperation { Type: null } branch:
                            RecordWrites(branch.Condition, state);
                            HashSet<(ISymbol Binding, IOperation? Site)> other = new(state);
                            if (oldRoot != null && Unwrap(branch.Condition) is IBinaryOperation test &&
                                SymbolEqualityComparer.Default.Equals(NullOperand(test), oldRoot)) {
                                HashSet<(ISymbol Binding, IOperation? Site)> empty = test.OperatorKind == BinaryOperatorKind.Equals ? state : other;
                                foreach (IFieldSymbol link in links) {
                                    empty.Remove((link, null));
                                }
                            }
                            bool left = Visit(branch.WhenTrue, state);
                            bool right = branch.WhenFalse == null || Visit(branch.WhenFalse, other);
                            if (!left) {
                                state.Clear();
                            }
                            if (right) {
                                state.UnionWith(other);
                            }
                            return left || right;
                        case IReturnOperation:
                            return false;
                        case IBranchOperation jump:
                            if (jump.BranchKind == BranchKind.Continue && state.Count != 0) {
                                safe = false;
                            }
                            return false;
                    }
                    
                    RecordWrites(statement, state);
                    // Only a definitely executed final store can discharge a
                    // requirement. Nested expressions may execute conditionally.
                    if (statement is IExpressionStatementOperation { Operation: ISimpleAssignmentOperation write } && Current(write.Value, loop)) {
                        if (BindingSymbol(write.Target) is { } target) {
                            state.Remove((target, null));
                        } else if (oldRoot != null && write.Target is IFieldReferenceOperation { Instance: { } instance } reset &&
                                   SymbolEqualityComparer.Default.Equals(BindingSymbol(instance), oldRoot)) {
                            state.Remove((reset.Field, null));
                        } else if (write.Target is IFieldReferenceOperation member && Current(member.Instance, loop)) {
                            Origins receiver = flow.Value(member.Instance);
                            if (receiver.Sites.Count == 1) {
                                state.Remove((member.Field, receiver.Sites.Single()));
                            }
                        }
                    }
                    return true;
                }
                
                void RecordWrites(IOperation expression, HashSet<(ISymbol Binding, IOperation? Site)> state) {
                    foreach (ISimpleAssignmentOperation write in expression.DescendantsAndSelf().OfType<ISimpleAssignmentOperation>()) {
                        if (!SourceCompiler.IsObject(write.Type)) {
                            continue;
                        }
                        if (oldRoot != null && SymbolEqualityComparer.Default.Equals(BindingSymbol(write.Target), oldRoot) &&
                            (state.Any(pair => pair.Binding is IFieldSymbol) || !Current(write.Value, loop))) {
                            safe = false;
                        }
                        if (Current(write.Value, loop)) {
                            continue;
                        }
                        if (oldRoot != null && write.Target is IFieldReferenceOperation link && links.Contains(link.Field)) {
                            if (!SymbolEqualityComparer.Default.Equals(BindingSymbol(write.Value), oldRoot)) {
                                safe = false;
                            }
                            continue;
                        }
                        if (BindingSymbol(write.Target) is { } target && owners.Contains(target)) {
                            state.Add((target, null));
                        } else if (write.Target is IFieldReferenceOperation field && flow.Value(write.Value).Sites.Overlaps(group)) {
                            foreach (IOperation site in flow.Value(Receiver(field)).Sites) {
                                if (group.Contains(site)) {
                                    state.Add((field.Field, site));
                                }
                            }
                        }
                    }
                }
            }
            
            // A sequential cursor can restart when all roots are body locals
            // or are definitely cleared before objects can be read or constructed.
            bool ConfinedToIteration(ILoopOperation outer, bool allowReset = false) {
                bool Inside(IOperation site) {
                    return outer.Body.Syntax.Span.Contains(site.Syntax.Span);
                }
                bool Escapes(IOperation? receiver, Origins value) {
                    if (!value.Sites.Any(Inside)) {
                        return false;
                    }
                    Origins target = flow.Value(receiver);
                    return target.Arguments.Count != 0 || target.Interior || target.Static || !target.Sites.All(Inside);
                }
                if (plan.CallerSites.Any(Inside) || flow.Captures.Any(edge => Escapes(edge.Receiver, flow.Source(edge)))) {
                    return false;
                }
                HashSet<ILocalSymbol> cleared = new(SymbolEqualityComparer.Default);
                if (allowReset && EnclosingLoop(outer) == null && outer.Body is IBlockOperation body) {
                    // An outermost loop cannot be re-entered after its final
                    // exit. The last generation remains valid after that exit.
                    foreach (IOperation statement in body.Operations) {
                        if (statement is IExpressionStatementOperation {
                            Operation: ISimpleAssignmentOperation {
                                IsRef: false, Target: ILocalReferenceOperation target, Value.ConstantValue: { HasValue: true, Value: null }
                            }
                        }) {
                            cleared.Add(target.Local);
                        } else if (statement.DescendantsAndSelf().Any(op => SourceCompiler.IsObject(op.Type) || op is IInvocationOperation)) {
                            break;
                        }
                    }
                }
                foreach (ISimpleAssignmentOperation write in operations.OfType<ISimpleAssignmentOperation>()) {
                    if (!SourceCompiler.IsObject(write.Type) || !flow.Value(write.Value).Sites.Any(Inside)) {
                        continue;
                    }
                    if (write.Target is IFieldReferenceOperation field) {
                        if (Escapes(Receiver(field), flow.Value(write.Value))) {
                            return false;
                        }
                    } else if (BindingSymbol(write.Target) is not ILocalSymbol local ||
                               !cleared.Contains(local) && !outer.Body.Syntax.Span.Contains(local.DeclaringSyntaxReferences[0].Span)) {
                        return false;
                    }
                }
                return true;
            }
            
            bool Current(IOperation? value, ILoopOperation loop) {
                if (value == null) {
                    return false;
                }
                value = Unwrap(value);
                if (value.ConstantValue is { HasValue: true, Value: null }) {
                    return true;
                }
                if (value is IConditionalOperation { IsRef: false } choice) {
                    return Current(choice.WhenTrue, loop) && Current(choice.WhenFalse, loop);
                }
                if (value is IObjectCreationOperation) {
                    return EnclosingLoop(value) == loop;
                }
                if (value is IInvocationOperation call && summaries.TryGetValue(call.TargetMethod, out Origins? returned)) {
                    return EnclosingLoop(call) == loop && returned.Sites.Count != 0 && returned.Arguments.Count == 0 && !returned.Interior && !returned.Static;
                }
                if (value is ILocalReferenceOperation local && loop.Body.Syntax.Span.Contains(local.Local.DeclaringSyntaxReferences[0].Span) &&
                    !operations.OfType<ISimpleAssignmentOperation>().Any(a => SymbolEqualityComparer.Default.Equals(BindingSymbol(a.Target), local.Local))) {
                    IVariableDeclaratorOperation? d = operations.OfType<IVariableDeclaratorOperation>().FirstOrDefault(v => SymbolEqualityComparer.Default.Equals(v.Symbol, local.Local));
                    return d?.GetVariableInitializer() is { } init && Current(init.Value, loop);
                }
                return false;
            }
        }
        
        // Each site executes at most once per iteration. A repeated site on
        // a path therefore denotes the same object if every edge around the
        // cycle connects current constructions. A crossing edge on a cycle
        // could instead lead to an arbitrarily long chain of older objects.
        private static bool TryObserveGraph(ILoopOperation loop, HashSet<IOperation> group, ObjectPlan plan, Flow flow) {
            if (group.Count < 2 || EnclosingLoop(loop) != null || group.Any(site =>
                site is not IObjectCreationOperation { Constructor.IsImplicitlyDeclared: true } ||
                EnclosingLoop(site) != loop || !plan.Regions.ContainsKey(site))) {
                return false;
            }
            Dictionary<IOperation, List<(IOperation Child, IFieldSymbol Field)>> edges = [ ];
            Dictionary<IOperation, List<RootStep>> paths = [ ];
            Queue<(IOperation Site, ILocalSymbol Root, RootStep? Path)> work = [ ];
            foreach (IOperation site in group) {
                edges.Add(site, [ ]);
                paths.Add(site, [ ]);
            }
            foreach (IOperation site in group) {
                Lifetime lifetime = plan.Regions[site].Lifetime;
                if (lifetime.Owners.Any(owner => owner is not (ILocalSymbol or IFieldSymbol))) {
                    return false;
                }
                foreach ((IOperation holder, IFieldSymbol field) in lifetime.Members) {
                    if (!edges.TryGetValue(holder, out List<(IOperation, IFieldSymbol)>? outgoing)) {
                        return false;
                    }
                    outgoing.Add((site, field));
                }
                foreach (ILocalSymbol root in lifetime.Owners.OfType<ILocalSymbol>()) {
                    work.Enqueue((site, root, null));
                }
            }
            
            // Reserve one possible survivor per simple path. Aliases may
            // overlap at runtime. Each prefix is loaded once before mutation.
            while (work.Count != 0) {
                (IOperation site, ILocalSymbol root, RootStep? path) = work.Dequeue();
                foreach ((IOperation child, IFieldSymbol field) in edges[site]) {
                    RootStep? ancestor = path;
                    while (ancestor != null && ancestor.Holder != child) {
                        ancestor = ancestor.Parent;
                    }
                    if (site == child || ancestor != null) {
                        continue;
                    }
                    RootStep next = new(root, path, site, field, path == null && flow.OnlyLocalSite(root, site));
                    paths[child].Add(next);
                    work.Enqueue((child, root, next));
                }
            }
            foreach (IOperation site in group) {
                Region policy = plan.Regions[site];
                Lifetime lifetime = policy.Lifetime;
                lifetime.ObservedEdges.UnionWith(lifetime.Members);
                lifetime.Members.Clear();
                lifetime.Owners.RemoveWhere(owner => owner is IFieldSymbol);
                lifetime.Paths.AddRange(paths[site]);
                policy.Capacity = checked(1 + lifetime.RootCount);
                if (lifetime.Paths.Count != 0 || policy.Capacity > 2 && policy.FitsOccupancyMask) {
                    lifetime.Release = Reclamation.ObservedRoots;
                }
                policy.SelectionLoop = loop;
                policy.Sites.Clear();
                policy.Sites.Add(site);
            }
            return true;
        }
        
        private static IEnumerable<(ILoopOperation, HashSet<IOperation>)> RegionComponents(List<(IOperation Site, ILoopOperation Loop)> repeated, ObjectPlan plan) {
            Dictionary<IOperation, HashSet<IOperation>> neighbors = [ ];
            foreach ((IOperation site, Region policy) in plan.Regions) {
                if (policy.Capacity != 0) {
                    continue;
                }
                neighbors.TryAdd(site, [ ]);
                foreach ((IOperation holder, _) in policy.Lifetime.Members) {
                    if (EnclosingLoop(holder) == EnclosingLoop(site)) {
                        neighbors.TryAdd(holder, [ ]);
                        neighbors[site].Add(holder);
                        neighbors[holder].Add(site);
                    }
                }
            }
            HashSet<IOperation> visited = [ ];
            foreach ((IOperation site, ILoopOperation loop) in repeated) {
                if (!neighbors.ContainsKey(site) || !visited.Add(site)) {
                    continue;
                }
                HashSet<IOperation> group = [ site ];
                Stack<IOperation> work = new();
                work.Push(site);
                while (work.TryPop(out IOperation? current)) {
                    foreach (IOperation other in neighbors[current]) {
                        if (visited.Add(other)) {
                            group.Add(other);
                            work.Push(other);
                        }
                    }
                }
                yield return (loop, group);
            }
        }
        
        private static Dictionary<CaptureId, List<IOperation>> CaptureDefinitions(ControlFlowGraph cfg) {
            Dictionary<CaptureId, List<IOperation>> definitions = [ ];
            foreach (BasicBlock basic in cfg.Blocks) {
                foreach (IFlowCaptureOperation capture in basic.Operations.SelectMany(op => op.DescendantsAndSelf()).OfType<IFlowCaptureOperation>()) {
                    if (!definitions.TryGetValue(capture.Id, out List<IOperation>? values)) {
                        definitions.Add(capture.Id, values = [ ]);
                    }
                    values.Add(capture.Value);
                }
            }
            return definitions;
        }
        
        private static IOperation AssignmentTarget(IOperation target, Dictionary<CaptureId, List<IOperation>> definitions) {
            if (target is IFlowCaptureReferenceOperation address && definitions.TryGetValue(address.Id, out List<IOperation>? choices) && choices.Count == 1) {
                return choices[0];
            }
            return target;
        }
        
        // Use the same evaluation order for forward provenance and backward liveness.
        private static List<(ISymbol Binding, IOperation Access)>[] ReferenceEvents(ControlFlowGraph cfg, Dictionary<CaptureId, List<IOperation>> definitions) {
            HashSet<CaptureId> addresses = [ ];
            HashSet<CaptureId> values = [ ];
            foreach (BasicBlock block in cfg.Blocks) {
                foreach (IOperation top in block.Operations.Concat(block.BranchValue == null ?
                    [ ] :
                    new[] {
                        block.BranchValue
                    })) {
                    foreach (IFlowCaptureReferenceOperation reference in top.DescendantsAndSelf().OfType<IFlowCaptureReferenceOperation>()) {
                        if (reference.Parent is ISimpleAssignmentOperation write && write.Target == reference && BindingSymbol(AssignmentTarget(reference, definitions)) != null) {
                            addresses.Add(reference.Id);
                        } else {
                            values.Add(reference.Id);
                        }
                    }
                }
            }
            addresses.ExceptWith(values);
            List<(ISymbol Binding, IOperation Access)>[] events = new List<(ISymbol, IOperation)>[cfg.Blocks.Length];
            foreach (BasicBlock block in cfg.Blocks) {
                int id = block.Ordinal;
                events[id] = [ ];
                foreach (IOperation op in block.Operations) {
                    Visit(op);
                }
                if (block.BranchValue != null) {
                    Visit(block.BranchValue);
                }
                
                void Visit(IOperation op) {
                    if (op is IFlowCaptureOperation capture && addresses.Contains(capture.Id)) {
                        return;
                    }
                    if (op is ISimpleAssignmentOperation { IsRef: false } write && SourceCompiler.IsObject(write.Type) &&
                        BindingSymbol(AssignmentTarget(write.Target, definitions)) is { } target) {
                        Visit(write.Value);
                        events[id].Add((target, write));
                        return;
                    }
                    if (SourceCompiler.IsObject(op.Type) && BindingSymbol(op) is { } symbol) {
                        events[id].Add((symbol, op));
                    }
                    foreach (IOperation child in op.ChildOperations) {
                        Visit(child);
                    }
                }
            }
            return events;
        }
        
        // Compute live references independently of their storage. A definition kills
        // the previous binding only after the entire right hand side has executed.
        private static Dictionary<int, HashSet<ISymbol>> LoopCarriedBindings(ControlFlowGraph cfg, Dictionary<int, int> components, List<(ISymbol Binding, IOperation Access)>[] events, HashSet<SyntaxNode> lastUseCopies) {
            HashSet<ISymbol>[] reads = Sets(), writes = Sets(), live = Sets();
            HashSet<ISymbol>[] Sets() {
                return cfg.Blocks.Select(_ => new HashSet<ISymbol>(SymbolEqualityComparer.Default)).ToArray();
            }
            for (int id = 0; id < events.Length; id++) {
                foreach ((ISymbol symbol, IOperation access) in events[id]) {
                    if (access is ISimpleAssignmentOperation) {
                        writes[id].Add(symbol);
                    } else if (!writes[id].Contains(symbol)) {
                        reads[id].Add(symbol);
                    }
                }
            }
            Queue<BasicBlock> work = new(cfg.Blocks.Reverse());
            while (work.TryDequeue(out BasicBlock? block)) {
                int id = block.Ordinal;
                int previous = live[id].Count;
                live[id].UnionWith(reads[id]);
                Merge(block.ConditionalSuccessor?.Destination);
                Merge(block.FallThroughSuccessor?.Destination);
                if (live[id].Count != previous) {
                    foreach (ControlFlowBranch incoming in block.Predecessors) {
                        work.Enqueue(incoming.Source);
                    }
                }
                
                void Merge(BasicBlock? next) {
                    if (next != null) {
                        foreach (ISymbol symbol in live[next.Ordinal]) {
                            if (!writes[id].Contains(symbol)) {
                                live[id].Add(symbol);
                            }
                        }
                    }
                }
            }
            Dictionary<int, HashSet<ISymbol>> carried = [ ];
            foreach (BasicBlock block in cfg.Blocks) {
                int component = components[block.Ordinal];
                if (block.Predecessors.Any(edge => edge.Source.Ordinal >= block.Ordinal && components[edge.Source.Ordinal] == component)) {
                    if (!carried.TryGetValue(component, out HashSet<ISymbol>? bindings)) {
                        carried.Add(component, bindings = new(SymbolEqualityComparer.Default));
                    }
                    bindings.UnionWith(live[block.Ordinal]);
                }
                HashSet<ISymbol> after = new(SymbolEqualityComparer.Default);
                if (block.ConditionalSuccessor?.Destination is { } yes) {
                    after.UnionWith(live[yes.Ordinal]);
                }
                if (block.FallThroughSuccessor?.Destination is { } next) {
                    after.UnionWith(live[next.Ordinal]);
                }
                foreach ((ISymbol binding, IOperation access) in events[block.Ordinal].AsEnumerable().Reverse()) {
                    if (access is not ISimpleAssignmentOperation write) {
                        after.Add(binding);
                    } else {
                        if (write.Value is ILocalReferenceOperation from && !after.Contains(from.Local)) {
                            lastUseCopies.Add(write.Syntax);
                        }
                        after.Remove(binding);
                    }
                }
            }
            return carried;
        }
        
        // When references only observe immutable primitive values and nullness, copy
        // the observed fields at publication. No generation has to survive the backedge.
        private static bool TrySplitOwners(IObjectCreationOperation creation, Region region, Flow flow, ObjectPlan plan) {
            if (ConstructionParent(creation) is not IVariableInitializerOperation { Parent: IVariableDeclaratorOperation root } ||
                region.Lifetime.Owners.Any(o => o is not ILocalSymbol) || region.Lifetime.Owners.Contains(root.Symbol)) {
                return false;
            }
            Dictionary<ILocalSymbol, HashSet<IFieldSymbol>> fields = new(SymbolEqualityComparer.Default);
            fields.Add(root.Symbol, new(SymbolEqualityComparer.Default));
            foreach (ILocalSymbol owner in region.Lifetime.Owners.Cast<ILocalSymbol>()) {
                fields.Add(owner, new(SymbolEqualityComparer.Default));
            }
            List<(ILocalSymbol From, ILocalSymbol To)> copies = [ ];
            foreach (IOperation op in flow.Operations) {
                if (op is IVariableDeclaratorOperation variable && region.Lifetime.Owners.Contains(variable.Symbol) &&
                    variable.GetVariableInitializer() is { } init && init.Value.ConstantValue is not { HasValue: true, Value: null }) {
                    return false;
                }
                if (op is not ILocalReferenceOperation local || !fields.TryGetValue(local.Local, out HashSet<IFieldSymbol>? used)) {
                    continue;
                }
                bool source = SymbolEqualityComparer.Default.Equals(local.Local, root.Symbol);
                if (op.Parent is IFieldReferenceOperation field && SourceCompiler.IsObjectScalar(field.Field.Type) &&
                    field.Parent is not (IIncrementOrDecrementOperation or IAddressOfOperation or IArgumentOperation or IParenthesizedOperation) &&
                    (field.Parent is not IAssignmentOperation assignment || assignment.Value == field)) {
                    used.Add(field.Field);
                    continue;
                }
                if (op.Parent is ISimpleAssignmentOperation { Parent: IExpressionStatementOperation, Target: ILocalReferenceOperation target } write &&
                    region.Lifetime.Owners.Contains(target.Local)) {
                    if (write.Value == op || write.Value.ConstantValue is { HasValue: true, Value: null }) {
                        continue;
                    }
                    if (write.Value is ILocalReferenceOperation from && fields.ContainsKey(from.Local)) {
                        copies.Add((from.Local, target.Local));
                        continue;
                    }
                }
                IOperation comparison = op.Parent is IConversionOperation { IsImplicit: true } conversion ? conversion : op;
                if (!source && comparison.Parent is IBinaryOperation { OperatorKind: BinaryOperatorKind.Equals or BinaryOperatorKind.NotEquals } test &&
                    (test.LeftOperand == comparison ? test.RightOperand : test.LeftOperand).ConstantValue is { HasValue: true, Value: null }) {
                    continue;
                }
                return false;
            }
            // Propagate demand backwards through copies, including cycles.
            // A binding may only forward a value that another binding reads.
            bool changed;
            do {
                changed = false;
                foreach ((ILocalSymbol from, ILocalSymbol to) in copies) {
                    int before = fields[from].Count;
                    fields[from].UnionWith(fields[to]);
                    changed |= before != fields[from].Count;
                }
            } while (changed);
            foreach ((ILocalSymbol local, HashSet<IFieldSymbol> used) in fields) {
                plan.Scalars.Add(local, used);
            }
            plan.Snapshots.UnionWith(region.Lifetime.Owners.Cast<ILocalSymbol>());
            return true;
        }
        
        private static void ReuseFrameSlots(IBlockOperation body, Flow flow, ObjectPlan plan, Dictionary<IMethodSymbol, Origins> summaries, Func<IOperation, IOperation, bool> exclusive) {
            if (plan.FrameSites.Count < 2) {
                return;
            }
            // Never split an expression or loop across intervals. Evaluation can
            // retain a temporary through all remaining operands or a backedge.
            Dictionary<IOperation, int> first = [ ], last = [ ];
            int position = 0;
            Visit(body);
            
            void Visit(IOperation op) {
                if (op is IBlockOperation block) {
                    foreach (IOperation child in block.Operations) {
                        Visit(child);
                    }
                } else if (op is IConditionalOperation { Type: null } branch) {
                    Visit(branch.Condition);
                    Visit(branch.WhenTrue);
                    if (branch.WhenFalse != null) {
                        Visit(branch.WhenFalse);
                    }
                } else {
                    foreach (IOperation use in op.DescendantsAndSelf()) {
                        if (use is IInvocationOperation call) {
                            IOperation? receiver = plan.ThreadCalls.TryGetValue(call, out Worker? worker) && !worker.Starts.Contains(call) ? worker.Entry.Instance : plan.DirectCalls.GetValueOrDefault(call)?.Instance;
                            if (receiver != null) {
                                foreach (IOperation root in flow.Value(receiver).Sites) {
                                    last[root] = position;
                                }
                            }
                        }
                        if (SourceCompiler.IsObject(use.Type)) {
                            first[use] = position;
                            foreach (IOperation site in flow.Value(use).Sites) {
                                last[site] = position;
                            }
                        }
                    }
                    position++;
                }
            }
            // An edge extends the child's interval through every possible use
            // of its holder. Propagate the latest endpoints first so each node
            // is settled once, including nodes in a cycle.
            Dictionary<IOperation, HashSet<IOperation>> children = [ ];
            foreach (Capture capture in flow.Captures) {
                Connect(flow.Value(capture.Receiver), flow.Source(capture));
            }
            foreach (ISimpleAssignmentOperation write in flow.Operations.OfType<ISimpleAssignmentOperation>()) {
                if (!plan.DeadLinks.Contains(write) && write.Target is IFieldReferenceOperation field && SourceCompiler.IsObject(write.Type)) {
                    Connect(flow.Value(Receiver(field)), flow.Value(write.Value));
                }
            }
            HashSet<IOperation> settled = [ ];
            Stack<IOperation> pending = new();
            foreach ((IOperation root, int end) in last.Where(pair => children.ContainsKey(pair.Key)).OrderByDescending(pair => pair.Value).ToArray()) {
                pending.Push(root);
                while (pending.TryPop(out IOperation? holder)) {
                    if (!settled.Add(holder) || !children.TryGetValue(holder, out HashSet<IOperation>? targets)) {
                        continue;
                    }
                    foreach (IOperation child in targets) {
                        last[child] = Math.Max(end, last.GetValueOrDefault(child));
                        pending.Push(child);
                    }
                }
            }
            
            void Connect(Origins holder, Origins value) {
                if (value.Sites.Count == 0) {
                    return;
                }
                if (holder.Unknown || holder.Arguments.Count != 0 || holder.Static || holder.Reads.Count != 0 || holder.Sites.Count == 0) {
                    foreach (IOperation child in value.Sites) {
                        last[child] = int.MaxValue;
                    }
                    return;
                }
                foreach (IOperation site in holder.Sites) {
                    if (!last.ContainsKey(site) || plan.CallerSites.Contains(site) || plan.Regions.ContainsKey(site)) {
                        last[site] = int.MaxValue;
                    }
                    if (!children.TryGetValue(site, out HashSet<IOperation>? targets)) {
                        children.Add(site, targets = [ ]);
                    }
                    targets.UnionWith(value.Sites);
                }
            }
            
            ReuseSlots(plan.FrameSites, plan, summaries, Disjoint, false);
            
            bool Disjoint(IOperation old, IOperation site) {
                return last.TryGetValue(old, out int end) && first.TryGetValue(site, out int start) && end < start || exclusive(old, site);
            }
        }
        
        private static void ReuseSlots(List<IOperation> sites, ObjectPlan plan, Dictionary<IMethodSymbol, Origins> summaries, Func<IOperation, IOperation, bool> disjoint, bool callerOwned) {
            if (sites.Count < 2) {
                return;
            }
            HashSet<IOperation> observed = plan.Regions.Values.Distinct().Where(r => r.Lifetime.ObserveRoots).SelectMany(r => r.Lifetime.Members.Select(edge => edge.Item1)).ToHashSet();
            Dictionary<ITypeSymbol, ITypeSymbol[]> layouts = new(SymbolEqualityComparer.Default);
            observed.UnionWith(plan.Domains.SelectMany(d => d.Incoming.Select(edge => edge.Holder)));
            observed.UnionWith(plan.Domains.SelectMany(d => d.Borrows));
            List<List<IOperation>> slots = [ ];
            foreach (IOperation site in sites.ToArray()) {
                // A base-shaped site can receive a larger concrete result.
                if (observed.Contains(site) || site is not IObjectCreationOperation &&
                    (plan.Dispatch.HasDerived(site.Type!) || plan.Dispatch.Slots(site.Type!) != null)) {
                    continue;
                }
                // Direct factory returns may be collapsed by recursive forwarding.
                if (callerOwned && site is IInvocationOperation && IsDirectReturn(site)) {
                    continue;
                }
                List<IOperation>? reuse = slots.FirstOrDefault(group =>
                    Compatible(group[0].Type!, site.Type!) &&
                    SymbolEqualityComparer.Default.Equals(GraphLayout(group[0]), GraphLayout(site)) &&
                    group.All(old => disjoint(old, site)));
                if (reuse == null) {
                    slots.Add([ site ]);
                } else {
                    sites.Remove(site);
                    plan.ReusedSlots.Add(site, reuse[0]);
                    reuse.Add(site);
                }
            }
            
            // Match complete field sequences, leaving padding and pointer
            // width to LLVM. Neither nominal identity nor field names escape.
            bool Compatible(ITypeSymbol left, ITypeSymbol right) {
                return SymbolEqualityComparer.Default.Equals(left, right) ||
                       plan.Dispatch.Slots(left) == null && plan.Dispatch.Slots(right) == null &&
                       !SourceCompiler.IsObject(left.BaseType) && !SourceCompiler.IsObject(right.BaseType) &&
                       !left.GetMembers().OfType<IMethodSymbol>().Any(SourceCompiler.IsSlot) && !right.GetMembers().OfType<IMethodSymbol>().Any(SourceCompiler.IsSlot) &&
                       Fields(left).SequenceEqual(Fields(right), SymbolEqualityComparer.Default);
            }
            
            ITypeSymbol[] Fields(ITypeSymbol type) {
                if (!layouts.TryGetValue(type, out ITypeSymbol[]? fields)) {
                    fields = SourceCompiler.Fields(type).Select(field => field.Type).ToArray();
                    layouts.Add(type, fields);
                }
                return fields;
            }
            
            IMethodSymbol? GraphLayout(IOperation site) {
                return site is IObjectCreationOperation { Constructor: { } ctor } && summaries.TryGetValue(ctor, out Origins? result) && result.EmbeddedStorage ? ctor :
                    site is IInvocationOperation call && summaries[call.TargetMethod].HasResultMembers ? call.TargetMethod : null;
            }
        }
        
        private static ILoopOperation? EnclosingLoop(IOperation op) {
            for (IOperation? p = op.Parent; p != null; p = p.Parent) {
                if (p is ILoopOperation loop) {
                    return loop;
                }
            }
            return null;
        }
        
        // Track one immutable int at a time. Each edge intersects the input
        // with its comparison. A join must cover every incoming interval.
        private static Dictionary<SyntaxNode, (long Min, long Max)> GuardedRanges(ControlFlowGraph graph, ISymbol symbol) {
            Dictionary<int, (long Min, long Max)> entries = new() {
                [0] = (int.MinValue, int.MaxValue)
            };
            Queue<int> work = new();
            work.Enqueue(0);
            while (work.TryDequeue(out int id)) {
                BasicBlock block = graph.Blocks[id];
                Propagate(block.ConditionalSuccessor, block.ConditionKind == ControlFlowConditionKind.WhenTrue);
                Propagate(block.FallThroughSuccessor, block.ConditionKind == ControlFlowConditionKind.WhenFalse);
                
                void Propagate(ControlFlowBranch? edge, bool positive) {
                    if (edge?.Destination is not { } next) {
                        return;
                    }
                    (long min, long max) = entries[id];
                    if (block.ConditionKind != ControlFlowConditionKind.None && block.BranchValue is IBinaryOperation { OperatorMethod: null } test) {
                        bool reversed = SymbolEqualityComparer.Default.Equals(BindingSymbol(test.RightOperand), symbol);
                        if ((reversed || SymbolEqualityComparer.Default.Equals(BindingSymbol(test.LeftOperand), symbol)) &&
                            (reversed ? test.LeftOperand : test.RightOperand).ConstantValue is { HasValue: true, Value: int limit }) {
                            BinaryOperatorKind kind = test.OperatorKind;
                            if (kind is BinaryOperatorKind.LessThan or BinaryOperatorKind.LessThanOrEqual or BinaryOperatorKind.GreaterThan or BinaryOperatorKind.GreaterThanOrEqual) {
                                bool upper = kind is BinaryOperatorKind.LessThan or BinaryOperatorKind.LessThanOrEqual != reversed;
                                bool inclusive = kind is BinaryOperatorKind.LessThanOrEqual or BinaryOperatorKind.GreaterThanOrEqual == positive;
                                if (upper == positive) {
                                    max = Math.Min(max, (long) limit - (inclusive ? 0 : 1));
                                } else {
                                    min = Math.Max(min, (long) limit + (inclusive ? 0 : 1));
                                }
                            } else if (kind == (positive ? BinaryOperatorKind.Equals : BinaryOperatorKind.NotEquals)) {
                                min = Math.Max(min, limit);
                                max = Math.Min(max, limit);
                            }
                        }
                    }
                    if (min > max) {
                        return;
                    }
                    if (entries.TryGetValue(next.Ordinal, out (long Min, long Max) prior)) {
                        min = Math.Min(min, prior.Min);
                        max = Math.Max(max, prior.Max);
                        if ((min, max) == prior) {
                            return;
                        }
                    }
                    entries[next.Ordinal] = (min, max);
                    work.Enqueue(next.Ordinal);
                }
            }
            Dictionary<SyntaxNode, (long Min, long Max)> facts = [ ];
            foreach ((int id, (long Min, long Max) interval) in entries) {
                BasicBlock block = graph.Blocks[id];
                foreach (IOperation top in block.Operations.Concat(block.BranchValue == null ?
                    [ ] :
                    new[] {
                        block.BranchValue
                    })) {
                    foreach (IOperation use in top.DescendantsAndSelf()) {
                        if (SymbolEqualityComparer.Default.Equals(BindingSymbol(use), symbol)) {
                            facts[use.Syntax] = facts.TryGetValue(use.Syntax, out (long Min, long Max) prior) ? (Math.Min(interval.Min, prior.Min), Math.Max(interval.Max, prior.Max)) : interval;
                        }
                    }
                }
            }
            return facts;
        }
        
        private static bool ReadOnlyUse(IOperation op) {
            while (op.Parent is IParenthesizedOperation parent) {
                op = parent;
            }
            return op.Parent is IBinaryOperation or IConversionOperation or IArgumentOperation { Parameter.RefKind: RefKind.None } ||
                   op.Parent is ISimpleAssignmentOperation { IsRef: false } assignment && assignment.Value == op;
        }
        
        private static int TripBound(ILoopOperation loop, IOperation site, Func<IOperation, (long Min, long Max)?> integerRange) {
            if (loop is not IForLoopOperation { Condition: { } condition, Before.Length: 1, AtLoopBottom.Length: 1 } counted ||
                !loop.Body.Syntax.Span.Contains(site.Syntax.Span) || counted.AtLoopBottom[0] is not IExpressionStatementOperation step ||
                counted.Before[0].DescendantsAndSelf().OfType<IVariableDeclaratorOperation>().ToArray() is not [ { } start ] ||
                start.Symbol.Type.SpecialType != SpecialType.System_Int32 ||
                start.GetVariableInitializer() is not { } init || integerRange(init.Value) is not { } initial) {
                return -1;
            }
            long stride = step.Operation switch {
                IIncrementOrDecrementOperation update when IsIndex(update.Target) => update.Kind == OperationKind.Increment ? 1 : -1,
                ICompoundAssignmentOperation { OperatorKind: BinaryOperatorKind.Add, Value.ConstantValue: { HasValue: true, Value: int n } } add when IsIndex(add.Target) => n,
                ICompoundAssignmentOperation { OperatorKind: BinaryOperatorKind.Subtract, Value.ConstantValue: { HasValue: true, Value: int n } } sub when IsIndex(sub.Target) => -(long) n,
                _ => 0
            };
            if (stride == 0) {
                return -1;
            }
            // The bound must hold for every entry to the body, including when
            // a runtime guard terminates the loop sooner. Exclude rebinding and escape.
            foreach (IOperation op in condition.DescendantsAndSelf().Concat(counted.Body.DescendantsAndSelf())) {
                if (IsIndex(op) && !ReadOnlyUse(op)) {
                    return -1;
                }
            }
            long limit = Limit(condition);
            if (limit == long.MaxValue) {
                return -1;
            }
            long first = stride > 0 ? initial.Min : initial.Max;
            long distance = stride > 0 ? limit - first : first - limit;
            long bound = distance <= 0 ? 0 : 1 + (distance - 1) / Math.Abs(stride);
            // A wrapping final update can keep the condition true indefinitely.
            long final = initial.Min == initial.Max ? first + bound * stride : limit - Math.Sign(stride) + stride;
            if (bound != 0 && final is < int.MinValue or > int.MaxValue) {
                return -1;
            }
            if (bound > int.MaxValue) {
                throw CompilationError.At(site.Syntax, "The required region exceeds the portable index range.", "CCSC1002");
            }
            return (int) bound;
            
            bool IsIndex(IOperation op) {
                return op is ILocalReferenceOperation local && SymbolEqualityComparer.Default.Equals(local.Local, start.Symbol);
            }
            
            long Limit(IOperation op) {
                if (Unwrap(op) is not IBinaryOperation test) {
                    return long.MaxValue;
                }
                if (test.OperatorKind is BinaryOperatorKind.ConditionalAnd or BinaryOperatorKind.ConditionalOr) {
                    long a = Limit(test.LeftOperand), b = Limit(test.RightOperand);
                    bool both = test.OperatorKind == BinaryOperatorKind.ConditionalAnd;
                    if (a == long.MaxValue || b == long.MaxValue) {
                        return both ? Math.Min(a, b) : long.MaxValue;
                    }
                    return both == stride > 0 ? Math.Min(a, b) : Math.Max(a, b);
                }
                bool reversed = IsIndex(Unwrap(test.RightOperand));
                if (!reversed && !IsIndex(Unwrap(test.LeftOperand)) ||
                    integerRange(reversed ? test.LeftOperand : test.RightOperand) is not { } range) {
                    return long.MaxValue;
                }
                bool less = reversed != stride > 0;
                long end = stride > 0 ? range.Max : range.Min;
                return test.OperatorKind switch {
                    BinaryOperatorKind.LessThan when less => end,
                    BinaryOperatorKind.LessThanOrEqual when less => end + Math.Sign(stride),
                    BinaryOperatorKind.GreaterThan when !less => end,
                    BinaryOperatorKind.GreaterThanOrEqual when !less => end + Math.Sign(stride),
                    _ => long.MaxValue
                };
            }
        }
        
        // Forward must-analysis. A proof survives a join only if it holds on every incoming
        // edge. Track bindings, never repeated field reads or null-forgiving annotations.
        private static HashSet<SyntaxNode> NonNullUses(ControlFlowGraph? cfg, Dictionary<CaptureId, List<IOperation>> definitions, Dictionary<IMethodSymbol, Origins> summaries) {
            HashSet<SyntaxNode> proven = [ ];
            if (cfg == null) {
                return proven;
            }
            Dictionary<int, HashSet<ISymbol>> entries = new() {
                [0] = new(SymbolEqualityComparer.Default)
            };
            Dictionary<int, HashSet<CaptureId>> captures = new() {
                [0] = [ ]
            };
            Queue<int> pending = new();
            pending.Enqueue(0);
            while (pending.TryDequeue(out int id)) {
                BasicBlock block = cfg.Blocks[id];
                HashSet<ISymbol> state = new(entries[id], SymbolEqualityComparer.Default);
                HashSet<CaptureId> present = new(captures[id]);
                
                bool Known(IOperation value) {
                    return ConstructionValue(value) is IObjectCreationOperation or IInstanceReferenceOperation ||
                           value is IInvocationOperation factory && summaries.TryGetValue(factory.TargetMethod, out Origins? result) &&
                           result is { Null: false, Unknown: false, Interior: false, Arguments.Count: 0, Reads.Count: 0, Sites.Count: > 0 } ||
                           value is IFlowCaptureReferenceOperation captured && present.Contains(captured.Id) ||
                           BindingSymbol(value) is { } source && state.Contains(source);
                }
                
                foreach (IOperation op in block.Operations) {
                    Visit(op);
                }
                if (block.BranchValue != null) {
                    Visit(block.BranchValue);
                }
                Propagate(block.ConditionalSuccessor, block.ConditionKind == ControlFlowConditionKind.WhenTrue);
                Propagate(block.FallThroughSuccessor, block.ConditionKind == ControlFlowConditionKind.WhenFalse);
                
                void Visit(IOperation op) {
                    foreach (IOperation child in op.ChildOperations) {
                        Visit(child);
                    }
                    // Snapshot the value on each incoming edge of a conditional,
                    // before later writes can change the original binding.
                    if (op is IFlowCaptureOperation saved) {
                        if (Known(saved.Value)) {
                            present.Add(saved.Id);
                        } else {
                            present.Remove(saved.Id);
                        }
                    }
                    if (op is ISimpleAssignmentOperation store && SourceCompiler.IsObject(store.Type)) {
                        if (BindingSymbol(AssignmentTarget(store.Target, definitions)) is { } target) {
                            if (Known(store.Value)) {
                                state.Add(target);
                            } else {
                                state.Remove(target);
                            }
                        } else if (store.Target is not IFieldReferenceOperation) {
                            state.Clear();
                        }
                    }
                    if (BindingSymbol(op) is { } binding) {
                        if (state.Contains(binding)) {
                            proven.Add(op.Syntax);
                        } else {
                            proven.Remove(op.Syntax);
                        }
                    }
                }
                
                void Propagate(ControlFlowBranch? branch, bool positive) {
                    if (branch?.Destination is not { } dest) {
                        return;
                    }
                    HashSet<ISymbol> output = new(state, SymbolEqualityComparer.Default);
                    if (block.BranchValue is IBinaryOperation test && test.OperatorKind == (positive ? BinaryOperatorKind.NotEquals : BinaryOperatorKind.Equals) &&
                        NullOperand(test) is { } checkedSymbol) {
                        output.Add(checkedSymbol);
                    }
                    if (block.BranchValue is IIsPatternOperation pattern && NullPattern(pattern) == positive && BindingSymbol(pattern.Value) is { } tested) {
                        output.Add(tested);
                    }
                    if (entries.TryGetValue(dest.Ordinal, out HashSet<ISymbol>? previous)) {
                        int before = previous.Count + captures[dest.Ordinal].Count;
                        previous.IntersectWith(output);
                        captures[dest.Ordinal].IntersectWith(present);
                        if (before == previous.Count + captures[dest.Ordinal].Count) {
                            return;
                        }
                    } else {
                        entries.Add(dest.Ordinal, output);
                        captures.Add(dest.Ordinal, new(present));
                    }
                    pending.Enqueue(dest.Ordinal);
                }
            }
            return proven;
        }
        
        // True means the pattern succeeds for a non-null reference.
        internal static bool? NullPattern(IIsPatternOperation test) {
            if (!SourceCompiler.IsObject(test.Value.Type)) {
                return null;
            }
            IPatternOperation pattern = test.Pattern;
            bool negated = pattern is INegatedPatternOperation;
            if (pattern is INegatedPatternOperation inverse) {
                pattern = inverse.Pattern;
            }
            return pattern is IConstantPatternOperation { Value.ConstantValue: { HasValue: true, Value: null } } ? negated : null;
        }
        
        private static ISymbol? NullOperand(IBinaryOperation test) {
            if (test.OperatorMethod != null || test.OperatorKind is not (BinaryOperatorKind.Equals or BinaryOperatorKind.NotEquals)) {
                return null;
            }
            IOperation? operand = test.LeftOperand.ConstantValue is { HasValue: true, Value: null } ? test.RightOperand :
                test.RightOperand.ConstantValue is { HasValue: true, Value: null } ? test.LeftOperand : null;
            while (operand is IConversionOperation { IsImplicit: true, OperatorMethod: null } cast && (cast.Conversion.IsIdentity || cast.Conversion.IsReference)) {
                operand = cast.Operand;
            }
            return operand == null ? null : BindingSymbol(operand);
        }
        
        private static bool IsDirectReturn(IOperation op) {
            while (op.Parent is IParenthesizedOperation or IConditionalOperation ||
                   op.Parent is IConversionOperation { IsImplicit: true, OperatorMethod: null } conversion &&
                   (conversion.Conversion.IsReference || conversion.Conversion.IsIdentity || op is IConditionalOperation && SourceCompiler.IsObject(conversion.Type))) {
                op = op.Parent;
            }
            return op.Parent is IReturnOperation;
        }
        
        private static IOperation Unwrap(IOperation op) {
            while (op is IParenthesizedOperation parentheses) {
                op = parentheses.Operand;
            }
            return op;
        }
        
    }
    
    internal static class SourceCompiler {
        
        internal static bool IsThreadingType(ITypeSymbol? type, string name, Compilation compilation) {
            return type != null && type.DeclaringSyntaxReferences.Length == 0 &&
                   SymbolEqualityComparer.Default.Equals(type, compilation.GetTypeByMetadataName("System.Threading." + name));
        }
        
        internal static bool AtomicWord(ITypeSymbol type) {
            return type.SpecialType is SpecialType.System_SByte or SpecialType.System_Byte or SpecialType.System_Int16 or SpecialType.System_UInt16 or
                SpecialType.System_Int32 or SpecialType.System_UInt32 or SpecialType.System_Int64 or SpecialType.System_UInt64;
        }
        
        private const string NativeAttributes = """
                                                namespace CCSC {
                                                    [System.AttributeUsage(System.AttributeTargets.Method)]
                                                    internal sealed class NativeImportAttribute : System.Attribute {
                                                        public NativeImportAttribute(string name) {}
                                                    }
                                                    [System.AttributeUsage(System.AttributeTargets.Method)]
                                                    internal sealed class NativeExportAttribute : System.Attribute {
                                                        public NativeExportAttribute(string name) {}
                                                    }
                                                }
                                                """;
        
        // Roslyn operations refer to the open definition even when the caller
        // has a constructed symbol. Materialize closed syntax nodes from those
        // symbols and ask Roslyn for ordinary bound bodies before storage analysis.
        private sealed class Specializer(CSharpCompilation compilation, CancellationToken token) : CSharpSyntaxRewriter {
            
            private const string GENERATED = "ccsc.closed";
            private readonly Dictionary<ISymbol, string> _names = new(SymbolEqualityComparer.Default);
            private readonly Dictionary<ISymbol, ISymbol?> _parents = new(SymbolEqualityComparer.Default);
            private readonly Queue<ISymbol> _pending = new();
            private readonly Dictionary<INamedTypeSymbol, List<MethodDeclarationSyntax>> _methods = new(SymbolEqualityComparer.Default);
            private readonly Dictionary<INamedTypeSymbol, TypeDeclarationSyntax> _types = new(SymbolEqualityComparer.Default);
            private readonly Dictionary<ITypeParameterSymbol, ITypeSymbol> _arguments = new(SymbolEqualityComparer.Default);
            private readonly Dictionary<SyntaxTree, SemanticModel> _models = [ ];
            private SemanticModel _model = null!;
            private ISymbol? _current;
            private readonly HashSet<string> _publicNames = new(StringComparer.Ordinal);
            
            // Preserve the legacy export rule, which counts even private
            // overloads when deciding whether a name is unique.
            private bool Deferred(IMethodSymbol method) {
                if (method.MethodKind != MethodKind.Ordinary || method.IsExtern || method.GetAttributes().Length != 0 ||
                    IsSlot(method) || method.ContainingType.TypeKind == TypeKind.Interface) {
                    return false;
                }
                if (method.ContainingType.IsGenericType) {
                    // Keep potential implicit implementations until dispatch
                    // discovery has accounted for all derived contracts.
                    return method.DeclaredAccessibility != Accessibility.Public ||
                           method.ContainingType.IsSealed && method.ContainingType.AllInterfaces.Length == 0;
                }
                return method.IsStatic && method.DeclaredAccessibility == Accessibility.Private && !_publicNames.Contains(method.Name);
            }
            
            private SemanticModel Model(SyntaxTree tree) {
                if (!_models.TryGetValue(tree, out SemanticModel? model)) {
                    _models.Add(tree, model = compilation.GetSemanticModel(tree));
                }
                return model;
            }
            
            internal SyntaxTree[] Close(SyntaxTree[] trees) {
                foreach (SyntaxTree tree in trees) {
                    _model = Model(tree);
                    foreach (TypeDeclarationSyntax declaration in tree.GetRoot(token).DescendantNodes().OfType<TypeDeclarationSyntax>()) {
                        if (declaration.Parent is TypeDeclarationSyntax) {
                            continue;
                        }
                        foreach (MethodDeclarationSyntax member in declaration.Members.OfType<MethodDeclarationSyntax>()) {
                            if (member.Modifiers.Any(SyntaxKind.PublicKeyword)) {
                                _publicNames.Add(member.Identifier.ValueText);
                            }
                        }
                        if (declaration.TypeParameterList == null) {
                            Request(_model.GetDeclaredSymbol(declaration, token)!, declaration);
                        }
                    }
                }
                while (_pending.Count != 0 || DiscoverOverrides()) {
                    ISymbol item = _pending.Dequeue();
                    token.ThrowIfCancellationRequested();
                    _current = item;
                    _arguments.Clear();
                    INamedTypeSymbol owner = item as INamedTypeSymbol ?? item.ContainingType!;
                    for (INamedTypeSymbol? part = owner; part != null; part = part.ContainingType) {
                        BindArguments(part.OriginalDefinition.TypeParameters, part.TypeArguments);
                    }
                    SyntaxNode node = Declaration(item.OriginalDefinition);
                    _model = Model(node.SyntaxTree);
                    if (item is IMethodSymbol method) {
                        BindArguments(method.OriginalDefinition.TypeParameters, method.TypeArguments);
                        if (method.GetAttributes().Length != 0 || method.IsAbstract && method.IsStatic) {
                            throw CompilationError.At(node, "Generic method specializations require ordinary internal linkage and static resolution.");
                        }
                        MethodDeclarationSyntax closed = (MethodDeclarationSyntax) base.VisitMethodDeclaration((MethodDeclarationSyntax) node)!;
                        if (method.IsGenericMethod) {
                            closed = closed.WithIdentifier(SyntaxFactory.Identifier(_names[item])).WithTypeParameterList(null).WithConstraintClauses(default);
                        }
                        closed = closed.WithAdditionalAnnotations(new SyntaxAnnotation(DECLARATION, Definition(node)));
                        if (!_methods.TryGetValue(owner, out List<MethodDeclarationSyntax>? list)) {
                            _methods.Add(owner, list = [ ]);
                        }
                        list.Add(closed.WithAdditionalAnnotations(new SyntaxAnnotation(GENERATED)));
                    } else {
                        TypeDeclarationSyntax closed = (TypeDeclarationSyntax) Visit(node)!;
                        if (owner.IsGenericType) {
                            closed = closed.WithIdentifier(SyntaxFactory.Identifier(_names[item])).WithTypeParameterList(null).WithConstraintClauses(default)
                                .WithAdditionalAnnotations(new SyntaxAnnotation(GENERATED));
                        }
                        _types.Add(owner, closed);
                    }
                }
                
                Dictionary<SyntaxNode, List<MemberDeclarationSyntax>> replacements = [ ];
                Dictionary<INamedTypeSymbol, List<MemberDeclarationSyntax>> children = new(SymbolEqualityComparer.Default);
                foreach ((INamedTypeSymbol symbol, TypeDeclarationSyntax declaration) in _types.OrderByDescending(pair => Depth(pair.Key))) {
                    TypeDeclarationSyntax closed = declaration;
                    if (_methods.TryGetValue(symbol, out List<MethodDeclarationSyntax>? methods)) {
                        closed = closed.AddMembers([ .. methods ]);
                    }
                    if (children.TryGetValue(symbol, out List<MemberDeclarationSyntax>? nested)) {
                        closed = closed.AddMembers([ .. nested ]);
                    }
                    if (symbol.ContainingType is { } parent) {
                        if (!children.TryGetValue(parent, out List<MemberDeclarationSyntax>? siblings)) {
                            children.Add(parent, siblings = [ ]);
                        }
                        siblings.Add(closed);
                        continue;
                    }
                    SyntaxNode original = Declaration(symbol.OriginalDefinition);
                    if (!replacements.TryGetValue(original, out List<MemberDeclarationSyntax>? list)) {
                        replacements.Add(original, list = [ ]);
                    }
                    list.Add(closed);
                }
                Declarations output = new(replacements);
                return trees.Select(tree => tree.WithRootAndOptions(output.Visit(tree.GetRoot(token))!, tree.Options)).ToArray();
            }
            
            // A generic slot is closed for the same method arguments on
            // every reachable implementation, including types found later.
            private bool DiscoverOverrides() {
                foreach (IMethodSymbol slot in _names.Keys.OfType<IMethodSymbol>().Where(m => m.IsGenericMethod && IsSlot(m)).ToArray()) {
                    _current = slot;
                    if (slot.ConstructedFrom.OverriddenMethod is { } parent) {
                        Request(parent.Construct(slot.TypeArguments.ToArray()), Declaration(slot));
                    }
                    foreach (INamedTypeSymbol type in _types.Keys) {
                        if (slot.ContainingType.TypeKind == TypeKind.Interface) {
                            if (type.FindImplementationForInterfaceMember(slot.ConstructedFrom) is IMethodSymbol implementation) {
                                Request(implementation.ConstructedFrom.Construct(slot.TypeArguments.ToArray()), Declaration(slot));
                            }
                        } else {
                            foreach (IMethodSymbol member in type.GetMembers(slot.Name).OfType<IMethodSymbol>()) {
                                if (member.IsOverride && SymbolEqualityComparer.Default.Equals(DispatchPlan.Root(member), DispatchPlan.Root(slot.ConstructedFrom))) {
                                    Request(member.Construct(slot.TypeArguments.ToArray()), Declaration(slot));
                                }
                            }
                        }
                    }
                }
                return _pending.Count != 0;
            }
            
            private static int Depth(INamedTypeSymbol type) {
                return type.ContainingType == null ? 0 : 1 + Depth(type.ContainingType);
            }
            
            private sealed class Declarations(Dictionary<SyntaxNode, List<MemberDeclarationSyntax>> replacements) : CSharpSyntaxRewriter {
                
                public override SyntaxList<TNode> VisitList<TNode>(SyntaxList<TNode> list) {
                    if (typeof(TNode) != typeof(MemberDeclarationSyntax)) {
                        return base.VisitList(list);
                    }
                    List<TNode> result = [ ];
                    foreach (TNode node in list) {
                        if (node is TypeDeclarationSyntax) {
                            if (replacements.TryGetValue(node, out List<MemberDeclarationSyntax>? closed)) {
                                result.AddRange(closed.Cast<TNode>());
                            }
                        } else {
                            result.Add((TNode) Visit(node)!);
                        }
                    }
                    return SyntaxFactory.List(result);
                }
                
            }
            
            private void BindArguments(IEnumerable<ITypeParameterSymbol> parameters, IEnumerable<ITypeSymbol> arguments) {
                foreach ((ITypeParameterSymbol parameter, ITypeSymbol argument) in parameters.Zip(arguments)) {
                    _arguments.Add(parameter, argument);
                }
            }
            
            private ITypeSymbol Substitute(ITypeSymbol type, SyntaxNode site) {
                if (type is ITypeParameterSymbol parameter) {
                    return _arguments.TryGetValue(parameter, out ITypeSymbol? value) ?
                        value :
                        throw CompilationError.At(site, "Cannot specialize an open type parameter.");
                }
                if (type is INamedTypeSymbol { IsGenericType: true } named) {
                    INamedTypeSymbol definition = named.OriginalDefinition;
                    if (named.ContainingType is { } parent) {
                        INamedTypeSymbol owner = (INamedTypeSymbol) Substitute(parent, site);
                        definition = owner.GetTypeMembers(named.Name, named.Arity).Single(t => SymbolEqualityComparer.Default.Equals(t.OriginalDefinition, named.OriginalDefinition));
                    }
                    return named.Arity == 0 ? definition : definition.Construct(named.TypeArguments.Select(t => Substitute(t, site)).ToArray());
                }
                return type;
            }
            
            private static IEnumerable<ITypeSymbol> Arguments(ISymbol item) {
                return item is IMethodSymbol method ? method.ContainingType.TypeArguments.Concat(method.TypeArguments) : ((INamedTypeSymbol) item).TypeArguments;
            }
            
            private static bool Contains(ITypeSymbol outer, ITypeSymbol inner) {
                if (SymbolEqualityComparer.Default.Equals(outer, inner)) {
                    return true;
                }
                if (outer is not INamedTypeSymbol named || !named.IsGenericType) {
                    return false;
                }
                return named.TypeArguments.Any(t => Contains(t, inner)) ||
                       inner is INamedTypeSymbol other && SymbolEqualityComparer.Default.Equals(named.OriginalDefinition, other.OriginalDefinition) &&
                       named.TypeArguments.Zip(other.TypeArguments).All(pair => Contains(pair.First, pair.Second));
            }
            
            private string Request(ISymbol item, SyntaxNode site) {
                if (_names.TryGetValue(item, out string? name)) {
                    return name;
                }
                if (item is INamedTypeSymbol { ContainingType: { } container }) {
                    Request(container, site);
                }
                if (item.DeclaringSyntaxReferences.Length != 1) {
                    throw CompilationError.At(site, "Expected one source declaration for specialization.");
                }
                // A repeated definition embedding the previous arguments in
                // larger arguments cannot close by memoizing exact requests.
                int growth = 0;
                for (ISymbol? prior = _current; prior != null; prior = _parents[prior]) {
                    if (SymbolEqualityComparer.Default.Equals(prior.OriginalDefinition, item.OriginalDefinition) &&
                        Arguments(item).Zip(Arguments(prior)).All(pair => Contains(pair.First, pair.Second)) && ++growth == 2) {
                        throw CompilationError.At(site, $"Expanding generic specialization of '{item.OriginalDefinition}'.");
                    }
                }
                name = item is IMethodSymbol { ConstructedFrom.ExplicitInterfaceImplementations: [ { } implemented ] } ? implemented.Name : item.Name;
                if (item is INamedTypeSymbol { IsGenericType: true } or IMethodSymbol { IsGenericMethod: true }) {
                    // A length prefix keeps argument boundaries unambiguous.
                    // Dollar signs cannot collide with source identifiers.
                    string identity = item is IMethodSymbol generic ?
                        generic.Arity.ToString(System.Globalization.CultureInfo.InvariantCulture) :
                        item.OriginalDefinition.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat);
                    name += "$" + identity.Length + "_" + identity;
                    foreach (ITypeSymbol argument in item is IMethodSymbol specialization ? specialization.TypeArguments : Arguments(item)) {
                        string key = argument.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                        name += "$" + key.Length + "_" + key;
                    }
                }
                _names.Add(item, name);
                _parents.Add(item, _current);
                _pending.Enqueue(item);
                return name;
            }
            
            private TypeSyntax TypeNode(ITypeSymbol type, SyntaxNode site) {
                if (type is not INamedTypeSymbol named) {
                    throw CompilationError.At(site, "Unsupported generic type argument.");
                }
                string name = named.IsGenericType ? Request(named, site) : named.Name;
                Stack<string> parts = new();
                parts.Push(name);
                for (INamedTypeSymbol? container = named.ContainingType; container != null; container = container.ContainingType) {
                    parts.Push(Request(container, site));
                }
                for (INamespaceSymbol ns = named.ContainingNamespace; !ns.IsGlobalNamespace; ns = ns.ContainingNamespace) {
                    parts.Push(ns.Name);
                }
                NameSyntax result = SyntaxFactory.AliasQualifiedName(SyntaxFactory.IdentifierName(SyntaxFactory.Token(SyntaxKind.GlobalKeyword)), SyntaxFactory.IdentifierName(parts.Pop()));
                while (parts.TryPop(out string? part)) {
                    result = SyntaxFactory.QualifiedName(result, SyntaxFactory.IdentifierName(part));
                }
                return result;
            }
            
            public override SyntaxNode? VisitBaseList(BaseListSyntax node) {
                // Pure static numeric contracts have already been checked by
                // Roslyn. They require no instance slot or metadata at runtime.
                List<BaseTypeSyntax> bases = [ ];
                foreach (BaseTypeSyntax entry in node.Types) {
                    if (_model.GetTypeInfo(entry.Type, token).Type is INamedTypeSymbol { TypeKind: TypeKind.Interface } contract &&
                        contract.DeclaringSyntaxReferences.Length == 0 && contract.ContainingNamespace.ToDisplayString() == "System.Numerics" &&
                        contract.AllInterfaces.Append(contract).All(i => i.GetMembers().All(m => m.IsStatic))) {
                        continue;
                    }
                    bases.Add((BaseTypeSyntax) Visit(entry)!);
                }
                return bases.Count == 0 ? null : node.WithTypes(SyntaxFactory.SeparatedList(bases));
            }
            
            public override SyntaxNode? VisitTypeParameterList(TypeParameterListSyntax node) {
                return null;
            }
            
            public override SyntaxNode? VisitTypeParameterConstraintClause(TypeParameterConstraintClauseSyntax node) {
                return null;
            }
            
            public override SyntaxNode? VisitMethodDeclaration(MethodDeclarationSyntax node) {
                if (node.TypeParameterList != null || Deferred(_model.GetDeclaredSymbol(node, token)!) || node.Parent is InterfaceDeclarationSyntax && node.Modifiers.Any(SyntaxKind.StaticKeyword) && node.Modifiers.Any(SyntaxKind.AbstractKeyword)) {
                    return null;
                }
                return base.VisitMethodDeclaration(node);
            }
            
            public override SyntaxNode? VisitPropertyDeclaration(PropertyDeclarationSyntax node) {
                return node.Parent is InterfaceDeclarationSyntax && node.Modifiers.Any(SyntaxKind.StaticKeyword) && node.Modifiers.Any(SyntaxKind.AbstractKeyword) ? null : base.VisitPropertyDeclaration(node);
            }
            
            public override SyntaxNode? VisitOperatorDeclaration(OperatorDeclarationSyntax node) {
                return node.Parent is InterfaceDeclarationSyntax && node.Modifiers.Any(SyntaxKind.AbstractKeyword) ? null : base.VisitOperatorDeclaration(node);
            }
            
            public override SyntaxNode? VisitConstructorDeclaration(ConstructorDeclarationSyntax node) {
                ConstructorDeclarationSyntax result = (ConstructorDeclarationSyntax) base.VisitConstructorDeclaration(node)!;
                return _current is INamedTypeSymbol { IsGenericType: true } type ? result.WithIdentifier(SyntaxFactory.Identifier(_names[type])) : result;
            }
            
            private const string DECLARATION = "ccsc.definition";
            private const string TARGET = "ccsc.target";
            
            private const string CONVERSION = "ccsc.conversion";
            private const string VIEW = "ccsc.view";
            
            // Use syntax identity within the original compilation. Mapped
            // locations can coincide across different declarations.
            private readonly Dictionary<SyntaxNode, string> _definitions = [ ];
            
            private string Definition(SyntaxNode node) {
                if (!_definitions.TryGetValue(node, out string? key)) {
                    _definitions.Add(node, key = _definitions.Count.ToString(System.Globalization.CultureInfo.InvariantCulture));
                }
                return key;
            }
            
            private SyntaxNode PreserveOperation(SyntaxNode original, SyntaxNode rewritten) {
                if (original is BaseObjectCreationExpressionSyntax or ConstructorInitializerSyntax or ElementAccessExpressionSyntax or
                    BinaryExpressionSyntax or PrefixUnaryExpressionSyntax or PostfixUnaryExpressionSyntax or AssignmentExpressionSyntax or CastExpressionSyntax) {
                    ISymbol? selected = _model.GetSymbolInfo(original, token).Symbol;
                    if (selected is IMethodSymbol { IsAbstract: true, IsStatic: true } slot && slot.ContainingType.TypeKind == TypeKind.Interface) {
                        // Static abstract operations bind through the constraint.
                        // Primitive implementations become built-in operators.
                        if (slot.DeclaringSyntaxReferences.Length == 0) {
                            return rewritten;
                        }
                        ITypeSymbol? receiver = _model.GetOperation(original, token) switch {
                            IBinaryOperation binary => binary.ConstrainedToType,
                            IUnaryOperation unary => unary.ConstrainedToType,
                            IConversionOperation cast => cast.ConstrainedToType,
                            _ => null
                        };
                        if (receiver != null) {
                            selected = Implementation(slot, receiver, original);
                        }
                    }
                    if (selected is { DeclaringSyntaxReferences.Length: 1 }) {
                        rewritten = rewritten.WithAdditionalAnnotations(new SyntaxAnnotation(TARGET, Definition(Declaration(selected.OriginalDefinition))));
                    }
                }
                if (original is not ExpressionSyntax expression || rewritten is not ExpressionSyntax value ||
                    original.Parent is MemberAccessExpressionSyntax member && member.Name == original) {
                    return rewritten;
                }
                TypeInfo info = _model.GetTypeInfo(expression, token);
                if (info.Type is not ITypeParameterSymbol parameter || info.ConvertedType == null) {
                    return rewritten;
                }
                Conversion conversion = _model.GetConversion(expression, token);
                ITypeSymbol destination = info.ConvertedType;
                if (conversion.MethodSymbol is { DeclaringSyntaxReferences.Length: 1, Parameters: [ { Type: { } input } ] } user) {
                    destination = input;
                    value = value.WithAdditionalAnnotations(new SyntaxAnnotation(CONVERSION, Definition(Declaration(user.OriginalDefinition))));
                }
                ITypeSymbol source = Substitute(parameter, original);
                ITypeSymbol target = Substitute(destination, original);
                // Preserve the original implicit reference view before overload
                // selection. Never cast a ref argument, box a value or downcast.
                if (target.TypeKind is TypeKind.Class or TypeKind.Interface && target.DeclaringSyntaxReferences.Length != 0 &&
                    compilation.ClassifyConversion(source, target) is { IsReference: true, IsImplicit: true }) {
                    SyntaxAnnotation[] conversions = value.GetAnnotations(CONVERSION).ToArray();
                    value = Cast(target, value.WithoutAnnotations(CONVERSION), original)
                        .WithAdditionalAnnotations(new SyntaxAnnotation(VIEW)).WithAdditionalAnnotations(conversions);
                }
                return value;
            }
            
            private ISymbol Implementation(ISymbol symbol, ITypeSymbol receiver, SyntaxNode site) {
                INamedTypeSymbol contract = (INamedTypeSymbol) Substitute(symbol.ContainingType, site);
                ISymbol slot = contract.GetMembers(symbol.Name).Single(m => SymbolEqualityComparer.Default.Equals(m.OriginalDefinition, symbol.OriginalDefinition));
                ITypeSymbol actual = Substitute(receiver, site);
                return actual.TypeKind == TypeKind.Interface ?
                    slot :
                    actual.FindImplementationForInterfaceMember(slot) ??
                    throw CompilationError.At(site, "Cannot resolve constrained implementation.");
            }
            
            private static string Position(SyntaxNode node) {
                FileLinePositionSpan span = node.GetLocation().GetMappedLineSpan();
                return $"{span.Path}({span.StartLinePosition.Line + 1},{span.StartLinePosition.Character + 1})";
            }
            
            public override SyntaxNode? Visit(SyntaxNode? node) {
                if (node is TypeDeclarationSyntax { Parent: TypeDeclarationSyntax } nested && _current?.OriginalDefinition.DeclaringSyntaxReferences[0].GetSyntax(token) != node) {
                    if (nested.TypeParameterList == null && _model.GetDeclaredSymbol(nested, token) is { } child) {
                        Request(Substitute(child, nested), nested);
                    }
                    return null;
                }
                SyntaxNode? result = base.Visit(node);
                if (node == null || result == null) {
                    return result;
                }
                if (node is BaseMethodDeclarationSyntax or BasePropertyDeclarationSyntax or VariableDeclaratorSyntax) {
                    result = result.WithAdditionalAnnotations(new SyntaxAnnotation(DECLARATION, Definition(node)));
                }
                if (_arguments.Count != 0) {
                    result = PreserveOperation(node, result);
                }
                if (node is ExpressionSyntax or StatementSyntax or MemberDeclarationSyntax) {
                    result = result.WithAdditionalAnnotations(new SyntaxAnnotation("ccsc.location", Position(node)));
                }
                return result;
            }
            
            // Rebinding a closed body must not pick a better overload or a
            // hidden method just because the type parameter is now concrete.
            private SyntaxNode PreserveTarget(SimpleNameSyntax node, ISymbol? symbol) {
                if (symbol is not (IMethodSymbol or IPropertySymbol or IFieldSymbol) || symbol.DeclaringSyntaxReferences.Length != 1) {
                    return node;
                }
                if (node.Parent is MemberAccessExpressionSyntax access && access.Name == node &&
                    _model.GetTypeInfo(access.Expression, token).Type is ITypeParameterSymbol receiver &&
                    symbol.ContainingType.TypeKind == TypeKind.Interface) {
                    symbol = Implementation(symbol, receiver, node);
                }
                return node.WithAdditionalAnnotations(new SyntaxAnnotation(TARGET, Definition(Declaration(symbol.OriginalDefinition))));
            }
            
            internal static void VerifyBindings(SemanticModel model, SyntaxNode root, CancellationToken token) {
                foreach (SyntaxNode node in root.GetAnnotatedNodes(CONVERSION)) {
                    string? expected = node.GetAnnotations(CONVERSION).Single().Data;
                    IMethodSymbol? method = model.GetConversion((ExpressionSyntax) node, token).MethodSymbol;
                    if (method == null || !method.DeclaringSyntaxReferences.Any(r => r.GetSyntax(token).GetAnnotations(DECLARATION).Any(a => a.Data == expected))) {
                        throw CompilationError.At(node, "Specialization would change the bound conversion.");
                    }
                }
                foreach (SyntaxNode node in root.GetAnnotatedNodes(TARGET)) {
                    string? expected = node.GetAnnotations(TARGET).Single().Data;
                    ISymbol? selected = model.GetSymbolInfo(node, token).Symbol;
                    while (selected != null) {
                        if (selected.DeclaringSyntaxReferences.Any(r => r.GetSyntax(token).GetAnnotations(DECLARATION).Any(a => a.Data == expected))) {
                            break;
                        }
                        selected = selected switch {
                            IMethodSymbol method => method.OverriddenMethod,
                            IPropertySymbol property => property.OverriddenProperty,
                            _ => null
                        };
                    }
                    if (selected == null) {
                        throw CompilationError.At(node, "Specialization would change the bound member or overload.");
                    }
                }
            }
            
            private static bool NumericContract(ISymbol symbol) {
                return symbol.ContainingNamespace.ToDisplayString() == "System.Numerics" && symbol.ContainingType.TypeKind == TypeKind.Interface &&
                       symbol.ContainingType.DeclaringSyntaxReferences.Length == 0;
            }
            
            private ExpressionSyntax Cast(ITypeSymbol type, ExpressionSyntax value, SyntaxNode site) {
                return SyntaxFactory.ParenthesizedExpression(SyntaxFactory.CastExpression(TypeNode(type, site), SyntaxFactory.ParenthesizedExpression(value))).WithTriviaFrom(site);
            }
            
            public override SyntaxNode? VisitMemberAccessExpression(MemberAccessExpressionSyntax node) {
                if (_model.GetSymbolInfo(node, token).Symbol is IPropertySymbol { IsStatic: true } property && NumericContract(property) &&
                    _model.GetTypeInfo(node.Expression, token).Type is ITypeParameterSymbol parameter && Substitute(parameter, node) is { } number && IsObjectScalar(number)) {
                    int value = property.Name switch {
                        "AdditiveIdentity" or "Zero" => 0,
                        "MultiplicativeIdentity" or "One" => 1,
                        "NegativeOne" => -1,
                        _ => throw CompilationError.At(node, $"Unsupported numeric constant '{property}'.")
                    };
                    return Cast(number, SyntaxFactory.LiteralExpression(SyntaxKind.NumericLiteralExpression, SyntaxFactory.Literal(value)), node);
                }
                return base.VisitMemberAccessExpression(node);
            }
            
            public override SyntaxNode? VisitInvocationExpression(InvocationExpressionSyntax node) {
                if (_model.GetSymbolInfo(node, token).Symbol is IMethodSymbol { IsStatic: true, Name: "CreateChecked" or "CreateTruncating" or "CreateSaturating", TypeArguments: [ ITypeSymbol input ] } convert &&
                    (NumericContract(convert) || IsObjectScalar(convert.ContainingType)) && node.ArgumentList.Arguments is [ { Expression: { } argument } ]) {
                    ITypeSymbol from = Substitute(input, node);
                    ITypeSymbol to = Substitute(convert.ReturnType, node);
                    if (IsObjectScalar(from) && IsObjectScalar(to)) {
                        bool floating = to.SpecialType is SpecialType.System_Double or SpecialType.System_Single;
                        bool integer = from.SpecialType is not (SpecialType.System_Double or SpecialType.System_Single);
                        if (!floating && !compilation.ClassifyConversion(from, to).IsImplicit && !(integer && convert.Name == "CreateTruncating")) {
                            throw CompilationError.At(node, $"Cannot preserve {convert.Name} from '{from}' to '{to}'.");
                        }
                        ExpressionSyntax operand = (ExpressionSyntax) Visit(argument)!;
                        if (_model.GetTypeInfo(argument, token).Type is not { } source ||
                            !SymbolEqualityComparer.Default.Equals(Substitute(source, node), from)) {
                            throw CompilationError.At(node, "Generic numeric conversion needs an exact input type.");
                        }
                        return Cast(to, operand, node);
                    }
                }
                return base.VisitInvocationExpression(node);
            }
            
            public override SyntaxNode? VisitPrefixUnaryExpression(PrefixUnaryExpressionSyntax node) {
                ExpressionSyntax result = (ExpressionSyntax) base.VisitPrefixUnaryExpression(node)!;
                if (_model.GetOperation(node, token) is IUnaryOperation { OperatorMethod: { } op } && NumericContract(op) &&
                    Substitute(op.ReturnType, node) is { SpecialType: SpecialType.System_Byte or SpecialType.System_SByte or SpecialType.System_Int16 or SpecialType.System_UInt16 } small) {
                    return Cast(small, result, node);
                }
                return result;
            }
            
            private bool ChangesEquality(IOperation operand) {
                while (operand is IConversionOperation { IsImplicit: true, OperatorMethod: null } conversion) {
                    operand = conversion.Operand;
                }
                return operand.Type is ITypeParameterSymbol parameter && Substitute(parameter, operand.Syntax) is INamedTypeSymbol concrete &&
                       concrete.IsReferenceType && Lineage(concrete).Any(t => t.GetMembers("op_Equality").Length != 0);
            }
            
            public override SyntaxNode? VisitBinaryExpression(BinaryExpressionSyntax node) {
                ExpressionSyntax result = (ExpressionSyntax) base.VisitBinaryExpression(node)!;
                if (_model.GetOperation(node, token) is IBinaryOperation operation) {
                    if (operation.OperatorMethod is { } implementation && NumericContract(implementation) &&
                        Substitute(implementation.ReturnType, node) is { SpecialType: SpecialType.System_Byte or SpecialType.System_SByte or SpecialType.System_Int16 or SpecialType.System_UInt16 } small) {
                        // Generic small-integer operators return T, whereas a
                        // closed C# expression promotes both inputs to int.
                        return Cast(small, result, node);
                    }
                    if (operation.OperatorMethod == null && operation.OperatorKind is BinaryOperatorKind.Equals or BinaryOperatorKind.NotEquals &&
                        (ChangesEquality(operation.LeftOperand) || ChangesEquality(operation.RightOperand))) {
                        throw CompilationError.At(node, "Reference equality cannot be rebound to a user-defined operator.");
                    }
                }
                return result;
            }
            
            public override SyntaxNode? VisitGenericName(GenericNameSyntax node) {
                return CloseName(node);
            }
            
            public override SyntaxNode? VisitIdentifierName(IdentifierNameSyntax node) {
                return CloseName(node);
            }
            
            private SyntaxNode CloseName(SimpleNameSyntax node) {
                ISymbol? symbol = _model.GetSymbolInfo(node, token).Symbol;
                if (symbol is ITypeParameterSymbol parameter) {
                    return TypeNode(Substitute(parameter, node), node).WithTriviaFrom(node);
                }
                if (symbol is INamedTypeSymbol { IsGenericType: true } type) {
                    return SyntaxFactory.IdentifierName(Request(Substitute(type, node), node)).WithTriviaFrom(node);
                }
                if (symbol is IMethodSymbol { IsGenericMethod: false } helper && Deferred(helper)) {
                    INamedTypeSymbol owner = (INamedTypeSymbol) Substitute(helper.ContainingType, node);
                    if (owner.IsGenericType) {
                        Request(owner, node);
                    }
                    Request(owner.GetMembers(helper.Name).OfType<IMethodSymbol>().Single(m =>
                        SymbolEqualityComparer.Default.Equals(m.OriginalDefinition, helper.OriginalDefinition)), node);
                }
                if (symbol is IMethodSymbol { IsGenericMethod: true } method) {
                    INamedTypeSymbol owner = (INamedTypeSymbol) Substitute(method.ContainingType, node);
                    if (owner.IsGenericType) {
                        Request(owner, node);
                    }
                    IMethodSymbol definition = owner.GetMembers(method.Name).OfType<IMethodSymbol>().Single(m => SymbolEqualityComparer.Default.Equals(m.OriginalDefinition, method.OriginalDefinition));
                    IMethodSymbol closed = definition.Construct(method.TypeArguments.Select(t => Substitute(t, node)).ToArray());
                    SimpleNameSyntax call = SyntaxFactory.IdentifierName(Request(closed, node)).WithTriviaFrom(node);
                    return call.WithAdditionalAnnotations(new SyntaxAnnotation(TARGET, Definition(Declaration(method.OriginalDefinition))));
                }
                return PreserveTarget(node, symbol);
            }
            
        }
        
        internal static List<SourceMethod>? Bind(List<(string Path, string Text)> files, TextWriter diagnostics, CancellationToken token) {
            SyntaxTree[] trees = files.Select(f => ParseUnsafe(f.Path, f.Text, token)).ToArray();
            SyntaxTree attributes = CSharpSyntaxTree.ParseText(NativeAttributes, cancellationToken: token);
            using Stream metadata = typeof(SourceCompiler).Assembly.GetManifestResourceStream("ccsc.System.Runtime.dll")
                                    ?? throw new CompilationError("error CCSC0001: Missing embedded C# reference metadata.");
            using Stream threading = typeof(SourceCompiler).Assembly.GetManifestResourceStream("ccsc.System.Threading.dll")
                                     ?? throw new CompilationError("error CCSC0001: Missing threading metadata.");
            using Stream threads = typeof(SourceCompiler).Assembly.GetManifestResourceStream("ccsc.System.Threading.Thread.dll")
                                   ?? throw new CompilationError("error CCSC0001: Missing thread metadata.");
            CSharpCompilation compilation = CSharpCompilation.Create("ccsc_input", [ .. trees, attributes ],
                [ MetadataReference.CreateFromStream(metadata), MetadataReference.CreateFromStream(threading), MetadataReference.CreateFromStream(threads) ], new(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true,
                    // Unsafe contexts downgrade ref-escape errors to CS9080–CS9097 warnings.
                    specificDiagnosticOptions: Enumerable.Range(9080, 18).ToDictionary(id => $"CS{id}", _ => ReportDiagnostic.Error)));
            bool failed = false;
            foreach (Diagnostic diagnostic in compilation.GetDiagnostics(token)) {
                if (diagnostic.Severity < DiagnosticSeverity.Warning) {
                    continue;
                }
                diagnostics.WriteLine(diagnostic);
                failed |= diagnostic.Severity == DiagnosticSeverity.Error;
            }
            if (failed) {
                return null;
            }
            
            if (trees.Any(tree => tree.GetRoot(token).DescendantNodes().Any(n => n is TypeParameterListSyntax))) {
                trees = new Specializer(compilation, token).Close(trees);
                compilation = compilation.RemoveAllSyntaxTrees().AddSyntaxTrees([ .. trees, attributes ]);
                foreach (Diagnostic diagnostic in compilation.GetDiagnostics(token)) {
                    if (diagnostic.Severity == DiagnosticSeverity.Error) {
                        diagnostics.WriteLine(diagnostic);
                        failed = true;
                    }
                }
                if (failed) {
                    return null;
                }
            }
            List<SourceMethod> methods = [ ];
            HashSet<IMethodSymbol> automaticTargets = new(SymbolEqualityComparer.Default);
            foreach (SyntaxTree tree in trees) {
                SemanticModel model = compilation.GetSemanticModel(tree);
                CompilationUnitSyntax root = tree.GetCompilationUnitRoot(token);
                if (root.ContainsAnnotations) {
                    Specializer.VerifyBindings(model, root, token);
                }
                if (root.AttributeLists.Count != 0) {
                    throw CompilationError.At(root.AttributeLists[0], "Assembly attributes are unsupported.");
                }
                foreach (MemberDeclarationSyntax member in root.Members) {
                    Visit(member, model);
                }
            }
            foreach (IMethodSymbol target in automaticTargets) {
                IFieldSymbol? backing = Backing((IPropertySymbol) target.AssociatedSymbol!);
                if (backing == null || IsSlot(target)) {
                    continue;
                }
                if (HasReferences(backing.Type)) {
                    throw CompilationError.At(Declaration(target), "Interface automatic properties cannot retain references.", "CCSC1002");
                }
                methods.Add(new(target, null, null) {
                    Automatic = backing
                });
            }
            if (methods.Count == 0) {
                throw CompilationError.At(trees[0].GetRoot(token), "Expected at least one static method.");
            }
            return methods;
            
            void Visit(MemberDeclarationSyntax member, SemanticModel model, bool inStructure = false) {
                token.ThrowIfCancellationRequested();
                switch (member) {
                    case BaseNamespaceDeclarationSyntax ns:
                        foreach (MemberDeclarationSyntax child in ns.Members) {
                            Visit(child, model);
                        }
                        break;
                    case InterfaceDeclarationSyntax contract:
                        if (inStructure || contract.TypeParameterList != null || contract.AttributeLists.Count != 0 ||
                            model.GetDeclaredSymbol(contract, token)!.Interfaces.Any(i => !IsObject(i))) {
                            throw CompilationError.At(contract, "Expected an ordinary non-generic source interface.");
                        }
                        foreach (MemberDeclarationSyntax operation in contract.Members) {
                            if (operation is not (MethodDeclarationSyntax or PropertyDeclarationSyntax or IndexerDeclarationSyntax) ||
                                model.GetDeclaredSymbol(operation, token) is not { IsAbstract: true, IsStatic: false }) {
                                throw CompilationError.At(operation, "Only abstract instance interface members are supported.");
                            }
                            Visit(operation, model);
                        }
                        break;
                    case ClassDeclarationSyntax { TypeParameterList: null, ParameterList: null, AttributeLists.Count: 0 } type:
                        if (inStructure) {
                            throw CompilationError.At(type, "Nested types in structures are unsupported.");
                        }
                        foreach (MemberDeclarationSyntax child in type.Members) {
                            Visit(child, model);
                        }
                        INamedTypeSymbol declared = model.GetDeclaredSymbol(type, token)!;
                        if (declared.Interfaces.Any(i => !IsObject(i)) || declared.BaseType is { SpecialType: not SpecialType.System_Object } parent && !IsObject(parent)) {
                            throw CompilationError.At(type, "Only single inheritance from a source class is supported.");
                        }
                        // A derived class may satisfy a new contract using a
                        // nonvirtual automatic property inherited from its base.
                        foreach (INamedTypeSymbol view in declared.AllInterfaces) {
                            foreach (IMethodSymbol slot in view.GetMembers().OfType<IMethodSymbol>()) {
                                if (slot.AssociatedSymbol is IPropertySymbol && declared.FindImplementationForInterfaceMember(slot) is IMethodSymbol target) {
                                    automaticTargets.Add(target);
                                }
                            }
                        }
                        if (declared.InstanceConstructors is [ { IsImplicitlyDeclared: true } implicitCtor ]) {
                            SourceMethod constructor = new(implicitCtor, null, null);
                            BindInitializers(constructor, compilation, token);
                            if (IsObject(declared.BaseType)) {
                                constructor.ImplicitBase = declared.BaseType!.InstanceConstructors.SingleOrDefault(c => c.Parameters.Length == 0)
                                                           ?? throw CompilationError.At(type, "An implicit base call requires a supported parameterless constructor.");
                            }
                            if (constructor.Defined) {
                                methods.Add(constructor);
                            }
                        }
                        break;
                    case StructDeclarationSyntax type:
                        if (inStructure) {
                            throw CompilationError.At(type, "Nested types in structures are unsupported.");
                        }
                        if (type.TypeParameterList != null) {
                            throw CompilationError.At(type, "Generic structures are unsupported.");
                        }
                        if (model.GetDeclaredSymbol(type, token)!.Interfaces.Any(i => !IsObject(i))) {
                            throw CompilationError.At(type, "Structures can implement only non-generic source interfaces.");
                        }
                        if (type.ParameterList != null) {
                            throw CompilationError.At(type, "Structure primary constructors are unsupported.");
                        }
                        if (type.AttributeLists.Count != 0) {
                            throw CompilationError.At(type, "Structure attributes and layout attributes are unsupported.");
                        }
                        if (type.Modifiers.Any(m => m.IsKind(SyntaxKind.RefKeyword))) {
                            throw CompilationError.At(type, "Reference structures are unsupported.");
                        }
                        if (type.Modifiers.Any(m => m.IsKind(SyntaxKind.StaticKeyword))) {
                            throw CompilationError.At(type, "Static structures are unsupported.");
                        }
                        if (type.Modifiers.Any(m => m.IsKind(SyntaxKind.PartialKeyword) || m.IsKind(SyntaxKind.FileKeyword))) {
                            throw CompilationError.At(type, "Partial and file-local structures are unsupported.");
                        }
                        if (type.Modifiers.Any(m => m.Kind() is not (SyntaxKind.PublicKeyword or SyntaxKind.InternalKeyword or SyntaxKind.PrivateKeyword or
                            SyntaxKind.ProtectedKeyword or SyntaxKind.UnsafeKeyword or SyntaxKind.ReadOnlyKeyword))) {
                            throw CompilationError.At(type, "Only ordinary value structures are supported.");
                        }
                        foreach (MemberDeclarationSyntax child in type.Members) {
                            Visit(child, model, true);
                        }
                        ObjectPlan.Units(model.GetDeclaredSymbol(type, token)!);
                        break;
                    case RecordDeclarationSyntax record when record.ClassOrStructKeyword.IsKind(SyntaxKind.StructKeyword):
                        throw CompilationError.At(record, "Record structures are unsupported.");
                    case FieldDeclarationSyntax field:
                        foreach (VariableDeclaratorSyntax variable in field.Declaration.Variables) {
                            IFieldSymbol symbol = (IFieldSymbol) model.GetDeclaredSymbol(variable, token)!;
                            if (symbol.GetAttributes().Length != 0 || symbol.IsVolatile || symbol.IsConst || symbol.IsFixedSizeBuffer ||
                                field.Modifiers.Any(m => m.IsKind(SyntaxKind.RefKeyword) || m.IsKind(SyntaxKind.FixedKeyword))) {
                                throw CompilationError.At(variable, "Unsupported field modifiers or attributes.");
                            }
                            if (inStructure && !symbol.IsStatic) {
                                if (symbol.RefKind != RefKind.None || !(IsObjectScalar(symbol.Type) || IsObject(symbol.Type) || IsStruct(symbol.Type))) {
                                    throw CompilationError.At(variable, "Structure fields require scalar values, source-class references or nested structures.");
                                }
                                continue;
                            }
                            if (symbol.IsStatic && !symbol.IsReadOnly && AtomicWord(symbol.Type) && variable.Initializer == null) {
                                // No type initializer. Only atomic intrinsics can address this storage.
                                continue;
                            }
                            if (!symbol.IsStatic && (IsObjectScalar(symbol.Type) || IsObject(symbol.Type) || IsStruct(symbol.Type))) {
                                continue;
                            }
                            if (symbol.IsStatic && symbol.IsReadOnly && IsObject(symbol.Type) && variable.Initializer != null &&
                                StaticValues(symbol, compilation) != null) {
                                continue;
                            }
                            throw CompilationError.At(variable, "Expected a primitive instance field, source-class reference, readonly primitive constant initializer or static readonly reference to an immutable object.");
                        }
                        break;
                    case ConstructorDeclarationSyntax ctor when !ctor.Modifiers.Any(SyntaxKind.StaticKeyword):
                        methods.Add(BindMethod(ctor, model, token));
                        break;
                    case MethodDeclarationSyntax method:
                        methods.Add(BindMethod(method, model, token));
                        break;
                    case BasePropertyDeclarationSyntax property when property is PropertyDeclarationSyntax or IndexerDeclarationSyntax:
                        BindProperty(property, model, methods, token);
                        break;
                    case EventDeclarationSyntax @event:
                        throw CompilationError.At(@event, inStructure ? "Structure events are unsupported." : $"Unsupported declaration '{@event.Kind()}'.");
                    case EventFieldDeclarationSyntax eventField:
                        throw CompilationError.At(eventField, inStructure ? "Structure events are unsupported." : $"Unsupported declaration '{eventField.Kind()}'.");
                    case BaseMethodDeclarationSyntax operation when operation is OperatorDeclarationSyntax or ConversionOperatorDeclarationSyntax:
                        methods.Add(BindMethod(operation, model, token));
                        break;
                    case DestructorDeclarationSyntax destructor:
                        throw CompilationError.At(destructor, inStructure ? "Structure destructors are unsupported." : $"Unsupported declaration '{destructor.Kind()}'.");
                    default:
                        throw CompilationError.At(member, $"Unsupported declaration '{member.Kind()}'.");
                }
            }
        }
        
        internal sealed class StaticNode(INamedTypeSymbol type, IFieldSymbol? alias = null) {
            
            internal readonly IFieldSymbol? Alias = alias;
            internal readonly INamedTypeSymbol Type = type;
            internal readonly Dictionary<IFieldSymbol, object?> Fields = new(SymbolEqualityComparer.Default);
            
        }
        
        // Only the finite tree of constructor arguments is evaluated. Constructor
        // bodies can copy an argument more than once, including a shared child.
        internal static StaticNode? StaticValues(IFieldSymbol field, Compilation compilation) {
            VariableDeclaratorSyntax declaration = (VariableDeclaratorSyntax) field.DeclaringSyntaxReferences[0].GetSyntax();
            if (declaration.Initializer == null || compilation.GetSemanticModel(declaration.SyntaxTree).GetOperation(declaration.Initializer.Value) is not { } value ||
                !SymbolEqualityComparer.Default.Equals(field.Type, value.Type)) {
                return null;
            }
            return Reference(value);
            
            StaticNode? Reference(IOperation expression) {
                if (expression is IObjectCreationOperation creation) {
                    return Evaluate(creation);
                }
                // Earlier fields in this declaration have been initialized and
                // are independently checked for immutable construction.
                if (expression is IFieldReferenceOperation { Field: { IsStatic: true, IsReadOnly: true } earlier } &&
                    earlier.Type is INamedTypeSymbol type && IsObject(type) &&
                    SymbolEqualityComparer.Default.Equals(earlier.ContainingType, field.ContainingType) &&
                    earlier.DeclaringSyntaxReferences is [ { } source ] && source.SyntaxTree == declaration.SyntaxTree &&
                    source.Span.End <= declaration.SpanStart && source.GetSyntax().FirstAncestorOrSelf<TypeDeclarationSyntax>()?.Span ==
                    declaration.FirstAncestorOrSelf<TypeDeclarationSyntax>()?.Span) {
                    return new(type, earlier);
                }
                return null;
            }
            
            StaticNode? Evaluate(IObjectCreationOperation node) {
                if (node.Constructor is not { } ctor || node.Initializer != null || !IsObject(node.Type) ||
                    IsObject(ctor.ContainingType.BaseType) || ctor.ContainingType.GetMembers().OfType<IFieldSymbol>().Any(f => !f.IsStatic && !f.IsReadOnly)) {
                    return null;
                }
                // A static image cannot execute instance initializers or delegation.
                if (Declaration(ctor) is ConstructorDeclarationSyntax { Initializer: not null } ||
                    ctor.ContainingType.GetMembers().OfType<IFieldSymbol>().Any(f => !f.IsStatic &&
                                                                                     (f.AssociatedSymbol != null || Declaration(f) is VariableDeclaratorSyntax { Initializer: { } init } &&
                                                                                     !compilation.GetSemanticModel(init.SyntaxTree).GetConstantValue(init.Value).HasValue))) {
                    return null;
                }
                StaticNode result = new(ctor.ContainingType);
                object?[] arguments = new object?[node.Arguments.Length];
                foreach (IArgumentOperation argument in node.Arguments) {
                    if (argument.Parameter is not { RefKind: RefKind.None } parameter) {
                        return null;
                    }
                    if (argument.Value.ConstantValue.HasValue && (IsObjectScalar(parameter.Type) || IsObject(parameter.Type))) {
                        arguments[parameter.Ordinal] = argument.Value.ConstantValue.Value;
                    } else if (IsObject(parameter.Type) && Reference(argument.Value) is { } constant) {
                        arguments[parameter.Ordinal] = constant;
                    } else {
                        return null;
                    }
                }
                if (ctor.IsImplicitlyDeclared) {
                    return result;
                }
                SyntaxNode syntax = ctor.DeclaringSyntaxReferences[0].GetSyntax();
                if (compilation.GetSemanticModel(syntax.SyntaxTree).GetOperation(syntax) is not IConstructorBodyOperation body ||
                    (body.BlockBody ?? body.ExpressionBody) is not IBlockOperation block) {
                    return null;
                }
                foreach (IOperation statement in block.Operations) {
                    if (statement is not IExpressionStatementOperation {
                            Operation: ISimpleAssignmentOperation {
                                Target: IFieldReferenceOperation { Instance: IInstanceReferenceOperation receiver } target, Value: { } value
                            }
                        } ||
                        receiver.ReferenceKind != InstanceReferenceKind.ContainingTypeInstance) {
                        return null;
                    }
                    if (value.ConstantValue.HasValue) {
                        result.Fields[target.Field] = value.ConstantValue.Value;
                    } else if (value is IParameterReferenceOperation parameter) {
                        result.Fields[target.Field] = arguments[parameter.Parameter.Ordinal];
                    } else if (value is IInstanceReferenceOperation { ReferenceKind: InstanceReferenceKind.ContainingTypeInstance }) {
                        result.Fields[target.Field] = result;
                    } else {
                        return null;
                    }
                }
                return result;
            }
        }
        
        internal static IEnumerable<INamedTypeSymbol> Lineage(ITypeSymbol? type) {
            for (INamedTypeSymbol? current = type as INamedTypeSymbol; current != null; current = current.BaseType) {
                yield return current;
                if (!IsObject(current.BaseType)) {
                    break;
                }
            }
        }
        
        internal static IEnumerable<IFieldSymbol> Fields(ITypeSymbol type) {
            return Lineage(type).Reverse().SelectMany(t => t.GetMembers().OfType<IFieldSymbol>()).Where(f => !f.IsStatic);
        }
        
        internal static bool IsSlot(IMethodSymbol method) {
            return method.IsVirtual || method.IsOverride || method.IsAbstract;
        }
        
        internal static bool IsObject(ITypeSymbol? type) {
            return type is INamedTypeSymbol { TypeKind: TypeKind.Class or TypeKind.Interface, SpecialType: SpecialType.None, IsStatic: false, IsGenericType: false } named &&
                   named.DeclaringSyntaxReferences.Length != 0;
        }
        
        internal static bool IsStruct(ITypeSymbol? type) {
            return type is INamedTypeSymbol { TypeKind: TypeKind.Struct, SpecialType: SpecialType.None, IsGenericType: false } named &&
                   named.DeclaringSyntaxReferences.Length != 0;
        }
        
        internal static bool IsObjectScalar(ITypeSymbol type) {
            return type.SpecialType is SpecialType.System_Boolean or SpecialType.System_Char or SpecialType.System_Byte or SpecialType.System_SByte or
                SpecialType.System_Int16 or SpecialType.System_UInt16 or SpecialType.System_Int32 or SpecialType.System_UInt32 or
                SpecialType.System_Int64 or SpecialType.System_UInt64 or SpecialType.System_Single or SpecialType.System_Double;
        }
        
        private static SyntaxTree ParseUnsafe(string path, string text, CancellationToken token) {
            SyntaxTree tree = CSharpSyntaxTree.ParseText(text, path: path, cancellationToken: token);
            CompilationUnitSyntax root = tree.GetCompilationUnitRoot(token);
            // A zero-width modifier establishes the Roslyn context without shifting source spans or trivia.
            IEnumerable<UsingDirectiveSyntax> aliases = root.DescendantNodes().OfType<UsingDirectiveSyntax>().Where(u => u.Alias != null && u.UnsafeKeyword.RawKind == 0);
            root = root.ReplaceNodes(aliases, (_, u) => u.WithUnsafeKeyword(SyntaxFactory.MissingToken(SyntaxKind.UnsafeKeyword)));
            IEnumerable<TypeDeclarationSyntax> types = root.DescendantNodes().OfType<TypeDeclarationSyntax>()
                .Where(c => c is ClassDeclarationSyntax or StructDeclarationSyntax or InterfaceDeclarationSyntax && !c.Ancestors().Any(a => a is ClassDeclarationSyntax or StructDeclarationSyntax or InterfaceDeclarationSyntax) &&
                            !c.Modifiers.Any(SyntaxKind.UnsafeKeyword));
            return tree.WithRootAndOptions(root.ReplaceNodes(types, (_, c) =>
                c.WithModifiers(c.Modifiers.Insert(0, SyntaxFactory.MissingToken(SyntaxKind.UnsafeKeyword)))), tree.Options);
        }
        
        private static SourceMethod BindMethod(BaseMethodDeclarationSyntax method, SemanticModel model, CancellationToken token) {
            IMethodSymbol symbol = model.GetDeclaredSymbol(method, token)!;
            if (symbol.OverriddenMethod is { } overridden && !IsObject(overridden.ContainingType)) {
                throw CompilationError.At(method, "Overriding runtime members is unsupported.");
            }
            if (symbol.IsGenericMethod || symbol.IsAsync || symbol.IsVararg
                || symbol.GetReturnTypeAttributes().Length != 0
                || method.Modifiers.Any(SyntaxKind.PartialKeyword)
                || method.ParameterList.Parameters.Any(p => p.AttributeLists.Count != 0 || p.Default != null ||
                                                            p.Modifiers.Any(m => m.Kind() is not (SyntaxKind.RefKeyword or SyntaxKind.InKeyword or
                                                                SyntaxKind.OutKeyword or SyntaxKind.ReadOnlyKeyword or SyntaxKind.ScopedKeyword)))) {
                throw CompilationError.At(method, "Expected a non-generic method or constructor with supported parameters.");
            }
            ValidateStructureType(symbol.ReturnType, method);
            foreach (IParameterSymbol parameter in symbol.Parameters) {
                ValidateStructureType(parameter.Type, method);
            }
            string? nativeName = null;
            bool import = false;
            foreach (AttributeData attribute in symbol.GetAttributes()) {
                import = SymbolEqualityComparer.Default.Equals(attribute.AttributeClass, model.Compilation.GetTypeByMetadataName("CCSC.NativeImportAttribute"));
                if (nativeName != null || !import && !SymbolEqualityComparer.Default.Equals(attribute.AttributeClass,
                    model.Compilation.GetTypeByMetadataName("CCSC.NativeExportAttribute"))) {
                    throw CompilationError.At(method, "Expected at most one native import or export attribute.");
                }
                if (attribute.ConstructorArguments is not [ { Value: string name } ] || name.Length == 0 ||
                    char.IsAsciiDigit(name[0]) || name.Any(c => c != '_' && !char.IsAsciiLetterOrDigit(c))) {
                    throw CompilationError.At(method, "Expected a native symbol name that is an ASCII C identifier.");
                }
                nativeName = name;
            }
            if (nativeName != null && method.Ancestors().Any(n => n.HasAnnotations("ccsc.closed"))) {
                throw CompilationError.At(method, "Native linkage on specialized members is unsupported.");
            }
            if (!symbol.IsStatic && nativeName != null) {
                throw CompilationError.At(method, "Instance members have a private receiver and cannot have native linkage.");
            }
            if (nativeName != null && (ContainsStruct(symbol.ReturnType) || symbol.Parameters.Any(p => ContainsStruct(p.Type)))) {
                throw CompilationError.At(method, "Structures have a private layout and cannot appear in native signatures.");
            }
            if (symbol.IsExtern != import) {
                throw CompilationError.At(method, "NativeImport requires a static extern method, and every extern method needs NativeImport.");
            }
            if (import || symbol.IsAbstract) {
                return new(symbol, null, nativeName);
            }
            if (model.GetOperation(method, token) is not IMethodBodyBaseOperation body ||
                (body.BlockBody ?? body.ExpressionBody) is not IBlockOperation block) {
                throw CompilationError.At(method, "Expected a method body.");
            }
            ValidateStructureOperations(block);
            ValidateInteriorReturn(symbol, block, method);
            SourceMethod result = new(symbol, block, nativeName);
            if (symbol.MethodKind == MethodKind.Constructor) {
                bool chained = method is ConstructorDeclarationSyntax { Initializer.ThisOrBaseKeyword.RawKind: (int) SyntaxKind.ThisKeyword };
                if (!chained) {
                    BindInitializers(result, model.Compilation, token);
                }
                if ((chained || IsObject(symbol.ContainingType.BaseType)) && body is IConstructorBodyOperation constructor) {
                    result.Delegation = constructor.Initializer;
                }
            }
            return result;
        }
        
        private static void ValidateInteriorReturn(IMethodSymbol symbol, IBlockOperation block, SyntaxNode method) {
            // A ref may cross a helper boundary when its object is borrowed for
            // the whole call. Rebinding a parameter invalidates this proof.
            bool Borrowed(IOperation? receiver) {
                if (symbol.RefKind == RefKind.None) {
                    return false;
                }
                if (receiver is IInstanceReferenceOperation) {
                    return true;
                }
                if (receiver is not IParameterReferenceOperation parameter) {
                    return false;
                }
                foreach (IOperation operation in block.Descendants()) {
                    IOperation? written = operation switch {
                        IAssignmentOperation assignment => assignment.Target,
                        IIncrementOrDecrementOperation update => update.Target,
                        _ => null
                    };
                    if (written is IParameterReferenceOperation target && SymbolEqualityComparer.Default.Equals(target.Parameter, parameter.Parameter)) {
                        return false;
                    }
                }
                return true;
            }
            
            bool Escapes(IOperation? operand) {
                return IsObject(operand?.Type) && !Borrowed(operand);
            }
            if (symbol.RefKind != RefKind.None || symbol.ReturnType is IPointerTypeSymbol) {
                foreach (IOperation operation in block.Descendants()) {
                    // An index argument can own the returned field just as the receiver can.
                    bool escapes = operation switch {
                        IPropertyReferenceOperation property when property.Property.RefKind != RefKind.None =>
                            Escapes(property.Instance) || property.Arguments.Any(a => Escapes(a.Value)),
                        IInvocationOperation call when call.TargetMethod.RefKind != RefKind.None =>
                            Escapes(call.Instance) || call.Arguments.Any(a => Escapes(a.Value)),
                        _ => false
                    };
                    if (escapes) {
                        throw CompilationError.At(operation.Syntax, "Cannot return an interior address through a locally owned receiver or argument.", "CCSC1002");
                    }
                }
            }
            // Roslyn permits returning an interior of a managed class. CCSC
            // can back that class with this activation's frame or region.
            if ((symbol.RefKind != RefKind.None || symbol.ReturnType is IPointerTypeSymbol) &&
                block.Descendants().OfType<IFieldReferenceOperation>().Any(f => IsObject(f.Instance?.Type) && IsStruct(f.Type) && !Borrowed(f.Instance))) {
                throw CompilationError.At(method, "Cannot return an interior address of a structure stored in a class.", "CCSC1002");
            }
            if (block.Descendants().OfType<IAddressOfOperation>().Any(a =>
                    a.Reference.DescendantsAndSelf().Any(part => IsStruct(part.Type))) &&
                (symbol.ReturnType is IPointerTypeSymbol || symbol.RefKind != RefKind.None ||
                 symbol.Parameters.Any(p => p.Type is IPointerTypeSymbol && p.RefKind != RefKind.None))) {
                throw CompilationError.At(method, "Cannot prove that a structure interior address remains within its activation.", "CCSC1002");
            }
        }
        
        // A compound operation can have three distinct caller-owned results.
        // Keep this order identical to the evaluation order in the emitter.
        internal static IEnumerable<IMethodSymbol> CompoundTargets(ICompoundAssignmentOperation update) {
            if (update.InConversion.MethodSymbol is { } input) {
                yield return input;
            }
            if (update.OperatorMethod is { } op) {
                yield return op;
            }
            if (update.OutConversion.MethodSymbol is { } output) {
                yield return output;
            }
        }
        
        internal static IOperation Actual(IOperation operation, int ordinal) {
            if (operation is ISimpleAssignmentOperation { Target: IPropertyReferenceOperation target } assignment) {
                if (ordinal == target.Property.Parameters.Length) {
                    return assignment.Value;
                }
                operation = target;
            }
            return operation switch {
                IInvocationOperation call when ordinal < 0 => call.Instance!,
                IObjectCreationOperation when ordinal < 0 => operation,
                IPropertyReferenceOperation property when ordinal < 0 => property.Instance is IInstanceReferenceOperation { ReferenceKind: InstanceReferenceKind.ImplicitReceiver } ? property.Parent!.Parent!.Parent! : property.Instance!,
                IBinaryOperation binary => ordinal == 0 ? binary.LeftOperand : binary.RightOperand,
                IConversionOperation conversion => conversion.Operand,
                IUnaryOperation unary => unary.Operand,
                _ => operation.ChildOperations.OfType<IArgumentOperation>().Single(a => a.Parameter!.Ordinal == ordinal).Value
            };
        }
        
        internal static IMethodSymbol? MemberTarget(IOperation op) {
            return op switch {
                IPropertyReferenceOperation p when p.Parent is not ISimpleAssignmentOperation assignment || assignment.Target != p || p.Property.RefKind != RefKind.None => p.Property.GetMethod,
                IConversionOperation conversion => conversion.OperatorMethod,
                IUnaryOperation unary => unary.OperatorMethod,
                IBinaryOperation binary => binary.OperatorMethod,
                ICompoundAssignmentOperation compound => compound.OperatorMethod,
                IIncrementOrDecrementOperation update => update.OperatorMethod,
                _ => null
            };
        }
        
        internal static IMethodSymbol TruthOperator(IBinaryOperation operation) {
            IMethodSymbol combine = operation.OperatorMethod!;
            string name = operation.OperatorKind == BinaryOperatorKind.ConditionalAnd ? WellKnownMemberNames.FalseOperatorName : WellKnownMemberNames.TrueOperatorName;
            return combine.ContainingType.GetMembers(name).OfType<IMethodSymbol>().SingleOrDefault(m =>
                       m.MethodKind == MethodKind.UserDefinedOperator && m.Parameters.Length == 1 &&
                       SymbolEqualityComparer.Default.Equals(m.Parameters[0].Type, combine.Parameters[0].Type))
                   ?? throw CompilationError.At(operation.Syntax, "Expected a matching conditional truth operator.");
        }
        
        internal static IFieldSymbol? Backing(IPropertySymbol property) {
            return property.ContainingType.GetMembers().OfType<IFieldSymbol>().FirstOrDefault(f => SymbolEqualityComparer.Default.Equals(f.AssociatedSymbol, property));
        }
        
        internal static SyntaxNode Declaration(ISymbol symbol) {
            return (symbol.DeclaringSyntaxReferences.FirstOrDefault() ?? symbol.ContainingType.DeclaringSyntaxReferences[0]).GetSyntax();
        }
        
        private static void BindInitializers(SourceMethod method, Compilation compilation, CancellationToken token) {
            foreach (IFieldSymbol field in method.Symbol.ContainingType.GetMembers().OfType<IFieldSymbol>().Where(f => !f.IsStatic)) {
                SyntaxNode declaration = Declaration(field.AssociatedSymbol ?? field);
                EqualsValueClauseSyntax? syntax = declaration switch {
                    VariableDeclaratorSyntax variable => variable.Initializer,
                    PropertyDeclarationSyntax property => property.Initializer,
                    _ => null
                };
                if (syntax == null) {
                    continue;
                }
                IOperation? value = compilation.GetSemanticModel(syntax.SyntaxTree).GetOperation(syntax, token) switch {
                    IFieldInitializerOperation initializer => initializer.Value,
                    IPropertyInitializerOperation initializer => initializer.Value,
                    _ => throw CompilationError.At(syntax, "Unsupported member initializer.")
                };
                // The existing immutable class representation already embeds these constants.
                if (IsObject(field.ContainingType) && field.AssociatedSymbol == null && field.IsReadOnly && IsObjectScalar(field.Type) && value.ConstantValue.HasValue) {
                    continue;
                }
                ValidateStructureOperations(value);
                method.Initializers.Add((field, value));
            }
        }
        
        private static void BindProperty(BasePropertyDeclarationSyntax syntax, SemanticModel model, List<SourceMethod> methods, CancellationToken token) {
            IPropertySymbol property = (IPropertySymbol) model.GetDeclaredSymbol(syntax, token)!;
            if (property.IsExtern || property.GetAttributes().Length != 0 ||
                property.Parameters.Any(p => p.HasExplicitDefaultValue || p.IsParams || p.RefKind != RefKind.None || p.GetAttributes().Length != 0)) {
                throw CompilationError.At(syntax, "Expected an supported property or indexer.");
            }
            ValidateStructureType(property.Type, syntax);
            IFieldSymbol? backing = Backing(property);
            if (backing != null && (backing.IsStatic || backing.GetAttributes().Length != 0 ||
                                    !(IsObjectScalar(property.Type) || IsObject(property.Type) || IsStruct(property.Type)))) {
                throw CompilationError.At(syntax, "Automatic properties require a supported instance field.");
            }
            foreach (IMethodSymbol? accessor in new[] {
                property.GetMethod, property.SetMethod
            }) {
                if (accessor == null) {
                    continue;
                }
                SyntaxNode node = Declaration(accessor);
                if (accessor.GetAttributes().Length != 0 || accessor.GetReturnTypeAttributes().Length != 0) {
                    throw CompilationError.At(node, "Accessor attributes are unsupported.");
                }
                IBlockOperation? block = model.GetOperation(node, token) switch {
                    IMethodBodyOperation body => body.BlockBody ?? body.ExpressionBody,
                    IBlockOperation expression => expression,
                    _ => null
                };
                if (accessor.IsAbstract) {
                    methods.Add(new(accessor, null, null));
                    continue;
                }
                if (block == null && backing != null && node is AccessorDeclarationSyntax { Body: null, ExpressionBody: null }) {
                    if (accessor.IsVirtual || accessor.IsOverride) {
                        if (HasReferences(backing.Type)) {
                            throw CompilationError.At(node, "Virtual automatic properties cannot retain references.", "CCSC1002");
                        }
                        methods.Add(new(accessor, null, null) {
                            Automatic = backing
                        });
                    }
                    continue;
                }
                if (block == null) {
                    throw CompilationError.At(node, "Expected an accessor body.");
                }
                ValidateStructureOperations(block);
                ValidateInteriorReturn(accessor, block, node);
                methods.Add(new(accessor, block, null));
            }
        }
        
        internal static bool ContainsStruct(ITypeSymbol? type) {
            if (type == null) {
                return false;
            }
            if (IsStruct(type)) {
                return true;
            }
            return type switch {
                IPointerTypeSymbol pointer => ContainsStruct(pointer.PointedAtType),
                IArrayTypeSymbol array => ContainsStruct(array.ElementType),
                INamedTypeSymbol named => named.TypeArguments.Any(ContainsStruct),
                _ => false
            };
        }
        
        private static void ValidateStructureType(ITypeSymbol? type, SyntaxNode node) {
            if (type == null) {
                return;
            }
            switch (type) {
                case IArrayTypeSymbol array when ContainsStruct(array.ElementType):
                    throw CompilationError.At(node, "Arrays of structures are unsupported.");
                case INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable when ContainsStruct(nullable.TypeArguments[0]):
                    throw CompilationError.At(node, "Nullable structures are unsupported.");
                case INamedTypeSymbol { IsGenericType: true } named when named.TypeArguments.Any(ContainsStruct):
                    throw CompilationError.At(node, "Generic types involving structures are unsupported.");
                case IPointerTypeSymbol pointer when HasReferences(pointer.PointedAtType):
                    throw CompilationError.At(node, "Raw pointers cannot expose embedded object references.", "CCSC1002");
                case IPointerTypeSymbol pointer:
                    ValidateStructureType(pointer.PointedAtType, node);
                    break;
            }
        }
        
        internal static bool HasReferences(ITypeSymbol? type) {
            if (!IsStruct(type)) {
                return false;
            }
            HashSet<ITypeSymbol> visited = new(SymbolEqualityComparer.Default);
            return Visit(type!);
            
            bool Visit(ITypeSymbol current) {
                return visited.Add(current) && current.GetMembers().OfType<IFieldSymbol>().Any(f =>
                    !f.IsStatic && (IsObject(f.Type) || IsStruct(f.Type) && Visit(f.Type)));
            }
        }
        
        private static bool PatternMentionsStruct(IOperation pattern) {
            return pattern.DescendantsAndSelf().Any(op => op switch {
                ITypePatternOperation typePattern => ContainsStruct(typePattern.MatchedType),
                IDeclarationPatternOperation declaration => ContainsStruct(declaration.MatchedType),
                IRecursivePatternOperation recursive => ContainsStruct(recursive.MatchedType),
                _ => false
            });
        }
        
        private static void ValidateStructureOperations(IOperation block) {
            foreach (IOperation op in block.DescendantsAndSelf()) {
                ValidateStructureType(op.Type, op.Syntax);
                switch (op) {
                    case IAddressOfOperation address when address.Reference.DescendantsAndSelf().OfType<IFieldReferenceOperation>().Any(f =>
                        IsObject(f.Instance?.Type) && IsStruct(f.Type) || IsObject(f.Type) && IsStruct(f.Instance?.Type)):
                        throw CompilationError.At(op.Syntax, "Cannot expose a raw address into object storage.", "CCSC1002");
                    case IConversionOperation { Type.TypeKind: TypeKind.Interface, OperatorMethod: null } box when IsStruct(box.Operand.Type):
                        throw CompilationError.At(op.Syntax, "Struct-to-interface conversion requires unsupported boxing.");
                    case IConversionOperation { Conversion.IsReference: true, IsImplicit: false, OperatorMethod: null } cast
                        when IsObject(cast.Type) && IsObject(cast.Operand.Type) && !(cast.Conversion.IsImplicit && cast.Syntax.Parent?.HasAnnotations("ccsc.view") == true):
                        throw CompilationError.At(op.Syntax, "Explicit class reference conversions and runtime-checked downcasts are unsupported.");
                    case ITypeOfOperation typeOf when ContainsStruct(typeOf.TypeOperand):
                        throw CompilationError.At(op.Syntax, "Runtime type information for structures is unsupported.");
                    case ISizeOfOperation sizeOf when IsStruct(sizeOf.TypeOperand):
                        throw CompilationError.At(op.Syntax, "Structure layout is private; sizeof is unsupported for structures.");
                    case IIsTypeOperation test when ContainsStruct(test.ValueOperand.Type) || ContainsStruct(test.TypeOperand):
                        throw CompilationError.At(op.Syntax, "Runtime type tests involving structures are unsupported.");
                    case IIsPatternOperation pattern when ContainsStruct(pattern.Value.Type) || PatternMentionsStruct(pattern.Pattern):
                        throw CompilationError.At(op.Syntax, "Pattern matching on structures is unsupported.");
                    case ISwitchExpressionOperation switchExpression when switchExpression.DescendantsAndSelf().Any(child => child is IPatternOperation pattern && PatternMentionsStruct(pattern)) ||
                                                                          ContainsStruct(switchExpression.Value.Type):
                        throw CompilationError.At(op.Syntax, "Pattern matching on structures is unsupported.");
                    case ISwitchOperation switchStatement when switchStatement.DescendantsAndSelf().Any(child => child is IPatternOperation pattern && PatternMentionsStruct(pattern)) ||
                                                               ContainsStruct(switchStatement.Value.Type):
                        throw CompilationError.At(op.Syntax, "Pattern matching on structures is unsupported.");
                    case IConversionOperation { IsImplicit: true, OperatorMethod: null, Operand: IObjectCreationOperation or IDefaultValueOperation } conversion when IsStruct(conversion.Type):
                        break;
                    case IConversionOperation { OperatorMethod: not null }:
                        break;
                    case IConversionOperation conversion when conversion.Operand.Type is IPointerTypeSymbol && conversion.Type is IPointerTypeSymbol:
                        break;
                    case IConversionOperation conversion when conversion.Operand.ConstantValue is { HasValue: true, Value: null } && conversion.Type is IPointerTypeSymbol:
                        break;
                    case IConversionOperation conversion when (ContainsStruct(conversion.Operand.Type) || ContainsStruct(conversion.Type)) &&
                                                              !SymbolEqualityComparer.Default.Equals(conversion.Operand.Type, conversion.Type):
                        throw CompilationError.At(op.Syntax, "Conversions involving structures are limited to identity conversions.");
                    case IInvocationOperation call when call.Instance != null && ContainsStruct(call.Instance.Type) && !IsStruct(call.TargetMethod.ContainingType):
                        throw CompilationError.At(op.Syntax, "Structure instance calls must target source structure methods.");
                    case IEventReferenceOperation @event when ContainsStruct(@event.Instance?.Type) || ContainsStruct(@event.Event.ContainingType):
                        throw CompilationError.At(op.Syntax, "Events on structures are unsupported.");
                    case IObjectCreationOperation creation when IsStruct(creation.Type):
                        if (creation.Initializer != null && creation.Initializer.Initializers.Any(i =>
                            i is not ISimpleAssignmentOperation { Target: IFieldReferenceOperation { Field.IsStatic: false, Instance: IInstanceReferenceOperation } or IPropertyReferenceOperation { Instance: IInstanceReferenceOperation } })) {
                            throw CompilationError.At(op.Syntax, "Only direct field and property assignments are supported in structure initializers.");
                        }
                        break;
                }
                if (op.Syntax is StackAllocArrayCreationExpressionSyntax or ImplicitStackAllocArrayCreationExpressionSyntax &&
                    op.Type is IPointerTypeSymbol pointer && IsStruct(pointer.PointedAtType)) {
                    throw CompilationError.At(op.Syntax, "stackalloc of structures is unsupported.");
                }
            }
        }
        
    }
    
}
