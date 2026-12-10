using System;
using System.Collections.Generic;
using System.Linq;

using Catalyst.CCSC.Frontend;

using LLVMSharp.Interop;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

using static Microsoft.CodeAnalysis.SpecialType;

namespace Catalyst.CCSC.Backend {
    
    internal sealed partial class MethodEmitter(LLVMContextRef context, LLVMModuleRef module, LLVMBuilderRef builder) {
        
        private LLVMValueRef function;
        private readonly Dictionary<ISymbol, LLVMValueRef> slots = new(SymbolEqualityComparer.Default);
        
        private readonly Dictionary<IMethodSymbol, LLVMValueRef> functions = new(SymbolEqualityComparer.Default);

        internal void Declare(IMethodSymbol symbol, string name, bool externalLinkage) {
            SyntaxNode declaration = symbol.DeclaringSyntaxReferences[0].GetSyntax();
            LLVMTypeRef result = TypeOf(symbol.ReturnType, declaration);
            LLVMTypeRef[] parameters = symbol.Parameters.Select(p => TypeOf(p.Type, p.DeclaringSyntaxReferences[0].GetSyntax())).ToArray();
            LLVMValueRef declared = module.AddFunction(name, LLVMTypeRef.CreateFunction(result, parameters));
            functions.Add(symbol, declared);
            if (!externalLinkage) {
                declared.Linkage = LLVMLinkage.LLVMInternalLinkage;
            }
            ApplyAbi(declared, symbol, false);
        }

        internal void EmitBody(IMethodSymbol symbol, IBlockOperation body) {
            function = functions[symbol];
            builder.PositionAtEnd(context.AppendBasicBlock(function, "entry"));
            slots.Clear();
            foreach (IParameterSymbol parameter in symbol.Parameters) {
                LLVMValueRef argument = function.GetParam((uint) parameter.Ordinal);
                LLVMValueRef slot = builder.BuildAlloca(argument.TypeOf, parameter.Name);
                slots.Add(parameter, slot);
                builder.BuildStore(argument, slot);
            }
            // Storage belongs to the invocation. Initializers still execute at the declaration.
            foreach (IVariableDeclaratorOperation variable in body.Descendants().OfType<IVariableDeclaratorOperation>()) {
                ILocalSymbol local = variable.Symbol;
                if (local.RefKind != RefKind.None) {
                    throw CompilationError.At(variable.Syntax, "Reference locals are unsupported.");
                }
                slots.Add(local, builder.BuildAlloca(TypeOf(local.Type, variable.Syntax), local.Name));
            }
            Statement(body);
            if (builder.InsertBlock.Terminator.Handle == 0) {
                if (symbol.ReturnsVoid) {
                    builder.BuildRetVoid();
                } else {
                    // Roslyn has checked all reachable exits. Only dead code can fall through here.
                    builder.BuildUnreachable();
                }
            }
        }
        
        private void Statement(IOperation statement) {
            switch (statement) {
                case IBlockOperation block:
                    foreach (IOperation child in block.Operations) {
                        if (builder.InsertBlock.Terminator.Handle != 0) {
                            // Still diagnose unsupported operations in unreachable source.
                            builder.PositionAtEnd(context.AppendBasicBlock(function, "unreachable"));
                        }
                        Statement(child);
                    }
                    foreach (ILocalSymbol local in block.Locals) {
                        slots.Remove(local);
                    }
                    break;
                case IVariableDeclarationGroupOperation group:
                    foreach (IVariableDeclarationOperation declaration in group.Declarations) {
                        foreach (IVariableDeclaratorOperation variable in declaration.Declarators) {
                            if (variable.GetVariableInitializer() is { } initializer) {
                                builder.BuildStore(Expression(initializer.Value), slots[variable.Symbol]);
                            }
                        }
                    }
                    break;
                case IExpressionStatementOperation expression:
                    Expression(expression.Operation);
                    break;
                case IReturnOperation ret:
                    if (ret.ReturnedValue == null) {
                        builder.BuildRetVoid();
                    } else {
                        builder.BuildRet(Expression(ret.ReturnedValue));
                    }
                    break;
                case IConditionalOperation conditional when conditional.Type == null:
                    EmitIf(conditional);
                    break;
                case IWhileLoopOperation loop when loop.ConditionIsTop && !loop.ConditionIsUntil:
                    EmitLoop(loop, loop.Condition);
                    break;
                case IForLoopOperation loop:
                    foreach (IOperation before in loop.Before) {
                        Statement(before);
                    }
                    EmitLoop(loop, loop.Condition);
                    break;
                case IBranchOperation branch when branch.BranchKind is BranchKind.Break or BranchKind.Continue:
                    builder.BuildBr(loopTargets[branch.Target]);
                    break;
                case IEmptyOperation:
                    break;
                default:
                    throw CompilationError.At(statement.Syntax, $"Unsupported statement '{statement.Kind}'.");
            }
        }
        
        private LLVMValueRef Slot(IOperation reference) {
            return reference switch {
                ILocalReferenceOperation local => slots[local.Local],
                IParameterReferenceOperation parameter => slots[parameter.Parameter],
                _ => throw CompilationError.At(reference.Syntax, "Expected a local variable or a by-value parameter.")
            };
        }
        
        // Narrow integers use extension attributes at the C ABI boundary.
        private void ApplyAbi(LLVMValueRef value, IMethodSymbol symbol, bool callSite) {
            ExtendAbi(value, symbol.ReturnType.SpecialType, 0, callSite);
            foreach (IParameterSymbol parameter in symbol.Parameters) {
                ExtendAbi(value, parameter.Type.SpecialType, parameter.Ordinal + 1, callSite);
            }
        }

        private void ExtendAbi(LLVMValueRef value, SpecialType type, int index, bool callSite) {
            string? attribute = type switch {
                System_SByte or System_Int16 => "signext",
                System_Boolean or System_Byte or System_Char or System_UInt16 => "zeroext",
                _ => null
            };
            if (attribute != null) {
                LLVMAttributeRef extension = context.CreateEnumAttribute(attribute, 0);
                if (callSite) {
                    value.AddCallSiteAttribute((LLVMAttributeIndex) index, extension);
                } else {
                    value.AddAttributeAtIndex((LLVMAttributeIndex) index, extension);
                }
            }
        }
        
        private LLVMTypeRef TypeOf(ITypeSymbol type, SyntaxNode node) {
            return type.SpecialType switch {
                System_Void => context.VoidType,
                System_Boolean => context.Int1Type,
                System_Byte or System_SByte => context.Int8Type,
                System_Char or System_UInt16 or System_Int16 => context.Int16Type,
                System_UInt32 or System_Int32 => context.Int32Type,
                System_UInt64 or System_Int64 => context.Int64Type,
                System_Single => context.FloatType,
                System_Double => context.DoubleType,
                _ => throw CompilationError.At(node, $"Type '{type}' is outside the supported unmanaged subset.")
            };
        }
        
        private static bool Floating(SpecialType type) {
            return type is System_Single or System_Double;
        }
        
        private static bool Signed(SpecialType type) {
            return type is System_SByte or System_Int16 or System_Int32 or System_Int64;
        }
        
        private LLVMValueRef Expression(IOperation op) {
            if (op.Type == null) {
                throw CompilationError.At(op.Syntax, $"Unsupported expression '{op.Kind}'.");
            }
            LLVMTypeRef type = TypeOf(op.Type, op.Syntax);
            SpecialType kind = op.Type.SpecialType;
            switch (op) {
                case IInvocationOperation invocation:
                    IMethodSymbol callee = invocation.TargetMethod;
                    if (!functions.TryGetValue(callee, out LLVMValueRef targetFunction)) {
                        throw CompilationError.At(op.Syntax, $"Call to '{callee}' requires a supported static definition or native import.");
                    }
                    LLVMValueRef[] arguments = new LLVMValueRef[callee.Parameters.Length];
                    // Roslyn provides arguments in evaluation order, including named arguments.
                    foreach (IArgumentOperation argument in invocation.Arguments) {
                        arguments[argument.Parameter!.Ordinal] = Expression(argument.Value);
                    }
                    LLVMValueRef call = builder.BuildCall2(targetFunction.GlobalValueType, targetFunction, arguments);
                    ApplyAbi(call, callee, true);
                    return call;
                case ILiteralOperation or IDefaultValueOperation:
                    object? value = op.ConstantValue.Value;
                    if (Floating(kind)) {
                        return LLVMValueRef.CreateConstReal(type, Convert.ToDouble(value));
                    }
                    ulong bits = Signed(kind) ? unchecked((ulong) Convert.ToInt64(value)) : Convert.ToUInt64(value);
                    return LLVMValueRef.CreateConstInt(type, bits);
                case IParameterReferenceOperation or ILocalReferenceOperation:
                    return builder.BuildLoad2(type, Slot(op));
                case ISimpleAssignmentOperation assignment when !assignment.IsRef:
                    LLVMValueRef target = Slot(assignment.Target);
                    LLVMValueRef assigned = Expression(assignment.Value);
                    builder.BuildStore(assigned, target);
                    return assigned;
                case IParenthesizedOperation parentheses:
                    return Expression(parentheses.Operand);
                case IConversionOperation cast when !cast.IsChecked && cast.OperatorMethod == null:
                    return ConvertValue(Expression(cast.Operand), cast.Operand.Type!, op.Type, op.Syntax);
                case ICompoundAssignmentOperation compound when !compound.IsChecked && compound.OperatorMethod == null:
                    return Compound(compound);
                case IIncrementOrDecrementOperation update when !update.IsChecked && update.OperatorMethod == null:
                    return Increment(update);
                case IUnaryOperation unary when !unary.IsChecked && unary.OperatorMethod == null:
                    LLVMValueRef arg = Expression(unary.Operand);
                    return unary.OperatorKind switch {
                        UnaryOperatorKind.Not or UnaryOperatorKind.BitwiseNegation => builder.BuildNot(arg),
                        UnaryOperatorKind.Plus => arg,
                        UnaryOperatorKind.Minus => Floating(kind) ? builder.BuildFNeg(arg) : builder.BuildNeg(arg),
                        _ => throw CompilationError.At(op.Syntax, $"Unsupported unary operator '{unary.OperatorKind}'.")
                    };
                case IBinaryOperation binary when !binary.IsChecked && binary.OperatorMethod == null:
                    LLVMValueRef left = Expression(binary.LeftOperand);
                    if (binary.OperatorKind is BinaryOperatorKind.ConditionalAnd or BinaryOperatorKind.ConditionalOr) {
                        return ShortCircuit(binary, left);
                    }
                    return Binary(binary.OperatorKind, left, Expression(binary.RightOperand), binary.LeftOperand.Type!, binary.Syntax);
                default:
                    throw CompilationError.At(op.Syntax, $"Unsupported expression '{op.Syntax}' ({op.Kind}).");
            }
        }
        
        private LLVMValueRef Divide(LLVMValueRef left, LLVMValueRef right, LLVMTypeRef type, bool signed, bool remainder) {
            // LLVM integer division by zero and signed division overflow are undefined.
            LLVMValueRef invalid = builder.BuildICmp(LLVMIntPredicate.LLVMIntEQ, right, LLVMValueRef.CreateConstInt(type, 0));
            if (signed) {
                LLVMValueRef min = LLVMValueRef.CreateConstInt(type, 1UL << (int) type.IntWidth - 1);
                LLVMValueRef overflow = builder.BuildAnd(builder.BuildICmp(LLVMIntPredicate.LLVMIntEQ, left, min),
                    builder.BuildICmp(LLVMIntPredicate.LLVMIntEQ, right, LLVMValueRef.CreateConstInt(type, ulong.MaxValue)));
                invalid = builder.BuildOr(invalid, overflow);
            }
            LLVMBasicBlockRef trap = context.AppendBasicBlock(function, "arith.error");
            LLVMBasicBlockRef valid = context.AppendBasicBlock(function, "arith.ok");
            builder.BuildCondBr(invalid, trap, valid);
            builder.PositionAtEnd(trap);
            LLVMTypeRef signature = LLVMTypeRef.CreateFunction(context.VoidType, Array.Empty<LLVMTypeRef>());
            LLVMValueRef intrinsic = module.GetNamedFunction("llvm.trap");
            if (intrinsic.Handle == 0) {
                intrinsic = module.AddFunction("llvm.trap", signature);
            }
            builder.BuildCall2(signature, intrinsic, Array.Empty<LLVMValueRef>());
            builder.BuildUnreachable();
            builder.PositionAtEnd(valid);
            if (remainder) {
                return signed ? builder.BuildSRem(left, right) : builder.BuildURem(left, right);
            }
            return signed ? builder.BuildSDiv(left, right) : builder.BuildUDiv(left, right);
        }
        
    }
    
}
