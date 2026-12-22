using Catalyst.CCSC.Frontend;

using LLVMSharp.Interop;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

using static LLVMSharp.Interop.LLVMAtomicOrdering;
using static LLVMSharp.Interop.LLVMAtomicRMWBinOp;
using static LLVMSharp.Interop.LLVMIntPredicate;
using static LLVMSharp.Interop.LLVMRealPredicate;

using static Microsoft.CodeAnalysis.Operations.BinaryOperatorKind;

namespace Catalyst.CCSC.Backend {
    
    internal sealed partial class MethodEmitter {
        
        internal bool UsesAtomics { get; private set; }
        
        private unsafe LLVMValueRef Atomic(IInvocationOperation call) {
            UsesAtomics = true;
            IMethodSymbol method = call.TargetMethod;
            const LLVMAtomicOrdering order = LLVMAtomicOrderingSequentiallyConsistent;
            bool access = SourceCompiler.IsThreadingType(method.ContainingType, "Volatile", _compilation);
            if (!access && method.Name == "MemoryBarrier" && method.Parameters.Length == 0) {
                sbyte name = 0;
                return LLVM.BuildFence(builder, order, 0, &name);
            }
            if (method.IsGenericMethod || method.Parameters.Length == 0 || !SourceCompiler.AtomicWord(method.Parameters[0].Type) ||
                (access ?
                    method.Name is not ("Read" or "Write") :
                    method.Name is not ("Add" or "Increment" or "Decrement" or "Exchange" or "CompareExchange" or "And" or "Or" or "Read"))) {
                throw CompilationError.At(call.Syntax, $"Unsupported atomic overload '{method}'.");
            }
            LLVMTypeRef type = TypeOf(method.Parameters[0].Type, call.Syntax);
            uint alignment = type.IntWidth / 8;
            LLVMValueRef[] args = new LLVMValueRef[method.Parameters.Length];
            foreach (IArgumentOperation argument in call.Arguments) {
                int index = argument.Parameter!.Ordinal;
                IOperation value = argument.Value;
                if (index != 0) {
                    args[index] = Expression(value);
                } else if (value is IFieldReferenceOperation { Field.IsStatic: true } field && field.Field.DeclaringSyntaxReferences.Length != 0) {
                    if (!_staticObjects.TryGetValue(field.Field, out LLVMValueRef cell)) {
                        cell = module.AddGlobal(type, "ccsc.atomic." + field.Field.Name);
                        cell.Linkage = LLVMLinkage.LLVMInternalLinkage;
                        cell.Initializer = LLVMValueRef.CreateConstNull(type);
                        cell.Alignment = alignment;
                        _staticObjects.Add(field.Field, cell);
                    }
                    args[0] = cell;
                } else if (value is IFieldReferenceOperation { Field.IsStatic: false } member && alignment <= 4 &&
                           (SourceCompiler.IsObject(member.Instance?.Type) || member.Instance is ILocalReferenceOperation { Local.RefKind: RefKind.None } or IParameterReferenceOperation { Parameter.RefKind: RefKind.None })) {
                    args[0] = FieldAddress(member);
                } else if (value is ILocalReferenceOperation { Local.RefKind: RefKind.None } or IParameterReferenceOperation { Parameter.RefKind: RefKind.None }) {
                    args[0] = Address(value);
                    args[0].Alignment = alignment;
                } else {
                    throw CompilationError.At(value.Syntax, "Atomic storage requires proven natural alignment and lifetime.", "CCSC1002");
                }
            }
            if (method.Name is "Read" or "Write") {
                bool read = method.Name == "Read";
                LLVMValueRef instruction = read ? builder.BuildLoad2(type, args[0]) : builder.BuildStore(args[1], args[0]);
                instruction.Alignment = alignment;
                instruction.Ordering = !access ? order : read ? LLVMAtomicOrderingAcquire : LLVMAtomicOrderingRelease;
                instruction.Volatile = true;
                return instruction;
            }
            if (method.Name == "CompareExchange") {
                LLVMValueRef pair = LLVM.BuildAtomicCmpXchg(builder, args[0], args[2], args[1], order, order, 0);
                return builder.BuildExtractValue(pair, 0);
            }
            LLVMAtomicRMWBinOp op = method.Name switch {
                "Exchange" => LLVMAtomicRMWBinOpXchg,
                "And" => LLVMAtomicRMWBinOpAnd,
                "Or" => LLVMAtomicRMWBinOpOr,
                _ => LLVMAtomicRMWBinOpAdd
            };
            LLVMValueRef operand = args.Length == 1 ? LLVMValueRef.CreateConstInt(type, method.Name == "Decrement" ? ulong.MaxValue : 1) : args[1];
            LLVMValueRef old = LLVM.BuildAtomicRMW(builder, op, args[0], operand, order, 0);
            return op == LLVMAtomicRMWBinOpAdd ? builder.BuildAdd(old, operand) : old;
        }
        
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
        
        private LLVMValueRef OperatorCall(IOperation site, IMethodSymbol method, params LLVMValueRef[] values) {
            return InvokeOperator(site, method, values, NeedsResultStorage(method) ? Destination(site) : default);
        }
        
        private LLVMValueRef InvokeOperator(IOperation site, IMethodSymbol method, LLVMValueRef[] values, LLVMValueRef destination) {
            for (int i = 0; i < values.Length; i++) {
                if (method.Parameters[i].RefKind != RefKind.None) {
                    LLVMValueRef copy = Temporary(values[i].TypeOf);
                    Store(values[i], copy);
                    values[i] = copy;
                }
            }
            return InvokeValues(method, values, default, destination, site.Syntax);
        }
        
        private LLVMValueRef Compound(ICompoundAssignmentOperation op) {
            if (op.OperatorMethod is { IsStatic: false } instance) {
                LLVMValueRef receiver = Receiver(op.Target, instance);
                return MemberCall(op, instance, [ Expression(op.Value) ], receiver);
            }
            Target target = PrepareTarget(op.Target);
            LLVMValueRef old = Read(target);
            if (op.Target.Type is IPointerTypeSymbol pointer) {
                LLVMValueRef updated = Offset(pointer, old, WideIndex(Expression(op.Value), op.Value.Type!), op.OperatorKind == Subtract, op.Syntax);
                Write(target, updated);
                return updated;
            }
            IMethodSymbol? symbol = op.OperatorMethod ?? op.SemanticModel!.GetSymbolInfo(op.Syntax).Symbol as IMethodSymbol;
            if (symbol == null || symbol.MethodKind is not (MethodKind.BuiltinOperator or MethodKind.UserDefinedOperator)) {
                throw CompilationError.At(op.Syntax, "Expected a resolved compound assignment operator.");
            }
            ITypeSymbol storageType = op.Target.Type!;
            ITypeSymbol promoted = symbol.Parameters[0].Type;
            LLVMValueRef storage = default;
            int stage = 0;
            LLVMValueRef left = ConvertOperand(old, storageType, promoted, op.InConversion);
            LLVMValueRef right = Expression(op.Value);
            LLVMValueRef result = op.OperatorMethod == null ? Binary(op.OperatorKind, left, right, promoted, op.Syntax) : Apply(symbol, [ left, right ]);
            LLVMValueRef assigned = ConvertOperand(result, symbol.ReturnType, storageType, op.OutConversion);
            Write(target, assigned);
            return assigned;
            
            LLVMValueRef Apply(IMethodSymbol method, LLVMValueRef[] arguments) {
                LLVMValueRef destination = default;
                if (NeedsResultStorage(method)) {
                    if (storage.Handle == 0) {
                        storage = Destination(op);
                    }
                    destination = MemberAddress(SiteLayout(op), storage, stage++);
                }
                return InvokeOperator(op, method, arguments, destination);
            }
            
            LLVMValueRef ConvertOperand(LLVMValueRef value, ITypeSymbol from, ITypeSymbol to, CommonConversion conversion) {
                if (conversion.MethodSymbol is not { } method) {
                    return ConvertValue(value, from, to, op.Syntax);
                }
                LLVMValueRef input = ConvertValue(value, from, method.Parameters[0].Type, op.Syntax);
                LLVMValueRef converted = Apply(method, [ input ]);
                return ConvertValue(converted, method.ReturnType, to, op.Syntax);
            }
        }
        
        private LLVMValueRef Increment(IIncrementOrDecrementOperation op) {
            if (op.OperatorMethod is { IsStatic: false } instance) {
                LLVMValueRef receiver = Receiver(op.Target, instance);
                LLVMValueRef call = MemberCall(op, instance, [ ], receiver);
                if (op.Type?.SpecialType == SpecialType.System_Void) {
                    return call;
                }
                return SourceCompiler.IsStruct(op.Target.Type) ? Load(TypeOf(op.Target.Type!, op.Syntax), receiver) : receiver;
            }
            Target target = PrepareTarget(op.Target);
            LLVMValueRef old = Read(target);
            LLVMValueRef next;
            if (op.OperatorMethod is { } method) {
                next = OperatorCall(op, method, old);
            } else if (op.Type is IPointerTypeSymbol pointer) {
                next = Offset(pointer, old, Index(context.Int64Type, 1), op.Kind == OperationKind.Decrement, op.Syntax);
            } else {
                LLVMTypeRef type = old.TypeOf;
                LLVMValueRef one = Floating(op.Type!.SpecialType) ? LLVMValueRef.CreateConstReal(type, 1) : LLVMValueRef.CreateConstInt(type, 1);
                next = Binary(op.Kind == OperationKind.Increment ? Add : Subtract, old, one, op.Type, op.Syntax);
            }
            Write(target, next);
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
