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
            LLVMTargetMachineRef machine = target.CreateTargetMachine(triple, "generic", "",
                codeGen, LLVMRelocMode.LLVMRelocPIC, LLVMCodeModel.LLVMCodeModelDefault);
            if (machine.Handle == 0) {
                throw new CompilationError($"error CCSC2001: Cannot create target machine for {triple}.");
            }
            try {
                module.Target = triple;
                LLVMTargetDataRef layout = machine.CreateTargetDataLayout();
                try {
                    module.DataLayout = layout.StringRepresentation;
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
