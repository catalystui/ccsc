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
        private readonly Dictionary<IOperation, LLVMValueRef> _objectStorage = [];
        private readonly Dictionary<ILocalSymbol, Dictionary<IFieldSymbol, LLVMValueRef>> _scalarFields = new(SymbolEqualityComparer.Default);
        private LLVMValueRef _resultStorage;

        private bool NeedsResultStorage(IMethodSymbol method) {
            return SourceCompiler.IsObject(method.ReturnType) && !borrowedResults.Contains(method);
        }

        private LLVMTypeRef Layout(ITypeSymbol type, SyntaxNode node) {
            if (!_layouts.TryGetValue(type, out LLVMTypeRef layout)) {
                List<LLVMTypeRef> elements = [];
                foreach (IFieldSymbol field in ((INamedTypeSymbol) type).GetMembers().OfType<IFieldSymbol>().Where(f => !f.IsStatic)) {
                    _fieldIndices.Add(field, elements.Count);
                    elements.Add(TypeOf(field.Type, node));
                }
                // Even an empty materialized object needs a distinct identity.
                layout = context.GetStructType(elements.Count == 0 ? [ context.Int8Type ] : elements.ToArray(), false);
                _layouts.Add(type, layout);
            }
            return layout;
        }

        private void PrepareObjects(ObjectPlan plan, IMethodSymbol symbol) {
            _objectStorage.Clear();
            _scalarFields.Clear();
            _resultStorage = NeedsResultStorage(symbol) ? function.GetParam((uint) symbol.Parameters.Length) : default;
            foreach (IOperation site in plan.CallerSites) {
                _objectStorage.Add(site, _resultStorage);
            }
            foreach ((ILocalSymbol local, HashSet<IFieldSymbol> used) in plan.Scalars) {
                Dictionary<IFieldSymbol, LLVMValueRef> slotsByField = new(SymbolEqualityComparer.Default);
                foreach (IFieldSymbol field in used) {
                    slotsByField.Add(field, builder.BuildAlloca(TypeOf(field.Type, field.DeclaringSyntaxReferences[0].GetSyntax()), local.Name + "." + field.Name));
                }
                _scalarFields.Add(local, slotsByField);
            }
            if (plan.FrameSites.Count == 0) {
                return;
            }
            LLVMTypeRef[] elements = plan.FrameSites.Select(site => Layout(site.Type!, site.Syntax)).ToArray();
            if (elements.Length == 1) {
                _objectStorage.Add(plan.FrameSites[0], builder.BuildAlloca(elements[0], "object.frame"));
                return;
            }
            LLVMTypeRef region = context.GetStructType(elements, false);
            LLVMValueRef storage = builder.BuildAlloca(region, "object.region");
            for (int i = 0; i < elements.Length; i++) {
                _objectStorage.Add(plan.FrameSites[i], MemberAddress(region, storage, i));
            }
        }

        private LLVMValueRef MemberAddress(LLVMTypeRef layout, LLVMValueRef storage, int index) {
            return builder.BuildGEP2(layout, storage, [ LLVMValueRef.CreateConstInt(context.Int32Type, 0), LLVMValueRef.CreateConstInt(context.Int32Type, (uint) index) ]);
        }

        private LLVMValueRef StaticObject(IFieldReferenceOperation field) {
            if (!SourceCompiler.IsObject(field.Type) || !field.Field.IsReadOnly || field.Field.DeclaringSyntaxReferences.Length == 0) {
                throw CompilationError.At(field.Syntax, "Unsupported static field.");
            }
            if (!_staticObjects.TryGetValue(field.Field, out LLVMValueRef storage)) {
                LLVMTypeRef layout = Layout(field.Type!, field.Syntax);
                storage = module.AddGlobal(layout, "ccsc.static." + field.Field.Name);
                storage.Linkage = LLVMLinkage.LLVMPrivateLinkage;
                storage.IsGlobalConstant = true;
                storage.Initializer = LLVMValueRef.CreateConstNull(layout);
                _staticObjects.Add(field.Field, storage);
            }
            return storage;
        }

        private LLVMValueRef FieldAddress(IFieldReferenceOperation field) {
            if (field.Instance == null || !SourceCompiler.IsObject(field.Instance.Type)) {
                throw CompilationError.At(field.Syntax, "Expected an instance field of a source class.");
            }
            if (field.Instance is ILocalReferenceOperation local && _scalarFields.TryGetValue(local.Local, out Dictionary<IFieldSymbol, LLVMValueRef>? fields)) {
                return fields[field.Field];
            }
            LLVMValueRef instance = Expression(field.Instance);
            LLVMTypeRef layout = Layout(field.Instance.Type!, field.Syntax);
            return MemberAddress(layout, instance, _fieldIndices[field.Field]);
        }

        private LLVMValueRef AssignmentAddress(IOperation target) {
            return target is IFieldReferenceOperation field ? FieldAddress(field) : Address(target);
        }

        private static IOperation? ObjectIdentityOperand(IOperation operand) {
            if (operand is IConversionOperation { IsImplicit: true, Conversion.IsReference: true, Type.SpecialType: SpecialType.System_Object } conversion) {
                operand = conversion.Operand;
            }
            return SourceCompiler.IsObject(operand.Type) ? operand : null;
        }

        private void InitializeObject(IObjectCreationOperation creation, LLVMValueRef storage, Dictionary<IFieldSymbol, LLVMValueRef>? scalars) {
            LLVMTypeRef layout = default;
            if (storage.Handle != 0) {
                layout = Layout(creation.Type!, creation.Syntax);
                Store(LLVMValueRef.CreateConstNull(layout), storage);
            } else if (scalars != null) {
                foreach ((IFieldSymbol field, LLVMValueRef member) in scalars) {
                    Store(LLVMValueRef.CreateConstNull(TypeOf(field.Type, creation.Syntax)), member);
                }
            }
            if (creation.Initializer == null) {
                return;
            }
            foreach (ISimpleAssignmentOperation assignment in creation.Initializer.Initializers.Cast<ISimpleAssignmentOperation>()) {
                IFieldSymbol field = ((IFieldReferenceOperation) assignment.Target).Field;
                LLVMValueRef value = Expression(assignment.Value);
                if (storage.Handle != 0) {
                    Store(value, MemberAddress(layout, storage, _fieldIndices[field]));
                } else if (scalars != null && scalars.TryGetValue(field, out LLVMValueRef slot)) {
                    Store(value, slot);
                }
            }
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
            return op.Kind == OperationKind.None &&
                   (op.Syntax.IsKind(SyntaxKind.PointerIndirectionExpression) || op.Syntax is ElementAccessExpressionSyntax &&
                   op.ChildOperations.First().Type is IPointerTypeSymbol);
        }
        
        private static bool HasAddress(IOperation op) {
            return op switch {
                IFieldReferenceOperation or ILocalReferenceOperation or IParameterReferenceOperation or IDeclarationExpressionOperation or IDiscardOperation => true,
                IInvocationOperation invocation => invocation.TargetMethod.RefKind != RefKind.None,
                ISimpleAssignmentOperation { IsRef: true } or IConditionalOperation { IsRef: true } => true,
                IParenthesizedOperation parens => HasAddress(parens.Operand),
                _ => IsIndirect(op)
            };
        }
        
        // Address yields the referent. The slot of a ref local/parameter instead holds its current binding.
        private LLVMValueRef Address(IOperation op) {
            switch (op) {
                case ILocalReferenceOperation local:
                    return local.Local.RefKind == RefKind.None ? slots[local.Local] : Load(Pointer, slots[local.Local]);
                case IParameterReferenceOperation parameter:
                    return parameter.Parameter.RefKind == RefKind.None ? slots[parameter.Parameter] : Load(Pointer, slots[parameter.Parameter]);
                case IDeclarationExpressionOperation declaration:
                    return Address(declaration.Expression);
                case IDiscardOperation discard:
                    return Temporary(TypeOf(discard.Type!, discard.Syntax));
                case IParenthesizedOperation parens:
                    return Address(parens.Operand);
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
                    if (op.Syntax.IsKind(SyntaxKind.PointerIndirectionExpression)) {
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
        
        private LLVMValueRef Call(IInvocationOperation invocation) {
            IMethodSymbol callee = invocation.TargetMethod;
            if (!functions.TryGetValue(callee, out LLVMValueRef target)) {
                throw CompilationError.At(invocation.Syntax, $"Call to '{callee}' requires a supported static definition or native import.");
            }
            bool fresh = NeedsResultStorage(callee);
            LLVMValueRef[] args = new LLVMValueRef[callee.Parameters.Length + (fresh ? 1 : 0)];
            if (fresh) {
                args[^1] = _objectStorage[invocation];
            }
            foreach (IArgumentOperation argument in invocation.Arguments) {
                IParameterSymbol parameter = argument.Parameter!;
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
            LLVMValueRef call = builder.BuildCall2(target.GlobalValueType, target, args);
            ApplyAbi(call, callee, true);
            return fresh ? args[^1] : call;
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
