using System.Collections.Generic;

using Catalyst.CCSC.Frontend;

using LLVMSharp.Interop;

namespace Catalyst.CCSC.Backend {
    
    internal static class ObjectEmitter {
        
        internal static unsafe void Emit(LLVMModuleRef module, string output, bool x64, string optimization, string? entry) {
            string triple = LLVMTargetRef.DefaultTriple;
            if (x64) {
                LLVM.InitializeX86TargetInfo();
                LLVM.InitializeX86Target();
                LLVM.InitializeX86TargetMC();
                LLVM.InitializeX86AsmPrinter();
                triple = "x86_64" + triple[triple.IndexOf('-')..];
            } else if (LLVM.InitializeNativeTarget() != 0 || LLVM.InitializeNativeAsmPrinter() != 0) {
                throw new CompilationError("error CCSC2001: LLVM does not support the host target.");
            }
            LLVMTargetRef target = LLVMTargetRef.GetTargetFromTriple(triple);
            LLVMCodeGenOptLevel codeGen = optimization switch {
                "O0" => LLVMCodeGenOptLevel.LLVMCodeGenLevelNone,
                "O1" => LLVMCodeGenOptLevel.LLVMCodeGenLevelLess,
                "O3" => LLVMCodeGenOptLevel.LLVMCodeGenLevelAggressive,
                _ => LLVMCodeGenOptLevel.LLVMCodeGenLevelDefault
            };
            // Apple Silicon Macs support LSE. Keep the generic baseline for
            // other AArch64 targets where these instructions are optional.
            string features = !x64 && System.OperatingSystem.IsMacOS() && (triple.StartsWith("arm64") || triple.StartsWith("aarch64")) ? "+lse" : "";
            LLVMTargetMachineRef machine = target.CreateTargetMachine(triple, "generic", features,
                codeGen, LLVMRelocMode.LLVMRelocPIC, LLVMCodeModel.LLVMCodeModelDefault);
            if (machine.Handle == 0) {
                throw new CompilationError($"error CCSC2001: Cannot create target machine for {triple}.");
            }
            try {
                module.Target = triple;
                LLVMTargetDataRef layout = machine.CreateTargetDataLayout();
                try {
                    module.DataLayout = layout.StringRepresentation;
                    BindStorage(module, triple.Contains("windows"), layout.PointerSize);
                    BindThreads(module, triple, layout.PointerSize);
                } finally {
                    LLVM.DisposeTargetData(layout);
                }
                if (entry != null) {
                    PrepareExecutable(module, entry);
                }
                // LLVM 23 represents its size levels as O2 with per-function size attributes.
                string pipeline = optimization;
                if (optimization is "Os" or "Oz") {
                    pipeline = "O2";
                    for (LLVMValueRef f = module.FirstFunction; f.Handle != 0; f = f.NextFunction) {
                        if (f.IsDeclaration) {
                            continue;
                        }
                        f.AddAttributeAtIndex(LLVMAttributeIndex.LLVMAttributeFunctionIndex, module.Context.CreateEnumAttribute("optsize", 0));
                        if (optimization == "Oz") {
                            f.AddAttributeAtIndex(LLVMAttributeIndex.LLVMAttributeFunctionIndex, module.Context.CreateEnumAttribute("minsize", 0));
                        }
                    }
                }
                using LLVMPassBuilderOptionsRef options = LLVMPassBuilderOptionsRef.Create();
                if (!module.TryRunPasses($"default<{pipeline}>", machine, options, out string passError)) {
                    throw new CompilationError($"error CCSC2004: LLVM optimization failed: {passError}");
                }
                if (!machine.TryEmitToFile(module, output, LLVMCodeGenFileType.LLVMObjectFile, out string error)) {
                    throw new CompilationError($"error CCSC2003: Cannot emit native object: {error}");
                }
            } finally {
                LLVM.DisposeTargetMachine(machine);
            }
        }
        
        // Portable IR has two private C ABI declarations. Bind them only
        // after target selection, before optimization and executable linkage.
        internal static void BindStorage(LLVMModuleRef module, bool windows, uint width) {
            LLVMValueRef acquire = module.GetNamedFunction("ccsc.heap.acquire");
            if (acquire.Handle == 0) {
                return;
            }
            LLVMValueRef release = module.GetNamedFunction("ccsc.heap.release");
            LLVMContextRef context = module.Context;
            LLVMTypeRef pointer = context.CreatePointerType(0);
            LLVMTypeRef size = width == 8 ? context.Int64Type : context.Int32Type;
            if (width is not (4 or 8) || windows && width != 8) {
                throw new CompilationError("error CCSC2001: Unsupported native allocation ABI.");
            }
            if (!windows && width == 8 && module.GetNamedFunction("malloc").Handle == 0 && module.GetNamedFunction("free").Handle == 0) {
                // Both signatures already match the native C ABI.
                acquire.Name = "malloc";
                if (release.Handle != 0) {
                    release.Name = "free";
                }
                return;
            }
            using LLVMBuilderRef builder = context.CreateBuilder();
            LLVMValueRef heap = windows ? Import("GetProcessHeap", pointer, [ ]) : default;
            LLVMValueRef alloc = windows ? Import("HeapAlloc", pointer, [ pointer, context.Int32Type, size ]) : Import("malloc", pointer, [ size ]);
            LLVMValueRef zero = LLVMValueRef.CreateConstNull(context.Int32Type);
            acquire.Linkage = LLVMLinkage.LLVMInternalLinkage;
            builder.PositionAtEnd(context.AppendBasicBlock(acquire, "entry"));
            LLVMValueRef bytes = acquire.GetParam(0);
            if (width == 4) {
                bytes = builder.BuildTrunc(bytes, size);
            }
            builder.BuildRet(Call(alloc, bytes));
            if (release.Handle != 0) {
                LLVMValueRef free = windows ? Import("HeapFree", context.Int32Type, [ pointer, context.Int32Type, pointer ]) : Import("free", context.VoidType, [ pointer ]);
                release.Linkage = LLVMLinkage.LLVMInternalLinkage;
                builder.PositionAtEnd(context.AppendBasicBlock(release, "entry"));
                LLVMValueRef status = Call(free, release.GetParam(0));
                if (windows) {
                    LLVMBasicBlockRef failure = context.AppendBasicBlock(release, "failure"), done = context.AppendBasicBlock(release, "done");
                    builder.BuildCondBr(builder.BuildICmp(LLVMIntPredicate.LLVMIntEQ, status, zero), failure, done);
                    builder.PositionAtEnd(failure);
                    LLVMValueRef trap = module.GetNamedFunction("llvm.trap");
                    builder.BuildCall2(trap.GlobalValueType, trap, [ ]);
                    builder.BuildUnreachable();
                    builder.PositionAtEnd(done);
                }
                builder.BuildRetVoid();
            }
            
            LLVMValueRef Import(string name, LLVMTypeRef result, LLVMTypeRef[] args) {
                LLVMTypeRef type = LLVMTypeRef.CreateFunction(result, args);
                LLVMValueRef existing = module.GetNamedFunction(name);
                if (existing.Handle == 0) {
                    return module.AddFunction(name, type);
                }
                if (!existing.IsDeclaration || existing.GlobalValueType != type) {
                    throw new CompilationError($"error CCSC2001: Native storage symbol '{name}' conflicts with a source declaration.");
                }
                return existing;
            }
            
            LLVMValueRef Call(LLVMValueRef target, LLVMValueRef argument) {
                LLVMValueRef[] arguments = windows ? [ builder.BuildCall2(heap.GlobalValueType, heap, [ ]), zero, argument ] : [ argument ];
                return builder.BuildCall2(target.GlobalValueType, target, arguments);
            }
        }
        
        internal static unsafe void BindThreads(LLVMModuleRef module, string triple, uint width) {
            LLVMValueRef start = module.GetNamedFunction("ccsc.thread.start");
            LLVMValueRef enter = module.GetNamedFunction("ccsc.monitor.Enter");
            LLVMValueRef attempt = module.GetNamedFunction("ccsc.monitor.TryEnter");
            LLVMValueRef exit = module.GetNamedFunction("ccsc.monitor.Exit");
            LLVMValueRef waitHook = module.GetNamedFunction("ccsc.monitor.Wait");
            bool monitors = enter.Handle != 0 || attempt.Handle != 0 || exit.Handle != 0;
            if (start.Handle == 0 && !monitors) {
                return;
            }
            bool windows = triple.Contains("windows");
            bool linux = triple.Contains("linux-gnu");
            if (width != 8 || !(windows || linux || triple.Contains("darwin") || triple.Contains("macos")) ||
                !(triple.StartsWith("x86_64") || triple.StartsWith("arm64") || triple.StartsWith("aarch64"))) {
                throw new CompilationError("error CCSC2001: Unsupported native thread ABI.");
            }
            LLVMContextRef context = module.Context;
            LLVMTypeRef pointer = context.CreatePointerType(0), word = context.Int32Type;
            LLVMTypeRef identity = linux ? context.Int64Type : pointer;
            LLVMValueRef nil = LLVMValueRef.CreateConstNull(pointer), zero = LLVMValueRef.CreateConstNull(word);
            using LLVMBuilderRef builder = context.CreateBuilder();
            bool observe = waitHook.Handle != 0 && !windows && !linux && (triple.StartsWith("arm64") || triple.StartsWith("aarch64"));
            LLVMValueRef selected = LLVMValueRef.CreateConstInt(word, 1), parking = LLVMValueRef.CreateConstInt(word, 2);
            if (monitors) {
                if (waitHook.Handle != 0 && enter.Handle == 0 && !windows) {
                    enter = module.AddFunction("ccsc.monitor.Enter", LLVMTypeRef.CreateFunction(context.VoidType, [ pointer ]));
                }
                // SRWLOCK_INIT is one null word. OS_UNFAIR_LOCK_INIT uses
                // the first zeroed uint32 of the aligned word. Neither owns
                // a handle or needs destruction after the final join.
                BindLock(enter, windows ? "AcquireSRWLockExclusive" : "os_unfair_lock_lock");
                BindLock(attempt, windows ? "TryAcquireSRWLockExclusive" : "os_unfair_lock_trylock");
                BindLock(exit, windows ? "ReleaseSRWLockExclusive" : "os_unfair_lock_unlock");
                BindWait(waitHook);
                BindPulse(module.GetNamedFunction("ccsc.monitor.Pulse"), false);
                BindPulse(module.GetNamedFunction("ccsc.monitor.PulseAll"), true);
                if (start.Handle == 0) {
                    VerifyProvider();
                    return;
                }
            }
            Dictionary<LLVMValueRef, LLVMValueRef> adapters = [ ];
            // The portable hook carries a direct source function, never a
            // dynamically typed delegate. Adapt its signature once per entry.
            for (LLVMUseRef use = start.FirstUse; use.Handle != 0; use = use.NextUse) {
                LLVMValueRef call = use.User, target = call.GetOperand(0);
                if (!adapters.TryGetValue(target, out LLVMValueRef adapter)) {
                    adapter = module.AddFunction("ccsc.thread.entry", LLVMTypeRef.CreateFunction(windows ? word : pointer, [ pointer ]));
                    adapter.Linkage = LLVMLinkage.LLVMInternalLinkage;
                    adapters.Add(target, adapter);
                    builder.PositionAtEnd(context.AppendBasicBlock(adapter, "entry"));
                    builder.BuildCall2(target.GlobalValueType, target, target.ParamsCount == 0 ? [ ] : [ adapter.GetParam(0) ]);
                    builder.BuildRet(windows ? zero : nil);
                }
                call.SetOperand(0, adapter);
            }
            LLVMValueRef join = module.GetNamedFunction("ccsc.thread.join");
            start.Linkage = join.Linkage = LLVMLinkage.LLVMInternalLinkage;
            builder.PositionAtEnd(context.AppendBasicBlock(start, "entry"));
            LLVMValueRef callback = start.GetParam(0), data = start.GetParam(1);
            if (windows) {
                LLVMValueRef handle = Native("CreateThread", pointer, nil, LLVMValueRef.CreateConstNull(context.Int64Type), callback, data, zero, nil);
                Require(start, builder.BuildICmp(LLVMIntPredicate.LLVMIntNE, handle, nil));
                builder.BuildRet(handle);
                builder.PositionAtEnd(context.AppendBasicBlock(join, "entry"));
                LLVMValueRef wait = Native("WaitForSingleObject", word, join.GetParam(0), LLVMValueRef.CreateConstInt(word, uint.MaxValue));
                Require(join, builder.BuildICmp(LLVMIntPredicate.LLVMIntEQ, wait, zero));
                LLVMValueRef close = Native("CloseHandle", word, join.GetParam(0));
                Require(join, builder.BuildICmp(LLVMIntPredicate.LLVMIntNE, close, zero));
            } else {
                LLVMValueRef slot = builder.BuildAlloca(identity);
                LLVMValueRef status = Native("pthread_create", word, slot, nil, callback, data);
                Require(start, builder.BuildICmp(LLVMIntPredicate.LLVMIntEQ, status, zero));
                LLVMValueRef handle = builder.BuildLoad2(identity, slot);
                builder.BuildRet(linux ? builder.BuildIntToPtr(handle, pointer) : handle);
                builder.PositionAtEnd(context.AppendBasicBlock(join, "entry"));
                LLVMValueRef result = Native("pthread_join", word, linux ? builder.BuildPtrToInt(join.GetParam(0), identity) : join.GetParam(0), nil);
                Require(join, builder.BuildICmp(LLVMIntPredicate.LLVMIntEQ, result, zero));
            }
            builder.BuildRetVoid();
            VerifyProvider();
            
            void VerifyProvider() {
                if (!module.TryVerify(LLVMVerifierFailureAction.LLVMReturnStatusAction, out string error)) {
                    throw new CompilationError($"error CCSC2002: Invalid thread provider: {error}");
                }
            }
            
            void BindLock(LLVMValueRef hook, string name) {
                if (hook.Handle == 0) {
                    return;
                }
                hook.Linkage = LLVMLinkage.LLVMInternalLinkage;
                builder.PositionAtEnd(context.AppendBasicBlock(hook, "entry"));
                if (linux) {
                    BindFutexLock(hook);
                    return;
                }
                if (hook != attempt) {
                    Native(name, context.VoidType, hook.GetParam(0));
                    builder.BuildRetVoid();
                    return;
                }
                LLVMValueRef acquired = Native(name, windows ? context.Int8Type : context.Int1Type, hook.GetParam(0));
                if (!windows) {
                    LLVMAttributeRef extension = context.CreateEnumAttribute("zeroext", 0);
                    module.GetNamedFunction(name).AddAttributeAtIndex((LLVMAttributeIndex) 0, extension);
                    acquired.AddCallSiteAttribute((LLVMAttributeIndex) 0, extension);
                }
                builder.BuildRet(windows ? builder.BuildIsNotNull(acquired) : acquired);
            }
            
            // Linux LP64 uses a four-byte private futex. States are unlocked
            // (0), owned (1) and owned with possible waiters (2). A woken
            // contender keeps state 2 so release passes the wake onward.
            void BindFutexLock(LLVMValueRef hook) {
                LLVMValueRef gate = hook.GetParam(0);
                LLVMValueRef one = LLVMValueRef.CreateConstInt(word, 1), two = LLVMValueRef.CreateConstInt(word, 2);
                LLVMBasicBlockRef done = context.AppendBasicBlock(hook, "done");
                if (hook == exit) {
                    if (enter.Handle == 0) {
                        // TryEnter alone cannot install the contended state.
                        LLVMValueRef release = builder.BuildStore(zero, gate);
                        release.Alignment = 4;
                        release.Ordering = LLVMAtomicOrdering.LLVMAtomicOrderingRelease;
                        builder.BuildBr(done);
                        builder.PositionAtEnd(done);
                        builder.BuildRetVoid();
                        return;
                    }
                    LLVMValueRef old = LLVM.BuildAtomicRMW(builder, LLVMAtomicRMWBinOp.LLVMAtomicRMWBinOpXchg, gate, zero, LLVMAtomicOrdering.LLVMAtomicOrderingRelease, 0);
                    LLVMBasicBlockRef wake = context.AppendBasicBlock(hook, "wake");
                    builder.BuildCondBr(builder.BuildICmp(LLVMIntPredicate.LLVMIntEQ, old, two), wake, done);
                    builder.PositionAtEnd(wake);
                    Futex(gate, true, 1);
                    builder.BuildBr(done);
                } else {
                    LLVMValueRef pair = LLVM.BuildAtomicCmpXchg(builder, gate, zero, one, LLVMAtomicOrdering.LLVMAtomicOrderingAcquire, LLVMAtomicOrdering.LLVMAtomicOrderingMonotonic, 0);
                    LLVMValueRef acquired = builder.BuildExtractValue(pair, 1);
                    if (hook == attempt) {
                        builder.BuildBr(done);
                        builder.PositionAtEnd(done);
                        builder.BuildRet(acquired);
                        return;
                    }
                    LLVMBasicBlockRef retry = context.AppendBasicBlock(hook, "retry");
                    LLVMBasicBlockRef park = context.AppendBasicBlock(hook, "park");
                    builder.BuildCondBr(acquired, done, retry);
                    builder.PositionAtEnd(retry);
                    LLVMValueRef previous = LLVM.BuildAtomicRMW(builder, LLVMAtomicRMWBinOp.LLVMAtomicRMWBinOpXchg, gate, two, LLVMAtomicOrdering.LLVMAtomicOrderingAcquire, 0);
                    builder.BuildCondBr(builder.BuildIsNull(previous), done, park);
                    builder.PositionAtEnd(park);
                    Futex(gate, false, 2);
                    builder.BuildBr(retry);
                }
                builder.PositionAtEnd(done);
                builder.BuildRetVoid();
            }
            
            void Futex(LLVMValueRef address, bool wake, uint value) {
                LLVMTypeRef wide = context.Int64Type;
                LLVMTypeRef signature = LLVMTypeRef.CreateFunction(wide, [ wide ], true);
                LLVMValueRef syscall = module.GetNamedFunction("syscall");
                if (syscall.Handle == 0) {
                    syscall = module.AddFunction("syscall", signature);
                } else if (!syscall.IsDeclaration || syscall.GlobalValueType != signature) {
                    throw new CompilationError("error CCSC2001: Native threading symbol 'syscall' conflicts with a source declaration.");
                }
                LLVMValueRef timeout = nil;
                if (!wake) {
                    timeout = module.GetNamedGlobal("ccsc.futex.timeout");
                    if (timeout.Handle == 0) {
                        LLVMValueRef duration = context.GetConstStruct([ LLVMValueRef.CreateConstInt(wide, 1), LLVMValueRef.CreateConstNull(wide) ], false);
                        timeout = module.AddGlobal(duration.TypeOf, "ccsc.futex.timeout");
                        timeout.Initializer = duration;
                        timeout.IsGlobalConstant = true;
                        timeout.Linkage = LLVMLinkage.LLVMInternalLinkage;
                    }
                }
                // SYS_futex on x86-64 and asm-generic AArch64, respectively.
                LLVMValueRef number = LLVMValueRef.CreateConstInt(wide, triple.StartsWith("x86_64") ? 202u : 98u);
                LLVMValueRef op = LLVMValueRef.CreateConstInt(wide, wake ? 129u : 128u);
                builder.BuildCall2(signature, syscall, [ number, address, op, LLVMValueRef.CreateConstInt(wide, value), timeout, nil, LLVMValueRef.CreateConstNull(wide) ]);
            }
            
            // A circular FIFO needs only a tail pointer next to the lock.
            // Each sleeping call supplies its own link, ready flag and (on
            // Windows) condition variable. The gate protects every link.
            LLVMValueRef Slot(LLVMValueRef address, uint index) {
                return builder.BuildGEP2(pointer, address, [ LLVMValueRef.CreateConstInt(word, index) ]);
            }
            
            // Darwin ARM64 only. The existing flag doubles as a park request.
            // The monitor, not the relaxed observations, publishes user data.
            void Observe(LLVMValueRef hook, LLVMValueRef ready, LLVMBasicBlockRef reacquire) {
                LLVMBasicBlockRef start = builder.InsertBlock;
                LLVMBasicBlockRef poll = context.AppendBasicBlock(hook, "observe");
                LLVMBasicBlockRef next = context.AppendBasicBlock(hook, "next");
                LLVMBasicBlockRef request = context.AppendBasicBlock(hook, "request");
                LLVMBasicBlockRef park = context.AppendBasicBlock(hook, "park");
                builder.BuildBr(poll);
                builder.PositionAtEnd(poll);
                LLVMValueRef remaining = builder.BuildPhi(word);
                LLVMValueRef state = builder.BuildLoad2(word, ready);
                state.Alignment = 4;
                state.Ordering = LLVMAtomicOrdering.LLVMAtomicOrderingMonotonic;
                builder.BuildCondBr(builder.BuildIsNull(state), next, reacquire);
                builder.PositionAtEnd(next);
                LLVMValueRef count = builder.BuildSub(remaining, LLVMValueRef.CreateConstInt(word, 1));
                remaining.AddIncoming([ LLVMValueRef.CreateConstInt(word, 8192), count ], [ start, next ], 2);
                builder.BuildCondBr(builder.BuildIsNull(count), request, poll);
                builder.PositionAtEnd(request);
                // Selection wins immediately or observes the park request and
                // issues a wake. Never overwrite an already selected waiter.
                LLVMValueRef pair = LLVM.BuildAtomicCmpXchg(builder, ready, zero, parking, LLVMAtomicOrdering.LLVMAtomicOrderingMonotonic, LLVMAtomicOrdering.LLVMAtomicOrderingMonotonic, 0);
                builder.BuildCondBr(builder.BuildExtractValue(pair, 1), park, reacquire);
                builder.PositionAtEnd(park);
            }
            
            void BindWait(LLVMValueRef hook) {
                if (hook.Handle == 0) {
                    return;
                }
                if (observe && hook.FirstUse.Handle != 0 && hook.FirstUse.NextUse.Handle != 0) {
                    hook.AddAttributeAtIndex(LLVMAttributeIndex.LLVMAttributeFunctionIndex, context.CreateEnumAttribute("noinline", 0));
                }
                hook.Linkage = LLVMLinkage.LLVMInternalLinkage;
                builder.PositionAtEnd(context.AppendBasicBlock(hook, "entry"));
                LLVMValueRef gate = hook.GetParam(0), queue = Slot(gate, 1);
                LLVMValueRef tail = builder.BuildLoad2(pointer, queue);
                LLVMTypeRef record = context.GetStructType(windows ? [ pointer, pointer, pointer ] : [ pointer, pointer ], false);
                LLVMValueRef node = builder.BuildAlloca(record);
                builder.BuildStore(node, node);
                LLVMValueRef ready = Slot(node, 1);
                if (!observe) {
                    builder.BuildStore(zero, ready);
                }
                if (windows) {
                    builder.BuildStore(nil, Slot(node, 2));
                }
                LLVMValueRef last = builder.BuildSelect(builder.BuildIsNull(tail), node, tail);
                builder.BuildStore(builder.BuildLoad2(pointer, last), node);
                builder.BuildStore(node, last);
                builder.BuildStore(node, queue);
                LLVMBasicBlockRef sleep = context.AppendBasicBlock(hook, "sleep");
                LLVMBasicBlockRef done = context.AppendBasicBlock(hook, "done");
                builder.BuildBr(sleep);
                builder.PositionAtEnd(sleep);
                if (windows) {
                    Native("SleepConditionVariableSRW", word, Slot(node, 2), gate, LLVMValueRef.CreateConstInt(word, uint.MaxValue), zero);
                } else {
                    // Re-arm only while holding the gate, before publishing
                    // the record or retrying an unselected wake.
                    if (observe) {
                        builder.BuildStore(zero, ready);
                    }
                    builder.BuildCall2(exit.GlobalValueType, exit, [ gate ]);
                    // Compare and park closes the unlock/notification race.
                    // A bounded kernel wait allows recovery even on a missed
                    // native wake. Only selection under the gate ends Wait.
                    if (linux) {
                        Futex(ready, false, 0);
                    } else {
                        LLVMBasicBlockRef reacquire = default;
                        if (observe) {
                            reacquire = context.AppendBasicBlock(hook, "reacquire");
                            Observe(hook, ready, reacquire);
                        }
                        LLVMValueRef expected = LLVMValueRef.CreateConstInt(context.Int64Type, observe ? 2u : 0u);
                        Native("os_sync_wait_on_address_with_timeout", word, ready, expected, LLVMValueRef.CreateConstInt(context.Int64Type, 4), zero, LLVMValueRef.CreateConstInt(word, 32), LLVMValueRef.CreateConstInt(context.Int64Type, 1000000000));
                        if (observe) {
                            builder.BuildBr(reacquire);
                            builder.PositionAtEnd(reacquire);
                        }
                    }
                    builder.BuildCall2(enter.GlobalValueType, enter, [ gate ]);
                }
                builder.BuildCondBr(builder.BuildICmp(LLVMIntPredicate.LLVMIntEQ, builder.BuildLoad2(word, ready), selected), done, sleep);
                builder.PositionAtEnd(done);
                builder.BuildRet(LLVMValueRef.CreateConstInt(context.Int1Type, 1));
            }
            
            void BindPulse(LLVMValueRef hook, bool all) {
                if (hook.Handle == 0) {
                    return;
                }
                hook.Linkage = LLVMLinkage.LLVMInternalLinkage;
                builder.PositionAtEnd(context.AppendBasicBlock(hook, "entry"));
                if (waitHook.Handle == 0) {
                    // The only waits may have been in dead internal methods.
                    builder.BuildRetVoid();
                    return;
                }
                LLVMValueRef queue = Slot(hook.GetParam(0), 1);
                LLVMBasicBlockRef check = context.AppendBasicBlock(hook, "check");
                LLVMBasicBlockRef wake = context.AppendBasicBlock(hook, "wake");
                LLVMBasicBlockRef done = context.AppendBasicBlock(hook, "done");
                builder.BuildBr(check);
                builder.PositionAtEnd(check);
                LLVMValueRef tail = builder.BuildLoad2(pointer, queue);
                builder.BuildCondBr(builder.BuildIsNull(tail), done, wake);
                builder.PositionAtEnd(wake);
                LLVMValueRef head = builder.BuildLoad2(pointer, tail);
                builder.BuildStore(builder.BuildLoad2(pointer, head), tail);
                builder.BuildStore(builder.BuildSelect(builder.BuildICmp(LLVMIntPredicate.LLVMIntEQ, head, tail), nil, tail), queue);
                LLVMValueRef ready = Slot(head, 1);
                if (observe) {
                    LLVMBasicBlockRef notify = context.AppendBasicBlock(hook, "notify");
                    LLVMValueRef old = LLVM.BuildAtomicRMW(builder, LLVMAtomicRMWBinOp.LLVMAtomicRMWBinOpXchg, ready, selected, LLVMAtomicOrdering.LLVMAtomicOrderingRelease, 0);
                    builder.BuildCondBr(builder.BuildICmp(LLVMIntPredicate.LLVMIntEQ, old, parking), notify, all ? check : done);
                    builder.PositionAtEnd(notify);
                } else {
                    LLVMValueRef store = builder.BuildStore(selected, ready);
                    store.Alignment = 4;
                    store.Ordering = LLVMAtomicOrdering.LLVMAtomicOrderingRelease;
                }
                if (windows) {
                    Native("WakeConditionVariable", context.VoidType, Slot(head, 2));
                } else if (linux) {
                    Futex(ready, true, 1);
                } else {
                    Native("os_sync_wake_by_address_any", word, ready, LLVMValueRef.CreateConstInt(context.Int64Type, 4), zero);
                }
                builder.BuildBr(all ? check : done);
                builder.PositionAtEnd(done);
                builder.BuildRetVoid();
            }
            
            LLVMValueRef Native(string name, LLVMTypeRef result, params LLVMValueRef[] arguments) {
                LLVMTypeRef signature = LLVMTypeRef.CreateFunction(result, System.Array.ConvertAll(arguments, a => a.TypeOf));
                LLVMValueRef target = module.GetNamedFunction(name);
                if (target.Handle == 0) {
                    target = module.AddFunction(name, signature);
                } else if (!target.IsDeclaration || target.GlobalValueType != signature) {
                    throw new CompilationError($"error CCSC2001: Native threading symbol '{name}' conflicts with a source declaration.");
                }
                return builder.BuildCall2(signature, target, arguments);
            }
            
            void Require(LLVMValueRef owner, LLVMValueRef valid) {
                LLVMBasicBlockRef done = context.AppendBasicBlock(owner, "ok"), fail = context.AppendBasicBlock(owner, "failure");
                builder.BuildCondBr(valid, done, fail);
                builder.PositionAtEnd(fail);
                Native("llvm.trap", context.VoidType);
                builder.BuildUnreachable();
                builder.PositionAtEnd(done);
            }
        }
        
        private static void PrepareExecutable(LLVMModuleRef module, string entry) {
            LLVMValueRef start = module.GetNamedFunction(entry);
            if (start.Handle == 0 || start.IsDeclaration || start.Linkage != LLVMLinkage.LLVMExternalLinkage ||
                start.ParamsCount != 0 || start.ReturnType != module.Context.VoidType) {
                throw new CompilationError($"error CCSC0002: Entry '{entry}' must name an exported parameterless void method.");
            }
            for (LLVMValueRef f = module.FirstFunction; f.Handle != 0; f = f.NextFunction) {
                if (f.IsDeclaration) {
                    if (f.IntrinsicID == 0) {
                        f.DLLStorageClass = LLVMDLLStorageClass.LLVMDLLImportStorageClass;
                    }
                } else {
                    // Win64 non-leaf frames need asynchronous unwind records even without language exceptions.
                    f.AddAttributeAtIndex(LLVMAttributeIndex.LLVMAttributeFunctionIndex, module.Context.CreateEnumAttribute("uwtable", 2));
                    if (f.Linkage == LLVMLinkage.LLVMExternalLinkage) {
                        LLVMComdatRef group = module.GetOrInsertComdat(f.Name);
                        group.SelectionKind = LLVMComdatSelectionKind.LLVMNoDeduplicateComdatSelectionKind;
                        f.Comdat = group;
                    }
                }
            }
        }
        
    }
    
}
