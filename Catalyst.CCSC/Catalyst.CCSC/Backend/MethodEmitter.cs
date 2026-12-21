using System;
using System.Collections.Generic;
using System.Linq;

using Catalyst.CCSC.Frontend;

using LLVMSharp.Interop;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

using static Microsoft.CodeAnalysis.SpecialType;

namespace Catalyst.CCSC.Backend {
    
    internal sealed partial class MethodEmitter(LLVMContextRef context, LLVMModuleRef module, LLVMBuilderRef builder, Dictionary<IMethodSymbol, ObjectPlan> plans, DispatchPlan dispatch) {
        
        private LLVMValueRef function;
        private IMethodSymbol _method = null!;
        private bool returnsReference;
        private ObjectPlan _plan = null!;
        private LLVMTypeRef Pointer => context.CreatePointerType(0);
        private readonly Dictionary<ISymbol, LLVMValueRef> slots = new(SymbolEqualityComparer.Default);
        
        private readonly Dictionary<IMethodSymbol, LLVMValueRef> functions = new(SymbolEqualityComparer.Default);
        
        internal void Declare(IMethodSymbol symbol, string name, bool externalLinkage) {
            SyntaxNode declaration = SourceCompiler.Declaration(symbol);
            bool fresh = NeedsResultStorage(symbol);
            if (SourceCompiler.IsObject(symbol.ReturnType) && (externalLinkage || symbol.RefKind != RefKind.None) ||
                symbol.Parameters.Any(p => SourceCompiler.IsObject(p.Type) && (externalLinkage || p.RefKind != RefKind.None))) {
                throw CompilationError.At(declaration, "Object references are supported only on internal by-value calls.");
            }
            if (externalLinkage && (SourceCompiler.ContainsStruct(symbol.ReturnType) || symbol.Parameters.Any(p => SourceCompiler.ContainsStruct(p.Type)))) {
                throw CompilationError.At(declaration, "Structures have a private layout and cannot appear in native signatures.");
            }
            LLVMTypeRef result = fresh && !plans[symbol].Mixed ? context.VoidType : StorageType(symbol.ReturnType, symbol.RefKind, declaration);
            LLVMTypeRef[] parameters = symbol.Parameters.Select(p => StorageType(p.Type, p.RefKind, declaration)).ToArray();
            if (!symbol.IsStatic) {
                parameters = [ .. parameters, Pointer ];
            }
            if (fresh || plans[symbol].OptionalDestination) {
                parameters = [ .. parameters, Pointer ];
            }
            LLVMValueRef declared = module.AddFunction(name, LLVMTypeRef.CreateFunction(result, parameters));
            functions.Add(symbol, declared);
            if (!externalLinkage && !symbol.IsAbstract) {
                declared.Linkage = LLVMLinkage.LLVMInternalLinkage;
            }
            ApplyAbi(declared, symbol, false);
        }
        
        internal void EmitBody(SourceMethod method, ObjectPlan plan) {
            IMethodSymbol symbol = method.Symbol;
            IOperation? body = method.Body ?? method.Initializers.FirstOrDefault().Value;
            _callbacks.Clear();
            function = functions[symbol];
            _method = symbol;
            _plan = plan;
            returnsReference = symbol.RefKind != RefKind.None;
            builder.PositionAtEnd(context.AppendBasicBlock(function, "entry"));
            slots.Clear();
            _handles.Clear();
            if (body != null) {
                _compilation = body.SemanticModel!.Compilation;
            }
            PrepareObjects(plan, symbol);
            foreach (IParameterSymbol parameter in symbol.Parameters) {
                LLVMValueRef argument = function.GetParam((uint) parameter.Ordinal);
                LLVMValueRef slot = builder.BuildAlloca(argument.TypeOf, parameter.Name);
                slots.Add(parameter, slot);
                builder.BuildStore(argument, slot);
            }
            // Storage belongs to the invocation. Initializers still execute at the declaration.
            foreach (IOperation op in method.Operations) {
                ILocalSymbol? local = op switch {
                    IVariableDeclaratorOperation variable => variable.Symbol,
                    ILocalReferenceOperation { IsDeclaration: true } declared => declared.Local,
                    _ => null
                };
                if (local != null && !plan.Elided.Contains(local) && !plan.ScalarAliases.ContainsKey(local) && !plan.ScalarChoices.ContainsKey(local) && !plan.Scalars.ContainsKey(local) && !slots.ContainsKey(local)) {
                    if (plan.MonitorRoots.Contains(local)) {
                        // The first member doubles as the ordinary receiver slot.
                        LLVMTypeRef layout = plan.WaitRoots.Contains(local) ? context.GetStructType([ Pointer, Pointer, Pointer ], false) : MonitorLayout;
                        LLVMValueRef record = builder.BuildAlloca(layout, local.Name + ".context");
                        Store(LLVMValueRef.CreateConstNull(layout), record);
                        slots.Add(local, record);
                    } else {
                        slots.Add(local, builder.BuildAlloca(StorageType(local.Type, local.RefKind, op.Syntax), local.Name));
                    }
                    if (_owningBindings.ContainsKey(local) || plan.NodeBindings.ContainsKey(local)) {
                        Store(LLVMValueRef.CreateConstNull(Pointer), slots[local]);
                    }
                }
            }
            // Slot selection may precede the first assignment on a branch.
            foreach (ILocalSymbol local in plan.Regions.Values.SelectMany(r => r.Lifetime.Embedded).Select(e => e.Local).Distinct<ILocalSymbol>(SymbolEqualityComparer.Default)) {
                Store(LLVMValueRef.CreateConstNull(TypeOf(local.Type, body!.Syntax)), slots[local]);
            }
            foreach ((IFieldSymbol field, IOperation value) in method.Initializers) {
                LLVMTypeRef layout = Layout(symbol.ContainingType, value.Syntax);
                Store(Expression(value), MemberAddress(layout, _this, _fieldIndices[field]));
            }
            if (method.Automatic is { } backing) {
                SyntaxNode syntax = SourceCompiler.Declaration(symbol);
                LLVMTypeRef layout = Layout(symbol.ContainingType, syntax);
                LLVMValueRef address = MemberAddress(layout, _this, _fieldIndices[backing]);
                if (symbol.MethodKind == MethodKind.PropertyGet) {
                    builder.BuildRet(Load(TypeOf(backing.Type, syntax), address));
                } else {
                    Store(function.GetParam(0), address);
                }
            }
            if (method.ImplicitBase is { } parent && functions.ContainsKey(parent)) {
                InvokeValues(parent, [], _this, default, SourceCompiler.Declaration(symbol));
            }
            if (method.Delegation != null) {
                Statement(method.Delegation);
            }
            if (method.Body != null) {
                Statement(method.Body);
            }
            if (builder.InsertBlock.Terminator.Handle == 0) {
                if (symbol.ReturnsVoid) {
                    ReleaseRegions();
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
                    for (int i = 0; i < block.Operations.Length; i++) {
                        IOperation child = block.Operations[i];
                        if (builder.InsertBlock.Terminator.Handle != 0) {
                            // Still diagnose unsupported operations in unreachable source.
                            builder.PositionAtEnd(context.AppendBasicBlock(function, "unreachable"));
                        }
                        Statement(child);
                        if (_plan.ReleaseAfter.TryGetValue(child, out List<IOperation>? ends)) {
                            foreach (IOperation site in ends) {
                                EndRegion(site);
                            }
                        }
                    }
                    if (builder.InsertBlock.Terminator.Handle == 0) {
                        EndBindings(block);
                    }
                    break;
                case IVariableDeclarationGroupOperation group:
                    foreach (IVariableDeclarationOperation declaration in group.Declarations) {
                        foreach (IVariableDeclaratorOperation variable in declaration.Declarators) {
                            if (variable.GetVariableInitializer() is { } initializer) {
                                if (_plan.CallbackBindings.TryGetValue(variable.Symbol, out ObjectPlan.Callback? callback)) {
                                    LLVMValueRef instance = Expression(callback.Instance!);
                                    LLVMValueRef callbackTarget = CallbackTarget(callback);
                                    _callbacks.Add(callback, (callbackTarget, plans[callback.Method].MonitoredEntry ? EntryReceiver(callback) : instance));
                                }
                                if (_plan.Elided.Contains(variable.Symbol) || _plan.InitiallyEmpty.Contains(variable.Symbol)) {
                                    continue;
                                }
                                if (_plan.ScalarChoices.TryGetValue(variable.Symbol, out HashSet<IFieldSymbol>? selected)) {
                                    SelectFields(variable.Symbol, (IConditionalOperation) initializer.Value, selected);
                                    continue;
                                }
                                if (_snapshots.Contains(variable.Symbol)) {
                                    StoreSnapshot(variable.Symbol, initializer.Value);
                                    continue;
                                }
                                if (_scalarFields.ContainsKey(variable.Symbol) && initializer.Value is ILocalReferenceOperation) {
                                    continue;
                                }
                                if (_scalarFields.TryGetValue(variable.Symbol, out Dictionary<IFieldSymbol, LLVMValueRef>? fields)) {
                                    InitializeObject((IObjectCreationOperation) ObjectPlan.ConstructionValue(initializer.Value), default, fields);
                                    continue;
                                }
                                StoreBinding(variable.Symbol, variable.Symbol.RefKind == RefKind.None ? Expression(initializer.Value) : Address(initializer.Value), slots[variable.Symbol]);
                            }
                        }
                    }
                    break;
                case IExpressionStatementOperation expression:
                    if (expression.Operation is ISimpleAssignmentOperation assignment && (_plan.DeadLinks.Contains(assignment) || TryTransfer(assignment))) {
                        break;
                    }
                    if (expression.Operation is ISimpleAssignmentOperation { Target: ILocalReferenceOperation target } copy && _snapshots.Contains(target.Local)) {
                        StoreSnapshot(target.Local, copy.Value);
                    } else if (expression.Operation is IObjectCreationOperation creation && SourceCompiler.IsObject(creation.Type) && (creation.Constructor!.IsImplicitlyDeclared && !functions.ContainsKey(creation.Constructor) || _scalarConstructors.ContainsKey(creation))) {
                        InitializeObject(creation, default, null);
                    } else if (expression.Operation is IInvocationOperation call) {
                        Call(call);
                    } else if (expression.Operation is ISimpleAssignmentOperation { IsRef: true } rebind) {
                        Address(rebind);
                    } else {
                        Expression(expression.Operation);
                    }
                    break;
                case IReturnOperation ret:
                    void Leave() {
                        if (_plan.Monitors.TryGetValue(ret, out IOperation? held)) {
                            MonitorCall(held, "Exit");
                        }
                        ReleaseRegions();
                    }
                    if (ret.ReturnedValue == null) {
                        Leave();
                        builder.BuildRetVoid();
                    } else if (_resultStorage.Handle != 0 && function.ReturnType == context.VoidType) {
                        Expression(ret.ReturnedValue);
                        Leave();
                        builder.BuildRetVoid();
                    } else {
                        LLVMValueRef returned = returnsReference ? Address(ret.ReturnedValue) : Expression(ret.ReturnedValue);
                        Leave();
                        builder.BuildRet(returned);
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
                    if (_plan.Monitors.TryGetValue(branch, out IOperation? held)) {
                        MonitorCall(held, "Exit");
                    }
                    EndBindings(branch);
                    builder.BuildBr(loopTargets[branch.Target]);
                    break;
                case ILockOperation gate when _plan.PrivateLocks.Contains(gate):
                    Statement(gate.Body);
                    break;
                case ILockOperation gate when _plan.Monitors.TryGetValue(gate, out IOperation? value):
                    MonitorCall(value, "Enter");
                    Statement(gate.Body);
                    if (builder.InsertBlock.Terminator.Handle == 0) {
                        MonitorCall(value, "Exit");
                    }
                    break;
                case IEmptyOperation:
                    break;
                default:
                    throw CompilationError.At(statement.Syntax, $"Unsupported statement '{statement.Kind}'.");
            }
        }
        
        // Narrow integers use extension attributes at the C ABI boundary.
        private void ApplyAbi(LLVMValueRef value, IMethodSymbol symbol, bool callSite) {
            if (symbol.RefKind == RefKind.None) {
                ExtendAbi(value, symbol.ReturnType.SpecialType, 0, callSite);
            }
            foreach (IParameterSymbol parameter in symbol.Parameters) {
                if (parameter.RefKind == RefKind.None) {
                    ExtendAbi(value, parameter.Type.SpecialType, parameter.Ordinal + 1, callSite);
                }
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
            if (SourceCompiler.IsObject(type)) {
                return Pointer;
            }
            if (SourceCompiler.IsStruct(type)) {
                return Layout(type, node);
            }
            if (type is IPointerTypeSymbol pointer) {
                if (SourceCompiler.IsObject(pointer.PointedAtType)) {
                    throw CompilationError.At(node, "Raw pointers to object references are unsupported.");
                }
                TypeOf(pointer.PointedAtType, node);
                return Pointer;
            }
            return type.SpecialType switch {
                System_IntPtr or System_UIntPtr => throw CompilationError.At(node, "Native-sized integer values require a target-specific integer type and are unsupported in portable IR."),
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
        
        private static LLVMValueRef Literal(LLVMTypeRef type, SpecialType kind, object? value) {
            if (Floating(kind)) {
                return LLVMValueRef.CreateConstReal(type, Convert.ToDouble(value));
            }
            ulong bits = Signed(kind) ? unchecked((ulong) Convert.ToInt64(value)) : Convert.ToUInt64(value);
            return LLVMValueRef.CreateConstInt(type, bits);
        }

        private LLVMValueRef Expression(IOperation op) {
            if (op.ConstantValue is { HasValue: true, Value: null } && (op.Type == null || SourceCompiler.IsObject(op.Type))) {
                return LLVMValueRef.CreateConstNull(Pointer);
            }
            if (op.Type == null) {
                throw CompilationError.At(op.Syntax, $"Unsupported expression '{op.Kind}'.");
            }
            LLVMTypeRef type = TypeOf(op.Type, op.Syntax);
            SpecialType kind = op.Type.SpecialType;
            switch (op) {
                case IInstanceReferenceOperation { ReferenceKind: InstanceReferenceKind.ContainingTypeInstance }:
                    return SourceCompiler.IsStruct(op.Type) ? Load(type, _this) : _this;
                case IObjectCreationOperation creation when SourceCompiler.IsObject(creation.Type):
                    LLVMValueRef storage = Destination(op);
                    InitializeObject(creation, storage, null);
                    return storage;
                case IObjectCreationOperation creation when SourceCompiler.IsStruct(creation.Type):
                    return StructCreation(creation);
                case IPropertyReferenceOperation property when _plan.Liveness.TryGetValue(property, out bool alive):
                    return LLVMValueRef.CreateConstInt(type, alive ? 1u : 0u);
                case IPropertyReferenceOperation property:
                    return Read(PrepareTarget(property));
                case IFieldReferenceOperation { Field.IsStatic: true } field:
                    return StaticObject(field);
                case IFieldReferenceOperation field:
                    return Load(type, FieldAddress(field));
                case IConditionalOperation conditional:
                    LLVMValueRef selected = ConditionalValue(conditional);
                    return conditional.IsRef ? Load(type, selected) : selected;
                case IInvocationOperation invocation:
                    LLVMValueRef call = Call(invocation);
                    return invocation.TargetMethod.RefKind == RefKind.None ? call : Load(type, call);
                case IAddressOfOperation address:
                    if (SourceCompiler.IsObject(address.Reference.Type)) {
                        throw CompilationError.At(op.Syntax, "Taking an object reference address is unsupported.");
                    }
                    return Address(address.Reference);
                case ISizeOfOperation size:
                    if (SourceCompiler.IsObject(size.TypeOperand)) {
                        throw CompilationError.At(op.Syntax, "Object layout is private.");
                    }
                    if (SourceCompiler.IsStruct(size.TypeOperand)) {
                        throw CompilationError.At(op.Syntax, "Structure layout is private; sizeof is unsupported for structures.");
                    }
                    LLVMTypeRef sized = size.TypeOperand.SpecialType is System_IntPtr or System_UIntPtr ? Pointer : TypeOf(size.TypeOperand, op.Syntax);
                    return builder.BuildIntCast2(sized.SizeOf, context.Int32Type, false);
                case { Kind: OperationKind.None, Syntax: StackAllocArrayCreationExpressionSyntax or ImplicitStackAllocArrayCreationExpressionSyntax }:
                    return StackAlloc(op);
                case { Kind: OperationKind.None } when IsIndirect(op):
                    return Load(type, Address(op));
                case IDefaultValueOperation when SourceCompiler.IsStruct(op.Type):
                    return LLVMValueRef.CreateConstNull(type);
                case ILiteralOperation or IDefaultValueOperation:
                    if (op.Type is IPointerTypeSymbol) {
                        return LLVMValueRef.CreateConstNull(Pointer);
                    }
                    return Literal(type, kind, op.ConstantValue.Value);
                case IParameterReferenceOperation or ILocalReferenceOperation:
                    return Load(type, Address(op));
                case ISimpleAssignmentOperation { IsRef: true } rebind:
                    return Load(type, Address(rebind));
                case ISimpleAssignmentOperation { Target: IPropertyReferenceOperation property } assignment:
                    Target access = PrepareTarget(property);
                    LLVMValueRef value = Expression(assignment.Value);
                    Write(access, value);
                    return value;
                case ISimpleAssignmentOperation assignment:
                    LLVMValueRef target = AssignmentAddress(assignment.Target);
                    LLVMValueRef assigned = Expression(assignment.Value);
                    ISymbol? binding = assignment.Target is IFieldReferenceOperation fieldTarget ? fieldTarget.Field : ObjectPlan.BindingSymbol(assignment.Target);
                    if (SourceCompiler.IsObject(assignment.Type) && binding is ILocalSymbol or IParameterSymbol && SymbolEqualityComparer.Default.Equals(binding, ObjectPlan.BindingSymbol(assignment.Value))) {
                        return assigned;
                    }
                    if (binding is ILocalSymbol root && _plan.NodeBindings.TryGetValue(root, out ObjectPlan.IndependentDomain? domain) &&
                        domain.MovesHead && (_plan.NodeSites.ContainsKey(assignment.Value) || domain.Policy == ObjectPlan.Retirement.Unique)) {
                        // Push moves the old head into the new link. Pop moves
                        // the successor back, so only the detached node dies.
                        if (!_plan.NodeSites.ContainsKey(assignment.Value)) {
                            DropChain(domain, Load(Pointer, target), assignment.Value is IFieldReferenceOperation);
                        }
                        Store(assigned, target);
                    } else {
                        StoreBinding(binding, assigned, target);
                    }
                    return assigned;
                case IParenthesizedOperation parentheses:
                    return Expression(parentheses.Operand);
                case IConversionOperation { OperatorMethod: { } conversionMethod, IsChecked: false } convert:
                    return OperatorCall(convert, conversionMethod, Expression(convert.Operand));
                case IUnaryOperation { OperatorMethod: { } unaryMethod, IsChecked: false } operation:
                    return OperatorCall(operation, unaryMethod, Expression(operation.Operand));
                case IBinaryOperation { OperatorMethod: { } binaryMethod, IsChecked: false } operation:
                    LLVMValueRef firstOperand = Expression(operation.LeftOperand);
                    return operation.OperatorKind is BinaryOperatorKind.ConditionalAnd or BinaryOperatorKind.ConditionalOr
                        ? ShortCircuit(operation, firstOperand)
                        : OperatorCall(operation, binaryMethod, firstOperand, Expression(operation.RightOperand));
                case IConversionOperation { IsImplicit: true, OperatorMethod: null } conversion when SourceCompiler.IsStruct(op.Type):
                    return Expression(conversion.Operand);
                case IConversionOperation { IsImplicit: true, OperatorMethod: null, Operand: IConditionalOperation choice } when SourceCompiler.IsObject(op.Type):
                    return Expression(choice);
                case IConversionOperation { Conversion.IsImplicit: true, Conversion.IsReference: true } upcast when SourceCompiler.IsObject(upcast.Type) && SourceCompiler.IsObject(upcast.Operand.Type):
                    return Expression(upcast.Operand);
                case IConversionOperation cast when !cast.IsChecked && cast.OperatorMethod == null:
                    if (op.Type is IPointerTypeSymbol && cast.Operand.ConstantValue is { HasValue: true, Value: null }) {
                        return LLVMValueRef.CreateConstNull(Pointer);
                    }
                    return ConvertValue(Expression(cast.Operand), cast.Operand.Type!, op.Type, op.Syntax);
                case ICompoundAssignmentOperation compound when !compound.IsChecked:
                    return Compound(compound);
                case IIncrementOrDecrementOperation update when !update.IsChecked:
                    return Increment(update);
                case IUnaryOperation unary when !unary.IsChecked && unary.OperatorMethod == null:
                    LLVMValueRef arg = Expression(unary.Operand);
                    return unary.OperatorKind switch {
                        UnaryOperatorKind.Not or UnaryOperatorKind.BitwiseNegation => builder.BuildNot(arg),
                        UnaryOperatorKind.Plus => arg,
                        UnaryOperatorKind.Minus => Floating(kind) ? builder.BuildFNeg(arg) : builder.BuildNeg(arg),
                        _ => throw CompilationError.At(op.Syntax, $"Unsupported unary operator '{unary.OperatorKind}'.")
                    };
                case IIsPatternOperation pattern when ObjectPlan.NullPattern(pattern) is bool nonNull:
                    LLVMValueRef testedReference = Expression(pattern.Value);
                    return builder.BuildICmp(nonNull ? LLVMIntPredicate.LLVMIntNE : LLVMIntPredicate.LLVMIntEQ, testedReference, LLVMValueRef.CreateConstNull(Pointer));
                case IBinaryOperation binary when !binary.IsChecked && binary.OperatorMethod == null:
                    if (_plan.IdentityResults.TryGetValue(binary, out bool equal)) {
                        return Index(context.Int1Type, equal ? 1 : 0);
                    }
                    if (binary.OperatorKind is BinaryOperatorKind.Equals or BinaryOperatorKind.NotEquals &&
                        ObjectIdentityOperand(binary.LeftOperand) is { } first && ObjectIdentityOperand(binary.RightOperand) is { } second) {
                        if ((first as ILocalReferenceOperation ?? second as ILocalReferenceOperation) is { } local && _snapshots.Contains(local.Local)) {
                            LLVMValueRef present = Load(context.Int1Type, slots[local.Local]);
                            return binary.OperatorKind == BinaryOperatorKind.Equals ? builder.BuildNot(present) : present;
                        }
                        return builder.BuildICmp(binary.OperatorKind == BinaryOperatorKind.Equals ? LLVMIntPredicate.LLVMIntEQ : LLVMIntPredicate.LLVMIntNE, Expression(first), Expression(second));
                    }
                    LLVMValueRef left = Expression(binary.LeftOperand);
                    if (binary.OperatorKind is BinaryOperatorKind.ConditionalAnd or BinaryOperatorKind.ConditionalOr) {
                        return ShortCircuit(binary, left);
                    }
                    LLVMValueRef right = Expression(binary.RightOperand);
                    if (binary.OperatorKind is BinaryOperatorKind.Add or BinaryOperatorKind.Subtract &&
                        (binary.LeftOperand.Type is IPointerTypeSymbol || binary.RightOperand.Type is IPointerTypeSymbol)) {
                        return PointerArithmetic(binary, left, right);
                    }
                    return Binary(binary.OperatorKind, left, right, binary.LeftOperand.Type!, binary.Syntax);
                default:
                    throw CompilationError.At(op.Syntax, $"Unsupported expression '{op.Syntax}' ({op.Kind}).");
            }
        }
        
        private void TrapIf(LLVMValueRef invalid, string name) {
            LLVMBasicBlockRef trap = context.AppendBasicBlock(function, name + ".error");
            LLVMBasicBlockRef valid = context.AppendBasicBlock(function, name + ".ok");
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
            TrapIf(invalid, "arith");
            if (remainder) {
                return signed ? builder.BuildSRem(left, right) : builder.BuildURem(left, right);
            }
            return signed ? builder.BuildSDiv(left, right) : builder.BuildUDiv(left, right);
        }
        
    }
    
}
