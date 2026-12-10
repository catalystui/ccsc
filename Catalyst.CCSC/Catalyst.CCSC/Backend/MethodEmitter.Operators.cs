using Catalyst.CCSC.Frontend;

using LLVMSharp.Interop;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

using static LLVMSharp.Interop.LLVMIntPredicate;
using static LLVMSharp.Interop.LLVMRealPredicate;

using static Microsoft.CodeAnalysis.Operations.BinaryOperatorKind;

namespace Catalyst.CCSC.Backend {
    
    internal sealed partial class MethodEmitter {
        
        private LLVMValueRef ConvertValue(LLVMValueRef value, ITypeSymbol from, ITypeSymbol to, SyntaxNode syntax) {
            if (from is IPointerTypeSymbol) {
                return to is IPointerTypeSymbol ? value : builder.BuildPtrToInt(value, TypeOf(to, syntax));
            }
            if (to is IPointerTypeSymbol) {
                return builder.BuildIntToPtr(WideIndex(value, from), Pointer);
            }
            if (from.SpecialType == to.SpecialType) {
                return value;
            }
            LLVMTypeRef type = TypeOf(to, syntax);
            bool signed = Signed(from.SpecialType);
            if (!Floating(from.SpecialType)) {
                if (!Floating(to.SpecialType)) {
                    return builder.BuildIntCast2(value, type, signed);
                }
                return signed ? builder.BuildSIToFP(value, type) : builder.BuildUIToFP(value, type);
            }
            if (!Floating(to.SpecialType)) {
                throw CompilationError.At(syntax, "Floating-point to integer conversions are unsupported.");
            }
            return to.SpecialType == SpecialType.System_Double ? builder.BuildFPExt(value, type) : builder.BuildFPTrunc(value, type);
        }
        
        private LLVMValueRef Compound(ICompoundAssignmentOperation op) {
            LLVMValueRef slot = AssignmentAddress(op.Target);
            LLVMValueRef old = Load(TypeOf(op.Target.Type!, op.Syntax), slot);
            if (op.Target.Type is IPointerTypeSymbol pointer) {
                LLVMValueRef updated = Offset(pointer, old, WideIndex(Expression(op.Value), op.Value.Type!), op.OperatorKind == Subtract, op.Syntax);
                Store(updated, slot);
                return updated;
            }
            // Roslyn's built-in operator signature includes the promoted left operand.
            if (op.SemanticModel!.GetSymbolInfo(op.Syntax).Symbol is not IMethodSymbol { MethodKind: MethodKind.BuiltinOperator } symbol) {
                throw CompilationError.At(op.Syntax, "Expected a built-in compound assignment operator.");
            }
            ITypeSymbol storageType = op.Target.Type!;
            ITypeSymbol promoted = symbol.Parameters[0].Type;
            LLVMValueRef left = ConvertValue(old, storageType, promoted, op.Syntax);
            LLVMValueRef result = Binary(op.OperatorKind, left, Expression(op.Value), promoted, op.Syntax);
            LLVMValueRef assigned = ConvertValue(result, symbol.ReturnType, storageType, op.Syntax);
            Store(assigned, slot);
            return assigned;
        }
        
        private LLVMValueRef Increment(IIncrementOrDecrementOperation op) {
            LLVMTypeRef type = TypeOf(op.Type!, op.Syntax);
            LLVMValueRef slot = AssignmentAddress(op.Target);
            LLVMValueRef old = Load(type, slot);
            if (op.Type is IPointerTypeSymbol pointer) {
                LLVMValueRef updated = Offset(pointer, old, LLVMValueRef.CreateConstInt(context.Int64Type, 1), op.Kind == OperationKind.Decrement, op.Syntax);
                Store(updated, slot);
                return op.IsPostfix ? old : updated;
            }
            LLVMValueRef one = Floating(op.Type!.SpecialType) ? LLVMValueRef.CreateConstReal(type, 1) : LLVMValueRef.CreateConstInt(type, 1);
            LLVMValueRef next = Binary(op.Kind == OperationKind.Increment ? Add : Subtract, old, one, op.Type, op.Syntax);
            Store(next, slot);
            return op.IsPostfix ? old : next;
        }
        
        private LLVMValueRef Binary(BinaryOperatorKind kind, LLVMValueRef left, LLVMValueRef right, ITypeSymbol operand, SyntaxNode syntax) {
            bool fp = Floating(operand.SpecialType);
            bool signed = Signed(operand.SpecialType);
            LLVMTypeRef type = TypeOf(operand, syntax);
            switch (kind) {
                case Add: return fp ? builder.BuildFAdd(left, right) : builder.BuildAdd(left, right);
                case Subtract: return fp ? builder.BuildFSub(left, right) : builder.BuildSub(left, right);
                case Multiply: return fp ? builder.BuildFMul(left, right) : builder.BuildMul(left, right);
                case BinaryOperatorKind.Divide when fp: return builder.BuildFDiv(left, right);
                case Remainder when fp: return builder.BuildFRem(left, right);
                case BinaryOperatorKind.Divide or Remainder: return Divide(left, right, type, signed, kind == Remainder);
                case And: return builder.BuildAnd(left, right);
                case Or: return builder.BuildOr(left, right);
                case ExclusiveOr: return builder.BuildXor(left, right);
                case LeftShift or RightShift or UnsignedRightShift:
                    // C# masks the count to five or six bits, including for negative counts.
                    LLVMValueRef count = builder.BuildIntCast2(right, type, false);
                    count = builder.BuildAnd(count, LLVMValueRef.CreateConstInt(type, type.IntWidth - 1));
                    if (kind == LeftShift) {
                        return builder.BuildShl(left, count);
                    }
                    return kind == RightShift && signed ? builder.BuildAShr(left, count) : builder.BuildLShr(left, count);
                case BinaryOperatorKind.Equals or NotEquals or LessThan or LessThanOrEqual or GreaterThan or GreaterThanOrEqual:
                    if (fp) {
                        LLVMRealPredicate predicate = kind switch {
                            BinaryOperatorKind.Equals => LLVMRealOEQ, NotEquals => LLVMRealUNE,
                            LessThan => LLVMRealOLT, LessThanOrEqual => LLVMRealOLE,
                            GreaterThan => LLVMRealOGT, _ => LLVMRealOGE
                        };
                        return builder.BuildFCmp(predicate, left, right);
                    }
                    LLVMIntPredicate comparison = kind switch {
                        BinaryOperatorKind.Equals => LLVMIntEQ, NotEquals => LLVMIntNE,
                        LessThan => signed ? LLVMIntSLT : LLVMIntULT,
                        LessThanOrEqual => signed ? LLVMIntSLE : LLVMIntULE,
                        GreaterThan => signed ? LLVMIntSGT : LLVMIntUGT,
                        _ => signed ? LLVMIntSGE : LLVMIntUGE
                    };
                    return builder.BuildICmp(comparison, left, right);
                default: throw CompilationError.At(syntax, $"Unsupported binary operator '{kind}'.");
            }
        }
        
    }
    
}
