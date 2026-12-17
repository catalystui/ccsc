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
            LLVMValueRef heap = windows ? Import("GetProcessHeap", pointer, []) : default;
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
                    builder.BuildCall2(trap.GlobalValueType, trap, []);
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
                LLVMValueRef[] arguments = windows ? [ builder.BuildCall2(heap.GlobalValueType, heap, []), zero, argument ] : [ argument ];
                return builder.BuildCall2(target.GlobalValueType, target, arguments);
            }
        }

        internal static void BindThreads(LLVMModuleRef module, string triple, uint width) {
            LLVMValueRef start = module.GetNamedFunction("ccsc.thread.start");
            if (start.Handle == 0) {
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
            Dictionary<LLVMValueRef, LLVMValueRef> adapters = [];
            // The portable hook carries a direct source function, never a
            // dynamically typed delegate. Adapt its signature once per entry.
            for (LLVMUseRef use = start.FirstUse; use.Handle != 0; use = use.NextUse) {
                LLVMValueRef call = use.User, target = call.GetOperand(0);
                if (!adapters.TryGetValue(target, out LLVMValueRef adapter)) {
                    adapter = module.AddFunction("ccsc.thread.entry", LLVMTypeRef.CreateFunction(windows ? word : pointer, [ pointer ]));
                    adapter.Linkage = LLVMLinkage.LLVMInternalLinkage;
                    adapters.Add(target, adapter);
                    builder.PositionAtEnd(context.AppendBasicBlock(adapter, "entry"));
                    builder.BuildCall2(target.GlobalValueType, target, target.ParamsCount == 0 ? [] : [ adapter.GetParam(0) ]);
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
            if (!module.TryVerify(LLVMVerifierFailureAction.LLVMReturnStatusAction, out string error)) {
                throw new CompilationError($"error CCSC2002: Invalid thread provider: {error}");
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
