using System.Linq;

using Catalyst.CCSC.Frontend;

using LLVMSharp.Interop;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace Catalyst.CCSC.Backend {
    
    internal sealed partial class MethodEmitter {
        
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
                ILocalReferenceOperation or IParameterReferenceOperation or IDeclarationExpressionOperation or IDiscardOperation => true,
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
            LLVMValueRef[] args = new LLVMValueRef[callee.Parameters.Length];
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
            return call;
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
