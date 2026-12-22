using System.Collections.Generic;

using Catalyst.CCSC.Frontend;

using LLVMSharp.Interop;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace Catalyst.CCSC.Backend {
    
    internal sealed partial class MethodEmitter {
        
        private readonly Dictionary<ILabelSymbol, LLVMBasicBlockRef> loopTargets = new(SymbolEqualityComparer.Default);
        
        private LLVMBasicBlockRef Block(string name) {
            return context.AppendBasicBlock(function, name);
        }
        
        private void FallThrough(LLVMBasicBlockRef destination) {
            if (builder.InsertBlock.Terminator.Handle == 0) {
                builder.BuildBr(destination);
            }
        }
        
        private void EmitIf(IConditionalOperation statement) {
            LLVMValueRef condition = Expression(statement.Condition);
            LLVMBasicBlockRef thenBlock = Block("if.then");
            LLVMBasicBlockRef end = Block("if.end");
            LLVMBasicBlockRef otherwise = statement.WhenFalse == null ? end : Block("if.else");
            builder.BuildCondBr(condition, thenBlock, otherwise);
            builder.PositionAtEnd(thenBlock);
            Statement(statement.WhenTrue);
            FallThrough(end);
            if (statement.WhenFalse != null) {
                builder.PositionAtEnd(otherwise);
                Statement(statement.WhenFalse);
                FallThrough(end);
            }
            builder.PositionAtEnd(end);
        }
        
        private void EmitLoop(ILoopOperation loop, IOperation? condition) {
            // A computed bound is available here, after its source evaluation.
            // Only outermost loops have a single-entry acquisition point.
            foreach ((IOperation site, ObjectPlan.Region policy) in _plan.Regions) {
                if (policy.ExtentLoop == loop) {
                    _regions.Add(site, AcquireRegion(site, policy));
                }
            }
            LLVMBasicBlockRef test = Block("loop.test");
            LLVMBasicBlockRef body = Block("loop.body");
            _plan.RepeatedReceivers.TryGetValue(loop, out List<IInvocationOperation>? received);
            bool releaseStep = received?.Exists(call => !_plan.ReusableResults.Contains(call)) == true;
            LLVMBasicBlockRef step = loop is IForLoopOperation ? Block("for.step") : releaseStep ? Block("loop.release") : test;
            LLVMBasicBlockRef end = Block("loop.end");
            loopTargets.Add(loop.ContinueLabel, step);
            loopTargets.Add(loop.ExitLabel, end);
            
            builder.BuildBr(test);
            builder.PositionAtEnd(test);
            foreach (ObjectPlan.IndependentDomain domain in _plan.Domains) {
                if (domain.Loop == loop && domain.Policy == ObjectPlan.Retirement.Trace) {
                    CollectNodes(domain);
                }
            }
            if (condition == null) {
                builder.BuildBr(body);
            } else {
                builder.BuildCondBr(Expression(condition), body, end);
            }
            builder.PositionAtEnd(body);
            foreach (RegionStorage sequential in _regions.Values) {
                if (sequential.Plan.Lifetime.ResetLoop == loop && sequential.Counts.Handle != 0) {
                    Store(Index(context.Int32Type, 0), sequential.Counts);
                }
            }
            // Reserve before any owner can be cleared while an iteration-local borrow survives.
            if (_loopRegions.TryGetValue(loop, out List<RegionStorage>? selections)) {
                foreach (RegionStorage region in selections) {
                    LLVMValueRef generation = SelectStorage(region);
                    for (int i = 0; i < region.Plan.Sites.Count; i++) {
                        _objectStorage[region.Plan.Sites[i]] = region.Plan.GroupLoop == null ? generation : MemberAddress(region.Layout, generation, i);
                    }
                }
            }
            Statement(loop.Body);
            FallThrough(step);
            if (step != test) {
                builder.PositionAtEnd(step);
                ReleaseIteration();
                if (loop is IForLoopOperation forLoop) {
                    foreach (IOperation increment in forLoop.AtLoopBottom) {
                        Statement(increment);
                    }
                }
                FallThrough(test);
            }
            builder.PositionAtEnd(end);
            ReleaseIteration(exiting: true);
            EndBindings(loop);
            
            void ReleaseIteration(bool exiting = false) {
                if (received == null) {
                    return;
                }
                // Continue flows through step. Break jumps directly to end.
                // Return uses the same owner cell in ReleaseRegions.
                foreach (IInvocationOperation call in received) {
                    if (!exiting && _plan.ReusableResults.Contains(call)) {
                        continue;
                    }
                    LLVMValueRef owner = _objectStorage[call];
                    ReleaseBlocks(owner, _plan.Received[call]);
                    Store(LLVMValueRef.CreateConstNull(Pointer), owner);
                }
            }
            loopTargets.Remove(loop.ContinueLabel);
            loopTargets.Remove(loop.ExitLabel);
        }
        
        private LLVMValueRef ShortCircuit(IBinaryOperation binary, LLVMValueRef left) {
            LLVMBasicBlockRef start = builder.InsertBlock;
            LLVMBasicBlockRef rhs = Block("logical.rhs");
            LLVMBasicBlockRef end = Block("logical.end");
            bool and = binary.OperatorKind == BinaryOperatorKind.ConditionalAnd;
            if (binary.OperatorMethod == null) {
                builder.BuildCondBr(left, and ? rhs : end, and ? end : rhs);
            } else {
                LLVMValueRef stop = OperatorCall(binary, SourceCompiler.TruthOperator(binary), left);
                builder.BuildCondBr(stop, end, rhs);
            }
            builder.PositionAtEnd(rhs);
            LLVMValueRef right = Expression(binary.RightOperand);
            if (binary.OperatorMethod != null) {
                right = OperatorCall(binary, binary.OperatorMethod, left, right);
            }
            LLVMBasicBlockRef rhsEnd = builder.InsertBlock;
            builder.BuildBr(end);
            builder.PositionAtEnd(end);
            LLVMValueRef result = builder.BuildPhi(left.TypeOf);
            result.AddIncoming([ left, right ], [ start, rhsEnd ], 2);
            return result;
        }
        
        private LLVMValueRef ConditionalValue(IConditionalOperation op) {
            LLVMBasicBlockRef yes = Block("cond.true"), no = Block("cond.false"), end = Block("cond.end");
            LLVMValueRef condition = Expression(op.Condition);
            if (dispatch.Choices.Count != 0) {
                _conditions[op] = condition;
            }
            builder.BuildCondBr(condition, yes, no);
            builder.PositionAtEnd(yes);
            LLVMValueRef first = op.IsRef ? Address(op.WhenTrue) : Expression(op.WhenTrue);
            LLVMBasicBlockRef firstEnd = builder.InsertBlock;
            builder.BuildBr(end);
            builder.PositionAtEnd(no);
            LLVMValueRef second = op.IsRef ? Address(op.WhenFalse!) : Expression(op.WhenFalse!);
            LLVMBasicBlockRef secondEnd = builder.InsertBlock;
            builder.BuildBr(end);
            builder.PositionAtEnd(end);
            LLVMValueRef result = builder.BuildPhi(first.TypeOf);
            result.AddIncoming([ first, second ], [ firstEnd, secondEnd ], 2);
            return result;
        }
        
    }
    
}
